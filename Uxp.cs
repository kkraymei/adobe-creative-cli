using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    const string UxpPluginId="io.github.kkraymei.adobecli.uxp";
    const string UxpPluginFolder=UxpPluginId+"_0.1.0";
    const int ProtocolVersion=1;
    const long UxpHeartbeatMaxAgeMs=6000;
    const long UxpFutureSkewMs=1000;
    const int UxpPollMs=15;

    static string UxpPluginDir {
        get { return Path.Combine(Path.GetDirectoryName(Root),"Adobe","UXP","Plugins","External",UxpPluginFolder); }
    }
    static string UxpReadyPath { get { return Path.Combine(Root,"uxp-ps-ready.json"); } }
    static string UxpRequestPath { get { return Path.Combine(Root,"uxp-ps-request.json"); } }
    static string UxpRunningPath { get { return Path.Combine(Root,"uxp-ps-request.running"); } }
    static string UxpResponseTmpPath { get { return Path.Combine(Root,"uxp-ps-response.tmp"); } }
    static string UxpResponsePath { get { return Path.Combine(Root,"uxp-ps-response.json"); } }

    sealed class UxpHeartbeat {
        internal bool Ready;
        internal long? AgeMs;
        internal string PluginVersion;
        internal object Protocol;
    }

    static bool UxpTryInteger(object raw,out long value){
        value=0;
        if(raw is int){value=(int)raw;return true;}
        if(raw is long){value=(long)raw;return true;}
        if(raw is decimal){
            decimal d=(decimal)raw;
            if(d!=Decimal.Truncate(d)||d<(decimal)Int64.MinValue||d>(decimal)Int64.MaxValue)return false;
            value=Decimal.ToInt64(d);return true;
        }
        if(raw is double){
            double d=(double)raw;
            if(Double.IsNaN(d)||Double.IsInfinity(d)||d!=Math.Truncate(d)||d< -9223372036854775808.0||d>=9223372036854775808.0)return false;
            value=(long)d;return true;
        }
        return false;
    }

    static bool UxpTimestampFresh(long nowMs,long timestampMs){
        decimal age=(decimal)nowMs-(decimal)timestampMs;
        return age>=-(decimal)UxpFutureSkewMs&&age<=(decimal)UxpHeartbeatMaxAgeMs;
    }

    static void UxpConsiderAge(long nowMs,long timestampMs,ref long? oldestAgeMs){
        decimal age=(decimal)nowMs-(decimal)timestampMs;
        if(age<-(decimal)UxpFutureSkewMs)return;
        long ms;
        if(age<=0)ms=0;
        else if(age>Int64.MaxValue)ms=Int64.MaxValue;
        else ms=(long)age;
        if(!oldestAgeMs.HasValue||ms<oldestAgeMs.Value)oldestAgeMs=ms;
    }

    // 心跳读取完全只读；半写、删除竞争或损坏数据都按未就绪处理。
    static UxpHeartbeat UxpReadHeartbeat(){
        var result=new UxpHeartbeat();
        try{
            string path=UxpReadyPath;
            if(!File.Exists(path))return result;
            string raw=File.ReadAllText(path,new UTF8Encoding(false));
            DateTime mtimeUtc=File.GetLastWriteTimeUtc(path);
            Map data;
            try{data=Json.Parse(raw);}
            catch(FormatException){return result;}

            object version;
            if(data.TryGetValue("version",out version))result.PluginVersion=version as string;
            object protocol;
            if(data.TryGetValue("protocol",out protocol)&&
                (protocol is string||protocol is int||protocol is long||protocol is decimal||protocol is double||protocol is bool))result.Protocol=protocol;

            long nowMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long mtimeMs=new DateTimeOffset(mtimeUtc).ToUnixTimeMilliseconds();
            long? heartbeatMs=null;
            long parsedMs;
            if(UxpTryInteger(Json.Get(data,"heartbeatAt"),out parsedMs))heartbeatMs=parsedMs;

            long? ageMs=null;
            UxpConsiderAge(nowMs,mtimeMs,ref ageMs);
            if(heartbeatMs.HasValue)UxpConsiderAge(nowMs,heartbeatMs.Value,ref ageMs);
            result.AgeMs=ageMs;

            long protocolNumber;
            bool schema=String.Equals(Json.Get(data,"id") as string,UxpPluginId,StringComparison.Ordinal)&&
                UxpTryInteger(protocol,out protocolNumber)&&protocolNumber==ProtocolVersion&&
                String.Equals(Json.Get(data,"host") as string,"PS",StringComparison.Ordinal);
            bool fresh=UxpTimestampFresh(nowMs,mtimeMs)||(heartbeatMs.HasValue&&UxpTimestampFresh(nowMs,heartbeatMs.Value));
            result.Ready=schema&&fresh;
            return result;
        }catch(Exception){
            return new UxpHeartbeat();
        }
    }

    static bool UxpPsReady(){
        return UxpReadHeartbeat().Ready;
    }

    static Map UxpHealth(){
        UxpHeartbeat heartbeat=UxpReadHeartbeat();
        var health=new Map();
        health["id"]="uxp";
        health["host"]="PS";
        health["installed"]=File.Exists(Path.Combine(UxpPluginDir,"manifest.json"));
        health["ready"]=heartbeat.Ready;
        health["heartbeatAgeMs"]=heartbeat.AgeMs.HasValue?(object)heartbeat.AgeMs.Value:null;
        health["pluginVersion"]=heartbeat.PluginVersion;
        health["protocol"]=heartbeat.Protocol;
        health["running"]=File.Exists(UxpRunningPath);
        health["pending"]=File.Exists(UxpRequestPath);
        return health;
    }

    // 只有请求仍是本次提交且从未出现 .running 时才允许清理；任何不确定状态都保留。
    static void UxpDeleteOwnPending(string requestPath,string runningPath,string id){
        try{
            if(File.Exists(runningPath)||!File.Exists(requestPath))return;
            Map pending=Json.Parse(File.ReadAllText(requestPath,new UTF8Encoding(false)));
            if(!String.Equals(Json.Get(pending,"id") as string,id,StringComparison.Ordinal))return;
            if(File.Exists(runningPath)||!File.Exists(requestPath))return;
            File.Delete(requestPath);
        }catch(Exception){} // 清理失败不能覆盖原始超时，残留现场留给诊断。
    }

    static Map UxpCall(string action,string value="",string doc="",int width=0,string[] args=null){
        if(!UxpPsReady())throw RetryMark(new ArgumentException("Photoshop UXP 扩展未就绪，请检查 adobe uxp recover。"),true,false,"heartbeat-unavailable");
        if(String.IsNullOrWhiteSpace(action))throw new ArgumentException("Photoshop UXP 请求缺少 action。","action");

        string requestPath=UxpRequestPath,runningPath=UxpRunningPath,responsePath=UxpResponsePath;
        if(File.Exists(runningPath))
            throw RetryMark(new InvalidOperationException("上一条 Photoshop UXP 请求仍在处理中：存在 uxp-ps-request.running。请检查 Photoshop 界面、对话框及该文件，确认没有任务运行后再清理并重试。"),true,false,"host-busy");
        if(File.Exists(requestPath))
            throw RetryMark(new InvalidOperationException("上一条 Photoshop UXP 请求仍在待领取队列中：存在 uxp-ps-request.json。请检查 Photoshop 中的插件状态，确认后再清理并重试。"),true,false,"queue-pending");
        // 此时没有本协议的在途请求；清掉上次遗留的响应，避免把旧结果当成本次结果。
        if(File.Exists(responsePath))File.Delete(responsePath);

        string id=Guid.NewGuid().ToString("N");
        string temp=Path.Combine(Root,"uxp-ps-request."+id+".tmp");
        int claimSeconds=String.Equals(action,"status",StringComparison.Ordinal)?60:20;
        int waitSeconds=claimSeconds+2;
        bool submitted=false,verifiedSuccess=false,claimed=false,unclaimedTimeout=false,staleCleanupFailed=false;
        Stopwatch clock=null;
        try{
            long expires=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+claimSeconds*1000L;
            var request=new {id,action,value,doc,width,path=value,project="",seq="",expires,args};
            var utf8=new UTF8Encoding(false);
            File.WriteAllText(temp,Json.Encode(request),utf8);
            clock=Stopwatch.StartNew();
            try{File.Move(temp,requestPath);}
            catch(IOException e){
                if(File.Exists(runningPath))throw RetryMark(new InvalidOperationException("无法提交 Photoshop UXP 请求：存在 uxp-ps-request.running。请检查 Photoshop 是否仍在处理上一条请求，确认后再清理并重试。",e),true,false,"host-busy");
                if(File.Exists(requestPath))throw RetryMark(new InvalidOperationException("无法提交 Photoshop UXP 请求：uxp-ps-request.json 已被其他请求占用。请检查 Photoshop 插件状态后再重试。",e),true,false,"queue-pending");
                throw;
            }
            submitted=true;

            while(true){
                bool running=File.Exists(runningPath);
                if(running)claimed=true;
                // 请求离开队列也说明已被取走；即便尚未观察到 .running，也按已认领保守处理。
                if(submitted&&!File.Exists(requestPath)&&!running)claimed=true;

                if(File.Exists(responsePath)){
                    string raw=null;
                    bool read=false;
                    try{raw=File.ReadAllText(responsePath,utf8);read=true;}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                    if(read){
                        Map response;
                        try{response=Json.Parse(raw);}
                        catch(FormatException e){throw new IOException("Photoshop UXP 响应不是有效的 JSON 对象，无法核对请求 id。已保留响应与运行现场供诊断。",e);}

                        object responseId=Json.Get(response,"id");
                        if(!(responseId is string)||!String.Equals((string)responseId,id,StringComparison.Ordinal)){
                            // 不属于本次请求的旧包不得当成结果；清掉后继续等本次响应。
                            try{if(File.Exists(responsePath))File.Delete(responsePath);}
                            catch(IOException){staleCleanupFailed=true;}
                            catch(UnauthorizedAccessException){staleCleanupFailed=true;}
                        }else{
                            object okValue;
                            if(!response.TryGetValue("ok",out okValue)||!(okValue is bool))
                                throw new IOException("Photoshop UXP 响应缺少布尔字段 ok。已保留响应与运行现场供诊断。");
                            if(!(bool)okValue){
                                object error=Json.Get(response,"error");
                                string message=error==null?"":Convert.ToString(error,CultureInfo.InvariantCulture);
                                if(String.IsNullOrEmpty(message))message="插件返回 ok=false。";
                                throw RetryMark(new IOException("Photoshop UXP 请求失败："+message),true,true,"host-error");
                            }
                            Map result=Json.Get(response,"result") as Map;
                            if(result==null)throw new IOException("Photoshop UXP 响应成功但缺少对象类型的 result。已保留响应与运行现场供诊断。");
                            verifiedSuccess=true;
                            return result;
                        }
                    }
                }

                if(clock.Elapsed.TotalSeconds>=waitSeconds){
                    if(!claimed){
                        if(File.Exists(runningPath))claimed=true;
                        else if(!File.Exists(requestPath))claimed=true;
                    }
                    string stale=staleCleanupFailed?" 另有一个 id 不匹配的旧响应未能清理，请检查文件占用。":"";
                    if(claimed)
                        throw RetryMark(new TimeoutException("Photoshop UXP 已认领请求但未在 "+waitSeconds+" 秒内完成（action="+action+"）。已保留 uxp-ps-request.running 和可能的响应，请检查 Photoshop 界面或模态对话框；本次不会重试。"+stale),false,true,"delivery-timeout");
                    unclaimedTimeout=true;
                    throw RetryMark(new TimeoutException("Photoshop UXP 未认领请求（action="+action+"，等待 "+waitSeconds+" 秒）。待领取的本次请求已安全清理，可重新提交；请检查 Photoshop UXP 插件是否正在运行。"+stale),true,false,"not-claimed");
                }
                Thread.Sleep(UxpPollMs);
            }
        }finally{
            if(verifiedSuccess){
                try{if(File.Exists(responsePath))File.Delete(responsePath);}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
            if(unclaimedTimeout)UxpDeleteOwnPending(requestPath,runningPath,id);
            try{if(File.Exists(temp))File.Delete(temp);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }
}
