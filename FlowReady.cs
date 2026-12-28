using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    // 按 Advanced.cs 的统一命令目录决定宿主；本函数只执行各 CommandFlow 策略，不再按操作名维护副本。
    static Map FlowDependency(List<string> args,int timeoutMs,bool checkOnly,bool apply,bool recover=false){
        string app=args[0];
        string backend=CcHosts.Contains(app)?"cep":"native";

        var cmd=new List<string>();string prChoice=null;
        for(int i=1;i<args.Count;i++){
            string a=args[i]??"";
            if(app=="ps"&&OptionHit(a,"--backend"))backend=BackendOption(args,ref i);
            else if(app=="pr"&&OptionHit(a,"--backend")){Need(prChoice==null,"Duplicate --backend");prChoice=OptionValue(args,ref i,"--backend");Need(!String.IsNullOrEmpty(prChoice),"--backend requires native, ffmpeg or auto");}
            else cmd.Add(a);
        }

        string op=cmd.Count>0?cmd[0].ToLowerInvariant():"";
        if(op.Length==0||FlowReadyHelp(op))return FlowReadyResult(app,backend,true,false,0,"offline");
        bool execute=apply;
        if(app=="pr")backend=PrBackend(prChoice,op)=="ffmpeg"?"ffmpeg":"cep";

        // UXP 只覆盖 PS 的部分只读操作和 export；其余动作即使预览也不能使用该后端。
        if(app=="ps"&&backend=="uxp"&&!new[]{"status","docs","layers","export"}.Contains(op))
            return FlowReadyResult(app,backend,false,true,0,"unsupported-uxp-action");

        CommandDef def;
        if(!CommandMap.TryGetValue(app+"."+op,out def))return FlowDependencyUnlisted(app,backend,execute,timeoutMs,checkOnly,recover);
        switch(def.Flow){
            case CommandFlow.Offline:
                return FlowReadyResult(app,backend,true,false,0,"offline");
            case CommandFlow.OfflinePreviewAware:
                return FlowReadyResult(app,backend,true,false,0,execute?"offline":"offline-preview");
            case CommandFlow.Host:
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false,recover);
            case CommandFlow.HostOptional:
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,true,recover);
            case CommandFlow.PreviewOrHost:
                if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false,recover);
            case CommandFlow.Installed:
                return FlowReadyInstalled(app,def.Backend??backend,app);
            case CommandFlow.PreviewOrInstalled:
                if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                return FlowReadyInstalled(app,def.Backend??backend,app);
            case CommandFlow.PsBatch:
                if(!execute&&!cmd.Contains("--action"))return FlowReadyResult(app,backend,true,false,0,"offline-batch-preview");
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false,recover);
            case CommandFlow.AcrOpen:
                if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                if(!true.Equals(RawDetect()["installed"]))return FlowReadyResult(app,backend,false,true,0,"acr-not-installed");
                return FlowReadyCep("ps","cep",timeoutMs,checkOnly,false);
            case CommandFlow.IedtTool:
                return FlowReadyIedt(app);
            case CommandFlow.AffinityTool:case CommandFlow.AffinityDoc:
                return FlowReadyAffinity();
            case CommandFlow.LrPreset:
                string sub=cmd.Count>1?(cmd[1]??"").ToLowerInvariant():"";
                if(sub=="list"||sub=="apply"&&(execute||cmd.Contains("--selected")))return FlowReadyInstalled(app,backend,"lr");
                return FlowReadyResult(app,backend,true,false,0,execute?"offline":"offline-preview");
            case CommandFlow.LrSelected:
                if(execute||cmd.Contains("--selected"))return FlowReadyInstalled(app,backend,"lr");
                return FlowReadyResult(app,backend,true,false,0,"offline-preview");
            case CommandFlow.LrCall:
                string name=cmd.Count>1?(cmd[1]??""):"";
                bool readOnly=name.StartsWith("get_",StringComparison.Ordinal)||name.StartsWith("list_",StringComparison.Ordinal)||
                    name=="search_photos"||name=="compare_develop_presets"||name=="summarize_develop_settings"||
                    name=="resolve_photo_ids"||name=="find_duplicate_groups";
                if(readOnly||execute||cmd.Contains("--selected"))return FlowReadyInstalled(app,backend,"lr");
                return FlowReadyResult(app,backend,true,false,0,"offline-preview");
        }
        return FlowReadyResult(app,backend,false,false,0,"unknown-command");
    }

    // 未知操作仍交给子进程报告参数错误；这里保留原有各应用的保守依赖判断。
    static Map FlowDependencyUnlisted(string app,string backend,bool execute,int timeoutMs,bool checkOnly,bool recover){
        switch(app){
            case "ps":case "pr":case "ae":case "me":case "br":
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false,recover);
            case "iedt":return FlowReadyIedt(app);
            case "affinity":return FlowReadyAffinity();
            case "lr":return FlowReadyResult(app,backend,true,false,0,execute?"offline":"offline-preview");
            case "au":case "pdf":case "ai":case "id":case "acr":
                return FlowReadyResult(app,backend,true,false,0,"offline");
        }
        return FlowReadyResult(app,backend,false,false,0,"unknown-app");
    }

    static Map FlowReadyIedt(string app){
        bool installed=File.Exists(IedtExe());
        return FlowReadyResult(app,"cli",installed,true,0,installed?"installed":"not-installed");
    }

    static Map FlowReadyCep(string app,string backend,int timeoutMs,bool checkOnly,bool offlineWhenStopped,bool recover=false){
        CcApp host=FlowReadyFindApp(app);
        if(host==null)return FlowReadyResult(app,backend,false,true,0,"not-installed");
        int limit=timeoutMs<=0?0:Math.Min(timeoutMs,60000);
        var clock=Stopwatch.StartNew();
        if(host.Path==null)return FlowReadyResult(app,backend,false,true,0,"not-installed");
        while(true){
            Map state=CcState(host);
            bool running=true.Equals(state["running"]);
            bool ready=true.Equals(state[backend=="uxp"?"uxpReady":"ready"]);
            if(offlineWhenStopped&&!running)return FlowReadyResult(app,backend,true,false,0,"offline-not-running");
            if(ready)return FlowReadyResult(app,backend,true,true,clock.ElapsedMilliseconds,"ready");
            long left=limit-clock.ElapsedMilliseconds;
            if(checkOnly||left<=0)return FlowReadyResult(app,backend,false,true,clock.ElapsedMilliseconds,
                !running?"not-running":checkOnly?"not-ready":"timeout");
            if(backend=="uxp"&&running&&recover){
                var recovery=UxpRecover(true,(int)left);
                var row=FlowReadyResult(app,backend,true.Equals(recovery["ready"]),true,clock.ElapsedMilliseconds,Field(recovery,"reason"));
                row["recovery"]=recovery;
                return row;
            }
            Thread.Sleep((int)Math.Min(100L,left));
        }
    }

    static Map FlowReadyInstalled(string app,string backend,string ccId){
        var host=FlowReadyFindApp(ccId);
        // macOS 的 PDF 命令不需要 Acrobat。
        bool installed=host!=null&&host.Path!=null||Sys.Mac&&ccId=="pdf";
        return FlowReadyResult(app,backend,installed,true,0,installed?"installed":"not-installed");
    }

    static CcApp FlowReadyFindApp(string id){
        foreach(CcApp app in CcApps())if(app!=null&&String.Equals(app.Id,id,StringComparison.Ordinal))return app;
        return null;
    }

    static bool FlowReadyHelp(string op){
        return op=="--help"||op=="help"||op=="-h";
    }

    static Map FlowReadyResult(string app,string backend,bool ready,bool required,long waitedMs,string reason){
        return new Map{{ "app",app },{ "backend",backend },{ "ready",ready },{ "required",required },{ "waitedMs",waitedMs },{ "reason",reason }};
    }
}
