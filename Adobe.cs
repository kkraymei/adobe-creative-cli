using System;
using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Text;

using Map=System.Collections.Generic.Dictionary<string,object>;

[assembly: System.Reflection.AssemblyVersion(Adobe.Version)]
[assembly: System.Reflection.AssemblyFileVersion(Adobe.Version+".0")]
[assembly: System.Reflection.AssemblyInformationalVersion(Adobe.Version)]

partial class Adobe {
    internal const string Version=Product.Version;
    const string Help="Adobe CLI "+Version+" · "+Sys.Name+@"
  adobe doctor                        检查应用与命令路径
  adobe commands [--level 等级]       列出命令交互分级 headless|host|launch|human
                                      设 ADOBE_MAX_INTERACTION=等级 可拒绝超出上限的命令
  adobe <长任务> --apply --async       ae aerender|render、pr export、ps batch|export、iedt batch|export 后台执行
  adobe job list | status ID | wait ID [--timeout 毫秒] | cancel ID   查询或等待后台任务；仅 aerender、iedt 可取消
  adobe cc list | versions | status | plugins | doctor
  adobe cc ready 应用... [--timeout 毫秒]  等待 CEP 心跳
  adobe cc launch 应用...             默认预览，--apply 启动，应用可能联网
  adobe update [--check|--rollback|--auto|--json|--yes]   检查、升级或回滚 CLI
  adobe lr <原有 lr 参数>             例如 adobe lr status
  adobe ps status | docs | layers     当前文档、文档清单、图层树
  adobe ps open <文件>
  adobe ps export <新文件.jpg|png> [--width 最大宽度]
  adobe ps show <图层ID> | hide <图层ID>
  adobe pr status | sequences | bins | timeline
  adobe pr inspect <工程.prproj>      离线列出已保存的序列
  adobe pr import <媒体文件>... [--files 清单|-]  导入到工程根目录，已有的跳过
  adobe pr marker <名称>              在当前播放头添加序列标记
  adobe flow <计划.json> [--check|--apply] [--wait-ms 毫秒] [--resume|--restart] [--set 名=值]
  adobe uxp recover [--apply] [--timeout 毫秒]  预览或恢复已运行 PS 的开发插件
  宿主命令与 flow 支持 --retries 0..10 [--retry-delay-ms 0..5000]，默认额外重试 3 次
PS / PR 操作默认预览，追加 --apply 执行。PR 实时命令需先打开 Premiere。
PS 查询会调用 Photoshop，应用未启动时会自动打开。详细参数见 README.md。";
    // JSON 使用 Lightroom\Bridge.cs 的 Json 编解码，避免 JavaScriptSerializer 首次加载约 35 ms。
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"AdobeCLI");
    static bool UseUxpBackend=false;
    const int HostDefaultRetries=3,HostMaxRetries=10,HostDefaultRetryDelayMs=300,HostMaxRetryDelayMs=5000;
    static int ConfiguredHostRetries=HostDefaultRetries,ConfiguredHostRetryDelayMs=HostDefaultRetryDelayMs;
    const string RetryableKey="AdobeCLI.Retryable",RetryDeliveredKey="AdobeCLI.Delivered",RetryReasonKey="AdobeCLI.RetryReason";
    const string RetryAttemptsKey="AdobeCLI.Attempts",RetryExhaustedKey="AdobeCLI.RetryExhausted",RetryStagingKey="AdobeCLI.Staging";
    const string RetryDialogsKey="AdobeCLI.DialogsDismissed",ErrorDetailKey="AdobeCLI.Detail";
    static int PsExportDialogsDismissed=0;
    // 宿主路径统一经 CcCatalog 发现，避免升级年份后仍指向旧安装目录。
    static string InstalledApp(string id){
        var app=CcApps().FirstOrDefault(a=>a.Id==id);
        return app==null?null:app.Path;
    }
    static string Ps {get{return InstalledApp("ps");}}
    static void Need(bool ok,string msg){if(!ok)throw new ArgumentException(msg);}
    // 素材和照片可能有几 GB：用系统的 SHA-256 实现，大块读取。结果是小写十六进制。
    internal static string StreamSha(Stream s){
        using(var sha=Sys.NewSha256()){
            var buffer=new byte[1<<17];int n;
            while((n=s.Read(buffer,0,buffer.Length))>0)sha.TransformBlock(buffer,0,n,null,0);
            sha.TransformFinalBlock(buffer,0,0);
            return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
        }
    }
    internal static string FileSha(string path){
        using(var s=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))return StreamSha(s);
    }
    static T RetryMark<T>(T error,bool retryable,bool delivered,string reason) where T:Exception{
        error.Data[RetryableKey]=retryable;error.Data[RetryDeliveredKey]=delivered;error.Data[RetryReasonKey]=reason;
        return error;
    }
    static bool RetryFlag(Exception error,string key){return error!=null&&error.Data!=null&&error.Data.Contains(key)&&true.Equals(error.Data[key]);}
    static bool RetryTagged(Exception error,string key){return error!=null&&error.Data!=null&&error.Data.Contains(key);}
    // 这些动作只读取状态，即使宿主已经受理后报错，重复执行也不会产生第二次业务写入。
    static bool RetryReadOnly(string action){
        return new[]{"status","docs","documents","formats","actions","selected","jobs","layers","comps","effects","sequences","bins","timeline"}.Contains(action);
    }
    static bool RetrySafeAfterDelivery(bool ps,string action){
        // PS export 每次尝试写入独立暂存文件，最终目标只在成功后提交，因此可安全重放。
        return ps&&action=="export"||RetryReadOnly(action);
    }
    static void HostRetryDelay(int baseDelayMs,int failedAttempt){
        if(baseDelayMs<=0)return;
        int factor=1<<Math.Min(Math.Max(failedAttempt-1,0),4);
        int delay=Math.Min(HostMaxRetryDelayMs,baseDelayMs*factor);
        if(delay>0)Thread.Sleep(delay);
    }
    static string HostStagingPath(string finalPath){
        string full=Path.GetFullPath(finalPath),dir=Path.GetDirectoryName(full),ext=Path.GetExtension(full);
        for(int i=0;i<5;i++){
            string candidate=Path.Combine(dir,".adobecli-export-"+Guid.NewGuid().ToString("N")+ext);
            if(!File.Exists(candidate)&&!Directory.Exists(candidate))return candidate;
        }
        throw new IOException("无法为导出分配唯一的暂存文件。");
    }
    static void HostDiscardStaging(string staging){
        if(String.IsNullOrEmpty(staging))return;
        try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void HostDeleteFile(string path){
        if(String.IsNullOrEmpty(path))return;
        try{if(File.Exists(path))File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file,StringBuilder path,int capacity,int flags);
    // The folder adobe.exe really is in. BaseDirectory is the link's folder when started through a symbolic link, such as the WinGet one.
    static string ProgramDir(){
        if(Sys.Mac)return Path.GetDirectoryName(Self);
        string home=AppDomain.CurrentDomain.BaseDirectory;
        try{
            var real=new StringBuilder(32768);
            using(var self=new FileStream(typeof(Adobe).Assembly.Location,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                int length=GetFinalPathNameByHandleW(self.SafeFileHandle,real,real.Capacity,0);
                if(length<=0||length>=real.Capacity)return home;
            }
            string path=real.ToString();
            if(path.StartsWith(@"\\?\UNC\"))path=@"\\"+path.Substring(8);
            else if(path.StartsWith(@"\\?\"))path=path.Substring(4);
            return Path.GetDirectoryName(path);
        }catch(IOException){return home;}catch(UnauthorizedAccessException){return home;}
    }
    delegate bool PsWindowEnum(IntPtr hwnd,IntPtr state);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumWindows(PsWindowEnum callback,IntPtr state);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumChildWindows(IntPtr parent,PsWindowEnum callback,IntPtr state);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int capacity);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd,StringBuilder text,int capacity);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);

    // Photoshop 保存失败时可能先显示原生模态提示，ExtendScript 在提示关闭前不会返回。
    // 只点击消息正文明确包含本次唯一暂存文件前缀的 PSDialogBox 的确认按钮，不关闭其他对话框。
    static bool TryDismissPsExportError(string staging){
        if(Sys.Mac)return false; // 尚未实现；见 Mac\HostDialog.cs
        const string prefix=".adobecli-export-";
        string name=Path.GetFileName(staging??"");
        if(!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||name.Length<prefix.Length+8)return false;
        string token=name.Substring(0,prefix.Length+8);
        var pids=new HashSet<uint>();
        foreach(var process in Process.GetProcessesByName("Photoshop"))using(process){try{pids.Add((uint)process.Id);}catch(InvalidOperationException){}}
        if(pids.Count==0)return false;
        bool dismissed=false;
        EnumWindows(delegate(IntPtr hwnd,IntPtr state){
            uint pid;GetWindowThreadProcessId(hwnd,out pid);
            if(!pids.Contains(pid)||!IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd))return true;
            var cls=new StringBuilder(128);
            if(GetClassName(hwnd,cls,cls.Capacity)<=0||cls.ToString()!="PSDialogBox")return true;
            var text=new StringBuilder();
            IntPtr button=IntPtr.Zero;
            EnumChildWindows(hwnd,delegate(IntPtr child,IntPtr unused){
                var caption=new StringBuilder(4096);
                var childClass=new StringBuilder(128);
                if(GetWindowText(child,caption,caption.Capacity)>0){
                    string value=caption.ToString();
                    if(GetClassName(child,childClass,childClass.Capacity)>0&&childClass.ToString()=="Static")text.AppendLine(value);
                    string label=value.Trim().TrimStart('&');
                    if(childClass.ToString()=="Button"&&(label=="确定"||label=="OK"||label=="好"||label=="关闭"||label=="Close"))button=child;
                }
                return true;
            },IntPtr.Zero);
            if(button!=IntPtr.Zero&&text.ToString().IndexOf(token,StringComparison.OrdinalIgnoreCase)>=0){dismissed=PostMessage(button,0xF5,IntPtr.Zero,IntPtr.Zero);return !dismissed;}
            return true;
        },IntPtr.Zero);
        if(dismissed)Interlocked.Increment(ref PsExportDialogsDismissed);
        return dismissed;
    }
    static void HostCommitExport(Map result,string staging,string finalPath){
        if(!File.Exists(staging))throw RetryMark(new IOException("Photoshop 报告导出成功，但暂存文件不存在。"),true,true,"staging-missing");
        if(File.Exists(finalPath)||Directory.Exists(finalPath)){
            IOException occupied=new IOException("导出完成，但目标路径在执行期间已被占用；完整文件保留在 "+staging+"。");
            RetryMark(occupied,false,true,"destination-appeared");
            occupied.Data[RetryStagingKey]=staging;
            throw occupied;
        }
        try{Sys.MoveNew(staging,finalPath);}
        catch(Exception e){
            if(!(e is IOException || e is UnauthorizedAccessException))throw;
            IOException failure=new IOException("无法提交到目标路径，请检查暂存文件 "+staging+"："+e.Message,e);
            RetryMark(failure,false,true,"staging-commit-failed");
            failure.Data[RetryStagingKey]=staging;
            throw failure;
        }
        result["file"]=finalPath;
        if(result.ContainsKey("output"))result["output"]=finalPath;
    }
    static string Quote(string arg){
        var s=new StringBuilder("\"");int slashes=0;
        foreach(char c in arg){
            if(c=='\\'){slashes++;continue;}
            if(c=='"')s.Append('\\',slashes+1);
            s.Append('\\',slashes).Append(c);slashes=0;
        }
        return s.Append('\\',slashes*2).Append('"').ToString();
    }
    // lr 的代码就在本程序内（Lightroom\*.cs），报错统一为 JSON。ADOBE_LR_EXE 可改用外部程序，主要供测试使用。
    static int Lightroom(string[] args){
        string external=Environment.GetEnvironmentVariable("ADOBE_LR_EXE");
        if(String.IsNullOrEmpty(external))return Cli.Run(args);
        Need(File.Exists(external),"找不到 ADOBE_LR_EXE 指定的程序。");
        using(var p=Process.Start(new ProcessStartInfo(external,String.Join(" ",args.Select(Quote))){UseShellExecute=false})){
            p.WaitForExit();return p.ExitCode;
        }
    }
    static object Inspect(string path){
        Need(Path.GetExtension(path).ToLowerInvariant()==".prproj","需要 .prproj 文件。");
        using(var file=File.OpenRead(path)){
            bool gzip=file.ReadByte()==31 && file.ReadByte()==139;file.Position=0;
            using(Stream data=gzip?(Stream)new GZipStream(file,CompressionMode.Decompress):file)
            using(var xml=XmlReader.Create(data,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=512L*1024*1024})){
                var seq=new List<object>();
                xml.MoveToContent();Need(xml.LocalName=="PremiereData","不支持此工程格式。");
                while(xml.Read()){
                    if(xml.NodeType!=XmlNodeType.Element||xml.Depth!=1||xml.LocalName!="Sequence")continue;
                    using(var sub=xml.ReadSubtree()){
                        var el=XElement.Load(sub);
                        seq.Add(new {name=(string)el.Element("Name"),id=(string)el.Attribute("ObjectUID")});
                    }
                }
                return new {project=Path.GetFullPath(path),sequences=seq};
            }
        }
    }
    static string Literal(object o){
        var s=new StringBuilder();
        foreach(char c in Json.Encode(o))if(c>127)s.Append("\\u"+((int)c).ToString("x4"));else s.Append(c);
        return s.ToString();
    }
    static bool PsBridgeReady(){
        DateTime stamp=File.GetLastWriteTimeUtc(Path.Combine(Root,"ps-ready"));
        if((DateTime.UtcNow-stamp).TotalSeconds>6)return false;
        foreach(var p in Sys.Processes("Photoshop")){
            using(p){
                try{if(p.StartTime.ToUniversalTime()<=stamp)return true;}
                catch(InvalidOperationException){} // 重启期间旧进程可能已经退出
            }
        }
        return false;
    }
    // CEP 扩展心跳每 3 秒一次。宿主在运行、扩展却已停跳时，请求永远不会被认领，不必空等认领超时再重试。
    // 两种情形判为失效：本次启动后写过心跳但已超过 15 秒未更新（扩展中途死掉）；
    // 宿主已运行 90 秒仍一次心跳都没有（扩展没加载）。宿主刚启动、尚未加载扩展时照常等待。
    const int CepStaleMs=15000,CepWarmupMs=90000;
    static string CepStale(string module){
        if(module=="ps")return null;
        // 心跳新鲜时直接放行：只读一次文件时间，正常请求不付进程查询和安装目录查找的开销。
        if((DateTime.UtcNow-File.GetLastWriteTimeUtc(Path.Combine(Root,module+"-ready"))).TotalMilliseconds<=CepStaleMs)return null;
        var app=FlowReadyFindApp(module);
        if(app==null)return null;
        var start=CcStarted(app);
        if(!start.HasValue)return null;
        DateTime now=DateTime.UtcNow,stamp=File.GetLastWriteTimeUtc(Path.Combine(Root,module+"-ready"));
        double age=(now-stamp).TotalMilliseconds,up=(now-start.Value).TotalMilliseconds;
        string name=module=="pr"?"Premiere":module=="me"?"Media Encoder":module=="ae"?"After Effects":module=="br"?"Bridge":module=="au"?"Audition":module;
        string fix="请在 "+name+" 里关闭再打开 窗口 > 扩展 > Adobe CLI";
        // Premiere 里本扩展是不可见扩展，没有菜单项；旧工作区残留的空白面板会让它停跳，关掉后切换窗口即重新激活。
        if(module=="pr")fix="若 Premiere 里有空白的 Adobe CLI 浮动面板，先关掉它；然后切到别的窗口再切回 Premiere";
        fix+="。仍无心跳时重启 "+name;
        if(stamp>=start.Value&&age>CepStaleMs)
            return module+" CEP 扩展心跳已停 "+(long)(age/1000)+" 秒（"+name+" 仍在运行），请求不会被认领。"+fix+"。";
        if(stamp<start.Value&&up>CepWarmupMs)
            return name+" 已运行 "+(long)(up/1000)+" 秒，Adobe CLI 扩展仍无心跳，请求不会被认领。"+fix+"。";
        return null;
    }
    // 同一应用的命令逐个执行。短查询撞上时排队片刻；仍被占用就明确报告，此时请求尚未发出，可以安全重试。
    static Exception BridgeDenied(string path,UnauthorizedAccessException e){
        return RetryMark(new UnauthorizedAccessException("无法访问 Adobe CLI 状态目录或锁："+path+"。未向宿主发送命令；请检查当前进程是否获准读写此目录。不要删除锁或重试已提交的写入。",e),false,false,"state-access-denied");
    }
    const int AppLockWaitMs=10000;
    static FileStream AppLock(string name){
        string path=Path.Combine(Root,name+".lock");
        var clock=Stopwatch.StartNew();
        while(true){
            try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(UnauthorizedAccessException e){throw BridgeDenied(path,e);}
            catch(IOException e){
                if(!Sys.InUse(e))throw; // 只等共享冲突；磁盘或权限错误立即报告
                if(clock.ElapsedMilliseconds>=AppLockWaitMs)
                    throw RetryMark(new IOException("另一条 "+name+" 命令仍在执行（"+name+".lock），已等待 "+(AppLockWaitMs/1000)+" 秒；本命令没有发出，请稍后重试。",e),true,false,"app-busy");
            }
            Thread.Sleep(50);
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr hwnd);
    static string HostProcess(string module){return module=="ps"?"Photoshop":module=="br"?"Adobe Bridge":module=="ae"?"AfterFX":module=="au"?"Adobe Audition":module=="me"?"Adobe Media Encoder":"Adobe Premiere Pro";}
    const string DialogsKey="AdobeCLI.Dialogs";
    static HostDialog Dialog(string module){
        string process=HostProcess(module);
        return new HostDialog(process,process=="AfterFX"?"After Effects":process.Replace("Adobe ",""),Root);
    }
    // 弹窗不会自己消失，因此一律不自动重试；delivered 说明命令是否已经交给宿主。
    static HostDialogException DialogError(HostDialogException e){
        RetryMark(e,false,e.Delivered,"host-dialog");e.Data[DialogsKey]=e.Dialogs.ToArray();
        return e;
    }
    static void DialogGate(string module){
        try{Dialog(module).Gate();}catch(HostDialogException e){throw DialogError(e);}
    }
    static bool BridgeBlocked(){
        if(Sys.Mac)return false;
        foreach(var p in Process.GetProcessesByName("Adobe Bridge")){
            using(p){
                var hwnd=p.MainWindowHandle;
                if(hwnd!=IntPtr.Zero&&!IsWindowEnabled(hwnd))return true;
            }
        }
        return false;
    }
    // 统一重试外壳：只重试已标记为瞬时且尚未送达的请求，或明确可安全重放的只读查询与暂存导出。
    static Map Call(bool ps,string action,string value="",string doc="",int width=0,string project="",string seq="",string module="pr",string[] args=null){
        int retries=Math.Max(0,Math.Min(HostMaxRetries,ConfiguredHostRetries));
        int delayMs=Math.Max(0,Math.Min(HostMaxRetryDelayMs,ConfiguredHostRetryDelayMs));
        int attempt=0;
        int dialogsBefore=PsExportDialogsDismissed;
        while(true){
            attempt++;
            bool staged=ps&&action=="export"&&!String.IsNullOrEmpty(value);
            string staging=staged?HostStagingPath(value):null;
            try{
                Map result=CallOnce(ps,action,staging??value,doc,width,project,seq,module,args);
                if(staged)HostCommitExport(result,staging,Path.GetFullPath(value));
                if(attempt>1){result["attempts"]=attempt;result["retried"]=attempt-1;}
                if(PsExportDialogsDismissed>dialogsBefore)result["dialogsDismissed"]=PsExportDialogsDismissed-dialogsBefore;
                return result;
            }catch(Exception e){
                bool marked=RetryTagged(e,RetryableKey);
                bool delivered=RetryFlag(e,RetryDeliveredKey);
                bool safe=RetryFlag(e,RetryableKey)&&(!delivered||RetrySafeAfterDelivery(ps,action));
                bool willRetry=safe&&attempt<=retries;
                if(willRetry){
                    if(staging!=null)HostDiscardStaging(staging);
                    HostRetryDelay(delayMs,attempt);
                    continue;
                }
                if(staging!=null&&marked&&(delivered==false||safe))HostDiscardStaging(staging);
                if(staging!=null&&marked&&!(delivered==false||safe)&&!e.Data.Contains(RetryStagingKey))e.Data[RetryStagingKey]=staging;
                if(marked){
                    if(!safe)e.Data[RetryableKey]=false;
                    if(safe)e.Data[RetryExhaustedKey]=true;
                    e.Data[RetryAttemptsKey]=attempt;
                }
                if(PsExportDialogsDismissed>dialogsBefore)e.Data[RetryDialogsKey]=PsExportDialogsDismissed-dialogsBefore;
                throw;
            }
        }
    }
    // 一次宿主请求用到的文件，以及它们此刻归谁。请求、响应与运行标记都带应用前缀，不同宿主的在途请求互不阻塞。
    // Script 为真时以 JSX 启动 Photoshop；否则写入信箱文件，由 CEP 扩展改名认领。
    sealed class HostRequest{
        public readonly string Module,Id,Stem,Output,Pending,Withdrawn,Input;
        public readonly bool Script;
        public bool Owned;       // 请求文件由本进程写出，且尚未被认领或撤回
        public bool ClaimSeen;   // 已确认扩展取走了请求
        public PsScript Sent;    // 以 JSX 启动时的发送过程
        bool ownsWithdrawn;
        public HostRequest(string module,bool script){
            Module=module;Script=script;Id=Guid.NewGuid().ToString("N");
            Stem=Path.Combine(Root,module+"-"+Id);
            Output=Stem+".json";Pending=Stem+".in";Withdrawn=Stem+".withdrawn";
            Input=script?Stem+".jsx":Path.Combine(Root,module+"-request.json");
        }
        public void MarkClaimed(){Owned=false;ClaimSeen=true;}
        // 原子撤回未认领的请求，成功返回 true。返回 false 时：blocked 为空表示已被认领，否则归属不明，请求仍记在本进程名下。
        public bool Withdraw(out Exception blocked){
            blocked=null;
            try{Sys.MoveNew(Input,Withdrawn);Owned=false;ownsWithdrawn=true;return true;}
            catch(FileNotFoundException){MarkClaimed();}
            catch(DirectoryNotFoundException){MarkClaimed();}
            catch(IOException e){blocked=e;}
            catch(UnauthorizedAccessException e){blocked=e;}
            return false;
        }
        public void Cleanup(){
            Exception blocked;
            if(Sent!=null)Sent.Dispose(); // 先停发送，再删脚本：没送到的请求不会在之后执行
            if(Owned){if(Script)HostDeleteFile(Input);else Withdraw(out blocked);}
            if(ownsWithdrawn)HostDeleteFile(Withdrawn);
            HostDeleteFile(Output);
            HostDeleteFile(Pending);
        }
    }
    static Map CallOnce(bool ps,string action,string value="",string doc="",int width=0,string project="",string seq="",string module="pr",string[] args=null,int claimLimit=0){
        // 宿主已有弹窗时不发送：命令会卡在宿主里，直到有人处理。claimLimit 只用于 MeRunning，由调用方自己检查。
        if(claimLimit==0)DialogGate(ps?"ps":module);
        if(ps&&UseUxpBackend){
            RequireUxp();
            return UxpCall(action,value,doc,width,args);
        }
        if(ps)module="ps";
        var request=new HostRequest(module,ps&&PsNeedsScript());
        // 仅状态查询允许较慢的宿主初始化。单次提交不重发；已标记可重试的未认领错误由外层 Call 重新提交。
        int claimSeconds=claimLimit>0?claimLimit:action=="status" && module!="au"?60:20;
        var expires=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+claimSeconds*1000;
        var q=new {id=request.Id,action,value,doc,width,path=value,project,seq,expires,args};
        var clock=Stopwatch.StartNew();
        if(request.Script)SubmitScript(request,q);else SubmitMailbox(request,q);
        try{return AwaitReply(request,action,value,claimSeconds,claimLimit==0?Dialog(module):null,clock);}
        finally{request.Cleanup();}
    }
    static void RequireUxp(){
        if(Environment.GetEnvironmentVariable("ADOBE_FLOW_CHILD")=="1"){
            if(!true.Equals(CcState(FlowReadyFindApp("ps"))["uxpReady"]))
                throw RetryMark(new TimeoutException("Flow 中 Photoshop UXP 心跳已失效。"),true,false,"heartbeat-unavailable");
            return;
        }
        var recovery=UxpRecover(true,20000);
        if(true.Equals(recovery["ready"]))return;
        string reason=Field(recovery,"reason");
        ArgumentException e=new ArgumentException("UXP 未就绪 "+reason+" "+Field(recovery,"error"));
        bool transient=reason=="busy"||reason=="uxp_running"||reason=="uxp_pending"||reason=="timeout"||reason=="load_failed";
        throw RetryMark(e,transient,false,"uxp-"+reason);
    }
    // Photoshop 的 CEP 扩展未就绪时改用 JSX 启动；Flow 子进程和较低的交互上限不允许这样做。
    static bool PsNeedsScript(){
        if(Environment.GetEnvironmentVariable("ADOBE_FLOW_CHILD")=="1"){
            if(!true.Equals(CcState(FlowReadyFindApp("ps"))["ready"]))
                throw RetryMark(new TimeoutException("Flow 中 Photoshop CEP 心跳已失效，已阻止 JSX 自动启动。"),true,false,"heartbeat-unavailable");
            return false;
        }
        // 交互上限低于 launch 时，CEP 未就绪也不以 JSX 启动 Photoshop（会抢焦点）。
        var maxLevel=MaxInteraction();
        if(maxLevel.HasValue&&maxLevel.Value<Interaction.Launch&&!PsBridgeReady())
            throw RetryMark(new TimeoutException("Photoshop CEP 心跳不可用；"+MaxInteractionVar+"="+InteractionName(maxLevel.Value)+" 禁止以 JSX 自动启动 Photoshop。"),true,false,"heartbeat-unavailable");
        return !PsBridgeReady();
    }
    static void SubmitScript(HostRequest request,object q){
        if(String.IsNullOrEmpty(Ps))throw new InvalidOperationException("找不到 Photoshop 安装。"); // 先查，否则会留下没人执行的脚本文件
        using(var reader=new StreamReader(typeof(Adobe).Assembly.GetManifestResourceStream("Photoshop.jsx"))){
            string jsx=reader.ReadToEnd().Replace("/*OUTPUT*/",Literal(request.Output.Replace('\\','/'))).Replace("/*REQUEST*/",Literal(q));
            request.Owned=true;
            File.WriteAllText(request.Input,jsx,new UTF8Encoding(false));
        }
        // 用 ShellExecute 启动，Photoshop 不继承本进程的标准输出。否则 PS 冷启动后一直握着管道，
        // `adobe ps ... | 下一条命令` 或 adobe flow 会等到 PS 退出才结束。
        request.Sent=new PsScript(request.Input);
    }
    static void SubmitMailbox(HostRequest request,object q){
        string module=request.Module;
        if(File.Exists(request.Input)||Directory.GetFiles(Root,module+"-*.running").Length>0)
            throw RetryMark(new ArgumentException("上一条 "+module+" 请求仍在处理中，请检查应用。"),true,false,"host-busy");
        string stale=CepStale(module);
        if(stale!=null)throw RetryMark(new TimeoutException(stale),false,false,"heartbeat-stale");
        File.WriteAllText(request.Pending,Json.Encode(q),new UTF8Encoding(false));
        Sys.MoveNew(request.Pending,request.Input);
        request.Owned=true;
    }
    static int ReplySeconds(string action,int claimSeconds){
        switch(action){
            case "batch":return 3600;
            case "render":case "export":return 1800;
            case "action":case "import":case "assemble":case "import-xml":case "import-ae":return 600;
            case "open":case "subject":case "save-as":case "psd":case "encode":return 120;
            default:return claimSeconds+2;
        }
    }
    static Map AwaitReply(HostRequest request,string action,string value,int claimSeconds,HostDialog dialog,Stopwatch clock){
        string module=request.Module;
        bool ps=module=="ps",script=request.Script;
        int limit=ReplySeconds(action,claimSeconds);
        // 查找进程约 20 ms，只在请求 1.5 秒内未被扩展认领时检查一次，正常请求不再付这笔开销。
        bool checkedProcess=script;
        long nextDialogCheck=0,nextBridgeCheck=3000,nextBeatCheck=2000;
        while(clock.Elapsed.TotalSeconds<limit){
            if(ps&&action=="export"&&!String.IsNullOrEmpty(value)&&clock.ElapsedMilliseconds>=nextDialogCheck){
                nextDialogCheck=clock.ElapsedMilliseconds+150;
                TryDismissPsExportError(value);
            }
            if(!checkedProcess&&clock.ElapsedMilliseconds>1500&&File.Exists(request.Input)){
                checkedProcess=true;
                Need(Sys.Running(HostProcess(module)),"请先打开 "+module+"。");
            }
            if(module=="br"&&clock.ElapsedMilliseconds>=nextBridgeCheck&&File.Exists(request.Input)){
                nextBridgeCheck=clock.ElapsedMilliseconds+2000;
                if(BridgeBlocked())throw new InvalidOperationException("Bridge 主窗口已禁用，请检查并处理启动脚本提示或其他模态对话框，再重试。");
            }
            // 发送后才出现的弹窗：只读查询很快报告；写入类操作可能是正常的进度窗口，画面静止才报告。
            // 弹窗不影响扩展认领，未认领的请求由 Cleanup 撤回；撤回失败说明刚被认领，按已送达报告。
            if(dialog!=null&&clock.ElapsedMilliseconds>1000&&!File.Exists(request.Output)){
                try{dialog.Watch(clock.ElapsedMilliseconds,!RetryReadOnly(action),script||!File.Exists(request.Input));}
                catch(HostDialogException e){throw DialogError(e);}
            }
            if(!script)CheckClaim(request,claimSeconds,clock,ref nextBeatCheck);
            Map reply=ReadReply(request);
            if(reply!=null)return reply;
            if(request.Sent!=null)request.Sent.Check();
            Thread.Sleep(15);
        }
        bool claimed=!script&&(request.ClaimSeen||!File.Exists(request.Input));
        if(dialog!=null)try{dialog.AtTimeout(script||claimed);}catch(HostDialogException e){throw DialogError(e);}
        throw RetryMark(new TimeoutException(ps?"Photoshop 未回复，请检查对话框。"+(script?PsScript.Hint:""):"应用未回复，请检查弹窗或在扩展菜单打开 Adobe CLI。"),false,claimed,"delivery-timeout");
    }
    // 请求仍未被认领时检查两件事，任一成立就原子撤回并立即失败；撤回时发现已被认领则继续等响应。
    static void CheckClaim(HostRequest request,int claimSeconds,Stopwatch clock,ref long nextBeatCheck){
        Exception blocked;
        // 扩展停跳（或宿主启动后始终没加载扩展）：不等满认领超时。这次撤不回来就留待下次检查。
        if(request.Owned&&clock.ElapsedMilliseconds>=nextBeatCheck){
            nextBeatCheck=clock.ElapsedMilliseconds+1000;
            string stale=CepStale(request.Module);
            if(stale!=null&&request.Withdraw(out blocked))throw RetryMark(new TimeoutException(stale),false,false,"heartbeat-stale");
        }
        // 认领超时：撤不回来时无法判断宿主是否已执行，按已送达报告。
        if(request.Owned&&clock.Elapsed.TotalSeconds>=claimSeconds){
            if(request.Withdraw(out blocked))
                throw RetryMark(new TimeoutException(request.Module+" CEP 未认领请求，请检查扩展清单和启动状态。"),true,false,"not-claimed");
            if(blocked!=null)
                throw RetryMark(new IOException(request.Module+" CEP 认领状态不明，且无法原子撤回请求，本次不会自动重试。",blocked),false,true,"withdraw-failed");
        }
    }
    // 尚无完整响应时返回 null。扩展以改名方式写出响应，内容不完整即为错误；JSX 直接写文件，可能只写了一半。
    static Map ReadReply(HostRequest request){
        if(!File.Exists(request.Output)||File.Exists(request.Stem+".running"))return null;
        if(!request.Script)request.MarkClaimed();
        string raw;
        try{raw=File.ReadAllText(request.Output).TrimStart('\ufeff').Trim();}
        catch(IOException){return null;}
        if(!raw.EndsWith("}")){
            if(request.Script)return null;
            throw new IOException(request.Module+": "+raw.Substring(0,Math.Min(raw.Length,160)));
        }
        Map result;
        try{result=Json.Parse(raw);}
        catch(FormatException e){
            if(request.Script)return null;
            throw new IOException(request.Module+": "+e.Message);
        }
        if(result.ContainsKey("error"))throw RetryMark(new IOException(result["error"].ToString()),true,true,"host-error");
        return result;
    }
    // 写入类命令统一给出 outputs：本次实际写出的文件，供脚本或下一步直接使用。
    static readonly Dictionary<string,string> OutputField=new Dictionary<string,string>{
        {"ps.export","file"},{"ps.psd","file"},{"ae.frame","output"},{"ae.save-as","saved"},
        {"ae.render","rendered"},{"pr.export","output"},{"pr.save","saved"}
    };
    static object WithOutputs(string key,object result){
        var map=result as Map;
        if(map==null||map.ContainsKey("outputs")||map.ContainsKey("preview"))return result;
        if(key=="ps.batch"){
            var rows=Json.Get(map,"results") as System.Collections.IList;
            map["outputs"]=rows==null?new List<object>():rows.Cast<object>().Select(r=>r as Map).Where(r=>r!=null&&Field(r,"file")!="").Select(r=>(object)Field(r,"file")).ToList();
        }else if(OutputField.ContainsKey(key)&&Field(map,OutputField[key])!=""){
            map["outputs"]=new List<object>{Field(map,OutputField[key])};
        }
        return map;
    }
    static string Field(Map m,string key){return m.ContainsKey(key)?Convert.ToString(m[key]):"";}
    // adobe pr import 文件... [--files 清单|-]：一次请求导入多个文件，已在工程里的文件跳过，避免重复素材。
    const int ImportLimit=500;
    static object PrImport(List<string> a,bool apply){
        var files=new List<string>();
        string list=TakeOption(a,"--files","adobe pr import 文件... [--files 清单|-]");
        if(list!=null)files.AddRange(ReadFileList(list));
        foreach(var f in a){Need(!f.StartsWith("--")&&!String.IsNullOrWhiteSpace(f),"未知选项 "+f);files.Add(Path.GetFullPath(f));}
        files=files.Distinct(Sys.Paths).ToList();
        Need(files.Count>0,"需要至少一个媒体文件。");
        Need(files.Count<=ImportLimit,"一次最多导入 "+ImportLimit+" 个文件，请分批。");
        var missing=files.Where(f=>!File.Exists(f)).Select(Path.GetFileName).ToArray();
        Need(missing.Length==0,"输入文件不存在："+String.Join(", ",missing.Take(5)));
        var status=Call(false,"status");
        Need(Field(status,"path")!="","请打开已保存的工程。");
        if(!apply)return new {preview=true,action="import",count=files.Count,files,target=status};
        return Call(false,"import",files[0],"",0,Field(status,"path"),"","pr",files.ToArray());
    }
    // adobe pr assemble 新序列名 --cuts 清单.json|-：按剪辑清单粗剪。每段建一个子剪辑（放进新素材箱），再按清单顺序建新序列。
    // 清单为 JSON 数组或 {"cuts":[...]}，每项 {"file":路径,"in":秒,"out":秒}；相对路径按清单所在目录解析。不改动已有序列。
    const int CutLimit=500;
    const string AssembleUsage="adobe pr assemble 新序列名 --cuts 清单.json|- [--apply]";
    static object PrAssemble(List<string> a,bool apply){
        string spec=TakeOption(a,"--cuts",AssembleUsage);
        Need(spec!=null&&a.Count==1&&!a[0].StartsWith("--")&&!String.IsNullOrWhiteSpace(a[0]),AssembleUsage);
        string name=a[0].Trim();
        Need(name.Length<=200,"序列名过长。");
        string text,baseDir;
        if(spec=="-"){
            Need(Console.IsInputRedirected,"--cuts - 需要从管道读取清单。");
            using(var r=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)))text=r.ReadToEnd();
            baseDir=Environment.CurrentDirectory;
        }else{
            string path=Path.GetFullPath(spec);
            Need(File.Exists(path),"找不到剪辑清单 "+path);
            text=File.ReadAllText(path);baseDir=Path.GetDirectoryName(path);
        }
        text=text.TrimStart('\ufeff').Trim();
        Map data;
        try{data=Json.Parse(text.StartsWith("[")?"{\"cuts\":"+text+"}":text);}
        catch(FormatException e){throw new ArgumentException("剪辑清单不是有效的 JSON："+e.Message);}
        var list=Json.Get(data,"cuts") as System.Collections.IList;
        Need(list!=null&&list.Count>0,"剪辑清单需要非空的 cuts 数组。");
        Need(list.Count<=CutLimit,"一个清单最多 "+CutLimit+" 段，请拆分。");
        var cuts=new List<Map>();var args=new List<string>{name};double total=0;
        for(int i=0;i<list.Count;i++){
            var m=list[i] as Map;
            string at="第 "+(i+1)+" 段";
            Need(m!=null,at+"不是对象。");
            string file=Field(m,"file");
            Need(file!="",at+"缺少 file。");
            file=Path.GetFullPath(Path.Combine(baseDir,file));
            Need(File.Exists(file),at+"的文件不存在："+file);
            double tin,tout;
            Need(Double.TryParse(Field(m,"in"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out tin)&&tin>=0&&tin<=86400,at+"的 in 需要 0 至 86400 秒。");
            Need(Double.TryParse(Field(m,"out"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out tout)&&tout<=86400,at+"的 out 需要不超过 86400 秒。");
            Need(tout-tin>=0.04,at+"的 out 必须比 in 至少晚 0.04 秒。");
            total+=tout-tin;
            cuts.Add(new Map{{"file",file},{"in",tin},{"out",tout}});
            args.Add(file);args.Add(tin.ToString("R",System.Globalization.CultureInfo.InvariantCulture));args.Add(tout.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
        }
        var status=Call(false,"status");
        Need(Field(status,"path")!="","请打开已保存的工程。");
        if(!apply)return new {preview=true,action="assemble",sequence=name,count=cuts.Count,seconds=Math.Round(total,3),cuts,target=status};
        return Call(false,"assemble",name,"",0,Field(status,"path"),"","pr",args.ToArray());
    }
    // adobe pr import-xml 序列.xml：把 FCP7 XML（xmeml）导入当前工程，交给 Premiere 自带的 XML 导入器建序列。
    // 预览只在本地读 XML：序列名、片段数、引用的素材，素材缺失时拒绝（否则导入后全是离线片段）。
    // 执行后回读新建序列的尺寸、帧率、各片段入出点与是否离线；有离线片段时 partial（退出码 3）。不改动已有序列。
    const string ImportXmlUsage="adobe pr import-xml 序列.xml [--apply]";
    static string MediaPathFromUrl(string url){
        string u=url.Trim();
        if(!u.StartsWith("file:",StringComparison.OrdinalIgnoreCase))return null;
        u=u.Substring(5);
        if(u.StartsWith("//localhost/",StringComparison.OrdinalIgnoreCase))u=u.Substring(11);
        else if(u.StartsWith("///"))u=u.Substring(2);
        else if(u.StartsWith("//")&&Sys.Mac)return null; // 其他主机上的文件；网络盘在 Mac 上是 /Volumes 下的普通路径
        else if(u.StartsWith("//"))return Uri.UnescapeDataString("\\\\"+u.Substring(2).Replace('/','\\'));// UNC
        u=Uri.UnescapeDataString(u);
        if(Sys.Mac)return u;
        if(System.Text.RegularExpressions.Regex.IsMatch(u,@"^/[A-Za-z]:"))u=u.Substring(1);
        return u.Replace('/','\\');
    }
    static object PrImportXml(List<string> a,bool apply){
        Need(a.Count==1&&!a[0].StartsWith("--")&&!String.IsNullOrWhiteSpace(a[0]),ImportXmlUsage);
        string xml=Path.GetFullPath(a[0]);
        Need(Path.GetExtension(xml).Equals(".xml",StringComparison.OrdinalIgnoreCase),"需要 FCP7 XML（.xml）文件。");
        Need(File.Exists(xml),"找不到 XML 文件 "+xml);
        XDocument doc;
        try{doc=XDocument.Load(xml);}
        catch(XmlException e){throw new ArgumentException("XML 无法解析："+e.Message);}
        Need(doc.Root!=null&&doc.Root.Name.LocalName=="xmeml","不是 FCP7 XML：根元素应为 xmeml。");
        var sequences=doc.Root.Descendants("sequence").Select(q=>(object)new Map{
            {"name",(string)q.Element("name")??""},
            {"video",q.Descendants("video").Elements("track").Elements("clipitem").Count()},
            {"audio",q.Descendants("audio").Elements("track").Elements("clipitem").Count()}}).ToList();
        Need(sequences.Count>0,"XML 里没有 sequence。");
        var media=new List<string>();var unsupported=new List<string>();
        foreach(var url in doc.Root.Descendants("pathurl").Select(e=>(string)e)){
            var local=MediaPathFromUrl(url??"");
            if(local==null){unsupported.Add(url);continue;}
            if(!media.Contains(local,Sys.Paths))media.Add(local);
        }
        Need(unsupported.Count==0,"只支持本地 file: 路径的素材："+String.Join(", ",unsupported.Take(3)));
        var missing=media.Where(f=>!File.Exists(f)).ToList();
        Need(missing.Count==0,"XML 引用的素材不存在："+String.Join(", ",missing.Take(5)));
        var status=Call(false,"status");
        Need(Field(status,"path")!="","请打开已保存的工程。");
        if(!apply)return new {preview=true,action="import-xml",xml,sequences,media,target=status};
        return Call(false,"import-xml",xml,"",0,Field(status,"path"),"","pr",new[]{xml});
    }
    static object Execute(bool ps,string[] argv){
        string op=argv[0];
        var a=argv.Skip(1).ToList();
        bool apply=a.Remove("--apply");
        string[] reads=ps?new[]{"status","docs","layers"}:new[]{"status","sequences","bins","timeline"};
        if(reads.Contains(op)){
            Need(!apply&&a.Count==0,"查询不接受额外参数。");
            if(op=="bins")Need(Field(Call(false,"status"),"project")!="","请先打开 Premiere 工程。");
            return Call(ps,op);
        }
        if(!ps&&op=="inspect"){Need(!apply&&a.Count==1,"adobe pr inspect <工程.prproj>");return Inspect(a[0]);}
        if(!ps&&op=="assemble")return PrAssemble(a,apply);
        if(!ps&&op=="import-xml")return PrImportXml(a,apply);
        var writes=ps?new[]{"show","hide","open","export"}:new[]{"import","marker"};
        Need(writes.Contains(op),"未知操作，请运行 adobe --help。");
        if(!ps&&op=="import")return PrImport(a,apply);
        int width=0;
        if(op=="export"&&a.Count==3&&a[1]=="--width"){
            Need(IntIn(a[2],1,30000,out width),"宽度必须为 1 至 30000 像素。");a.RemoveRange(1,2);
        }
        Need(a.Count==1&&!String.IsNullOrWhiteSpace(a[0]),"需要一个文件路径、图层 ID 或标记名。");
        string v=a[0];
        if(op=="export"||op=="open"||op=="import"){
            v=Path.GetFullPath(v);
            if(op=="export"){
                Need(new[]{".jpg",".jpeg",".png"}.Contains(Path.GetExtension(v).ToLowerInvariant()),"仅支持 JPEG 或 PNG。");
                Need(!File.Exists(v)&&Directory.Exists(Path.GetDirectoryName(v)),"输出文件已存在或目录不存在。");
            }else{
                Need(File.Exists(v),"输入文件不存在。");
                if(op=="open")Need(new[]{".psd",".psb",".tif",".tiff",".jpg",".jpeg",".png",".webp",".bmp"}.Contains(Path.GetExtension(v).ToLowerInvariant()),"不支持此图像格式。");
            }
        }
        if(op=="show"||op=="hide"){int layer;Need(int.TryParse(v,out layer)&&layer>0,"需要正整数图层 ID。");}
        var status=Call(ps,"status");
        string doc=ps&&status["active"] is Map?Field((Map)status["active"],"id"):"";
        if(ps&&op!="open")Need(doc!="","没有活动文档。");
        if(!ps)Need(Field(status,"path")!=""&&(op!="marker"||Field(status,"sequenceId")!=""),"请打开已保存的工程，添加标记时还需激活序列。");
        if(!apply)return new {preview=true,action=op,value=v,width,target=status};
        return Call(ps,op,v,doc,width,Field(status,"path"),Field(status,"sequenceId"));
    }
    static string AllHelp {get{return String.Join(Environment.NewLine,Help+ExtraHelp+AeRenderHelp,DesignHelp,AudioHelp,RawHelp,PdfPlusHelp,IedtHelp,AffinityHelp,UpdateHelp);}}
    static object Dispatch(string app,string[] av){
        switch(app){
            case "pr":
                if(av[0]=="capabilities"){Need(av.Length==1,"pr capabilities");return PrCapabilities();}
                if(PrLocalWrite(av[0]))return PrLocalRender(av[0],av.Skip(1).ToArray());
                break;
            case "iedt":return Iedt(app,av);
            case "affinity":return Affinity(av);
            case "ae":if(av[0]=="aerender")return AeRender(av);break;
            case "ai":case "id":return Design(app,av);
            case "au":return Audio(app,av);
            case "acr":return Raw(app,av);
            case "pdf":if(!IsExtraCommand("pdf."+av[0]))return PdfPlus(app,av);break;
        }
        bool extra=IsExtraCommand(app+"."+av[0])||!(app=="pr"||app=="ps");
        return WithOutputs(app+"."+av[0],extra?Extra(app,av):Execute(app=="ps",av));
    }
    // 执行类命令、整条 Flow 和等待成片期间不让系统空闲睡眠（熄屏后的新型待机会挂起本进程）；屏幕仍可关闭。
    // 请求属于本线程，命令也一直在本线程上运行。
    static bool HoldsAwake(string[] argv){
        return argv.Contains("--apply")||argv.Length>1&&(argv[0]=="flow"||argv[0]=="me"&&argv[1]=="wait");
    }
    static string CepBus{get{return Path.Combine(Path.GetDirectoryName(Root),"Adobe","CEP","extensions","io.github.kkraymei.adobecli","bus.js");}}
    [STAThread] static int Main(string[] argv){
        if(Sys.Mac&&String.IsNullOrEmpty(Environment.GetEnvironmentVariable("IEDT_EXE"))){
            string iedt=Sys.DefaultIedt(ProgramDir());
            if(iedt!=null)Environment.SetEnvironmentVariable("IEDT_EXE",iedt);
        }
        bool hold=HoldsAwake(argv);
        // Flow 的子步骤不重复提醒，由 Flow 自己提醒一次。
        if(hold&&Environment.GetEnvironmentVariable("ADOBE_FLOW_CHILD")!="1")BatteryNote.Start();
        using(hold?new KeepAwake():null)return Run(argv);
    }
    static int Run(string[] argv){
        Console.OutputEncoding=new UTF8Encoding(false);
        try{
            if(argv.Length==2&&argv[0]=="help"&&argv[1]=="update"){Console.WriteLine(UpdateHelp);return 0;}
            if(argv.Length==0||argv[0]=="--help"||argv[0]=="help"||argv[0]=="-h"){Console.WriteLine(AllHelp);return 0;}
            string app=argv[0];
            if(app=="update")return UpdateCommand(argv.Skip(1).ToArray());
            if(app=="--version"){Console.WriteLine(Version);return 0;}
            if(app=="commands"){Console.WriteLine(Json.Encode(CommandsListing(argv.Skip(1).ToArray())));return 0;}
            TryAutoUpdate(argv);
            if(app=="lr"){GuardInteraction("lr",argv.Skip(1).ToArray());return Lightroom(argv.Skip(1).ToArray());}
            if(app=="cc"){
                if(argv.Length==1||argv[1]=="--help"){Console.WriteLine(AllHelp);return 0;}
                var cc=Cc(argv.Skip(1).ToArray());
                Console.WriteLine(Json.Encode(cc));
                return cc is Map && true.Equals(Json.Get((Map)cc,"timedOut"))?1:0;
            }
            if(app=="doctor"){
                if(argv.Skip(1).Any(a=>a=="--backends")){
                    Need(argv.Length==2,"adobe doctor [--backends]");
                    Console.WriteLine(Json.Encode(new {version=Version,backends=new Map{
                        {"cep",new {installed=File.Exists(CepBus),photoshopReady=PsBridgeReady()}},
                        {"uxp",UxpHealth()}}}));
                    return 0;
                }
                var installed=new HashSet<string>(CcApps().Where(a=>a.Path!=null).Select(a=>a.Id));
                Console.WriteLine(Json.Encode(new {version=Version,
                    au=installed.Contains("au"),
                    ai=DesignInstalled("ai"),
                    id=DesignInstalled("id"),
                    acr=Sys.Mac?true.Equals(RawDetect()["installed"]):File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),@"Adobe\Plug-Ins\CC\File Formats\Camera Raw.8bi")),
                    lr=installed.Contains("lr"),ps=installed.Contains("ps"),pr=installed.Contains("pr"),
                    ae=installed.Contains("ae"),me=installed.Contains("me"),br=installed.Contains("br"),pdf=PdfDocType()!=null,premiereBridge=File.Exists(CepBus)}));
                return 0;
            }
            if(app=="uxp")return UxpCommand(argv.Skip(1).ToArray());
            if(app=="flow")return Flow(argv.Skip(1).ToArray());
            if(app=="job")return JobCommand(argv.Skip(1).ToArray());
            Need(FlowApps.Contains(app),"使用 adobe --help 查看命令。");
            var forward=new List<string>();
            var retry=new RetryOptions();string prBackend=null;
            for(int i=1;i<argv.Length;i++){
                if(app=="ps"&&OptionHit(argv[i],"--backend"))UseUxpBackend=BackendOption(argv,ref i)=="uxp";
                else if(app=="pr"&&OptionHit(argv[i],"--backend")){Need(prBackend==null,"Duplicate --backend");prBackend=OptionValue(argv,ref i,"--backend");Need(!String.IsNullOrEmpty(prBackend),"--backend requires native, ffmpeg or auto");}
                else if(!retry.Take(argv,ref i,null))forward.Add(argv[i]);
            }
            ConfiguredHostRetries=retry.Retries;ConfiguredHostRetryDelayMs=retry.DelayMs;
            if(forward.Count==0||forward[0]=="--help"){Console.WriteLine(AllHelp);return 0;}
            bool background=forward.Remove("--async");
            Need(!forward.Contains("--async"),"--async 只能指定一次。");
            GuardInteraction(app,forward);
            if(app=="pr"){
                PrBackend(prBackend,forward[0]); // strict selection, before any possible host/file request
                Need(!background||!PrLocalCommand(forward[0]),"FFmpeg commands run synchronously; execute them from a background shell if needed.");
            }
            if(!(app=="pr"&&PrLocalCommand(forward[0]))){
                try{Directory.CreateDirectory(Root);}catch(UnauthorizedAccessException e){throw BridgeDenied(Root,e);}
            }
            if(background){
                // 子进程收到原命令（保留 --backend、重试参数），只去掉 --async。
                var child=new List<string>(argv);child.Remove("--async");
                Console.WriteLine(Json.Encode(JobSubmit(child,app+"."+forward[0])));
                return 0;
            }
            // aerender 用独立引擎，不经过 AE 的 CEP 通道；单独加锁，长时间渲染不阻塞 ae status 等查询。
            string lockName=app=="ae"&&forward[0]=="aerender"?"aerender":app;
            CommandDef def;
            bool locks=!CommandMap.TryGetValue(app+"."+forward[0],out def)||def.Locks;
            using(var mutex=locks?AppLock(lockName):null){
                var av=forward.ToArray();
                var result=Dispatch(app,av);
                // 执行类命令附上完成凭证；产物核验失败时以 3 报告，结果照常输出。
                bool outputsOk=!av.Contains("--apply")||AddCompletion(result as Map);
                Console.WriteLine(Json.Encode(result));
                // 批处理部分失败时返回 3，与 lr 的"可能部分完成"一致。
                var map=result as Map;
                if(map!=null&&map.ContainsKey("partial")&&true.Equals(map["partial"]))return 3;
                if(!outputsOk)return 3;
            }
            return 0;
        }catch(Exception e){
            var error=new Map{{"error",e.Message}};
            if(RetryTagged(e,RetryableKey))error["retryable"]=RetryFlag(e,RetryableKey);
            if(RetryTagged(e,RetryDeliveredKey))error["delivered"]=RetryFlag(e,RetryDeliveredKey);
            if(RetryTagged(e,RetryReasonKey))error["retryReason"]=e.Data[RetryReasonKey];
            if(e.Data!=null&&e.Data.Contains(RetryAttemptsKey))error["attempts"]=e.Data[RetryAttemptsKey];
            if(RetryFlag(e,RetryExhaustedKey))error["retriesExhausted"]=true;
            if(e.Data!=null&&e.Data.Contains(RetryStagingKey))error["staging"]=e.Data[RetryStagingKey];
            if(e.Data!=null&&e.Data.Contains(AeRenderLogKey))error["log"]=e.Data[AeRenderLogKey];
            if(e.Data!=null&&e.Data.Contains(DialogsKey))error["dialogs"]=e.Data[DialogsKey];
            if(e.Data!=null&&e.Data.Contains(RetryDialogsKey))error["dialogsDismissed"]=e.Data[RetryDialogsKey];
            var detail=e.Data==null?null:e.Data[ErrorDetailKey] as Map;
            if(detail!=null)foreach(var kv in detail)if(!error.ContainsKey(kv.Key))error[kv.Key]=kv.Value;
            string stage=ErrorStage(e);
            if(stage!=null)error["stage"]=stage;
            if(e.Data!=null&&e.Data.Contains(InteractionKey)){error["interaction"]=e.Data[InteractionKey];error["maxInteraction"]=e.Data[MaxInteractionKey];}
            BatteryNote.Stop();
            Console.Error.WriteLine(Json.Encode(error));return e is ArgumentException?2:1;
        }
    }
}

