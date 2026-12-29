using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string, object>;

// Plan, approve, apply and rollback for catalog edits (develop, auto, preset apply, rate, import). See Approval.cs.
//   adobe lr develop --ids 1,2 --exposure 0.5 --plan p.json   reads current state, writes the plan
//   adobe lr approve p.json [--code X]                        a person confirms in a terminal, or --code records their approval given in chat
//   adobe lr apply p.json [--apply]                           preview; with --apply: drift check, snapshots, write, verify, receipt
//   adobe lr rollback p.json [--apply]                        preview; with --apply: restores the state recorded in the plan
internal static partial class Plans {
    internal const string DirectApplyVariable="LR_DIRECT_APPLY";
    internal static readonly string[] Plannable={"develop","auto","preset apply","rate","import"};
    static readonly string[] AutoKeys={"Exposure2012","Contrast2012","Highlights2012","Shadows2012","Whites2012","Blacks2012",
        "Vibrance","Saturation","WhiteBalance","Temperature","Tint","IncrementalTemperature","IncrementalTint"};
    const int Shown=30;

    static void Check(bool ok,string message){if(!ok)throw new ArgumentException(message);}
    internal static string GateMessage{get{
        return "非交互调用方执行写入需要已批准的计划：把 --apply 换成 --plan 文件.json，由你本人在终端运行 adobe lr approve 文件.json，再运行 adobe lr apply 文件.json。（可信脚本可设 "+DirectApplyVariable+"=1 跳过。）";
    }}
    static string Id(object v){return Convert.ToString(v,CultureInfo.InvariantCulture);}
    static string Sha(string text){
        using(var sha=SHA256.Create()){
            var s=new StringBuilder(64);
            foreach(var b in sha.ComputeHash(new UTF8Encoding(false).GetBytes(text)))s.Append(b.ToString("x2"));
            return s.ToString();
        }
    }
    // Key-sorted JSON, so the same settings always hash the same regardless of plugin output order.
    static object Canonical(object v){
        var m=v as Map;
        if(m!=null){var s=new SortedDictionary<string,object>(StringComparer.Ordinal);foreach(var kv in m)s[kv.Key]=Canonical(kv.Value);return s;}
        var l=v as IList;
        if(l!=null&&!(v is string))return l.Cast<object>().Select(Canonical).ToList();
        return v;
    }
    static bool DevelopKind(string op){return op!="rate";}

    // 单次改动上限：防止一份计划把照片改得面目全非。--max-change 只能放宽或收紧列出的滑块。
    internal const decimal DefaultExposureChange=1.5m,DefaultSliderChange=40m;
    static decimal SliderMax(string key){return key=="Exposure2012"?5m:100m;}
    static decimal Num(object v){return v==null?0m:Convert.ToDecimal(v,CultureInfo.InvariantCulture);}
    internal static Map ParseMaxChange(string text,Map parameters){
        var limits=new Map();
        foreach(var key in parameters.Keys)limits[key]=key=="Exposure2012"?DefaultExposureChange:DefaultSliderChange;
        if(text==null)return limits;
        foreach(var part in text.Split(',')){
            var kv=part.Split('=');
            Check(kv.Length==2,"--max-change 格式为 exposure=2,contrast=60");
            string name=kv[0].Trim().ToLowerInvariant();
            string key=parameters.Keys.FirstOrDefault(k=>k.Replace("2012","").ToLowerInvariant()==name);
            Check(key!=null,"--max-change 的 "+name+" 不在本次调整的参数中。");
            decimal n;
            Check(Decimal.TryParse(kv[1].Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out n)&&n>0&&n<=2*SliderMax(key),
                "--max-change "+name+" 须为 0 至 "+(2*SliderMax(key))+" 的正数。");
            limits[key]=n;
        }
        return limits;
    }
    // 每张照片的目标值；增量模式按当前值相加并截断到滑块范围。缺省值按 Lightroom 默认 0 计。
    static Map Target(Map parameters,Map before,bool relative){
        var after=new Map();
        foreach(var kv in parameters){
            decimal v=relative?Num(Json.Get(before,kv.Key))+Num(kv.Value):Num(kv.Value);
            decimal max=SliderMax(kv.Key);
            after[kv.Key]=Math.Max(-max,Math.Min(max,v));
        }
        return after;
    }

    // Current state per photo: filename, display values, and a fingerprint of everything the operation can touch.
    sealed class State {public string File;public Map Values;public string Print;}
    static Dictionary<string,State> Capture(Bridge lr,string op,IList<string> ids,string catalog){
        var states=new Dictionary<string,State>();
        if(!DevelopKind(op)){
            for(int i=0;i<ids.Count;i+=100){
                var chunk=ids.Skip(i).Take(100).ToList();
                var r=lr.Call("get_photo_metadata",new Map{{"photo_ids",chunk}},catalog);
                Check(!Cli.NonEmpty(Json.Get(r,"missing")),"照片不存在: "+Json.Encode(Json.Get(r,"missing")));
                foreach(Map p in (IList)(Json.Get(r,"photos")??new List<object>())){
                    int rating=p.ContainsKey("rating")&&p["rating"]!=null?Convert.ToInt32(p["rating"]):0;
                    int pick=p.ContainsKey("pickStatus")&&p["pickStatus"]!=null?Convert.ToInt32(p["pickStatus"]):0;
                    states[Id(p["id"])]=new State{File=Json.Get(p,"filename") as string,
                        Values=new Map{{"rating",rating},{"pick",pick}},Print="rating="+rating+";pick="+pick};
                }
            }
        } else {
            string temp=Path.Combine(Path.GetTempPath(),"lr-plan-"+Guid.NewGuid().ToString("N")+".json");
            try{
                for(int i=0;i<ids.Count;i+=3000){
                    var chunk=ids.Skip(i).Take(3000).ToList();
                    var r=lr.Call("export_develop_settings",new Map{{"photo_ids",chunk},{"destination",temp},{"overwrite",true}},catalog);
                    Check(!Cli.NonEmpty(Json.Get(r,"missing")),"照片不存在: "+Json.Encode(Json.Get(r,"missing")));
                    var doc=Json.Parse(File.ReadAllText(temp,Encoding.UTF8));
                    foreach(Map p in (IList)doc["photos"]){
                        var settings=Json.Get(p,"settings") as Map??new Map();
                        states[Id(p["id"])]=new State{File=Json.Get(p,"filename") as string,Values=settings,
                            Print=Sha(Json.Encode(Canonical(settings)))};
                    }
                }
            } finally { if(File.Exists(temp))File.Delete(temp); }
        }
        var lost=ids.Where(id=>!states.ContainsKey(id)).ToList();
        Check(lost.Count==0,"未读到照片状态: "+String.Join(",",lost.Take(20)));
        return states;
    }
    static Map Shown_(string op,Map parameters,Map values){
        var keys=op=="develop"?parameters.Keys.ToList():op=="auto"?AutoKeys.ToList():op=="rate"?new List<string>{"rating","pick"}:new List<string>();
        var m=new Map();
        foreach(var k in keys)m[k]=values.ContainsKey(k)?values[k]:null;
        return m;
    }

    internal static int Create(string file,string op,string tool,Map parameters,List<string> ids,Bridge lr,bool relative=false,Map limits=null){
        Check(Plannable.Contains(op),"--plan 适用于 develop、auto、preset apply、rate。");
        Check(ids.Count<=3000,"单个计划最多 3000 张，请拆分。");
        var catalog=Json.Get(lr.Call("get_catalog_info",new Map()),"path") as string;
        Check(!String.IsNullOrEmpty(catalog),"无法确定当前目录。");
        var states=Capture(lr,op,ids,catalog);
        var targets=new Dictionary<string,Map>();
        if(op=="develop"){
            if(limits==null)limits=ParseMaxChange(null,parameters);
            var over=new List<string>();
            foreach(var id in ids){
                var before=Shown_(op,parameters,states[id].Values);
                var after=Target(parameters,before,relative);
                foreach(var kv in after){
                    decimal change=Math.Abs(Num(kv.Value)-Num(Json.Get(before,kv.Key)));
                    if(change>Num(limits[kv.Key]))over.Add(id+":"+kv.Key.Replace("2012","")+" 变化 "+change.ToString("0.##",CultureInfo.InvariantCulture));
                }
                targets[id]=after;
            }
            Check(over.Count==0,"以下改动超过单次上限（曝光 "+DefaultExposureChange+" EV、其余 "+DefaultSliderChange+"，可用 --max-change 调整），未生成计划: "+String.Join("; ",over.Take(20))+(over.Count>20?" …共 "+over.Count+" 处":""));
        }
        var doc=new Map{
            {"kind","lr-plan"},{"version",1},{"created",DateTime.UtcNow.ToString("o")},
            {"expires",DateTime.UtcNow.Add(Approval.Lifetime).ToString("o")},
            {"catalog",catalog},{"op",op},{"tool",tool},{"parameters",parameters},
            {"items",ids.Select(id=>{
                var item=new Map{{"id",id},{"filename",states[id].File},
                    {"before",Shown_(op,parameters,states[id].Values)},{"state",states[id].Print}};
                if(targets.ContainsKey(id))item["after"]=targets[id];
                return item;}).ToList()}};
        if(op=="develop"){doc["mode"]=relative?"relative":"absolute";doc["max_change"]=limits;}
        string path=Path.GetFullPath(file);
        string digest=Approval.WritePlan(path,Json.Encode(doc));
        Console.WriteLine(Json.Encode(new {plan=path,sha256=digest,code=digest.Substring(0,Approval.CodeLength),status="pending",
            op,mode=Json.Get(doc,"mode"),count=ids.Count,parameters,next="由你本人运行: adobe lr approve \""+path+"\" ；之后: adobe lr apply \""+path+"\" --apply"}));
        return 0;
    }

    static Map Load(string file){
        string path=Path.GetFullPath(file);
        Check(File.Exists(path),"找不到计划: "+path);
        Check(new FileInfo(path).Length<64*1024*1024,"计划文件过大。");
        var plan=Json.Parse(File.ReadAllText(path,Encoding.UTF8));
        Check("lr-plan".Equals(Json.Get(plan,"kind"))&&Equals(1,Json.Get(plan,"version")),"不是 lr 计划文件: "+path);
        Check(Plannable.Contains(Json.Get(plan,"op") as string),"计划中的操作无效。");
        return plan;
    }
    static DateTime Expires(Map plan){
        return DateTime.Parse((string)plan["expires"],CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToUniversalTime();
    }
    static List<Map> Items(Map plan){return ((IList)plan["items"]).Cast<Map>().ToList();}
    static string Value(object v){
        if(v==null)return "—";
        if(v is decimal||v is double)return Convert.ToDecimal(v).ToString("0.####",CultureInfo.InvariantCulture);
        return Convert.ToString(v,CultureInfo.InvariantCulture);
    }
    static string Pick(object v){var n=v==null?0:Convert.ToInt32(v);return n==1?"pick":n==-1?"reject":"none";}
    static string Summary(Map plan){
        string op=(string)plan["op"];
        if(op=="import")return ImportSummary(plan);
        var p=(Map)plan["parameters"];
        var items=Items(plan);
        var s=new StringBuilder();
        s.AppendLine("Lightroom 计划  "+op+"  共 "+items.Count+" 张");
        s.AppendLine("目录      "+plan["catalog"]);
        bool rel="relative".Equals(Json.Get(plan,"mode"));
        if(op=="develop")s.AppendLine((rel?"增量      ":"设为      ")+String.Join("  ",p.Select(kv=>kv.Key.Replace("2012","")+"="+(rel&&Num(kv.Value)>0?"+":"")+Value(kv.Value))));
        var caps=Json.Get(plan,"max_change") as Map;
        if(caps!=null)s.AppendLine("单次上限  "+String.Join("  ",caps.Select(kv=>kv.Key.Replace("2012","")+" ±"+Value(kv.Value))));
        if(op=="auto")s.AppendLine("自动调整  "+(true.Equals(Json.Get(p,"tone"))?"色调 ":"")+(true.Equals(Json.Get(p,"white_balance"))?"白平衡":""));
        if(op=="preset apply")s.AppendLine("预设      "+(Json.Get(p,"preset_uuid")??((Json.Get(p,"preset_folder")!=null?p["preset_folder"]+" / ":"")+p["preset_name"]))+"（预设包含的参数全部覆盖）");
        if(op=="rate")s.AppendLine("设为      "+(p.ContainsKey("rating")?"★"+p["rating"]+" ":"")+(p.ContainsKey("flag")?"旗标 "+p["flag"]:""));
        s.AppendLine("执行前每张自动保存快照或记录原值，可用 adobe lr rollback 恢复。");
        foreach(var it in items.Take(Shown)){
            var before=Json.Get(it,"before") as Map??new Map();
            string change;
            var target=Json.Get(it,"after") as Map??p;
            if(op=="develop")change=String.Join("  ",p.Select(kv=>kv.Key.Replace("2012","")+" "+Value(Json.Get(before,kv.Key))+"→"+Value(Json.Get(target,kv.Key))));
            else if(op=="rate")change="★"+Value(Json.Get(before,"rating"))+" "+Pick(Json.Get(before,"pick"))+" → "+
                (p.ContainsKey("rating")?"★"+p["rating"]:"★"+Value(Json.Get(before,"rating")))+" "+(p.ContainsKey("flag")?p["flag"]:Pick(Json.Get(before,"pick")));
            else if(op=="auto")change="当前 "+String.Join(" ",before.Where(kv=>kv.Value!=null).Select(kv=>kv.Key.Replace("2012","")+"="+Value(kv.Value)));
            else change="";
            s.AppendLine("  "+Id(it["id"]).PadLeft(8)+"  "+(Json.Get(it,"filename")??"?")+"  "+change);
        }
        if(items.Count>Shown)s.AppendLine("  …另 "+(items.Count-Shown)+" 张，完整列表见计划文件");
        return s.ToString().TrimEnd();
    }
    static List<string> Drift(Map plan,Dictionary<string,State> now,Func<Map,string> expected){
        return Items(plan).Where(it=>now[Id(it["id"])].Print!=expected(it)).Select(it=>Id(it["id"])).ToList();
    }
    static string Catalog(Bridge lr,Map plan){
        var current=Json.Get(lr.Call("get_catalog_info",new Map()),"path") as string;
        Check(String.Equals(current,(string)plan["catalog"],StringComparison.Ordinal),"当前目录与计划不符: "+current);
        return current;
    }
    static void Fail(Map result){
        if(!true.Equals(Json.Get(result,"success"))||new[]{"missing","failed","skipped","ai_update_failed","cancelled"}.Any(k=>Cli.NonEmpty(Json.Get(result,k))))
            throw new IOException("Lightroom 报告未完成: "+Json.Encode(result));
    }

    static int Apply(string file,int seconds){
        string path=Path.GetFullPath(file);
        var plan=Load(path);
        string op=(string)plan["op"],tool=(string)plan["tool"];
        var p=(Map)plan["parameters"];
        var ids=Items(plan).Select(it=>Id(it["id"])).ToList();
        // develop 计划逐张记录目标值（增量模式下各不相同）；旧计划没有 after 时用统一参数。
        var targets=Items(plan).ToDictionary(it=>Id(it["id"]),it=>Json.Get(it,"after") as Map??p);
        using(var lr=new Bridge(seconds)){
            string catalog=Catalog(lr,plan);
            var now=Capture(lr,op,ids,catalog);
            var drift=Drift(plan,now,it=>(string)it["state"]);
            Check(drift.Count==0,"计划生成后这些照片已被修改，未执行: "+String.Join(",",drift.Take(20))+"。请重新生成计划。");
            string digest=Approval.Claim(path,Expires(plan));
            var receipt=new Map{{"status","running"},{"digest",digest},{"op",op},{"catalog",catalog},{"started",DateTime.UtcNow.ToString("o")}};
            var snapshots=new Map();var completed=new List<string>();var reports=new List<Map>();
            receipt["snapshots"]=snapshots;receipt["completed_ids"]=completed;
            int code=0;
            try{
                if(DevelopKind(op)){
                    string name="lr-plan "+digest.Substring(0,12);
                    foreach(var id in ids){
                        var r=lr.Call("create_develop_snapshot",new Map{{"photo_id",id},{"name",name}},catalog);
                        Fail(r);
                        snapshots[id]=Id(Json.Get((Map)r["snapshot"],"id"));
                    }
                }
                int size=DevelopKind(op)?100:1000;
                for(int i=0;i<ids.Count;i+=size){
                    var batch=ids.Skip(i).Take(size).ToList();
                    Map request;
                    if(op=="develop")request=new Map{{"items",batch.Select(id=>new Map{{"photo_id",id},{"settings",targets[id]}}).ToList()}};
                    else {request=new Map(p);request["photo_ids"]=batch;}
                    var r=lr.Call(tool,request,catalog);
                    reports.Add(r);
                    Fail(r);
                    completed.AddRange(batch);
                }
                receipt["status"]="applied";
            }catch(Exception e){
                receipt["status"]="failed";receipt["error"]=e.Message;code=3;
            }
            // Record the state after the write; rollback refuses if it changes again before rollback.
            try{
                var after=Capture(lr,op,ids,catalog);
                receipt["after"]=ids.ToDictionary(id=>id,id=>(object)after[id].Print);
                var mismatch=new List<string>();
                if(op=="develop")foreach(var id in completed)foreach(var kv in targets[id]){
                    object v;
                    if(!after[id].Values.TryGetValue(kv.Key,out v)||v==null||Math.Abs(Convert.ToDecimal(v)-Convert.ToDecimal(kv.Value))>0.0001m)mismatch.Add(id+":"+kv.Key);
                }
                if(op=="rate")foreach(var id in completed){
                    var a=after[id].Values;
                    if(p.ContainsKey("rating")&&Convert.ToInt32(a["rating"])!=Convert.ToInt32(p["rating"]))mismatch.Add(id+":rating");
                    if(p.ContainsKey("flag")&&Pick(a["pick"])!=(string)p["flag"])mismatch.Add(id+":flag");
                }
                if(op=="auto"||op=="preset apply")receipt["changed"]=completed.Count(id=>after[id].Print!=now[id].Print);
                receipt["verified"]=mismatch.Count==0&&code==0;
                receipt["mismatches"]=mismatch;
                if(mismatch.Count>0&&code==0){receipt["status"]="unverified";code=3;}
            }catch(Exception e){receipt["verified"]=false;receipt["verify_error"]=e.Message;if(code==0)code=3;}
            receipt["finished"]=DateTime.UtcNow.ToString("o");
            receipt["reports"]=reports;
            Approval.WriteReceipt(path,Json.Encode(receipt));
            Console.WriteLine(Json.Encode(new Map{{"success",code==0},{"plan",path},{"status",receipt["status"]},{"count",ids.Count},
                {"completed",completed.Count},{"verified",receipt["verified"]},{"mismatches",Json.Get(receipt,"mismatches")},
                {"error",Json.Get(receipt,"error")},{"ids",String.Join(",",ids)},{"rollback","adobe lr rollback \""+path+"\" --apply"}}));
            if(code!=0)Cli.Fail("执行未完全成功，回执见 "+path+Approval.AppliedSuffix+"。可用 adobe lr rollback 恢复。");
            return code;
        }
    }

    static int Rollback(string file,bool force,int seconds){
        string path=Path.GetFullPath(file);
        var plan=Load(path);
        var receipt=Json.Parse(Approval.ReadReceipt(path));
        Check(!"running".Equals(Json.Get(receipt,"status")),"计划仍在执行或执行被中断，先在 Lightroom 中核对。");
        Check(!force||Approval.Interactive,"--force 只能由你本人在终端使用。");
        string op=(string)plan["op"];
        var ids=Items(plan).Select(it=>Id(it["id"])).ToList();
        var after=Json.Get(receipt,"after") as Map;
        using(var lr=new Bridge(seconds)){
            string catalog=Catalog(lr,plan);
            var now=Capture(lr,op,ids,catalog);
            if(!force){
                Check(after!=null,"回执缺少执行后的状态，需由你本人在终端加 --force 回滚。");
                var drift=ids.Where(id=>!Equals(Json.Get(after,id),now[id].Print)).ToList();
                Check(drift.Count==0,"执行后这些照片又被修改过，回滚会覆盖这些修改，未执行: "+String.Join(",",drift.Take(20))+"。确认后由你本人在终端加 --force。");
            }
            Approval.ClaimRollback(path,"{\"status\":\"running\"}");
            var result=new Map{{"status","rolled-back"},{"started",DateTime.UtcNow.ToString("o")}};
            int code=0;
            try{
                if(DevelopKind(op)){
                    var snaps=(Map)receipt["snapshots"];
                    foreach(var id in ids){
                        object snap;
                        if(!snaps.TryGetValue(id,out snap))continue; // no snapshot: the write never reached this photo
                        Fail(lr.Call("apply_develop_snapshot",new Map{{"photo_id",id},{"snapshot_id",Id(snap)}},catalog));
                    }
                } else {
                    foreach(var g in Items(plan).GroupBy(it=>Json.Encode(it["before"]))){
                        var before=(Map)g.First()["before"];
                        Fail(lr.Call("set_rating_and_flag",new Map{{"photo_ids",g.Select(it=>Id(it["id"])).ToList()},
                            {"rating",Convert.ToInt32(before["rating"])},{"flag",Pick(before["pick"])}},catalog));
                    }
                }
                var restored=Capture(lr,op,ids,catalog);
                var drift=Drift(plan,restored,it=>(string)it["state"]);
                result["verified"]=drift.Count==0;
                result["not_restored"]=drift;
                if(drift.Count>0){result["status"]="unverified";code=3;}
            }catch(Exception e){result["status"]="failed";result["error"]=e.Message;code=3;}
            result["finished"]=DateTime.UtcNow.ToString("o");
            Approval.WriteRollback(path,Json.Encode(result));
            result["plan"]=path;result["success"]=code==0;
            Console.WriteLine(Json.Encode(result));
            return code;
        }
    }

    // 不带 --apply 时只读计划与批准状态，不连接 Lightroom，与其他写入命令的预览约定一致（Flow 预览不会真的执行）。
    static int Preview(string file,string verb){
        string path=Path.GetFullPath(file);
        var plan=Load(path);
        string status=Approval.Status(path);
        var ids=(string)plan["op"]=="import"?new List<string>():Items(plan).Select(it=>Id(it["id"])).ToList();
        bool ready=verb=="apply"?status=="approved":status=="applied";
        Console.WriteLine(Json.Encode(new Map{{"preview",true},{"action",verb},{"plan",path},{"op",plan["op"]},{"status",status},
            {"ready",ready},{"count",ids.Count},{"ids",String.Join(",",ids)},{"expires",plan["expires"]}}));
        if(!ready)Cli.Fail(verb=="apply"
            ?(status=="pending"?"计划尚未批准：由你本人在终端运行 adobe lr approve \""+path+"\"。":"计划状态为 "+status+"，不能执行。")
            :"计划状态为 "+status+"，只有已执行的计划可以回滚。");
        return ready?0:2;
    }

    internal static int Run(string[] argv){
        string verb=argv[0];
        Check(argv.Length>=2,"用法: adobe lr approve 计划.json [--code 摘要前6位] | adobe lr apply|rollback 计划.json [--apply]");
        string file=argv[1];
        bool force=false,apply=false,timed=false;int seconds=600;string code=null;
        for(int i=2;i<argv.Length;i++){
            if(verb!="approve"&&argv[i]=="--apply")apply=true;
            else if(verb=="rollback"&&argv[i]=="--force")force=true;
            else if(verb=="approve"&&argv[i]=="--code"&&i+1<argv.Length)code=argv[++i];
            else if(argv[i]=="--timeout"&&i+1<argv.Length&&verb!="approve"){
                Check(Int32.TryParse(argv[++i],out seconds)&&seconds>=5&&seconds<=1800,"--timeout 范围 5 至 1800");
                timed=true;
            }
            else throw new ArgumentException("未识别的参数 "+argv[i]);
        }
        if(verb=="approve"){var plan=Load(file);return Approval.Approve(Path.GetFullPath(file),Summary(plan),Expires(plan),code);}
        if(!apply)return Preview(file,verb);
        bool import="import".Equals(Json.Get(Load(file),"op"));
        if(verb=="apply")return import?ApplyImport(file,seconds,timed):Apply(file,seconds);
        return import?RollbackImport(file,force,seconds,timed):Rollback(file,force,seconds);
    }
}
