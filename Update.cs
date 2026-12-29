using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

// 更新逻辑由安装根目录的共享 creative_update.py 提供；这里只负责入口、自动检查条件和运行环境。
partial class Adobe {
    const string UpdateProject="adobe",UpdateScriptName="creative_update.py",UpdateAutoVariable="CREATIVE_UPDATE_ADOBE";
    const string UpdateUsage="adobe update [--check|--rollback|--auto] [--json] [--yes]";
    const string UpdateHelp=@"Adobe CLI "+Version+@" 更新
  adobe update                        默认升级
  adobe update --check                只检查更新
  adobe update --rollback             回滚到上一版本
  adobe update --auto                 静默自动检查，仅在 stderr 显示提醒
  adobe update [--json] [--yes]       使用 JSON 输出或跳过确认
更新脚本 creative_update.py 和说明 UPDATE.md 位于安装根目录，由共享更新器分发。
自动检查只在交互终端中设置 CREATIVE_UPDATE_ADOBE（非 0/false/off/no，推荐 1）后触发。";
    static readonly string[] UpdateAutoCommands={"lr","cc","doctor","uxp","flow","ps","pr","ae","me","br","au","ai","id","acr","pdf","iedt"};

    static bool UpdateAutoConfigured(){
        string value=Environment.GetEnvironmentVariable(UpdateAutoVariable);
        if(String.IsNullOrWhiteSpace(value))return false;
        string text=value.Trim().ToLowerInvariant();
        return text!="0"&&text!="false"&&text!="off"&&text!="no";
    }
    static bool UpdateInteractive(){
        // 与共享脚本的 --auto 一致：stdin 与提醒所在的 stderr 都连接交互终端。
        return Environment.UserInteractive&&!Console.IsInputRedirected&&!Console.IsErrorRedirected;
    }
    static bool UpdateAutoEligible(string[] argv){
        if(argv==null||argv.Length==0||Environment.GetEnvironmentVariable("ADOBE_FLOW_CHILD")=="1")return false;
        if(!UpdateAutoConfigured()||!UpdateInteractive())return false;
        if(Array.IndexOf(UpdateAutoCommands,argv[0])<0)return false;
        if(argv[0]!="doctor"&&argv.Length<2)return false;
        for(int i=1;i<argv.Length;i++){
            string a=argv[i];
            if(a=="--help"||a=="-h"||a=="help"||a=="--version")return false;
        }
        return true;
    }
    // 自动检查是辅助功能：缺少脚本、Python 或执行失败都不改变原命令和退出码。
    static void TryAutoUpdate(string[] argv){
        if(!UpdateAutoEligible(argv))return;
        try{RunCreativeUpdate(new List<string>{"--auto"},true);}catch(Exception){}
    }
    static int UpdateCommand(string[] args){
        if(args.Length==1&&(args[0]=="--help"||args[0]=="-h"||args[0]=="help")){
            Console.WriteLine(UpdateHelp);return 0;
        }
        string mode=null;bool json=false,yes=false;
        foreach(string arg in args){
            if(arg=="--check"||arg=="--rollback"||arg=="--auto"){
                Need(mode==null,UpdateUsage+" 的检查、回滚、自动模式只能选一个。");mode=arg;
            }else if(arg=="--json"){
                Need(!json,UpdateUsage);json=true;
            }else if(arg=="--yes"){
                Need(!yes,UpdateUsage);yes=true;
            }else Need(false,UpdateUsage);
        }
        var child=new List<string>();
        if(mode!=null)child.Add(mode);
        if(json)child.Add("--json");
        if(yes)child.Add("--yes");
        // --auto 无论由启动检查还是显式指定，都只把提醒交给 stderr，stdout 保持安静。
        return RunCreativeUpdate(child,mode=="--auto");
    }
    static bool UpdateFileExists(string path){
        try{return !String.IsNullOrWhiteSpace(path)&&File.Exists(path);}catch(Exception){return false;}
    }
    static bool UpdateWindowsApps(string dir){
        if(Sys.Mac||String.IsNullOrWhiteSpace(dir))return false;
        string normalized=dir.Trim().Trim('"').Replace('/','\\').TrimEnd('\\');
        if(normalized.IndexOf("\\WindowsApps\\",StringComparison.OrdinalIgnoreCase)>=0)return true;
        return Path.GetFileName(normalized).Equals("WindowsApps",StringComparison.OrdinalIgnoreCase);
    }
    static string[] UpdateDirectories(string root,string pattern){
        try{return Directory.Exists(root)?Directory.GetDirectories(root,pattern):new string[0];}catch(Exception){return new string[0];}
    }
    static int UpdateInstallNumber(string path){
        string name=Path.GetFileName(path)??"";int n=0,digits=0;
        foreach(char c in name){
            if(c>='0'&&c<='9'){n=n*10+(c-'0');digits++;}
        }
        return digits==0?-1:n;
    }
    static IEnumerable<string> UpdateKnownPythons(){
        string conda=(Environment.GetEnvironmentVariable("CONDA_PREFIX")??"").Trim().Trim('"'),home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(!String.IsNullOrWhiteSpace(conda)){
            yield return Path.Combine(conda,Sys.Mac?Path.Combine("bin","python3"):"python.exe");
        }
        if(Sys.Mac){
            if(!String.IsNullOrWhiteSpace(home)){
                yield return Path.Combine(home,".conda","envs","adobecli","bin","python3");
                yield return Path.Combine(home,"miniconda3","envs","adobecli","bin","python3");
            }
            yield return "/opt/homebrew/bin/python3";
            yield return "/usr/local/bin/python3";
            yield return "/usr/bin/python3";
            yield break;
        }
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!String.IsNullOrWhiteSpace(home)){
            yield return Path.Combine(home,".conda","envs","adobecli","python.exe");
            string condaRoot=Path.Combine(home,".conda","envs");
            foreach(string dir in UpdateDirectories(condaRoot,"*").OrderByDescending(UpdateInstallNumber)){
                yield return Path.Combine(dir,"python.exe");
            }
        }
        if(!String.IsNullOrWhiteSpace(local)){
            yield return Path.Combine(local,"Programs","Python","Python314","python.exe");
            string installs=Path.Combine(local,"Programs","Python");
            foreach(string dir in UpdateDirectories(installs,"Python*").OrderByDescending(UpdateInstallNumber)){
                yield return Path.Combine(dir,"python.exe");
            }
        }
        foreach(string root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}){
            if(String.IsNullOrWhiteSpace(root))continue;
            foreach(string dir in UpdateDirectories(root,"Python*").OrderByDescending(UpdateInstallNumber)){
                yield return Path.Combine(dir,"python.exe");
            }
        }
    }
    // PATH 中的 python 优先，但 WindowsApps 的商店占位程序不能用，必须跳过并找真实 Python。
    static string FindCreativePython(){
        string path=Environment.GetEnvironmentVariable("PATH")??"";
        string[] names=Sys.Mac?new[]{"python3","python"}:new[]{"python.exe","python3.exe"};
        foreach(string entry in path.Split(Path.PathSeparator)){
            string dir=(entry??"").Trim().Trim('"');
            if(dir.Length==0||UpdateWindowsApps(dir))continue;
            foreach(string name in names){
                string candidate=Path.Combine(dir,name);
                if(UpdateFileExists(candidate))return candidate;
            }
        }
        foreach(string candidate in UpdateKnownPythons())if(UpdateFileExists(candidate))return candidate;
        return null;
    }
    static int RunCreativeUpdate(IList<string> arguments,bool silent){
        string root=ProgramDir(),script=Path.Combine(root,UpdateScriptName);
        if(!File.Exists(script))throw new InvalidOperationException("找不到安装根目录下的 "+UpdateScriptName+"。请确认共享更新脚本与 adobe 程序位于同一目录。");
        string python=FindCreativePython();
        if(python==null)throw new InvalidOperationException("找不到可用的 Python 3。请安装 Python，或设置 CONDA_PREFIX；Windows 的应用商店 python 占位程序不可用。");
        var command=new List<string>{UpdateScriptName,UpdateProject,Version};
        command.AddRange(arguments);
        var info=new ProcessStartInfo(python,String.Join(" ",command.Select(Quote))){
            WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=silent
        };
        if(silent){
            info.RedirectStandardInput=true;info.RedirectStandardOutput=true;info.StandardOutputEncoding=new UTF8Encoding(false);
        }
        Process child;
        try{child=Process.Start(info);}
        catch(Win32Exception e){throw new InvalidOperationException("无法启动 Python："+python,e);}
        catch(InvalidOperationException e){throw new InvalidOperationException("无法启动 Python："+python,e);}
        if(child==null)throw new InvalidOperationException("无法启动 Python："+python);
        using(child){
            if(silent){
                child.StandardInput.Close();
                child.BeginOutputReadLine();
            }
            child.WaitForExit();
            return child.ExitCode;
        }
    }
}
