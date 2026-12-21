using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class Tools {
    static readonly Dictionary<string,Map> specs=new Dictionary<string,Map>();
    static Tools(){
        using(var stream=typeof(Tools).Assembly.GetManifestResourceStream("schema.jsonl"))
        using(var reader=new StreamReader(stream)){
            reader.ReadLine();
            var result=(Map)Json.Parse(reader.ReadLine())["result"];
            foreach(Map m in (IList)result["tools"]) specs.Add((string)m["name"],m);
        }
    }
    static void Require(bool ok,string msg){if(!ok)throw new ArgumentException(msg);}
    static Map Spec(string name){
        Require(specs.ContainsKey(name),"Unknown tool: "+name);
        return specs[name];
    }
    static void Validate(object value,Map schema,string label){
        var kind=Json.Get(schema,"type");
        string actual=value is Map?"object":value is IList?"array":value is string?"string":
            value is bool?"boolean":value==null?"null":value is int||value is long?"integer":"number";
        var kinds=kind as IList ?? new object[]{kind};
        Require(kind==null||kinds.Contains(actual)||(actual=="integer"&&kinds.Contains("number")),label+" type mismatch");
        var choices=Json.Get(schema,"enum") as IList;
        Require(choices==null||choices.Contains(value),label+" invalid value");
        if(schema.ContainsKey("const"))Require(Object.Equals(schema["const"],value),label+" unexpected value");
        if(actual=="integer"||actual=="number"){
            double n=Convert.ToDouble(value);
            if(schema.ContainsKey("minimum"))Require(n>=Convert.ToDouble(schema["minimum"]),label+" below minimum");
            if(schema.ContainsKey("maximum"))Require(n<=Convert.ToDouble(schema["maximum"]),label+" above maximum");
        }
        if(value is string && schema.ContainsKey("minLength"))Require(((string)value).Length>=Convert.ToInt32(schema["minLength"]),label+" too short");
        var array=value as IList;
        if(array!=null){
            if(schema.ContainsKey("maxItems"))Require(array.Count<=Convert.ToInt32(schema["maxItems"]),label+" too many items");
            if(schema.ContainsKey("minItems"))Require(array.Count>=Convert.ToInt32(schema["minItems"]),label+" too few items");
            if(Json.Get(schema,"items") is Map)foreach(object item in array)Validate(item,(Map)schema["items"],label+"[]");
        }
        var obj=value as Map;
        if(obj==null)return;
        var fields=Json.Get(schema,"properties") as Map;
        foreach(string key in Json.Get(schema,"required") as IList ?? new object[0])Require(obj.ContainsKey(key),label+" missing "+key);
        foreach(var kv in obj){
            if(fields!=null && fields.ContainsKey(kv.Key))Validate(kv.Value,(Map)fields[kv.Key],label+"."+kv.Key);
            else {
                Require(fields==null || schema.ContainsKey("additionalProperties") && !false.Equals(schema["additionalProperties"]),label+" unknown field "+kv.Key);
                if(Json.Get(schema,"propertyNames") is Map)Validate(kv.Key,(Map)schema["propertyNames"],label);
                if(Json.Get(schema,"additionalProperties") is Map)Validate(kv.Value,(Map)schema["additionalProperties"],label);
            }
        }
    }
    static readonly string[] Incomplete={"failed","missing","skipped","cancelled","ai_update_failed"};
    static void Ensure(Map result){
        if(false.Equals(Json.Get(result,"success"))||false.Equals(Json.Get(result,"complete"))||
            Incomplete.Any(k=>Cli.NonEmpty(Json.Get(result,k))))
            throw new IOException("Incomplete step: "+Json.Encode(result));
    }
    static bool ReadOnly(string name,Map args){
        return (name.StartsWith("get_")||name.StartsWith("list_")||
        new[]{"search_photos","compare_develop_presets","summarize_develop_settings","resolve_photo_ids","find_duplicate_groups"}.Contains(name))
        && !args.ContainsKey("save_to") && !"export".Equals(Json.Get(args,"render"));
    }
    public static int Run(string[] av){
        var op=av[0];
        if(op=="tools"){
            Console.WriteLine(Json.Encode(av.Length==1?(object)specs.Keys.ToArray():Spec(av[1])));return 0;
        }
        var a=new Queue<string>(av.Skip(1));
        Require(a.Count>0,"lr call NAME [--file args.json] | lr workflow FILE");
        var target=a.Dequeue();
        bool apply=false; int timeout=60; string file=null;
        while(a.Count>0){
            string flag=a.Dequeue();
            if(flag=="--apply")apply=true;
            else if(flag=="--file"&&op=="call"&&a.Count>0)file=a.Dequeue();
            else if(flag=="--timeout"&&a.Count>0)Require(int.TryParse(a.Dequeue(),out timeout)&&timeout>=5&&timeout<=1800,"timeout 5..1800");
            else throw new ArgumentException("Unexpected option "+flag);
        }
        var steps=new List<Map>();
        if(op=="call")steps.Add(new Map{{"action",target},{"params",file==null?new Map():Json.Parse(File.ReadAllText(file))}});
        else{
            var doc=Json.Parse(File.ReadAllText(target));
            Require(doc.Count==1 && Json.Get(doc,"steps") is IList,"Expected {steps:[...]}");
            foreach(Map step in (IList)doc["steps"])steps.Add(step);
        }
        Require(steps.Count>0,"Empty workflow");
        bool write=false;
        foreach(var step in steps){
            Require(step.Keys.All(k=>k=="action"||k=="params"),"Unknown step property");
            string name=(string)step["action"];
            if(!step.ContainsKey("params"))step.Add("params",new Map());
            var args=step["params"] as Map;
            Require(args!=null,"Expected object parameters");
            Validate(args,(Map)Spec(name)["inputSchema"],name);
            write|=!ReadOnly(name,args);
        }
        if(write&&!apply){Console.WriteLine(Json.Encode(new {preview=true,steps}));return 0;}
        // Raw tool writes cannot be planned (no generic before/after state); only people or trusted scripts run them.
        Require(!write||Approval.DirectAllowed(Plans.DirectApplyVariable),"call/workflow 写入只能由你本人在终端执行，或可信脚本设 "+Plans.DirectApplyVariable+"=1。批量调参请用 develop/auto/preset apply/rate 加 --plan。");
        var results=new List<Map>();
        using(var lr=new Bridge(timeout)){
            try{
                if(write){
                    // One catalog read; the plugin re-checks it before every step.
                    var catalog=Json.Get(lr.Call("get_catalog_info",new Map()),"path") as string;
                    if(String.IsNullOrEmpty(catalog))throw new IOException("Catalog unknown");
                    foreach(var step in steps){
                        var result=Photo.Run(lr,(string)step["action"],(Map)step["params"],catalog);
                        Ensure(result);
                        results.Add(result);
                    }
                } else for(int i=0;i<steps.Count;){
                    string name=(string)steps[i]["action"];
                    int n=0;
                    while(i+n<steps.Count && n<1000 && !Photo.Local((string)steps[i+n]["action"]))n++;
                    if(n<2){
                        // Locally computed step, or a lone plugin step: one ordinary call.
                        var result=Photo.Run(lr,name,(Map)steps[i]["params"]);
                        if(!(op=="call" && name=="find_duplicate_groups"))Ensure(result);
                        results.Add(result);
                        i++;
                        continue;
                    }
                    // Consecutive read-only plugin steps share one request.
                    var chunk=steps.GetRange(i,n);
                    var replies=lr.Batch(chunk.Select(s=>new Map{{"action",s["action"]},{"params",s["params"]}}).ToList(),false,0,null,timeout*n);
                    for(int k=0;k<replies.Count;k++){
                        var reply=(Map)replies[k];
                        if(reply.ContainsKey("error"))throw new IOException(chunk[k]["action"]+" — "+reply["error"]);
                        var result=Json.Get(reply,"result") as Map ?? new Map{{"result",Json.Get(reply,"result")}};
                        Photo.InspectPreviews((string)chunk[k]["action"],result);
                        Ensure(result);
                        results.Add(result);
                    }
                    if(replies.Count<n)throw new IOException("Batch stopped after "+replies.Count+" steps");
                    i+=n;
                }
            }catch(Exception e){
                Console.WriteLine(Json.Encode(new {success=false,completed=results.Count,results}));
                Console.Error.WriteLine(e.Message);return write?3:1;
            }
        }
        Console.WriteLine(Json.Encode(op=="call"?(object)results[0]:results));return 0;
    }
}


