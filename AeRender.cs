using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

// adobe ae aerender：用 After Effects 自带的 aerender 冷启动独立引擎渲染已保存工程，不需要打开 AE 界面或 CEP。
// REA 研究（AE-01/03/04）证明：缺素材时 aerender 仍以 0 退出且不出成片；-reuse 会早于产物返回并重置已打开的工程。
// 因此这里从不使用 -reuse，并且只有“退出码 0 + 日志无错误 + 产物结构完整”同时成立时才把暂存文件提交到目标路径。
// 实测 AE 会把以点开头的输出名改成下划线开头，所以暂存名不以点开头，归属按文件名中的唯一 ID 判断。
partial class Adobe {
    const string AeRenderHelp=@"
adobe ae aerender <工程.aep> <合成名> <新文件.mp4|.mov> [--start 帧] [--end 帧] [--mfr on|off]
                  [--rs 渲染设置模板] [--om 输出模块模板] [--timeout 秒] [--apply]
  用 aerender 冷启动独立引擎无界面渲染，不连接也不改动已打开的 AE。默认预览，--apply 执行。
  先写同目录的 adobecli-render-<ID> 暂存文件，退出码、日志错误、MP4/MOV 结构全部通过后才移到目标；
  失败时删除本次暂存并保留日志供排查。AE 会在工程旁自建“工程名 日志”文件夹。";
    static readonly string[] AeRenderFormats={".mp4",".mov"};
    const int AeRenderDefaultTimeoutSec=7200,AeRenderMaxTimeoutSec=86400;
    const string AeRenderLogKey="AdobeCLI.Log";

    static string AeRenderExe(){
        string custom=Environment.GetEnvironmentVariable("ADOBE_AERENDER");
        if(!String.IsNullOrEmpty(custom))return custom;
        string ae=InstalledApp("ae");
        return ae==null?null:Path.Combine(Path.GetDirectoryName(ae),"aerender.exe");
    }

    sealed class AeRenderJob {
        public string Project,Comp,Output,Mfr,RenderTemplate,OutputTemplate;
        public int? Start,End;
        public int TimeoutSec=AeRenderDefaultTimeoutSec;
        public bool Apply;
    }

    static AeRenderJob AeRenderParse(string[] argv){
        const string usage="adobe ae aerender <工程.aep> <合成名> <新文件.mp4|.mov> [--start 帧] [--end 帧] [--mfr on|off] [--rs 模板] [--om 模板] [--timeout 秒] [--apply]";
        var job=new AeRenderJob();
        var pos=new List<string>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int i=1;i<argv.Length;i++){
            string a=argv[i];
            Need(a!=null&&a.IndexOf('\0')<0,"参数无效。");
            if(a=="--apply"){job.Apply=true;continue;}
            if(!a.StartsWith("--",StringComparison.Ordinal)){pos.Add(a);continue;}
            Need(new[]{"--start","--end","--mfr","--rs","--om","--timeout"}.Contains(a),"未知选项 "+a+"。"+usage);
            Need(seen.Add(a),a+" 只能指定一次。");
            Need(i+1<argv.Length&&!String.IsNullOrWhiteSpace(argv[i+1]),a+" 需要一个值。");
            string v=argv[++i];
            int n;
            switch(a){
                case "--start":case "--end":
                    Need(Int32.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n<=10000000,a+" 需要非负整数帧号。");
                    if(a=="--start")job.Start=n;else job.End=n;
                    break;
                case "--mfr":
                    v=v.ToLowerInvariant();
                    Need(v=="on"||v=="off","--mfr 只支持 on 或 off。");
                    job.Mfr=v.ToUpperInvariant();
                    break;
                case "--timeout":
                    Need(Int32.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n>=1&&n<=AeRenderMaxTimeoutSec,"--timeout 需要 1 至 "+AeRenderMaxTimeoutSec+" 秒。");
                    job.TimeoutSec=n;
                    break;
                case "--rs":job.RenderTemplate=v;break;
                case "--om":job.OutputTemplate=v;break;
            }
        }
        Need(pos.Count==3,usage);
        job.Project=Path.GetFullPath(pos[0]);
        string pext=Path.GetExtension(job.Project).ToLowerInvariant();
        Need(pext==".aep"||pext==".aepx","需要 .aep 或 .aepx 工程。");
        Need(File.Exists(job.Project),"找不到工程文件 "+job.Project);
        job.Comp=pos[1];
        Need(!String.IsNullOrWhiteSpace(job.Comp),"合成名不能为空。");
        job.Output=Path.GetFullPath(pos[2]);
        Need(AeRenderFormats.Contains(Path.GetExtension(job.Output).ToLowerInvariant()),"输出只支持 "+String.Join(" ",AeRenderFormats)+"，以便核对成片结构。");
        Need(Directory.Exists(Path.GetDirectoryName(job.Output)),"输出目录不存在。");
        Need(!File.Exists(job.Output)&&!Directory.Exists(job.Output),"输出文件已存在："+job.Output);
        Need(!job.Start.HasValue||!job.End.HasValue||job.End.Value>=job.Start.Value,"--end 不能小于 --start。");
        return job;
    }

    static List<string> AeRenderArgs(AeRenderJob job,string output,string log){
        var a=new List<string>{"-project",job.Project,"-comp",job.Comp,"-output",output};
        if(job.Start.HasValue){a.Add("-s");a.Add(job.Start.Value.ToString(CultureInfo.InvariantCulture));}
        if(job.End.HasValue){a.Add("-e");a.Add(job.End.Value.ToString(CultureInfo.InvariantCulture));}
        if(job.Mfr!=null){a.Add("-mfr");a.Add(job.Mfr);a.Add("100");}
        if(job.RenderTemplate!=null){a.Add("-RStemplate");a.Add(job.RenderTemplate);}
        if(job.OutputTemplate!=null){a.Add("-OMtemplate");a.Add(job.OutputTemplate);}
        a.Add("-v");a.Add("ERRORS_AND_PROGRESS");
        if(log!=null){a.Add("-log");a.Add(log);}
        return a;
    }

    static object AeRender(string[] argv){
        var job=AeRenderParse(argv);
        string exe=AeRenderExe();
        bool installed=exe!=null&&File.Exists(exe);
        if(!job.Apply){
            return new {preview=true,action="aerender",installed,aerender=exe,project=job.Project,comp=job.Comp,output=job.Output,
                start=job.Start,end=job.End,mfr=job.Mfr,timeoutSec=job.TimeoutSec,args=AeRenderArgs(job,job.Output,null)};
        }
        if(!installed)throw new InvalidOperationException("找不到 aerender.exe，请确认已安装 After Effects，或设置 ADOBE_AERENDER。");
        Directory.CreateDirectory(Root);
        string id=Guid.NewGuid().ToString("N");
        string ext=Path.GetExtension(job.Output);
        string staging=Path.Combine(Path.GetDirectoryName(job.Output),"adobecli-render-"+id+ext);
        string log=Path.Combine(Root,"aerender-"+id+".log");
        var args=AeRenderArgs(job,staging,log);
        var clock=Stopwatch.StartNew();
        var stdout=new StringBuilder();var stderr=new StringBuilder();
        int exit;bool timedOut=false;
        var psi=new ProcessStartInfo(exe,String.Join(" ",args.Select(Quote))){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(exe),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        using(var p=new Process{StartInfo=psi}){
            p.OutputDataReceived+=(s,e)=>{if(e.Data!=null)lock(stdout)stdout.AppendLine(e.Data);};
            p.ErrorDataReceived+=(s,e)=>{if(e.Data!=null)lock(stderr)stderr.AppendLine(e.Data);};
            p.Start();
            p.StandardInput.Close();
            p.BeginOutputReadLine();p.BeginErrorReadLine();
            if(!p.WaitForExit((int)Math.Min((long)job.TimeoutSec*1000,Int32.MaxValue))){
                timedOut=true;
                AeRenderKillTree(p.Id);
                p.WaitForExit(30000);
            }else p.WaitForExit();
            exit=timedOut?-1:p.ExitCode;
        }
        string outText;lock(stdout)outText=stdout.ToString();
        string errText;lock(stderr)errText=stderr.ToString();
        var check=AeRenderInspectLog(log);
        string actual=AeRenderActualOutput(check,staging);

        string reason=null,message=null;
        if(timedOut){reason="render-timeout";message="aerender 超过 "+job.TimeoutSec+" 秒未结束，已终止其进程树。";}
        else if(exit!=0){reason="render-exit";message="aerender 以退出码 "+exit+" 结束。";}
        else if(!(bool)check["logFound"]){reason="render-log-missing";message="aerender 没有写出日志，无法确认渲染结果。";}
        else if((int)check["errorCount"]>0){reason="render-log-errors";message="aerender 日志记录了错误："+Field(check,"firstError");}
        else if(actual==null){reason="render-unexpected-output";message="日志中的输出路径不是本次暂存文件："+Field(check,"declaredOutput");}
        else{
            string bad=AeRenderVerifyMedia(actual);
            if(bad!=null){reason="render-output-invalid";message="成片校验失败："+bad;}
        }

        if(reason!=null){
            // 只清理本次带唯一 ID 的暂存成片；删不掉时报告位置，不碰目标路径。
            string left=null;
            foreach(var f in AeRenderOwnedOutputs(staging,id)){
                HostDeleteFile(f);
                if(File.Exists(f))left=f;
            }
            var e=RetryMark(new IOException(message+(errText.Trim().Length>0?" stderr："+AeRenderTail(errText):"")),false,true,reason);
            e.Data[AeRenderLogKey]=log;
            if(left!=null)e.Data[RetryStagingKey]=left;
            throw e;
        }

        string final=job.Output;
        bool changed=!String.Equals(Path.GetExtension(actual),ext,StringComparison.OrdinalIgnoreCase);
        if(changed)final=Path.ChangeExtension(job.Output,Path.GetExtension(actual));
        if(File.Exists(final)||Directory.Exists(final)){
            var e=RetryMark(new IOException("渲染完成，但目标路径在执行期间已被占用；完整成片保留在 "+actual+"。"),false,true,"destination-appeared");
            e.Data[RetryStagingKey]=actual;e.Data[AeRenderLogKey]=log;
            throw e;
        }
        try{File.Move(actual,final);}
        catch(Exception ex){
            if(!(ex is IOException||ex is UnauthorizedAccessException))throw;
            var e=RetryMark(new IOException("无法提交到目标路径，请检查暂存文件 "+actual+"："+ex.Message,ex),false,true,"staging-commit-failed");
            e.Data[RetryStagingKey]=actual;e.Data[AeRenderLogKey]=log;
            throw e;
        }
        HostDeleteFile(log);
        var m=Regex.Match(outText,@"aerender version\s+(\S+)",RegexOptions.IgnoreCase);
        var result=new Map{
            {"action","aerender"},{"project",job.Project},{"comp",job.Comp},{"file",final},{"outputs",new List<object>{final}},
            {"bytes",new FileInfo(final).Length},{"lastLoggedFrame",check["lastFrame"]},{"finished",check["finished"]},
            {"elapsedMs",clock.ElapsedMilliseconds},{"verified",new List<object>{"exit-code","log-no-errors","container-structure"}}};
        if(m.Success)result["aerenderVersion"]=m.Groups[1].Value;
        if(changed){result["extensionChanged"]=true;result["requested"]=job.Output;}
        return result;
    }

    // 进度行是抽样的（实测 48 帧合成最后一条可能是 46 或 47），lastFrame 只是最后记录的帧序号，不等于总帧数。
    // 日志是 UTF-8，提示语随语言变化；错误判断只依赖行首标记、错误计数和“错误代码”这类稳定片段。
    static Map AeRenderInspectLog(string log){
        var r=new Map{{"logFound",false},{"errorCount",0},{"firstError",""},{"declaredOutput",""},{"lastFrame",null},{"finished",false}};
        if(!File.Exists(log))return r;
        r["logFound"]=true;
        string text;
        try{text=File.ReadAllText(log,Encoding.UTF8);}catch(IOException){r["logFound"]=false;return r;}
        var errors=new List<string>();
        int counted=0,last=-1;
        foreach(var raw in text.Split('\n')){
            string line=raw.TrimEnd('\r').Trim();
            if(line.Length==0)continue;
            var n=Regex.Match(line,@"(\d+)\s*个错误|(\d+)\s+errors?\b",RegexOptions.IgnoreCase);
            if(n.Success)counted=Math.Max(counted,Int32.Parse(n.Groups[1].Success?n.Groups[1].Value:n.Groups[2].Value,CultureInfo.InvariantCulture));
            // 实测找不到合成时写的是“aerender ERROR: No comp was found…”，退出码仍为 0。
            if(Regex.IsMatch(line,@"^(?:aerender\s+)?(?:WARNING|ERROR)\s*:",RegexOptions.IgnoreCase)||
               line.IndexOf("错误代码",StringComparison.Ordinal)>=0||line.IndexOf("error code",StringComparison.OrdinalIgnoreCase)>=0||
               line.IndexOf("意外错误",StringComparison.Ordinal)>=0||line.IndexOf("unexpected error",StringComparison.OrdinalIgnoreCase)>=0)
                errors.Add(line);
            var o=Regex.Match(line,@"^PROGRESS:\s*(?:输出到|Output To)\s*[:：]\s*(.+)$",RegexOptions.IgnoreCase);
            if(o.Success)r["declaredOutput"]=o.Groups[1].Value.Trim();
            var f=Regex.Match(line,@"^PROGRESS:\s*\d+(?:[:;]\d+)+\s*\((\d+)\)\s*[:：]");
            if(f.Success)last=Math.Max(last,Int32.Parse(f.Groups[1].Value,CultureInfo.InvariantCulture));
            if(line.IndexOf("完成的合成",StringComparison.Ordinal)>=0||line.IndexOf("Finished composition",StringComparison.OrdinalIgnoreCase)>=0)r["finished"]=true;
        }
        r["errorCount"]=Math.Max(counted,errors.Count);
        // aerender 的汇总行（WARNING:… 记录了 N 个错误，第一个错误是 …）含真正原因，优先于前面的笼统提示。
        string first=errors.FirstOrDefault(x=>Regex.IsMatch(x,@"^(?:aerender\s+)?(?:WARNING|ERROR)\s*:.*\d",RegexOptions.IgnoreCase))??errors.FirstOrDefault();
        if(first!=null)r["firstError"]=first.Length>300?first.Substring(0,300):first;
        if(last>=0)r["lastFrame"]=last;
        return r;
    }

    // 输出模块可能改写扩展名（实测请求 .mov 得到 .mp4）或文件名字符。只接受与本次暂存同目录、文件名含本次唯一 ID 的路径。
    static string AeRenderActualOutput(Map check,string staging){
        string declared=Field(check,"declaredOutput");
        if(declared.Length==0)return staging;
        string full;
        try{full=Path.GetFullPath(declared);}catch(Exception){return null;}
        string id=Path.GetFileNameWithoutExtension(staging).Substring("adobecli-render-".Length);
        bool sameDir=String.Equals(Path.GetDirectoryName(full),Path.GetDirectoryName(staging),StringComparison.OrdinalIgnoreCase);
        return sameDir&&Path.GetFileName(full).IndexOf(id,StringComparison.OrdinalIgnoreCase)>=0?full:null;
    }

    static IEnumerable<string> AeRenderOwnedOutputs(string staging,string id){
        try{return Directory.GetFiles(Path.GetDirectoryName(staging),"*"+id+"*");}catch(IOException){return new string[0];}
    }

    // MP4/MOV 都是 ISO BMFF：顶层需要 ftyp 开头，且有非空 moov 与 mdat。只读文件头，不依赖外部解码器。
    static string AeRenderVerifyMedia(string path){
        if(!File.Exists(path))return "成片不存在 "+path;
        var info=new FileInfo(path);
        if(info.Length<16)return "成片为空或过小（"+info.Length+" 字节）";
        bool ftyp=false,moov=false,mdat=false;
        using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            var head=new byte[16];
            long pos=0;
            for(int box=0;box<4096&&pos+8<=s.Length;box++){
                s.Position=pos;
                if(s.Read(head,0,8)!=8)break;
                long size=((long)head[0]<<24)|((long)head[1]<<16)|((long)head[2]<<8)|head[3];
                string type=Encoding.ASCII.GetString(head,4,4);
                int header=8;
                if(size==1){
                    if(s.Read(head,8,8)!=8)return "盒子头截断";
                    size=0;for(int i=8;i<16;i++)size=(size<<8)|head[i];
                    header=16;
                }else if(size==0)size=s.Length-pos;
                if(size<header||pos+size>s.Length)return "盒子 "+type+" 长度越界，文件可能未写完";
                if(box==0&&type!="ftyp")return "缺少 ftyp 文件头";
                if(type=="ftyp")ftyp=true;
                if(type=="moov"&&size>header)moov=true;
                if(type=="mdat"&&size>header)mdat=true;
                pos+=size;
            }
        }
        if(!ftyp)return "缺少 ftyp 文件头";
        if(!moov)return "缺少 moov（索引未写入，渲染可能未完成）";
        if(!mdat)return "缺少 mdat（没有媒体数据）";
        return null;
    }

    static void AeRenderKillTree(int pid){
        try{
            using(var k=Process.Start(new ProcessStartInfo("taskkill.exe","/PID "+pid.ToString(CultureInfo.InvariantCulture)+" /T /F"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                k.WaitForExit(15000);
        }catch(Exception){}
    }

    static string AeRenderTail(string text){
        text=text.Trim();
        return text.Length>400?text.Substring(text.Length-400):text;
    }
}
