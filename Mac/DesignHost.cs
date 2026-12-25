using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// macOS 上与 Illustrator、InDesign、Photoshop 的连接：经系统自带的 osascript 发送 AppleScript，由宿主执行同一段 ExtendScript。
// Illustrator 30.1、Photoshop 27.3 自带的脚本字典里有 do javascript；InDesign 的字典是运行时生成的，do script 的写法来自公开资料。
// 都还没有在真实软件上执行过。成员与根目录 DesignHost.cs 一致。
partial class Adobe {
    const string Osascript="/usr/bin/osascript";
    const int DesignTimeoutSeconds=1800;

    sealed class DesignConnection {
        public string App;
        public string Target; // 应用包路径
        public bool Launch;
    }

    static string DesignAppPath(string app){return CcApps().Where(a=>a.Id==app).Select(a=>a.Path).FirstOrDefault();}
    static bool DesignInstalled(string app){return DesignAppPath(app)!=null;}

    static DesignConnection DesignConnect(string app,bool launch){
        bool any;
        string target=AppleTarget(app=="ai"?"Illustrator":"InDesign",DesignAppPath(app),out any);
        if(!any&&!launch)return null;
        if(target==null)throw new InvalidOperationException("找不到 "+DesignProduct(app)+"。");
        return new DesignConnection{App=app,Target=target,Launch=launch};
    }
    // 要连接的应用包。多个年份并存时取正在运行的那一个，否则 AppleScript 会另外启动最新版。
    static string AppleTarget(string process,string path,out bool any){
        string installed=path==null?null:Sys.Bundle(path)??path,running=null;
        any=false;
        foreach(var p in Sys.Processes(process))using(p){
            any=true;
            string bundle=null;
            try{bundle=Sys.Bundle(p.MainModule?.FileName??"");}
            catch(Exception e)when(e is InvalidOperationException||e is System.ComponentModel.Win32Exception){}
            if(bundle!=null&&(running==null||Sys.SameFile(bundle,installed)))running=bundle;
        }
        return running??installed;
    }
    static void DesignRelease(DesignConnection connection){}

    static string AppleText(string s){
        return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\n","\\n").Replace("\r","\\r").Replace("\t","\\t")+"\"";
    }
    static string DesignAppleScript(DesignConnection c,string script){
        string target="application "+AppleText(c.Target);
        return "with timeout of "+DesignTimeoutSeconds+" seconds\n"+
            // tell 会启动未运行的宿主；只有 new 允许这样做。
            (c.Launch?"":"if "+target+" is not running then error \"not running\" number -600\n")+
            "tell "+target+" to return "+(c.App=="ai"?"do javascript "+AppleText(script):"do script "+AppleText(script)+" language javascript")+"\n"+
            "end timeout\n";
    }

    // 执行一段 ExtendScript，返回它最后一个表达式的文字。
    static string DesignSend(DesignConnection connection,string script){
        string product=DesignProduct(connection.App),text,error;
        int exit;
        using(var run=new AppleRun(DesignAppleScript(connection,script))){
            exit=run.Wait(out text,out error);
        }
        if(exit==0){
            if(text==""||text=="missing value")throw new InvalidOperationException(product+" 执行了脚本，但没有返回结果。操作可能已经生效，请先检查文档。");
            return text;
        }
        throw new InvalidOperationException(AppleProblem(product,error,DesignTimeoutSeconds));
    }

    static string AppleCode(string error){
        var code=Regex.Match(error,@"\((-?\d+)\)$");
        return code.Success?code.Groups[1].Value:"";
    }
    static string AppleProblem(string product,string error,int seconds){
        switch(AppleCode(error)){
            case "-1743":case "-1744":
                return "没有控制 "+product+" 的权限。请在 系统设置 → 隐私与安全性 → 自动化 中，允许运行本命令的程序控制它，然后重试。";
            case "-600":case "-609":
                return product+" 没有运行，或在操作途中退出了。";
            case "-1712":
                return product+" 在 "+seconds/60+" 分钟内没有回应。操作可能仍在进行，请先检查软件，不要直接重试。";
        }
        return product+" AppleScript 调用失败："+error;
    }

    // 一次 osascript 调用。脚本经标准输入传递：文本可能很长，也不会出现在进程列表里。
    sealed class AppleRun:IDisposable {
        readonly Process process;
        readonly Task<string> stdout,stderr;
        public AppleRun(string script){
            process=Process.Start(new ProcessStartInfo(Osascript,"-"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)});
            stdout=process.StandardOutput.ReadToEndAsync();
            stderr=process.StandardError.ReadToEndAsync();
            try{process.StandardInput.Write(script);process.StandardInput.Close();}catch(IOException){} // 提前退出时看它的错误输出
        }
        public bool Done{get{return process.HasExited;}}
        public int Wait(out string text,out string error){
            process.WaitForExit();
            text=stdout.Result.TrimEnd('\n');error=stderr.Result.Trim();
            return process.ExitCode;
        }
        // 正常情况下宿主写完响应就会返回；仍在等待的（没回答权限提问、软件还在启动）直接结束，不留下后台进程。
        public void Dispose(){
            try{if(!process.WaitForExit(1000))process.Kill();}catch(InvalidOperationException){}
            process.Dispose();
        }
    }

    // CEP 扩展未就绪时让 Photoshop 执行一个 JSX 文件，结果由脚本写入响应文件。Photoshop 在 Mac 上没有登记 .jsx 这种文件，
    // 所以不用“打开文件”，改用它脚本字典里的 do javascript；软件没有运行时由系统启动。
    sealed class PsScript:IDisposable {
        public const string Hint="首次使用时 macOS 会询问是否允许控制 Photoshop，请先回答，再重试。";
        const int TimeoutSeconds=3700; // 长于最久的等待（批处理 3600 秒），由 AwaitReply 决定何时放弃
        readonly AppleRun run;
        Stopwatch finished;
        public PsScript(string file){
            bool any;
            string target=AppleTarget("Photoshop",Ps,out any);
            run=new AppleRun("with timeout of "+TimeoutSeconds+" seconds\ntell application "+AppleText(target)+" to return do javascript "+
                AppleText("$.evalFile(new File("+Literal(file)+"));'done'")+"\nend timeout\n");
        }
        // 尚无响应时调用。发送失败立即报告，不等到超时。
        public void Check(){
            if(!run.Done)return;
            string text,error;
            if(run.Wait(out text,out error)!=0){
                string code=AppleCode(error);
                bool sent=!(code=="-1743"||code=="-1744"||code=="-600"||error.Contains("syntax error"));
                throw RetryMark(new InvalidOperationException(AppleProblem("Photoshop",error,TimeoutSeconds)),false,sent,"applescript-failed");
            }
            // 响应文件先于返回写好；留一点余地后仍没有，就不会再有了。
            if(finished==null)finished=Stopwatch.StartNew();
            if(finished.ElapsedMilliseconds>2000)
                throw RetryMark(new InvalidOperationException("Photoshop 执行了脚本，但没有写出结果。操作可能已经生效，请先检查文档。"),false,true,"no-response");
        }
        public void Dispose(){run.Dispose();}
    }
}
