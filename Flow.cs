using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

// adobe flow：按 JSON 计划依次调用 adobe 的现有命令，每一步都是一个独立的 adobe 子进程，沿用各命令自己的校验和锁。
// 预览：每步只做预览；依赖前面写入步骤结果的步骤标为 deferred，不执行。
// 执行：每步先预览，确认是写入再加 --apply；每完成一步就记录状态，中断后可 --resume 跳过已完成的步骤。
partial class Adobe {
    const string FlowUsage="adobe flow 计划.json [--check|--apply] [--wait-ms 0..60000] [--retries 0..10] [--retry-delay-ms 0..5000] [--resume|--restart] [--set 名=值]...";
    const int FlowMaxSteps=50,FlowMaxCommand=30000;
    static readonly string[] FlowApps={"ps","pr","ae","me","br","pdf","lr","au","ai","id","acr","iedt"};
    static readonly Regex FlowRef=new Regex(@"\$\{([A-Za-z_][A-Za-z0-9_-]*)((?:\.[A-Za-z_][A-Za-z0-9_-]*)+)\}");
    static readonly Regex FlowId=new Regex(@"^[A-Za-z_][A-Za-z0-9_-]{0,39}$");

    sealed class FlowStep{public string Id;public List<string> Run;public bool AllowPartial,AllowHuman;}
    sealed class FlowRun{public int Exit;public Map Result;}

    static int Flow(string[] argv){
        string planPath=null;bool apply=false,resume=false,restart=false;
        bool check=false,hasWait=false,hasRetries=false,hasRetryDelay=false;
        int waitMs=20000;
        int retries=HostDefaultRetries,retryDelayMs=HostDefaultRetryDelayMs;
        var sets=new List<KeyValuePair<string,string>>();
        for(int i=0;i<argv.Length;i++){
            string a=argv[i];
            if(a=="--apply")apply=true;
            else if(a=="--check")check=true;
            else if(a=="--wait-ms"){
                Need(!hasWait&&++i<argv.Length&&Int32.TryParse(argv[i],out waitMs)&&waitMs>=0&&waitMs<=60000,FlowUsage);
                hasWait=true;
            }
            else if(a=="--retries"||a.StartsWith("--retries=",StringComparison.Ordinal)){
                string value=null;
                if(a=="--retries"){if(++i<argv.Length)value=argv[i];}else value=a.Substring("--retries=".Length);
                Need(!hasRetries&&value!=null&&Int32.TryParse(value,out retries)&&retries>=0&&retries<=HostMaxRetries,FlowUsage);
                hasRetries=true;
            }
            else if(a=="--retry-delay-ms"||a.StartsWith("--retry-delay-ms=",StringComparison.Ordinal)){
                string value=null;
                if(a=="--retry-delay-ms"){if(++i<argv.Length)value=argv[i];}else value=a.Substring("--retry-delay-ms=".Length);
                Need(!hasRetryDelay&&value!=null&&Int32.TryParse(value,out retryDelayMs)&&retryDelayMs>=0&&retryDelayMs<=HostMaxRetryDelayMs,FlowUsage);
                hasRetryDelay=true;
            }
            else if(a=="--resume")resume=true;
            else if(a=="--restart")restart=true;
            else if(a=="--set"){
                Need(i+1<argv.Length&&argv[i+1].IndexOf('=')>0,"--set 需要 名=值。");
                string kv=argv[++i];int eq=kv.IndexOf('=');
                sets.Add(new KeyValuePair<string,string>(kv.Substring(0,eq),kv.Substring(eq+1)));
            }else{Need(!a.StartsWith("--")&&planPath==null,FlowUsage);planPath=a;}
        }
        Need(planPath!=null,FlowUsage);
        Need(!check||!apply,FlowUsage);
        Need(!(resume&&restart),"--resume 和 --restart 只能选一个。");
        Need(apply||!(resume||restart),"--resume 和 --restart 只用于 --apply。");
        planPath=Path.GetFullPath(planPath);
        Need(File.Exists(planPath),"找不到计划文件 "+planPath);
        string text=File.ReadAllText(planPath).TrimStart('\ufeff');
        Map plan;
        try{plan=Json.Parse(text);}catch(FormatException e){throw new ArgumentException("计划不是有效的 JSON："+e.Message);}

        var vars=new Dictionary<string,string>();
        var rawVars=Json.Get(plan,"vars");
        if(rawVars!=null){
            Need(rawVars is Map,"vars 必须是对象。");
            foreach(var kv in (Map)rawVars){
                Need(FlowId.IsMatch(kv.Key),"变量名无效："+kv.Key);
                Need(kv.Value is string||kv.Value is int||kv.Value is long||kv.Value is decimal||kv.Value is double,"变量 "+kv.Key+" 只能是字符串或数字。");
                vars[kv.Key]=Convert.ToString(kv.Value,CultureInfo.InvariantCulture);
            }
        }
        foreach(var kv in sets){Need(vars.ContainsKey(kv.Key),"计划的 vars 里没有 "+kv.Key+"，--set 只能覆盖已声明的变量。");vars[kv.Key]=kv.Value;}

        var steps=ParseSteps(plan,vars);
        if(!check)FlowGuardInteraction(steps,apply);
        if(check){
            var checks=new List<Map>();
            foreach(var step in steps){
                var args=step.Run.Select(a=>FlowRef.Replace(a,m=>m.Groups[1].Value=="vars"?vars[m.Groups[2].Value.Substring(1)]:m.Value)).ToList();
                Need(!args.Contains("--apply"),"步骤参数展开后不能包含 --apply。");
                var dep=FlowDependency(args,0,true,true);
                dep["id"]=step.Id;
                dep["interaction"]=InteractionName(FlowStepInteraction(step.Run,true,true));
                checks.Add(dep);
            }
            bool ready=checks.All(d=>true.Equals(d["ready"]));
            Console.WriteLine(Json.Encode(new {plan=planPath,check=true,ready,steps=checks}));
            return ready?0:1;
        }
        string hash=Sha(text+"\n"+String.Join("\n",sets.Select(kv=>kv.Key+"="+kv.Value)));
        string dir=Path.Combine(Root,"flows"),statePath=Path.Combine(dir,Sha(planPath.ToLowerInvariant()).Substring(0,24)+".json");
        Map state=null;
        Directory.CreateDirectory(dir);
        if(apply){
            Map old=null;
            if(File.Exists(statePath)){try{old=Json.Parse(File.ReadAllText(statePath));}catch(FormatException){old=null;}}
            bool unfinished=old!=null&&!true.Equals(Json.Get(old,"finished"));
            if(resume){
                Need(unfinished,"没有可续跑的中断记录。");
                Need(Field(old,"hash")==hash,"计划或 --set 已修改，不能续跑，请用 --restart 从头执行。");
                state=old;
            }else{
                if(unfinished&&!restart){
                    var doneIds=Json.Get(old,"steps") is Map?((Map)old["steps"]).Keys.ToArray():new string[0];
                    throw new ArgumentException("上次执行在完成 "+doneIds.Length+" 步后中断（"+String.Join(", ",doneIds)+"）。用 --resume 从断点继续，或 --restart 从头执行。");
                }
                state=new Map{{"plan",planPath},{"hash",hash},{"started",DateTime.Now.ToString("s")},{"finished",false},{"steps",new Map()}};
            }
            SaveFlowState(statePath,state);
        }
        var done=state==null?new Map():(Map)state["steps"];
        var results=new Dictionary<string,Map>();
        var deferred=new HashSet<string>();
        var report=new List<Map>();
        int exit=0;string failed=null;
        foreach(var step in steps){
            if(done.ContainsKey(step.Id)){
                results[step.Id]=Json.Get((Map)done[step.Id],"result") as Map??new Map();
                report.Add(new Map{{"id",step.Id},{"status","resumed"}});
                continue;
            }
            var temp=new List<string>();
            try{
                string pending;List<string> display;List<string> args;
                try{args=ResolveStep(step,vars,results,deferred,temp,out pending,out display);}
                catch(InvalidOperationException e){
                    report.Add(new Map{{"id",step.Id},{"status","failed"},{"run",step.Run},{"error",e.Message}});
                    failed=step.Id;exit=1;break;
                }
                if(pending!=null){
                    deferred.Add(step.Id);
                    report.Add(new Map{{"id",step.Id},{"status","deferred"},{"dependsOn",pending},{"run",display}});
                    continue;
                }
                Need(!args.Contains("--apply"),"步骤参数展开后不能包含 --apply。");
                var dependency=FlowDependencyWithRetry(args,waitMs,false,apply,retries,retryDelayMs);
                if(!true.Equals(dependency["ready"])){
                    failed=step.Id;exit=1;
                    report.Add(new Map{{"id",step.Id},{"status","failed"},{"exit",1},{"run",display},{"dependency",dependency}});
                    break;
                }
                var r=RunChild(args,retries,retryDelayMs);
                bool write=r.Exit==0&&true.Equals(Json.Get(r.Result,"preview"));
                string status=r.Exit!=0?"failed":write?(apply?"applied":"preview"):"done";
                if(write&&apply){
                    var previewDependency=dependency;
                    dependency=FlowDependencyWithRetry(args,waitMs,true,apply,retries,retryDelayMs);
                    dependency["previewCheck"]=previewDependency;
                    if(!true.Equals(dependency["ready"])){
                        failed=step.Id;exit=1;
                        report.Add(new Map{{"id",step.Id},{"status","failed"},{"exit",1},{"run",display},{"dependency",dependency}});
                        break;
                    }
                    r=RunChild(args.Concat(new[]{"--apply"}).ToList(),retries,retryDelayMs);
                    status=r.Exit==0?"applied":r.Exit==3&&step.AllowPartial?"partial":"failed";
                }
                if(write&&!apply){deferred.Add(step.Id);results[step.Id]=Planned(r.Result);}
                else results[step.Id]=r.Result;
                report.Add(new Map{{"id",step.Id},{"status",status},{"exit",r.Exit},{"run",display},{"interaction",InteractionName(FlowStepInteraction(step.Run,apply,true))},{"dependency",dependency},{"result",r.Result}});
                if(status=="failed"){failed=step.Id;exit=r.Exit==0?1:r.Exit;break;}
                if(status=="partial")exit=3;
                if(apply){done[step.Id]=new Map{{"exit",r.Exit},{"result",r.Result}};SaveFlowState(statePath,state);}
            }finally{
                foreach(var f in temp)try{File.Delete(f);}catch(IOException){}
            }
        }
        if(apply&&failed==null){state["finished"]=true;state["ended"]=DateTime.Now.ToString("s");SaveFlowState(statePath,state);}
        var finishedStates=new[]{"done","applied","partial","resumed"};
        Console.WriteLine(Json.Encode(new {
            flow=Json.Get(plan,"name") as string??Path.GetFileNameWithoutExtension(planPath),
            plan=planPath,preview=!apply,
            completed=report.Count(o=>finishedStates.Contains(Field(o,"status"))),total=steps.Count,failed,retries,retryDelayMs,
            deferred=report.Where(o=>Field(o,"status")=="deferred").Select(o=>Field(o,"id")).ToArray(),
            steps=report}));
        return exit;
    }

    // Flow 自己的瞬时重试只发生在宿主就绪检查阶段，此时还没有提交任何写入。
    static Map FlowDependencyWithRetry(List<string> args,int waitMs,bool execute,bool recover,int retries,int delayMs){
        int attempt=0;
        while(true){
            attempt++;
            Map dependency=FlowDependency(args,waitMs,false,execute,recover);
            if(true.Equals(dependency["ready"])){
                if(attempt>1){dependency["attempts"]=attempt;dependency["retried"]=attempt-1;}
                return dependency;
            }
            string reason=Field(dependency,"reason");
            bool transient=reason=="not-ready"||reason=="timeout"||reason=="busy"||reason=="uxp_running"||reason=="uxp_pending"||reason=="load_failed"||reason=="not-running"&&args[0]=="ps";
            dependency["retryable"]=transient;
            if(!transient||attempt>retries){
                if(attempt>1){dependency["attempts"]=attempt;dependency["retried"]=attempt-1;}
                if(transient&&attempt>retries)dependency["retriesExhausted"]=true;
                return dependency;
            }
            HostRetryDelay(delayMs,attempt);
        }
    }

    static List<FlowStep> ParseSteps(Map plan,Dictionary<string,string> vars){
        var raw=Json.Get(plan,"steps") as IList;
        Need(raw!=null&&raw.Count>0,"计划需要非空的 steps 数组。");
        Need(raw.Count<=FlowMaxSteps,"一份计划最多 "+FlowMaxSteps+" 步。");
        var steps=new List<FlowStep>();
        var ids=new HashSet<string>();
        for(int n=0;n<raw.Count;n++){
            var m=raw[n] as Map;
            string where="第 "+(n+1)+" 步";
            Need(m!=null,where+"必须是对象。");
            string id=Json.Get(m,"id") as string??"step"+(n+1);
            Need(FlowId.IsMatch(id)&&id!="vars",where+"的 id 无效："+id);
            Need(ids.Add(id),"步骤 id 重复："+id);
            var run=Json.Get(m,"run") as IList;
            Need(run!=null&&run.Count>0,"步骤 "+id+" 需要 run 数组，例如 [\"ps\",\"status\"]。");
            var args=new List<string>();
            foreach(var x in run){
                Need(x is string||x is int||x is long||x is decimal||x is double,"步骤 "+id+" 的 run 只能包含字符串或数字。");
                args.Add(Convert.ToString(x,CultureInfo.InvariantCulture));
            }
            Need(FlowApps.Contains(args[0]),"步骤 "+id+" 的应用必须是 "+String.Join("、",FlowApps)+" 之一。");
            Need(!args.Contains("--apply"),"步骤 "+id+" 不要写 --apply，由 adobe flow --apply 统一控制。");
            Need(!args.Any(a=>a=="--retries"||a.StartsWith("--retries=",StringComparison.Ordinal)||a=="--retry-delay-ms"||a.StartsWith("--retry-delay-ms=",StringComparison.Ordinal)),"步骤 "+id+" 不要写重试参数，请用 adobe flow --retries 和 --retry-delay-ms 统一控制。");
            Need(!args.Contains("--async"),"步骤 "+id+" 不能使用 --async，Flow 需要每步的结果。");
            Need(!args.Any(a=>a=="-"),"步骤 "+id+" 不能从管道读取，请用 ${步骤.outputs} 引用前一步。");
            foreach(var a in args)foreach(Match r in FlowRef.Matches(a)){
                string target=r.Groups[1].Value,path=r.Groups[2].Value.Substring(1);
                if(target=="vars")Need(path.IndexOf('.')<0&&vars.ContainsKey(path),"步骤 "+id+" 引用了未声明的变量 "+path);
                else Need(steps.Any(s=>s.Id==target),"步骤 "+id+" 只能引用前面的步骤，找不到 "+target);
            }
            var partial=Json.Get(m,"allowPartial");
            Need(partial==null||partial is bool,"步骤 "+id+" 的 allowPartial 必须是 true 或 false。");
            var human=Json.Get(m,"allowHuman");
            Need(human==null||human is bool,"步骤 "+id+" 的 allowHuman 必须是 true 或 false。");
            // 需要人处理对话框的命令默认不进入无人值守的计划。
            Need(true.Equals(human)||FlowStepInteraction(args,true,false)<Interaction.Human,
                "步骤 "+id+" 的命令可能出现需要人处理的对话框（human）。确认有人值守时在该步写 \"allowHuman\": true。");
            steps.Add(new FlowStep{Id=id,Run=args,AllowPartial=true.Equals(partial),AllowHuman=true.Equals(human)});
        }
        return steps;
    }

    static Interaction FlowStepInteraction(List<string> run,bool apply,bool dynamic){
        var rest=new List<string>();
        for(int i=1;i<run.Count;i++){
            if(run[i]=="--backend"){i++;continue;}
            if(run[i].StartsWith("--backend=",StringComparison.Ordinal))continue;
            rest.Add(run[i]);
        }
        return CommandInteraction(run[0],rest,apply,dynamic);
    }
    // 执行前一次性核对交互上限，避免前面的步骤已写入、后面的步骤才被拒绝。
    static void FlowGuardInteraction(List<FlowStep> steps,bool apply){
        var max=MaxInteraction();
        if(!max.HasValue)return;
        var over=steps.Select(s=>new{s.Id,Level=FlowStepInteraction(s.Run,apply,true)}).Where(x=>x.Level>max.Value).ToList();
        if(over.Count==0)return;
        var worst=over.Max(x=>x.Level);
        throw InteractionError("计划步骤 "+String.Join("、",over.Select(x=>x.Id+"（"+InteractionName(x.Level)+"）")),worst,max.Value);
    }

    // 解析 ${步骤.字段}。整段引用到数组时展开为多个参数；紧跟 --files 时写成临时清单文件。
    // 引用到预览中尚未执行的写入步骤时，pending 给出它的 id，只返回用于展示的参数。
    static List<string> ResolveStep(FlowStep step,Dictionary<string,string> vars,Dictionary<string,Map> results,HashSet<string> deferred,List<string> temp,out string pending,out List<string> display){
        pending=null;display=new List<string>();
        var args=new List<string>();
        for(int i=0;i<step.Run.Count;i++){
            string a=step.Run[i];
            var whole=FlowRef.Match(a);
            if(whole.Success&&whole.Length==a.Length){
                bool wait;object v=Lookup(whole,vars,results,deferred,out wait);
                if(wait&&pending==null)pending=whole.Groups[1].Value;
                var list=v as IList;
                if(list!=null){
                    var items=list.Cast<object>().Select(x=>{
                        if(!(x is string||x is int||x is long||x is decimal||x is double))throw new InvalidOperationException(a+" 里含有对象，不能当作参数。");
                        return Convert.ToString(x,CultureInfo.InvariantCulture);
                    }).ToList();
                    string label="<"+a.Substring(2,a.Length-3)+"："+items.Count+" 项>";
                    if(i>0&&step.Run[i-1]=="--files"){
                        display.Add(label);
                        if(!wait){
                            if(items.Count==0)throw new InvalidOperationException(a+" 是空列表。");
                            string file=Path.Combine(Root,"flows","list-"+Guid.NewGuid().ToString("N")+".txt");
                            File.WriteAllLines(file,items,new UTF8Encoding(false));temp.Add(file);args.Add(file);
                        }
                    }else{
                        display.AddRange(wait?new List<string>{label}:items);
                        args.AddRange(items);
                    }
                    continue;
                }
                string s=v==null?a:Convert.ToString(v,CultureInfo.InvariantCulture);
                args.Add(s);display.Add(s);
                continue;
            }
            string waitFor=null;
            string replaced=FlowRef.Replace(a,mt=>{
                bool wait;object v=Lookup(mt,vars,results,deferred,out wait);
                if(wait){if(waitFor==null)waitFor=mt.Groups[1].Value;if(v==null)return mt.Value;}
                if(v is IList||v is Map)throw new InvalidOperationException(mt.Value+" 是列表或对象，只能单独作为一个参数使用。");
                return Convert.ToString(v,CultureInfo.InvariantCulture);
            });
            if(waitFor!=null&&pending==null)pending=waitFor;
            args.Add(replaced);display.Add(replaced);
        }
        if(pending==null&&args.Sum(x=>x.Length+3)>FlowMaxCommand)
            throw new InvalidOperationException("参数太长，请改用 --files ${步骤.outputs}。");
        return args;
    }

    static object Lookup(Match m,Dictionary<string,string> vars,Dictionary<string,Map> results,HashSet<string> deferred,out bool wait){
        string target=m.Groups[1].Value;
        var path=m.Groups[2].Value.Substring(1).Split('.');
        wait=deferred.Contains(target);
        if(target=="vars")return vars[path[0]];
        object cur=results.ContainsKey(target)?results[target]:null;
        foreach(var p in path){
            var map=cur as Map;
            if(map==null||!map.ContainsKey(p)){
                if(wait)return null;
                throw new InvalidOperationException("步骤 "+target+" 的结果里没有 "+String.Join(".",path)+"。");
            }
            cur=map[p];
        }
        return cur;
    }

    // 预览结果里给出计划写出的文件：ps batch 的 files[].output。用于在预览中展示后续步骤的参数。
    static Map Planned(Map preview){
        var m=new Map(preview);
        if(!m.ContainsKey("outputs")){
            var files=Json.Get(m,"files") as IList;
            if(files!=null){
                var outs=files.Cast<object>().Select(f=>f as Map).Where(f=>f!=null&&Field(f,"output")!="").Select(f=>(object)Field(f,"output")).ToList();
                if(outs.Count>0)m["outputs"]=outs;
            }
        }
        return m;
    }

    static FlowRun RunChild(List<string> args,int retries,int retryDelayMs){
        string self=Process.GetCurrentProcess().MainModule.FileName;
        var child=new List<string>(args);
        if(args[0]!="lr"){
            child.Add("--retries");child.Add(retries.ToString(CultureInfo.InvariantCulture));
            child.Add("--retry-delay-ms");child.Add(retryDelayMs.ToString(CultureInfo.InvariantCulture));
        }
        var psi=new ProcessStartInfo(self,String.Join(" ",child.Select(Quote))){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)};
        psi.EnvironmentVariables["ADOBE_FLOW_CHILD"]="1";
        // lr 与 iedt 只对交互调用方放行直接 --apply。Flow 子进程的 stdin 是管道；
        // 由人在终端启动的 Flow 把这一点传给子进程，AI 或脚本启动的 Flow 仍须走已批准的计划。
        if(!Console.IsInputRedirected){psi.EnvironmentVariables["LR_DIRECT_APPLY"]="1";psi.EnvironmentVariables["IEDT_DIRECT_APPLY"]="1";}
        using(var p=new Process{StartInfo=psi})
        using(var outEnd=new System.Threading.ManualResetEvent(false))
        using(var errEnd=new System.Threading.ManualResetEvent(false)){
            // 不以管道关闭为结束条件：子进程启动的其他程序若继承了管道，会一直占着它。
            // 子进程退出后最多再等 3 秒收尾输出。
            var outBuf=new StringBuilder();var errBuf=new StringBuilder();
            p.OutputDataReceived+=(s,ev)=>{if(ev.Data==null)outEnd.Set();else lock(outBuf)outBuf.AppendLine(ev.Data);};
            p.ErrorDataReceived+=(s,ev)=>{if(ev.Data==null)errEnd.Set();else lock(errBuf)errBuf.AppendLine(ev.Data);};
            p.Start();
            p.StandardInput.Close();
            p.BeginOutputReadLine();p.BeginErrorReadLine();
            p.WaitForExit(Int32.MaxValue);
            var grace=Stopwatch.StartNew();
            outEnd.WaitOne(3000);errEnd.WaitOne(Math.Max(0,3000-(int)grace.ElapsedMilliseconds));
            string output;lock(outBuf)output=outBuf.ToString().Trim();
            string errText;lock(errBuf)errText=errBuf.ToString();
            Map result=null;
            if(output.StartsWith("{"))try{result=Json.Parse(output);}catch(FormatException){}
            if(result==null)result=output.Length>0?new Map{{"text",output}}:new Map();
            string e=errText.Trim();
            if(p.ExitCode!=0&&e.Length>0&&!result.ContainsKey("error")){
                Map em=null;
                if(e.StartsWith("{"))try{em=Json.Parse(e);}catch(FormatException){}
                result["error"]=em!=null&&em.ContainsKey("error")?em["error"]:e;
                if(em!=null)foreach(var kv in em)if(kv.Key!="error"&&!result.ContainsKey(kv.Key))result[kv.Key]=kv.Value;
            }
            return new FlowRun{Exit=p.ExitCode,Result=result};
        }
    }

    static void SaveFlowState(string path,Map state){
        string tmp=path+".tmp";
        File.WriteAllText(tmp,Json.Encode(state),new UTF8Encoding(false));
        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
    }

    static string Sha(string s){
        using(var sha=SHA256.Create())return String.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(s)).Select(b=>b.ToString("x2")));
    }
}
