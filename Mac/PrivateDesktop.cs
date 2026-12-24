using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

// macOS 上的渲染进程。没有 Windows 那样的私有桌面：aerender 若带出窗口，用户会看到（尚未对照真实 After Effects 核实）。
// 渲染进程自成一个进程组，由外层 sh 看管：本程序被强杀时管道断开，sh 随即结束整组，不留下后台渲染。
partial class Adobe {
    sealed class PrivateRun {
        public int Exit;public bool TimedOut;public string Out="",Err="";
        public List<string> Windows=new List<string>(); // 与 Windows 版一致；这里不检查窗口，始终为空。
    }
    const string RenderGuard="set -m\n\"$@\" </dev/null 3<&- &\njob=$!\n"+
        "( cat <&3; kill -KILL -- -$job ) >/dev/null 2>&1 &\nguard=$!\n"+
        "wait $job; code=$?\nkill -KILL -- -$guard 2>/dev/null\nexit $code";
    static PrivateRun RunOnPrivateDesktop(string exe,string arguments,string cwd,int timeoutMs){
        var run=new PrivateRun();
        var info=new ProcessStartInfo("/bin/sh","-c "+Quote("exec 3<&0\n"+RenderGuard)+" sh "+Quote(exe)+" "+arguments){
            UseShellExecute=false,WorkingDirectory=cwd,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)};
        using(var p=Process.Start(info)){
            var stdout=p.StandardOutput.ReadToEndAsync();
            var stderr=p.StandardError.ReadToEndAsync();
            if(!p.WaitForExit(timeoutMs)){
                run.TimedOut=true;
                p.StandardInput.Close(); // 看管进程据此结束整组
                if(!p.WaitForExit(10000))Sys.KillTree(p.Id);
            }else run.Exit=p.ExitCode;
            // 留下的后台服务可能还握着管道，不无限等待。
            Task.WaitAll(new Task[]{stdout,stderr},5000);
            if(stdout.IsCompleted)run.Out=stdout.Result;
            if(stderr.IsCompleted)run.Err=stderr.Result;
        }
        return run;
    }
}
