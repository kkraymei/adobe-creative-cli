using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

// adobe affinity：调用并列项目 affinity-creative-cli 的 affinity.exe，让 Flow 能串联 Affinity（约定见 CLI-CONTRACT.md 第 7 节）。
// 只转发固定的读取、预览和已批准的写入；open、launch 会占用桌面，不在此列。
// 批准始终由 affinity.exe 自己核对。--approve 的哈希须来自用户批准过的那次预览，本适配器和 Flow 都不会自动填写。
partial class Adobe {
    const string AffinityHelp=@"
Affinity
 adobe affinity doctor | capabilities | mcp-status | inspect --file PATH
 adobe affinity doc inspect | selection inspect | layers inspect --document FILE.af --connect
 adobe affinity layer rename|visibility | shape fill | text replace | selection align-x --document FILE.af ... --connect [--approve HASH --apply]
 adobe affinity doc save-copy|export-png --document FILE.af --workspace DIR --out NEW-DIR/FILE --connect [--approve HASH --apply]
 adobe affinity palette|script ... [--approve HASH --apply] | v2 batch-plan|batch-check|interchange-check ...
 Preview first and show it to the user. HASH is the planHash (12 or more digits) the user approved; a Flow step carries --approve HASH.
 Only --connect contacts Affinity, which must be open with FILE.af current. open and launch: use affinity.exe directly.";
    static readonly string[] AffinityOps={"doctor","capabilities","mcp-status","inspect","palette","script","v2","doc","selection","layers","layer","shape","text"};

    static string AffinityExe(){
        string custom=Environment.GetEnvironmentVariable("AFFINITY_EXE");
        return custom??Path.GetFullPath(Path.Combine(ProgramDir(),"..","affinity-creative-cli","affinity.exe"));
    }
    // 不带 --apply 时只是预览、带 --apply 才写入的操作。其余都是只读。
    static bool AffinityWrites(IList<string> av){
        string sub=av.Count>1?(av[1]??"").ToLowerInvariant():"";
        switch(av[0].ToLowerInvariant()){
            case "palette":case "script":case "layer":case "shape":case "text":return true;
            case "v2":return sub=="batch-plan";
            case "doc":case "selection":return sub!="inspect";
        }
        return false;
    }
    static ArgumentException AffinityRefusal(string code,string message){
        var e=new ArgumentException(message);
        e.Data[ErrorDetailKey]=new Map{{"code",code},{"retryable",false},{"delivered",false}};
        return e;
    }
    static ArgumentException AffinityNotApproved(string what){
        return AffinityRefusal("plan_not_approved",what+"没有已批准的计划哈希。先预览，把结果给用户看，得到批准后加 --approve <planHash 前 12 位以上>。");
    }
    // Flow 执行前一次性核对：不让前面的步骤已经写入，才在后面发现 Affinity 的写入没有批准。
    static void FlowGuardAffinity(List<FlowStep> steps){
        foreach(var s in steps)
            if(s.Run[0]=="affinity"&&s.Run.Count>1&&AffinityWrites(s.Run.Skip(1).ToList())&&!s.Run.Contains("--approve"))
                throw AffinityNotApproved("步骤 "+s.Id+" ");
    }

    static object Affinity(string[] argv){
        var av=argv.ToList();
        Need(av.Count>0&&AffinityOps.Contains(av[0]),AffinityHelp);
        bool apply=av.Contains("--apply"),connect=av.Contains("--connect"),writes=AffinityWrites(av);
        Need(!apply||writes,"affinity "+String.Join(" ",av.TakeWhile(a=>!a.StartsWith("--",StringComparison.Ordinal)))+" 只读，不能加 --apply；读取打开的文档请加 --connect。");
        int k=av.IndexOf("--approve");
        string approved=null;
        if(k>=0){
            approved=k+1<av.Count?av[k+1]:"";
            Need(writes&&Regex.IsMatch(approved,@"\A[0-9A-Fa-f]{12,64}\z"),"--approve 需要已批准预览的 planHash，12 至 64 位十六进制。");
        }
        if(apply&&approved==null)throw AffinityNotApproved("");
        // affinity.exe 不接受只带 --approve 的预览。去掉它，预览后在这里比对，Flow 预览就能发现计划已变。
        if(!apply&&approved!=null)av.RemoveRange(k,2);
        // 登记为不接触软件的命令由 --headless 强制保证。
        if(!connect&&!av.Contains("--headless"))av.Add("--headless");

        string exe=AffinityExe();
        if(!File.Exists(exe))throw AffinityRefusal("affinity_missing","找不到 "+exe+"。把 AFFINITY_EXE 设为 affinity.exe 的路径。");
        var info=new ProcessStartInfo(exe,String.Join(" ",av.Select(Quote))){
            UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,CreateNoWindow=true};
        using(var child=Process.Start(info)){
            var stdout=child.StandardOutput.ReadToEndAsync();
            var stderr=child.StandardError.ReadToEndAsync();
            // affinity.exe 自己最多等 Affinity 30 秒；离线核验大量文件可能较久。
            if(!child.WaitForExit(connect?120000:3600000)){
                try{if(!child.HasExited)child.Kill();}catch(Exception){}
                var late=new TimeoutException("affinity.exe 超时。"+(apply?"写入可能已经完成，先核对文档，不要直接重试。":""));
                late.Data[ErrorDetailKey]=new Map{{"code",apply?"submission_uncertain":"timeout"},{"retryable",false},{"delivered",connect&&apply}};
                throw late;
            }
            int exit=child.ExitCode;
            string data=stdout.Result.Trim(),message=stderr.Result.Trim();
            Map result=AffinityJson(data);
            if(exit==0||exit==3){
                if(result==null){
                    var bad=new InvalidOperationException("affinity.exe 没有返回有效的 JSON。"+(apply?"先核对文档，不要直接重试。":""));
                    bad.Data[ErrorDetailKey]=new Map{{"code",apply?"submission_uncertain":"invalid_response"},{"retryable",false},{"delivered",connect&&apply}};
                    throw bad;
                }
                if(exit==3)result["partial"]=true;
                if(!apply&&approved!=null){
                    if(!Field(result,"planHash").StartsWith(approved,StringComparison.OrdinalIgnoreCase))
                        throw AffinityRefusal("plan_not_approved","文档、参数或目标在批准后有变化，计划已不同。请重新预览并取得批准。");
                    result["approvalMatches"]=true;
                }
                return result;
            }
            // 错误 JSON 在 stderr 最后一行；v2 batch-check 一项都没完成时，结果在 stdout。
            Map detail=AffinityJson(message.Substring(message.LastIndexOf('\n')+1))??result;
            string text=detail==null?"":Field(detail,"error");
            if(text.Length==0)text=detail==null&&message.Length>0?message:"affinity.exe 退出码 "+exit;
            var error=exit==2?new ArgumentException(text):(Exception)new InvalidOperationException(text);
            if(detail!=null){detail.Remove("error");error.Data[ErrorDetailKey]=detail;}
            throw error;
        }
    }
    static Map AffinityJson(string text){
        if(!text.StartsWith("{",StringComparison.Ordinal))return null;
        try{return Json.Parse(text) as Map;}catch(FormatException){return null;}
    }
    static Map FlowReadyAffinity(){
        bool installed=File.Exists(AffinityExe());
        return FlowReadyResult("affinity","cli",installed,true,0,installed?"installed":"not-installed");
    }
}
