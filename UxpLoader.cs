using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

partial class Adobe {
    static void LoadLocalUxp(int timeoutMs){
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Uxp","Loader");
        string node=File.ReadAllText(Path.Combine(dir,"node.path")).Trim();
        Need(node.Length>3 && node[1]==':' && node[2]=='\\' &&
             Path.GetFileName(node).Equals("node.exe",StringComparison.OrdinalIgnoreCase) &&
             new DriveInfo(node.Substring(0,3)).DriveType==DriveType.Fixed && File.Exists(node),
             @"请更新 Uxp\Loader\node.path 中的本机 Node.js 路径。");
        var info=new ProcessStartInfo(node,"load.mjs --load"){
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables.Remove("NODE_OPTIONS");
        info.EnvironmentVariables.Remove("NODE_PATH");
        using(var p=Process.Start(info)){
            p.BeginOutputReadLine();
            var error=p.StandardError.ReadToEndAsync();
            if(!p.WaitForExit(timeoutMs)){
                try{p.Kill();}catch(InvalidOperationException){}
                throw new TimeoutException("等待本地 UXP 加载器超时。");
            }
            if(p.ExitCode!=0)throw new InvalidOperationException(error.Wait(300)?error.Result.Trim():"UXP loader failed");
        }
    }

    static int UxpCommand(string[] args){
        const string usage="adobe uxp recover [--apply] [--timeout 0..60000]";
        Need(args.Length>0 && args[0]=="recover",usage);
        bool apply=false,hasTimeout=false;
        int timeout=20000;
        for(int i=1;i<args.Length;i++){
            if(args[i]=="--apply"&&!apply)apply=true;
            else if(args[i]=="--timeout"&&!hasTimeout){
                Need(++i<args.Length && Int32.TryParse(args[i],out timeout) && timeout>=0 && timeout<=60000,usage);
                hasTimeout=true;
            }else throw new ArgumentException(usage);
        }
        var result=UxpRecover(apply,timeout);
        Console.WriteLine(Json.Encode(result));
        return !apply||true.Equals(result["ready"])?0:1;
    }
}
