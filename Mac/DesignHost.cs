using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// macOS 上与 Illustrator、InDesign 的连接：经系统自带的 osascript 发送 AppleScript，由宿主执行同一段 ExtendScript。
// 命令写法来自公开资料，尚未对照真实软件核实。成员与根目录 DesignHost.cs 一致。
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
        string path=DesignAppPath(app),installed=path==null?null:Sys.Bundle(path)??path,running=null;
        bool any=false;
        // 多个年份并存时连接正在运行的那一个，否则 AppleScript 会另外启动最新版。
        foreach(var p in Sys.Processes(app=="ai"?"Illustrator":"InDesign"))using(p){
            any=true;
            string bundle=null;
            try{bundle=Sys.Bundle(p.MainModule?.FileName??"");}
            catch(Exception e)when(e is InvalidOperationException||e is System.ComponentModel.Win32Exception){}
            if(bundle!=null&&(running==null||Sys.SameFile(bundle,installed)))running=bundle;
        }
        if(!any&&!launch)return null;
        string target=running??installed;
        if(target==null)throw new InvalidOperationException("找不到 "+DesignProduct(app)+"。");
        return new DesignConnection{App=app,Target=target,Launch=launch};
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
        // 脚本经标准输入传递：文本可能很长，也不会出现在进程列表里。
        var info=new ProcessStartInfo(Osascript,"-"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)};
        using(var p=Process.Start(info)){
            var stdout=p.StandardOutput.ReadToEndAsync();
            var stderr=p.StandardError.ReadToEndAsync();
            try{p.StandardInput.Write(DesignAppleScript(connection,script));p.StandardInput.Close();}catch(IOException){} // 提前退出时看它的错误输出
            p.WaitForExit();
            text=stdout.Result.TrimEnd('\n');error=stderr.Result.Trim();exit=p.ExitCode;
        }
        if(exit==0){
            if(text==""||text=="missing value")throw new InvalidOperationException(product+" 执行了脚本，但没有返回结果。操作可能已经生效，请先检查文档。");
            return text;
        }
        var code=Regex.Match(error,@"\((-\d+)\)$");
        switch(code.Success?code.Groups[1].Value:""){
            case "-1743":case "-1744":
                throw new InvalidOperationException("没有控制 "+product+" 的权限。请在 系统设置 → 隐私与安全性 → 自动化 中，允许运行本命令的程序控制它，然后重试。");
            case "-600":case "-609":
                throw new InvalidOperationException(product+" 没有运行，或在操作途中退出了。");
            case "-1712":
                throw new InvalidOperationException(product+" 在 "+DesignTimeoutSeconds/60+" 分钟内没有回应。操作可能仍在进行，请先检查软件，不要直接重试。");
        }
        throw new InvalidOperationException(product+" AppleScript 调用失败："+error);
    }
}
