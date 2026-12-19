using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    // Decide which host (if any) one expanded Flow step needs, then wait at most 60 seconds.
    static Map FlowDependency(List<string> args,int timeoutMs,bool checkOnly,bool apply,bool recover=false){
        string app=args[0];
        string backend=CcHosts.Contains(app)?"cep":"native";

        var cmd=new List<string>();
        for(int i=1;i<args.Count;i++){
            string a=args[i]??"";
            if(app=="ps"&&(a=="--backend"||a.StartsWith("--backend=",StringComparison.Ordinal))){
                string mode;
                if(a=="--backend"){
                    Need(i+1<args.Count,"--backend 需要 cep 或 uxp。");
                    mode=args[++i]??"";
                }else mode=a.Substring("--backend=".Length);
                mode=mode.ToLowerInvariant();
                Need(mode=="cep"||mode=="uxp","--backend 只支持 cep 或 uxp。");
                backend=mode;
            }else cmd.Add(a);
        }

        string op=cmd.Count>0?cmd[0].ToLowerInvariant():"";
        if(op.Length==0||FlowReadyHelp(op))return FlowReadyResult(app,backend,true,false,0,"offline");
        bool execute=apply;

        switch(app){
            case "ps":
                if(backend=="uxp"&&!new[]{"status","docs","layers","export"}.Contains(op))
                    return FlowReadyResult(app,backend,false,true,0,"unsupported-uxp-action");
                if(op=="batch"&&!execute&&!cmd.Contains("--action"))
                    return FlowReadyResult(app,backend,true,false,0,"offline-batch-preview");
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false,recover);

            case "pr":
                if(op=="inspect")return FlowReadyResult(app,backend,true,false,0,"offline");
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false);

            case "ae":
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false);

            case "me":
                if(op=="presets")return FlowReadyResult(app,backend,true,false,0,"offline");
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,false);

            case "br":
                if(op=="scan")return FlowReadyResult(app,backend,true,false,0,"offline");
                if(op=="open"){
                    if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                    return FlowReadyInstalled(app,"native","br");
                }
                // br status answers locally when Bridge is stopped; only a running host needs CEP.
                return FlowReadyCep(app,backend,timeoutMs,checkOnly,op=="status");

            case "au":
                if(op=="formats")return FlowReadyResult(app,backend,true,false,0,"offline");
                if(op=="status")return FlowReadyCep(app,backend,timeoutMs,checkOnly,true);
                if(op=="documents")return FlowReadyCep(app,backend,timeoutMs,checkOnly,false);
                if(op=="open"||op=="save"||op=="save-as"||op=="export"||op=="close"||op=="play"||op=="pause"||op=="stop"){
                    if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                    return FlowReadyCep(app,backend,timeoutMs,checkOnly,false);
                }
                return FlowReadyResult(app,backend,true,false,0,"offline");

            case "pdf":
                if(op=="status")return FlowReadyResult(app,backend,true,false,0,"offline");
                if(op=="info"||op=="extract")return FlowReadyInstalled(app,backend,"pdf");
                if(op=="merge"||op=="split"||op=="delete"||op=="rotate"||op=="reorder"||op=="insert"||op=="replace"||op=="metadata"){
                    if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                    return FlowReadyInstalled(app,backend,"pdf");
                }
                return FlowReadyResult(app,backend,true,false,0,"offline");

            case "lr":
                if(!FlowReadyLr(op,cmd,execute))return FlowReadyResult(app,backend,true,false,0,execute?"offline":"offline-preview");
                return FlowReadyInstalled(app,backend,"lr");

            case "ai":
            case "id":
                if(op=="status"||op=="documents"||op=="docs")return FlowReadyResult(app,backend,true,false,0,"offline");
                if(op=="new"||op=="text"||op=="add-text"||op=="add"||op=="export"||op=="save"){
                    if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                    return FlowReadyInstalled(app,backend,app);
                }
                return FlowReadyResult(app,backend,true,false,0,"offline");

            case "acr":
                if(op=="open"){
                    if(!execute)return FlowReadyResult(app,backend,true,false,0,"offline-preview");
                    if(!true.Equals(RawDetect()["installed"]))return FlowReadyResult(app,backend,false,true,0,"acr-not-installed");
                    return FlowReadyCep("ps","cep",timeoutMs,checkOnly,false);
                }
                return FlowReadyResult(app,backend,true,false,0,"offline");

            case "iedt":
                string tool=Environment.GetEnvironmentVariable("IEDT_EXE")??Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\IEDT\iedt.exe"));
                bool installed=File.Exists(tool);
                return FlowReadyResult(app,"cli",installed,true,0,installed?"installed":"not-installed");
        }
        return FlowReadyResult(app,backend,false,false,0,"unknown-app");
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
        bool installed=host!=null&&host.Path!=null;
        return FlowReadyResult(app,backend,installed,true,0,installed?"installed":"not-installed");
    }

    static bool FlowReadyLr(string op,List<string> cmd,bool execute){
        if(op=="--version"||op=="tools")return false;
        bool selected=cmd.Contains("--selected");
        if(op=="status"||op=="selected"||op=="search"||op=="review")return true;
        if(op=="preset"){
            string sub=cmd.Count>1?(cmd[1]??"").ToLowerInvariant():"";
            if(sub=="list")return true;
            if(sub=="apply")return execute||selected;
            return false;
        }
        if(op=="auto"||op=="develop"||op=="rate"||op=="export")return execute||selected;
        if(op=="call"){
            string name=cmd.Count>1?(cmd[1]??""):"";
            bool readOnly=name.StartsWith("get_",StringComparison.Ordinal)||name.StartsWith("list_",StringComparison.Ordinal)||
                name=="search_photos"||name=="compare_develop_presets"||name=="summarize_develop_settings"||
                name=="resolve_photo_ids"||name=="find_duplicate_groups";
            return readOnly||execute||selected;
        }
        if(op=="workflow")return true;
        return false;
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
