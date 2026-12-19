using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    const string UxpRecoveryMutexName="Local\\AdobeCLI.UxpRecovery.v1";
    const int UxpRecoveryPollMs=25;

    // 心跳必须新鲜、协议匹配，并且晚于本次检查到的 Photoshop 进程启动时间。
    static bool UxpRecoveryHeartbeatCurrent(DateTime startedUtc){
        return File.GetLastWriteTimeUtc(UxpReadyPath)>=startedUtc && UxpPsReady();
    }

    static Map UxpRecoveryResult(Map result,Stopwatch clock,string reason){
        result["reason"]=reason;
        result["waitedMs"]=clock.ElapsedMilliseconds;
        return result;
    }

    static Map UxpRecover(bool apply,int timeoutMs){
        if(timeoutMs<0)throw new ArgumentOutOfRangeException("timeoutMs","timeoutMs 必须为非负整数。");
        var clock=Stopwatch.StartNew();
        var result=new Map{
            {"ready",false},{"preview",!apply},{"reason",""},
            {"applied",false},{"timedOut",false},
            {"psRunning",false},{"processChanged",false},
            {"running",false},{"pending",false},
            {"timeoutMs",timeoutMs},{"waitedMs",0L}
        };
        Mutex gate=null;
        bool owned=false;
        try{
            try{gate=new Mutex(false,UxpRecoveryMutexName);}
            catch(Exception e){
                if(e is ThreadAbortException)throw;
                result["error"]=e.Message;
                return UxpRecoveryResult(result,clock,"mutex_unavailable");
            }
            try{owned=gate.WaitOne(0,false);}
            catch(AbandonedMutexException){owned=true;}
            catch(Exception e){
                if(e is ThreadAbortException)throw;
                result["error"]=e.Message;
                return UxpRecoveryResult(result,clock,"mutex_unavailable");
            }
            if(!owned){
                result["running"]=File.Exists(UxpRunningPath);
                result["pending"]=File.Exists(UxpRequestPath);
                return UxpRecoveryResult(result,clock,"busy");
            }

            CcApp ps=null;
            foreach(CcApp app in CcApps()){
                if(String.Equals(app.Id,"ps",StringComparison.OrdinalIgnoreCase)){ps=app;break;}
            }
            DateTime? started=ps==null?(DateTime?)null:CcStarted(ps);
            if(!started.HasValue)return UxpRecoveryResult(result,clock,"photoshop_not_running");
            result["psRunning"]=true;

            bool ready=UxpRecoveryHeartbeatCurrent(started.Value);
            bool running=File.Exists(UxpRunningPath),pending=File.Exists(UxpRequestPath);
            result["ready"]=ready;
            result["running"]=running;
            result["pending"]=pending;

            DateTime? now=CcStarted(ps);
            if(!now.HasValue){
                result["psRunning"]=false;
                result["ready"]=false;
                return UxpRecoveryResult(result,clock,"photoshop_exited");
            }
            if(now.Value!=started.Value){
                result["processChanged"]=true;
                result["ready"]=false;
                return UxpRecoveryResult(result,clock,"process_changed");
            }

            if(ready)return UxpRecoveryResult(result,clock,"already_ready");
            if(running)return UxpRecoveryResult(result,clock,"uxp_running");
            if(pending)return UxpRecoveryResult(result,clock,"uxp_pending");
            if(!apply)return UxpRecoveryResult(result,clock,"reload_required");

            long remaining=timeoutMs-clock.ElapsedMilliseconds;
            if(remaining<=0){
                result["timedOut"]=true;
                return UxpRecoveryResult(result,clock,"timeout");
            }

            result["applied"]=true;
            try{LoadLocalUxp((int)remaining);}
            catch(Exception e){
                if(e is ThreadAbortException)throw;
                result["error"]=e.Message;
                if(e is TimeoutException){
                    result["timedOut"]=true;
                    return UxpRecoveryResult(result,clock,"timeout");
                }
                return UxpRecoveryResult(result,clock,"load_failed");
            }

            while(true){
                now=CcStarted(ps);
                if(!now.HasValue){
                    result["psRunning"]=false;
                    result["ready"]=false;
                    return UxpRecoveryResult(result,clock,"photoshop_exited");
                }
                if(now.Value!=started.Value){
                    result["processChanged"]=true;
                    result["ready"]=false;
                    return UxpRecoveryResult(result,clock,"process_changed");
                }
                if(UxpRecoveryHeartbeatCurrent(started.Value)){
                    DateTime? verified=CcStarted(ps);
                    if(!verified.HasValue){
                        result["psRunning"]=false;
                        result["ready"]=false;
                        return UxpRecoveryResult(result,clock,"photoshop_exited");
                    }
                    if(verified.Value!=started.Value){
                        result["processChanged"]=true;
                        result["ready"]=false;
                        return UxpRecoveryResult(result,clock,"process_changed");
                    }
                    result["ready"]=true;
                    return UxpRecoveryResult(result,clock,"recovered");
                }

                remaining=timeoutMs-clock.ElapsedMilliseconds;
                if(remaining<=0){
                    result["timedOut"]=true;
                    return UxpRecoveryResult(result,clock,"timeout");
                }
                Thread.Sleep((int)Math.Min((long)UxpRecoveryPollMs,remaining));
            }
        }finally{
            if(owned){
                try{gate.ReleaseMutex();}
                catch(ApplicationException){}
            }
            if(gate!=null)gate.Dispose();
        }
    }
}
