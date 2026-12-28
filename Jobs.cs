using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

// 完成凭证与异步任务。
// 完成凭证：带 --apply 的写入在结果中给出 completion。阶段从低到高：
//   submitted 请求已写出但未被宿主认领；claimed 宿主已认领但结果不明；
//   completed 宿主报告成功，没有可核验的产物或只核验了存在；verified 每个产物都通过了独立的结构检查。
// 异步任务：adobe <命令> --apply --async 立即返回任务 ID，隐藏的 job run 进程执行原命令并写回结果。
partial class Adobe {
    internal const string StageSubmitted="submitted",StageClaimed="claimed",StageCompleted="completed",StageVerified="verified";

    // 只读文件头尾，不解码整幅图像或视频，避免长时间占用大文件。
    static Map VerifyOutput(string path){
        var row=new Map{{"path",path}};
        try{
            var info=new FileInfo(path);
            if(!info.Exists){row["ok"]=false;row["error"]="文件不存在";return row;}
            if((info.Attributes&FileAttributes.ReparsePoint)!=0){row["ok"]=false;row["error"]="拒绝核验重解析点";return row;}
            row["bytes"]=info.Length;
            if(info.Length==0){row["ok"]=false;row["error"]="文件为空";return row;}
            string ext=Path.GetExtension(path).ToLowerInvariant();
            string check=null,error=null;
            byte[] head=ReadSpan(path,0,16),tail=ReadSpan(path,Math.Max(0,info.Length-4096),4096);
            switch(ext){
                case ".jpg":case ".jpeg":
                    check="jpeg";
                    if(!(head.Length>=3&&head[0]==0xFF&&head[1]==0xD8&&head[2]==0xFF))error="缺少 JPEG 文件头";
                    else if(!ContainsBytes(tail,new byte[]{0xFF,0xD9}))error="缺少 JPEG 结束标记，文件可能未写完";
                    break;
                case ".png":
                    check="png";
                    if(!StartsWith(head,new byte[]{0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A}))error="缺少 PNG 签名";
                    else if(!ContainsBytes(tail.Skip(Math.Max(0,tail.Length-32)).ToArray(),Encoding.ASCII.GetBytes("IEND")))error="缺少 IEND，文件可能未写完";
                    break;
                case ".mp4":case ".mov":case ".m4v":
                    check="isobmff";error=AeRenderVerifyMedia(path);break;
                case ".pdf":
                    check="pdf";
                    if(!StartsWith(head,Encoding.ASCII.GetBytes("%PDF-")))error="缺少 %PDF- 文件头";
                    else if(!ContainsBytes(tail,Encoding.ASCII.GetBytes("%%EOF")))error="缺少 %%EOF，文件可能未写完";
                    break;
                case ".psd":case ".psb":
                    check="psd";if(!StartsWith(head,Encoding.ASCII.GetBytes("8BPS")))error="缺少 8BPS 文件头";break;
                case ".tif":case ".tiff":
                    check="tiff";
                    if(!(StartsWith(head,new byte[]{0x49,0x49,0x2A,0x00})||StartsWith(head,new byte[]{0x4D,0x4D,0x00,0x2A})||StartsWith(head,new byte[]{0x49,0x49,0x2B,0x00})||StartsWith(head,new byte[]{0x4D,0x4D,0x00,0x2B})))error="缺少 TIFF 文件头";
                    break;
                case ".wav":
                    check="wav";
                    if(!(head.Length>=12&&Encoding.ASCII.GetString(head,0,4)=="RIFF"&&Encoding.ASCII.GetString(head,8,4)=="WAVE"))error="缺少 RIFF/WAVE 文件头";
                    break;
            }
            row["check"]=check??"exists";
            row["ok"]=error==null;
            if(error!=null)row["error"]=error;
        }catch(Exception e){row["ok"]=false;row["error"]=e.Message;}
        return row;
    }
    static byte[] ReadSpan(string path,long offset,int count){
        using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            if(offset>=s.Length)return new byte[0];
            s.Position=offset;
            var b=new byte[Math.Min(count,(int)Math.Min(int.MaxValue,s.Length-offset))];
            int n=0;while(n<b.Length){int r=s.Read(b,n,b.Length-n);if(r<=0)break;n+=r;}
            if(n<b.Length)Array.Resize(ref b,n);
            return b;
        }
    }
    static bool StartsWith(byte[] data,byte[] prefix){
        if(data.Length<prefix.Length)return false;
        for(int i=0;i<prefix.Length;i++)if(data[i]!=prefix[i])return false;
        return true;
    }
    static bool ContainsBytes(byte[] data,byte[] needle){
        for(int i=0;i+needle.Length<=data.Length;i++){
            int j=0;while(j<needle.Length&&data[i+j]==needle[j])j++;
            if(j==needle.Length)return true;
        }
        return false;
    }
    // A container signature is not audio/video codec evidence. This optional audit never starts Premiere.
    static Map PrVerifyExport(string[] args){
        var opt=args.ToList();
        const string usage="pr verify-export FILE [--audio-codec aac] [--container mp4|mov]";
        string audio=TakeOption(opt,"--audio-codec",usage),container=TakeOption(opt,"--container",usage);
        Need(opt.Count==1&&!opt[0].StartsWith("--"),usage);
        Need(audio==null||System.Text.RegularExpressions.Regex.IsMatch(audio,"^[a-z0-9_]+$"),usage);
        Need(container==null||container=="mp4"||container=="mov",usage);
        string file=Path.GetFullPath(opt[0]);
        Need(File.Exists(file),"找不到输入文件："+file);
        string probeName=Path.DirectorySeparatorChar=='\\'?"ffprobe.exe":"ffprobe";
        string probe=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Select(d=>d.Trim().Trim('"')).Where(d=>d.Length>0&&Path.IsPathRooted(d))
            .Select(d=>Path.Combine(d,probeName)).FirstOrDefault(File.Exists);
        Need(probe!=null,"需要本机 PATH 上的 ffprobe；没有运行导出或更改文件。");
        var info=new ProcessStartInfo(probe,"-v error -protocol_whitelist file -format_whitelist mov -show_entries format=format_name:format_tags=major_brand:stream=index,codec_type,codec_name,profile,channels,sample_rate -of json -i "+Quote(file)){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        Map meta;
        using(var proc=Process.Start(info)){
            var stdout=proc.StandardOutput.ReadToEndAsync();var stderr=proc.StandardError.ReadToEndAsync();
            if(!proc.WaitForExit(30000)){try{proc.Kill();}catch(InvalidOperationException){}throw new TimeoutException("ffprobe timed out; file not verified");}
            string output=stdout.Result,err=stderr.Result;
            Need(proc.ExitCode==0,"ffprobe failed: "+err.Trim());meta=Json.Parse(output);
        }
        var fmt=Json.Get(meta,"format") as Map;var streams=Json.Get(meta,"streams") as IList;
        Need(fmt!=null&&streams!=null&&streams.Count>0,"No container/stream evidence from ffprobe");
        var tags=Json.Get(fmt,"tags") as Map;
        string brand=tags==null?"":Field(tags,"major_brand").Trim();
        string actual=brand=="qt"?"mov":new[]{"isom","iso2","iso3","iso4","iso5","iso6","iso7","iso8","iso9","mp41","mp42","avc1","M4V"}.Contains(brand)?"mp4":"unknown";
        var audioStreams=streams.Cast<object>().OfType<Map>().Where(s=>Field(s,"codec_type")=="audio").ToArray();
        var problems=new List<string>();
        if(audio!=null&&(audioStreams.Length==0||audioStreams.Any(s=>Field(s,"codec_name")!=audio)))problems.Add("Not every audio stream matches "+audio+" (or no audio stream)");
        if(container!=null&&container!=actual)problems.Add("Container major brand does not confirm "+container);
        return new Map{{"input",file},{"verified",problems.Count==0},{"partial",problems.Count>0},{"verification","stream-metadata-only"},{"container",actual},{"majorBrand",brand},{"format",Field(fmt,"format_name")},{"streams",streams},{"issues",problems}};
    }
    // 给执行结果加 completion。返回 false 表示有产物没通过核验，调用方以退出码 3 报告。
    static bool AddCompletion(Map map){
        if(map==null||map.ContainsKey("completion")||true.Equals(Json.Get(map,"preview")))return true;
        var outputs=(Json.Get(map,"outputs") as IList??new List<object>()).Cast<object>()
            .Select(o=>Convert.ToString(o,CultureInfo.InvariantCulture)).Where(o=>!String.IsNullOrEmpty(o)).ToList();
        var completion=new Map();
        if(outputs.Count==0){
            completion["stage"]=StageCompleted;
            completion["evidence"]="host-reported";
            map["completion"]=completion;
            return true;
        }
        var checks=outputs.Select(VerifyOutput).ToList();
        bool ok=checks.All(c=>true.Equals(c["ok"]));
        bool structural=checks.All(c=>Field(c,"check")!="exists");
        completion["stage"]=ok&&structural?StageVerified:StageCompleted;
        completion["evidence"]=ok?(structural?"outputs-verified":"outputs-exist"):"outputs-failed";
        completion["verified"]=ok&&structural;
        completion["outputs"]=checks;
        map["completion"]=completion;
        return ok;
    }
    // 错误结果的阶段：已标记送达与否时才能判断。
    static string ErrorStage(Exception e){
        if(!RetryTagged(e,RetryDeliveredKey))return null;
        return RetryFlag(e,RetryDeliveredKey)?StageClaimed:StageSubmitted;
    }

    // ---------- Media Encoder 的成片扩展名 ----------
    // ME 不管目标文件名，一律写成预设格式自己的扩展名（实测 .mp4 配 QuickTime 预设写出 .mov），
    // 此时 pending/output 指向的文件永远不会出现，me wait 只能空等。所以提交前按预设的 ExporterFileType（四字符码）核对。
    // 只列扩展名确定的格式；其余格式和读不出类型的预设不拦。H.264/HEVC 的复用器设为“无”时可能是 .m4v，也放行。
    // pr export 由 Premiere 直接写到给定文件名，不受影响。
    static readonly Dictionary<string,string[]> PresetExtensions=new Dictionary<string,string[]>(StringComparer.Ordinal){
        {"MooV",new[]{".mov"}},{"H264",new[]{".mp4",".m4v"}},{"HEVC",new[]{".mp4",".m4v"}},
        {"WAVE",new[]{".wav"}},{"MP3 ",new[]{".mp3"}},{"AIFF",new[]{".aif"}},{"AVIV",new[]{".avi"}},
        {"MXF ",new[]{".mxf"}},{"DMXF",new[]{".mxf"}},{"JMXF",new[]{".mxf"}},{"PMXF",new[]{".mxf"}},{"MXFX",new[]{".mxf"}}
    };
    static void CheckPresetExtension(string preset,string target){
        var m=System.Text.RegularExpressions.Regex.Match(File.ReadAllText(preset),@"<ExporterFileType>\s*(\d+)\s*</ExporterFileType>");
        uint code;string[] allowed;
        if(!m.Success||!UInt32.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out code))return;
        string type=new string(new[]{(char)(code>>24),(char)(code>>16&255),(char)(code>>8&255),(char)(code&255)});
        if(!PresetExtensions.TryGetValue(type,out allowed)||allowed.Contains(Path.GetExtension(target),StringComparer.OrdinalIgnoreCase))return;
        throw new ArgumentException("预设 "+Path.GetFileName(preset)+" 输出 "+allowed[0]+"，Media Encoder 会把 "+Path.GetFileName(target)+" 改写成该扩展名，me wait 等不到成片。请把目标改为 "+Path.ChangeExtension(target,allowed[0])+"，或换用输出 "+Path.GetExtension(target)+" 的预设。");
    }
    // 目标没出现时，找同名但扩展名不同、或 ME 为避免覆盖而加了 _1 的文件，写进超时提示。
    static string MeWaitSiblings(string file){
        string stem=Path.GetFileNameWithoutExtension(file);
        var same=new System.Text.RegularExpressions.Regex("^"+System.Text.RegularExpressions.Regex.Escape(stem)+@"(_\d+)?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var hits=new DirectoryInfo(Path.GetDirectoryName(file)).GetFiles()
            .Where(f=>!f.Extension.Equals(".xmp",StringComparison.OrdinalIgnoreCase)&&same.IsMatch(Path.GetFileNameWithoutExtension(f.Name)))
            .OrderByDescending(f=>f.LastWriteTimeUtc).Take(3).Select(f=>f.Name).ToArray();
        return hits.Length==0?"":"。同一文件夹里有 "+String.Join("、",hits)+"，ME 可能按预设改了扩展名或加了序号，请核对";
    }

    // ---------- 等待 Media Encoder 成片 ----------
    // adobe me wait 文件 [--timeout 秒] [--settle 秒]
    // 只看文件：大小和修改时间连续 settle 秒不变，且结构核验通过，才算写完。
    // ME 连续 60 秒未运行而文件仍未写完时提前失败，不空等到超时。
    const string MeWaitUsage="adobe me wait 文件 [--timeout 秒] [--settle 秒]";
    static object MeWait(string[] x){
        string file=null;int timeout=3600,settle=5;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<x.Length;i++){
            string a=x[i];
            if(a=="--timeout"||a=="--settle"){
                Need(seen.Add(a),a+" 只能指定一次。");
                int n=0;
                Need(i+1<x.Length&&Int32.TryParse(x[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out n),a+" 需要正整数秒数。"+MeWaitUsage);
                if(a=="--timeout"){Need(n>=1&&n<=86400,"--timeout 需要 1 至 86400 秒。");timeout=n;}
                else{Need(n>=1&&n<=300,"--settle 需要 1 至 300 秒。");settle=n;}
                i++;continue;
            }
            Need(!a.StartsWith("--",StringComparison.Ordinal),"未知选项 "+a+"。"+MeWaitUsage);
            Need(file==null,MeWaitUsage);
            Need(!String.IsNullOrWhiteSpace(a)&&a.IndexOf('\0')<0,"参数为空。");
            file=a;
        }
        Need(file!=null,MeWaitUsage);
        file=Path.GetFullPath(file);
        Need(Directory.Exists(Path.GetDirectoryName(file)),"输出目录不存在："+Path.GetDirectoryName(file));
        var clock=Stopwatch.StartNew();
        long size=-1;DateTime stamp=DateTime.MinValue;long stableSince=-1,meAbsentSince=-1;string lastError=null;
        var dialog=Dialog("me");
        while(true){
            long now=clock.ElapsedMilliseconds;
            var info=new FileInfo(file);
            if(info.Exists){
                if(info.Length==size&&info.LastWriteTimeUtc==stamp){
                    if(stableSince<0)stableSince=now;
                    if(now-stableSince>=settle*1000L){
                        var check=VerifyOutput(file);
                        if(true.Equals(check["ok"])){
                            var map=new Map{{"output",file},{"bytes",info.Length},{"seconds",Math.Round(clock.Elapsed.TotalSeconds,1)},{"outputs",new List<object>{file}}};
                            AddCompletion(map);
                            return map;
                        }
                        lastError=Field(check,"error");
                        stableSince=now;   // 结构还不完整：可能 ME 还要补写文件尾，继续等。
                    }
                }else{size=info.Length;stamp=info.LastWriteTimeUtc;stableSince=-1;}
            }
            // 文件还在增长说明编码没被挡住，不看弹窗。
            if(!info.Exists||stableSince>=0){
                try{dialog.Watch(now,true,true);}catch(HostDialogException e){throw DialogError(e);}
            }
            bool meRunning=Sys.Running("Adobe Media Encoder");
            if(meRunning)meAbsentSince=-1;else if(meAbsentSince<0)meAbsentSince=now;
            if(meAbsentSince>=0&&now-meAbsentSince>=60000)
                throw new InvalidOperationException("Media Encoder 已连续 60 秒未运行，成片仍未写完："+file+(lastError!=null?"（"+lastError+"）":""));
            if(now>=timeout*1000L)
                throw new TimeoutException("等待成片超时（"+timeout+" 秒）："+file+(info.Exists?"，当前 "+info.Length+" 字节":"，文件尚未出现"+MeWaitSiblings(file))+(lastError!=null?"；"+lastError:""));
            Thread.Sleep(500);
        }
    }

    // pr encode 返回 jobId 只说明 Premiere 交出了任务。Media Encoder 会静默拒收部分预设
    // （实测 HEVC「Match Source - High Bitrate」）：jobId 照常返回，ME 队列却是空的，me wait 只能空等到超时。
    // 交出后确认 ME 真的接手：成片文件出现，或 ME 报告队列正在编码，即确认；
    // ME 扩展在线却连续 20 秒空闲、文件也没出现，判为没收到任务。ME 扩展始终不在线时，以文件为准等 120 秒。
    // 提交前 ME 已在编码别的任务时，“队列在跑”证明不了本任务已入队：返回 started:false、confirm:me-busy，由 me wait 定论。
    // 提交前 ME 不在线（冷启动）时，载入工程可能较慢，空闲时限放宽到 60 秒。
    const int EncodeConfirmMs=120000,EncodeIdleMs=20000,EncodeColdIdleMs=60000;
    static bool MeReady(){return true.Equals(CcState(FlowReadyFindApp("me"))["ready"]);}
    // null：ME 正忙于别的请求或暂时没回，不下结论。
    static bool? MeRunning(out string state){
        state=null;
        try{
            var st=CallOnce(false,"status","","",0,"","","me",null,5);
            state=Field(st,"state");
            if(st.ContainsKey("running")&&st["running"] is bool)return (bool)st["running"];
        }catch(Exception){}
        return null;
    }
    static void PrEncodeConfirm(Map result,string target,bool wasReady,bool wasBusy){
        int idleMs=wasReady?EncodeIdleMs:EncodeColdIdleMs;
        var clock=Stopwatch.StartNew();
        long idleSince=-1;string state=null;
        string job=Field(result,"jobId");
        string hint="任务（jobId "+job+"）已交给 Media Encoder，但 ME 没有开始编码 "+target+"。常见原因是 ME 拒收了该预设（本机 HEVC「Match Source - High Bitrate」会被静默丢弃），可换 H.264 预设重试；也可在 ME 队列里查看。";
        var dialog=Dialog("me");
        while(true){
            try{dialog.Watch(clock.ElapsedMilliseconds,true,true);}catch(HostDialogException e){throw DialogError(e);}
            if(File.Exists(target)){
                result["started"]=true;result["confirm"]="output-appeared";
                result["confirmSeconds"]=Math.Round(clock.Elapsed.TotalSeconds,1);
                return;
            }
            long now=clock.ElapsedMilliseconds;
            if(MeReady()){
                string seen;bool? running=MeRunning(out seen);
                if(seen!=null)state=seen;
                if(!running.HasValue)idleSince=-1;
                if(running==true){
                    result["started"]=!wasBusy;result["confirm"]=wasBusy?"me-busy":"me-running";
                    if(wasBusy)result["note"]="提交前 Media Encoder 已在编码其他任务，无法确认本任务已入队；用 adobe me wait 核验成片，超时未出现则检查预设。";
                    result["confirmSeconds"]=Math.Round(clock.Elapsed.TotalSeconds,1);
                    return;
                }
                if(running==false){
                    if(idleSince<0)idleSince=now;
                    else if(now-idleSince>=idleMs)
                        throw RetryMark(new InvalidOperationException(hint+"（ME 已空闲 "+(idleMs/1000)+" 秒，状态 "+state+"）"),false,true,"encode-not-started");
                }
            }else idleSince=-1;
            if(now>=EncodeConfirmMs)
                throw RetryMark(new TimeoutException(hint+"（"+(EncodeConfirmMs/1000)+" 秒内成片文件没有出现"+(state==null?"，且 ME 的 Adobe CLI 扩展不在线，无法查看队列":"")+"）"),false,true,"encode-not-started");
            Thread.Sleep(1000);
        }
    }

    // ---------- 异步任务 ----------
    static readonly HashSet<string> AsyncCommands=new HashSet<string>(StringComparer.Ordinal){
        "ae.aerender","ae.render","pr.export","ps.batch","ps.export","iedt.batch","iedt.export"};
    // 只有 CLI 自己拥有的进程能安全终止；CEP 宿主里已认领的任务停不下来，未认领的请求被强杀后还可能留给宿主稍后执行。
    static readonly HashSet<string> CancellableCommands=new HashSet<string>(StringComparer.Ordinal){"ae.aerender","iedt.batch","iedt.export"};
    static readonly System.Text.RegularExpressions.Regex JobIdPattern=new System.Text.RegularExpressions.Regex(@"\A[a-f0-9]{32}\z");
    static string JobsDir{get{return Path.Combine(Root,"jobs");}}
    static string JobDir(string id){
        Need(id!=null&&JobIdPattern.IsMatch(id),"任务 ID 无效。");
        return Path.Combine(JobsDir,id);
    }
    static void JobWrite(string path,object value){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(tmp,Json.Encode(value),new UTF8Encoding(false));
        if(File.Exists(path))File.Replace(tmp,path,null,true);else File.Move(tmp,path);
    }
    static Map JobRead(string path){
        try{return File.Exists(path)?Json.Parse(File.ReadAllText(path,Encoding.UTF8)):null;}catch(Exception){return null;}
    }
    static string Self{get{return Process.GetCurrentProcess().MainModule.FileName;}}
    static long ProcessStartTicks(Process p){try{return p.StartTime.ToUniversalTime().Ticks;}catch(Exception){return 0;}}
    static bool JobProcessAlive(Map job,string pidKey,string startKey){
        object pid=Json.Get(job,pidKey),start=Json.Get(job,startKey);
        if(pid==null)return false;
        try{
            using(var p=Process.GetProcessById(Convert.ToInt32(pid))){
                if(p.HasExited)return false;
                return start==null||Convert.ToInt64(start)==ProcessStartTicks(p);
            }
        }catch(Exception){return false;}
    }

    // argv 为完整命令（含应用名），不含 --async。
    static Map JobSubmit(List<string> argv,string key){
        Need(AsyncCommands.Contains(key),"--async 只适用于 "+String.Join("、",AsyncCommands.Select(k=>"adobe "+k.Replace('.',' ')))+"。");
        Need(argv.Contains("--apply"),"--async 只用于执行，请同时指定 --apply；预览请直接运行。");
        Need(Environment.GetEnvironmentVariable("ADOBE_FLOW_CHILD")!="1","Flow 步骤不能使用 --async。");
        string id=Guid.NewGuid().ToString("N"),dir=JobDir(id);
        Directory.CreateDirectory(dir);
        var job=new Map{{"id",id},{"command",argv.Cast<object>().ToList()},{"key",key},{"created",DateTime.UtcNow.ToString("o")},
            {"cwd",Environment.CurrentDirectory},{"cancellable",CancellableCommands.Contains(key)}};
        JobWrite(Path.Combine(dir,"job.json"),job);
        // 不继承本进程的句柄：调用方读本命令的输出时不会等到任务结束。窗口隐藏，不抢焦点。
        using(var p=Sys.StartDetached(Self,"job run "+id,Environment.CurrentDirectory)){
            job["runnerPid"]=p.Id;job["runnerStart"]=ProcessStartTicks(p);
        }
        JobWrite(Path.Combine(dir,"job.json"),job);
        return new Map{{"job",id},{"stage",StageSubmitted},{"status","running"},{"command",job["command"]},
            {"cancellable",job["cancellable"]},{"next","adobe job wait "+id}};
    }

    static int JobRun(string id){
        string dir=JobDir(id),jobPath=Path.Combine(dir,"job.json"),resultPath=Path.Combine(dir,"result.json");
        var job=JobRead(jobPath);
        Need(job!=null,"找不到任务 "+id);
        Need(!File.Exists(resultPath),"任务已结束。");
        var command=((IList)job["command"]).Cast<object>().Select(o=>Convert.ToString(o,CultureInfo.InvariantCulture)).ToList();
        var psi=new ProcessStartInfo(Self,String.Join(" ",command.Select(Quote))){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false),WorkingDirectory=Field(job,"cwd")};
        var result=new Map{{"id",id}};
        try{
            using(var p=Process.Start(psi)){
                p.StandardInput.Close();
                // 子进程 PID 写入 job.json 前先等 runner 自己的 PID 落盘，避免两次写入互相覆盖。
                for(int i=0;i<50&&Json.Get(JobRead(jobPath)??new Map(),"runnerPid")==null;i++)Thread.Sleep(100);
                var current=JobRead(jobPath)??job;
                current["childPid"]=p.Id;current["childStart"]=ProcessStartTicks(p);
                JobWrite(jobPath,current);
                var stdout=p.StandardOutput.ReadToEndAsync();
                var stderr=p.StandardError.ReadToEndAsync();
                p.WaitForExit();
                string o=stdout.Result.Trim(),e=stderr.Result.Trim();
                result["exit"]=p.ExitCode;
                result["status"]=p.ExitCode==0?"succeeded":p.ExitCode==3?"partial":"failed";
                Map parsed=null;try{if(o.Length>0)parsed=Json.Parse(o);}catch(FormatException){}
                if(parsed!=null)result["result"]=parsed;else if(o.Length>0)result["output"]=o;
                // 错误总在最后一行，前面可能有 {"note":...} 提醒行。
                int cut=e.LastIndexOf('\n')+1;
                Map err=null;try{if(cut<e.Length&&e[cut]=='{')err=Json.Parse(e.Substring(cut));}catch(FormatException){}
                if(err!=null&&err.ContainsKey("error")){result["error"]=err;e=e.Substring(0,cut).Trim();}else err=null;
                if(e.Length>0)result["stderr"]=e;
                var completion=parsed==null?null:Json.Get(parsed,"completion") as Map;
                result["stage"]=completion!=null?Json.Get(completion,"stage"):err!=null&&Json.Get(err,"stage")!=null?err["stage"]:p.ExitCode==0?StageCompleted:null;
            }
        }catch(Exception ex){result["status"]="failed";result["exit"]=1;result["error"]=new Map{{"error",ex.Message}};}
        result["finished"]=DateTime.UtcNow.ToString("o");
        // 取消可能已先写入结果；不覆盖。
        if(!File.Exists(resultPath))JobWrite(resultPath,result);
        return 0;
    }

    static Map JobState(string id){
        string dir=JobDir(id);
        var job=JobRead(Path.Combine(dir,"job.json"));
        Need(job!=null,"找不到任务 "+id);
        var state=new Map{{"job",id},{"command",job["command"]},{"created",job["created"]},{"cancellable",Json.Get(job,"cancellable")}};
        var result=JobRead(Path.Combine(dir,"result.json"));
        if(result!=null){
            foreach(var k in new[]{"status","exit","stage","finished","result","error","output","stderr","note"})
                if(result.ContainsKey(k))state[k]=result[k];
            return state;
        }
        if(JobProcessAlive(job,"runnerPid","runnerStart")||JobProcessAlive(job,"childPid","childStart")){
            state["status"]="running";
            state["stage"]=StageSubmitted;
        }else{
            state["status"]="lost";
            state["note"]="执行进程已退出但没有写回结果（可能被系统或用户终止）。先检查宿主状态与输出文件，再决定是否重新提交。";
        }
        return state;
    }
    static bool JobFinished(Map state){string s=Field(state,"status");return s!="running";}

    static int JobCommand(string[] argv){
        const string usage="adobe job list [--limit 1..200] | status 任务ID | wait 任务ID [--timeout 0..3600000 毫秒] | cancel 任务ID";
        Need(argv.Length>0,usage);
        string op=argv[0];
        if(op=="run"){Need(argv.Length==2,usage);return JobRun(argv[1]);}
        if(op=="list"){
            int limit=20;
            if(argv.Length==3&&argv[1]=="--limit")Need(IntIn(argv[2],1,200,out limit),usage);
            else Need(argv.Length==1,usage);
            var rows=new List<Map>();
            if(Directory.Exists(JobsDir)){
                foreach(var d in new DirectoryInfo(JobsDir).GetDirectories().Where(d=>JobIdPattern.IsMatch(d.Name)).OrderByDescending(d=>d.CreationTimeUtc).Take(limit)){
                    try{
                        var s=JobState(d.Name);
                        rows.Add(new Map{{"job",d.Name},{"status",s["status"]},{"stage",Json.Get(s,"stage")},{"command",s["command"]},{"created",s["created"]}});
                    }catch(ArgumentException){}
                }
            }
            Console.WriteLine(Json.Encode(new Map{{"count",rows.Count},{"jobs",rows}}));
            return 0;
        }
        Need(argv.Length>=2,usage);
        string id=argv[1];
        if(op=="status"){
            Need(argv.Length==2,usage);
            Console.WriteLine(Json.Encode(JobState(id)));
            return 0;
        }
        if(op=="wait"){
            int timeout=30000;
            if(argv.Length==4&&argv[2]=="--timeout")Need(IntIn(argv[3],0,3600000,out timeout),usage);
            else Need(argv.Length==2,usage);
            var clock=Stopwatch.StartNew();
            Map state;
            while(true){
                state=JobState(id);
                if(JobFinished(state)||clock.ElapsedMilliseconds>=timeout)break;
                Thread.Sleep(250);
            }
            bool done=JobFinished(state);
            state["timedOut"]=!done;
            Console.WriteLine(Json.Encode(state));
            if(!done)return 1;
            object exit=Json.Get(state,"exit");
            return exit==null?1:Convert.ToInt32(exit);
        }
        if(op=="cancel"){
            Need(argv.Length==2,usage);
            var state=JobState(id);
            Need(!JobFinished(state),"任务已结束（"+state["status"]+"），无需取消。");
            Need(true.Equals(Json.Get(state,"cancellable")),"该任务在宿主内执行，无法安全取消：已认领的任务会继续运行，强行停止等待还可能留下稍后被执行的请求。请在宿主界面中处理，或用 adobe job wait 等它结束。");
            var job=JobRead(Path.Combine(JobDir(id),"job.json"));
            foreach(var pair in new[]{new[]{"runnerPid","runnerStart"},new[]{"childPid","childStart"}})
                if(JobProcessAlive(job,pair[0],pair[1]))Sys.KillTree(Convert.ToInt32(job[pair[0]]));
            string resultPath=Path.Combine(JobDir(id),"result.json");
            if(!File.Exists(resultPath))JobWrite(resultPath,new Map{{"id",id},{"status","cancelled"},{"exit",1},
                {"finished",DateTime.UtcNow.ToString("o")},{"note","已终止任务进程树。暂存文件由命令自身清理；若有残留，按命令说明检查输出目录。"}});
            Console.WriteLine(Json.Encode(JobState(id)));
            return 0;
        }
        throw new ArgumentException(usage);
    }
}
