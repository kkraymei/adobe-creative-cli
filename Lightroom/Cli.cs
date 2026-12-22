using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static partial class Cli {
    public const string Version = Product.Version;
    const string Help = "lr "+Version+@" | Lightroom Classic 本地命令行
  lr tools [NAME] | lr call NAME [--file params.json] [--apply]
  lr workflow steps.json [--apply]   写入工作流默认只预览
  lr review --ids 12,34 | --selected --expect 2
  lr auto --ids 12,34 --mode tone|wb|both [--apply]
  lr status                                  当前目录和版本
  lr selected [--limit 100] [--offset 0]     无选择时可能返回整个胶片栏
  lr search --filename IMG [--rating 4] [--camera 型号] [--folder 路径]
  lr preset list [--query 名称] [--folder 分组] [--refresh]  列表缓存 60 秒
  lr develop --selected --exposure 0.5 --contrast 20
  lr rate --ids 12,34 --rating 5 [--flag pick|reject|none]
  lr preset apply ""预设名称"" --selected [--folder 分组]
  lr preset apply --uuid 预设UUID --selected
  lr export --selected --output D:\Photos [--quality 95] [--width 最大像素宽] [--format jpeg|png|tiff|original]
  lr import --path D:\Photos\Out [--collection 名称] [--plan p.json | --apply]   原位导入文件或文件夹（递归）
  lr import --files 清单|- [--collection 名称] --plan p.json   清单里的文件须恰好是所在文件夹的全部照片
  lr export --ids 12,34 --output D:\Photos --by-id [--format jpeg|png] [--width 4096] [--apply]
调色参数为绝对值。exposure 范围 -5 至 5，其余范围 -100 至 100
  --contrast --highlights --shadows --whites --blacks --texture
  --clarity --dehaze --vibrance --saturation
写入默认仅预览。指定 --ids 或 --selected 二选一。执行时追加 --apply
选区执行必须同时指定 --expect 张数。导出跳过同名文件。
  lr develop --selected --expect 3 --exposure 0.5 --apply
审批计划（develop、auto、preset apply、rate、import）：
  lr develop --ids 12,34 --exposure 0.5 --plan D:\plans\p1.json   记录当前值，写计划
  lr develop --ids 12,34 --exposure 0.3 --relative --plan p2.json   参数为增量，按每张当前值算目标
  计划检查单次改动：曝光不超过 1.5 EV，其余滑块不超过 40；--max-change exposure=2,contrast=60 放宽
  lr approve D:\plans\p1.json    你本人在终端核对差异表，输入摘要前 6 位批准
  lr approve D:\plans\p1.json --code 摘要前6位   你在对话里批准该计划后，由 AI 记录（仅此计划、执行一次）
  lr apply D:\plans\p1.json --apply      漂移检查、建快照、写入、回读校验，仅能执行一次；不带 --apply 只看批准状态
  lr rollback D:\plans\p1.json --apply [--force]   按快照或原值恢复
  非交互调用方（AI、脚本）对这些写入使用 --apply 会被拒绝，需走计划；LR_DIRECT_APPLY=1 可跳过。
分页查询支持 --limit 和 --offset。连接命令支持 --timeout 秒 (5-1800)。
导入未指定 --timeout 时按张数放宽等待：至少 600 秒，每张 30 秒。超时后回执状态为 unknown，
等 Lightroom 完成再用 lr rollback；它仍在忙时回滚会拒绝，且不消耗回滚机会。
结果为 JSON，错误输出到 stderr。lr --version 显示版本。";
    static readonly string[] Sliders = {"Exposure2012","Contrast2012","Highlights2012","Shadows2012",
        "Whites2012","Blacks2012","Texture","Clarity2012","Dehaze","Vibrance","Saturation"};
    // "adobe lr" sets this: messages on stderr become one JSON object per line, {"note":...} or {"error":...}.
    // Run as lr.exe, they stay plain text.
    internal static bool JsonErrors=false;
    internal static void Note(string message) {
        Console.Error.WriteLine(JsonErrors ? Json.Encode(new Map{{"note",message}}) : message);
    }
    internal static void Fail(string message, Exception e=null) {
        if(!JsonErrors) { Console.Error.WriteLine(message); return; }
        var error=new Map{{"error",message}};
        var dialog=e as HostDialogException;
        var silent=e as NoReplyException;
        if(dialog!=null) Reason(error,false,dialog.Delivered,"host-dialog");
        else if(e is HostBusyException) Reason(error,true,false,"app-busy");
        else if(silent!=null) Reason(error,false,silent.Delivered,"delivery-timeout");
        if(dialog!=null) error["dialogs"]=dialog.Dialogs;
        Console.Error.WriteLine(Json.Encode(error));
    }
    static void Reason(Map error, bool retryable, bool delivered, string reason) {
        error["retryable"]=retryable; error["delivered"]=delivered; error["retryReason"]=reason;
    }
    static void Check(bool ok, string message) { if (!ok) throw new ArgumentException(message); }
    static int Number(string s, int min, int max, string key) {
        int value;
        Check(Int32.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out value)
            && value>=min && value<=max, key+" 范围 "+min+" 至 "+max+"，需要整数。");
        return value;
    }
    static string Choice(string s, string valid) {
        Check(valid.Split(' ').Contains(s), "参数需为 "+valid);
        return s;
    }
    static Dictionary<string,string> Options(Queue<string> q) {
        var o = new Dictionary<string,string>();
        while (q.Count>0) {
            var key=q.Dequeue();
            Check(key.StartsWith("--") && key.Length>2 && !o.ContainsKey(key), "无效或重复的参数 "+key);
            if (key=="--selected" || key=="--apply" || key=="--refresh" || key=="--by-id" || key=="--relative") o.Add(key,"true");
            else {
                Check(q.Count>0 && !q.Peek().StartsWith("--") && !String.IsNullOrWhiteSpace(q.Peek()),key+" 缺少值。");
                o.Add(key,q.Dequeue());
            }
        }
        return o;
    }
    static string Take(Dictionary<string,string> o, string key, string fallback=null) {
        string v;
        if (!o.TryGetValue(key,out v)) return fallback;
        o.Remove(key);
        return v;
    }
    static void End(Dictionary<string,string> o) {
        Check(o.Count==0,"未识别或不适用的参数 "+String.Join(" ",o.Keys));
    }
    static Map Read(string op, Dictionary<string,string> o, Bridge lr) {
        var args=new Map();
        if(op=="status") { End(o); return lr.Call("get_catalog_info",args); }
        var name="get_selected_photos";
        if (op=="search" || op=="preset list") {
            bool search=op=="search";
            name=search?"search_photos":"list_develop_presets";
            foreach(string key in (search?"filename camera folder rating":"query folder").Split(' ')) {
                var v=Take(o,"--"+key);
                if (v!=null) args[key]=key=="rating"?(object)Number(v,0,5,key):v;
            }
            Check(!search || args.Count>0,"search 需要至少一个过滤条件。");
            // Ask the plugin to re-read presets instead of using its 60-second list cache.
            if(!search && Take(o,"--refresh")!=null) args["refresh"]=true;
        }
        args["limit"]=Number(Take(o,"--limit","100"),1,1000,"--limit");
        args["offset"]=Number(Take(o,"--offset","0"),0,Int32.MaxValue,"--offset");
        End(o);
        return lr.Call(name,args);
    }
    static string Operation(string op, Dictionary<string,string> o, string preset, Map args) {
        if(op=="auto"){
            var mode=Choice(Take(o,"--mode","tone"),"tone wb both");
            args["tone"]=mode!="wb";args["white_balance"]=mode!="tone";return "apply_auto_adjustments";
        }
        if (op=="develop") {
            foreach (var key in Sliders) {
                var flag="--"+key.Replace("2012","").ToLowerInvariant();
                var v=Take(o,flag);
                if(v==null) continue;
                decimal n;
                int max=key=="Exposure2012"?5:100;
                Check(Decimal.TryParse(v,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out n) && n>=-max && n<=max,flag+" 范围 -"+max+" 至 "+max);
                args[key]=n;
            }
            Check(args.Count>0,"请指定调色参数。");
            return "set_develop_settings";
        }
        if (op=="rate") {
            if(o.ContainsKey("--rating")) args["rating"]=Number(Take(o,"--rating"),0,5,"--rating");
            if(o.ContainsKey("--flag")) args["flag"]=Choice(Take(o,"--flag"),"pick reject none");
            Check(args.Count>0,"请指定 --rating 或 --flag。");
            return "set_rating_and_flag";
        }
        if (op=="preset apply") {
            var uuid=Take(o,"--uuid");
            Check((uuid==null) != String.IsNullOrWhiteSpace(preset),"指定预设名称或 --uuid，二选一。");
            if(uuid!=null) args["preset_uuid"]=uuid;
            else {
                args["preset_name"]=preset;
                if(o.ContainsKey("--folder")) args["preset_folder"]=Take(o,"--folder");
            }
            return "apply_develop_preset";
        }
        Check(op=="export","未知命令 "+op+"，请运行 lr --help。");
        var output=Take(o,"--output");
        Check(output!=null,"导出需要 --output 文件夹。");
        var path=Path.GetFullPath(output);
        Check(!File.Exists(path),"输出必须是目录。");
        args["destination"]=path;
        args["on_existing"]="skip";
        args["format"]=Choice(Take(o,"--format","jpeg"),"jpeg png tiff original");
        if(o.ContainsKey("--quality")) {
            Check((string)args["format"]=="jpeg","只有 JPEG 支持 --quality。");
            args["quality"]=Number(Take(o,"--quality"),0,100,"--quality");
        }
        if(o.ContainsKey("--width")) {
            Check((string)args["format"]!="original","导出原始文件时不能指定 --width。");
            args["width"]=Number(Take(o,"--width"),16,65000,"--width");
        }
        return "export_photos";
    }
    static List<string> Selected(Bridge lr,int? expected) {
        var ids=new List<string>();
        int total=-1;
        do {
            var page=lr.Call("get_selected_photos",new {offset=ids.Count,limit=500});
            var n=Convert.ToInt32(page["count"]);
            Check(n>0,"没有可用照片。");
            Check(!expected.HasValue || expected==n,"期望 "+expected+" 张，实际 "+n+" 张。未写入。");
            Check(total<0 || total==n,"读取期间选区数量变化，请重试。");
            total=n;
            var photos=(IList)page["photos"];
            Check(photos.Count>0 && ids.Count+photos.Count<=total,"选区分页异常。");
            foreach(Map photo in photos) ids.Add(photo["id"].ToString());
        } while (ids.Count<total);
        return ids;
    }
    internal static bool NonEmpty(object data) {
        if (data==null) return false;
        if(data is ICollection) return ((ICollection)data).Count>0;
        return data.ToString()!="0" && !false.Equals(data);
    }
    static void InspectExport(Map report,string folder,string format){
        var files=Directory.GetFiles(folder);
        if(files.Length!=1)throw new IOException("导出目录中应恰有一个文件。");
        var file=new FileInfo(files[0]);
        if((file.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("拒绝验证重解析点。");
        report["output_path"]=file.FullName;
        using(var stream=file.OpenRead())
        using(var image=System.Drawing.Image.FromStream(stream,false,true)){
            var expected=format=="jpeg"?System.Drawing.Imaging.ImageFormat.Jpeg:System.Drawing.Imaging.ImageFormat.Png;
            if(image.RawFormat.Guid!=expected.Guid)throw new IOException("导出格式不符。");
            using(var decoded=new System.Drawing.Bitmap(image)){
                report["width"]=decoded.Width;
                report["height"]=decoded.Height;
            }
            report["bytes"]=stream.Length;
            report["file_verified"]=true;
        }
    }
    // 导入：原位导入文件或文件夹。AI 与脚本须走计划（lr import --path X --plan p.json），回滚时从目录移除本次新导入的照片。
    static int Import(Dictionary<string,string> o, Bridge lr, bool timed) {
        var source=Take(o,"--path");
        var list=Take(o,"--files");
        Check((source!=null)!=(list!=null),"导入需要 --path 文件或文件夹，或 --files 清单，二选一。");
        if(list!=null) source=Plans.FolderOfList(Plans.ReadFileList(list));
        var collection=Take(o,"--collection");
        var planFile=Take(o,"--plan");
        bool apply=Take(o,"--apply")!=null;
        End(o);
        Check(planFile==null || !apply,"--plan 只生成计划，不能与 --apply 同用。");
        if(planFile!=null) return Plans.CreateImport(planFile,source,collection,lr);
        var full=Path.GetFullPath(source).TrimEnd('\\');
        var files=Plans.ImportFiles(full);
        var args=new Map{{"source_path",full}};
        if(collection!=null) args["collection_name"]=collection;
        if(!apply) {
            Console.WriteLine(Json.Encode(new {preview=true,tool="import_photos",count=files.Count,parameters=args,files}));
            return 0;
        }
        if(!Approval.DirectAllowed(Plans.DirectApplyVariable)) throw new ArgumentException(Plans.GateMessage);
        var result=lr.Call("import_photos",args,null,Plans.PhotoSeconds(files.Count,lr.Seconds,timed));
        Console.WriteLine(Json.Encode(result));
        return true.Equals(Json.Get(result,"success")) && !NonEmpty(Json.Get(result,"failed")) ? 0 : 3;
    }
    static int Write(string op, Dictionary<string,string> o, string preset, Bridge lr) {
        var args=new Map();
        var tool=Operation(op,o,preset,args);
        bool byId=op=="export" && Take(o,"--by-id")!=null;
        if(byId)Check(new[]{"jpeg","png"}.Contains((string)args["format"]),"--by-id 仅支持 JPEG 或 PNG。");
        var raw=Take(o,"--ids");
        bool selected=Take(o,"--selected")!=null, apply=Take(o,"--apply")!=null;
        Check(selected != (raw!=null),"请指定 --ids 或 --selected，二选一。");
        int? expected=null;
        if(o.ContainsKey("--expect")) expected=Number(Take(o,"--expect"),1,Int32.MaxValue,"--expect");
        Check(!selected || !apply || expected.HasValue,"执行选区操作前请用 --expect 指定照片数量。");
        var planFile=Take(o,"--plan");
        bool relative=Take(o,"--relative")!=null;
        var maxChange=Take(o,"--max-change");
        End(o);
        Check(planFile!=null || !relative && maxChange==null,"--relative 和 --max-change 只能与 --plan 同用。");
        Check(op=="develop" || !relative && maxChange==null,"--relative 和 --max-change 只适用于 develop。");
        Check(planFile==null || !apply,"--plan 只生成计划，不能与 --apply 同用。");
        Check(planFile==null || Plans.Plannable.Contains(op),"--plan 适用于 develop、auto、preset apply、rate。");
        // Catalog edits from agents and scripts go through an approved plan (export only writes new files).
        if(apply && op!="export" && !Approval.DirectAllowed(Plans.DirectApplyVariable)) throw new ArgumentException(Plans.GateMessage);
        if(selected) Note("提醒：无明确选区时 Lightroom 可能返回整个胶片栏。");
        string path=null;
        if(apply && selected) {
            path=Json.Get(lr.Call("get_catalog_info",new {}),"path") as string;
            Check(!String.IsNullOrEmpty(path),"无法确定当前目录。");
        }
        var ids=selected?Selected(lr,expected):raw.Split(',').Select(x=>x.Trim()).ToList();
        Check(ids.All(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\A[1-9][0-9]*\z"))
            && ids.Distinct().Count()==ids.Count,"照片 ID 必须为不重复的正整数。");
        Check(!expected.HasValue || expected==ids.Count,"照片数量与 --expect 不符。");
        if(planFile!=null) return Plans.Create(planFile,op,tool,args,ids,lr,relative,Plans.ParseMaxChange(maxChange,args));
        int size=byId?1:(op=="develop"||op=="auto")?100:1000;
        if (!apply) {
            if(byId){
                Console.WriteLine(Json.Encode(new {preview=true,tool,count=ids.Count,batches=ids.Count,ids,parameters=args,by_id=true,layout="<run>/<photo_id>/"}));
                return 0;
            }
            Console.WriteLine(Json.Encode(new {preview=true,tool,count=ids.Count,batches=(ids.Count+size-1)/size,ids,parameters=args}));
            return 0;
        }
        var reports=new List<Map>();
        string run=byId?Path.Combine((string)args["destination"],"lr-"+Guid.NewGuid().ToString("N")):null;
        if(!selected) path=Json.Get(lr.Call("get_catalog_info",new {}),"path") as string;
        Check(!String.IsNullOrEmpty(path),"无法确定当前目录。");
        for(int i=0;i<ids.Count;i+=size) {
            var batch=ids.GetRange(i,Math.Min(size,ids.Count-i));
            try {
                var request=new Map();
                if(op=="develop") request["items"]=batch.Select(id=>new {photo_id=id,settings=args}).ToArray();
                else { request=new Map(args); request["photo_ids"]=batch; }
                if(byId){
                    var folder=Path.Combine(run,batch[0]);
                    if(Directory.Exists(folder))throw new IOException("目标目录已存在。");
                    Directory.CreateDirectory(folder);
                    request["destination"]=folder;
                }
                // The plugin checks the catalog path itself before running each batch.
                var result=lr.Call(tool,request,path);
                reports.Add(result);
                if(op=="export"){
                    result["requested_ids"]=batch;
                    result["completed"]=false;
                }
                if(byId){
                    result["photo_id"]=batch[0];
                    result["output_directory"]=request["destination"];
                    result["file_verified"]=false;
                }
                if(!true.Equals(Json.Get(result,"success")) ||
                    new[]{"missing","failed","skipped","ai_update_failed","cancelled"}.Any(k=>NonEmpty(Json.Get(result,k))))
                    throw new IOException("本批有缺失、跳过或未成功的项目。");
                if(op=="export"){
                    if(!true.Equals(Json.Get(result,"complete")) ||
                       Convert.ToString(Json.Get(result,"exported"))!=batch.Count.ToString(CultureInfo.InvariantCulture))
                        throw new IOException("宿主未确认全部导出，或导出数与请求数不符。");
                    result["completed"]=true;
                    if(byId)InspectExport(result,(string)request["destination"],(string)args["format"]);
                }
            } catch(Exception e) {
                Console.WriteLine(Json.Encode(new {success=false,completedBeforeBatch=i,batchIds=batch,reports}));
                Fail(e.Message+" 已停止，当前批次可能已部分生效，请检查后再执行。",e);
                return 3;
            }
        }
        // --by-id 导出逐张核验过文件；outputs 供 Flow 或管道交给下一步（如 adobe ps batch --files）。
        if(byId){
            var outputs=reports.Select(r=>Json.Get(r,"output_path") as string).Where(p=>p!=null).ToList();
            Console.WriteLine(Json.Encode(new {success=true,tool,count=ids.Count,outputs,reports}));
        }else Console.WriteLine(Json.Encode(new {success=true,tool,count=ids.Count,reports}));
        return 0;
    }
    static int Main(string[] argv) {
        Console.OutputEncoding=new UTF8Encoding(false);
        // Every write runs on this thread until it returns.
        using(argv.Contains("--apply")?new KeepAwake():null)return Run(argv);
    }
    internal static int Run(string[] argv) {
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        try {
            var q=new Queue<string>(argv);
            if(q.Count==0 || q.Contains("--help") || q.Peek()=="help" || q.Peek()=="-h") {
                Console.WriteLine(Help); return 0;
            }
            if(new[]{"approve","apply","rollback"}.Contains(q.Peek()))return Plans.Run(argv);
            if(new[]{"tools","call","workflow"}.Contains(q.Peek()))return Tools.Run(argv); string op=q.Dequeue(), preset=null;
            if(op=="--version") { Console.WriteLine(Version); return 0; }
            if(op=="preset") {
                Check(q.Count>0,"请指定 preset list 或 preset apply。");
                op+=" "+q.Dequeue();
                if(op=="preset apply" && q.Count>0 && !q.Peek().StartsWith("--")) preset=q.Dequeue();
            }
            var o=Options(q);
            bool timed=o.ContainsKey("--timeout");
            int seconds=Number(Take(o,"--timeout",op=="export"||op=="import"?"600":op=="auto"?"300":"60"),5,1800,"--timeout");
            using(var lr=new Bridge(seconds)) {
                if(op=="review")return Review(o,lr);
                if(op=="import")return Import(o,lr,timed);
                if(new[]{"status","selected","search","preset list"}.Contains(op)) {
                    Console.WriteLine(Json.Encode(Read(op,o,lr))); return 0;
                }
                return Write(op,o,preset,lr);
            }
        } catch(ArgumentException e) {
            Fail(e.Message); return 2;
        } catch(HostDialogException e) {
            Fail(e.Message,e); return 1;
        } catch(HostBusyException e) {
            Fail(e.Message,e); return 1;
        } catch(Exception e) {
            Fail(e.GetBaseException().Message+" 请确认 Lightroom Classic 已打开目录，增效工具管理器中 LRCCli 2 已启动。",e);
            return 1;
        }
    }
}



