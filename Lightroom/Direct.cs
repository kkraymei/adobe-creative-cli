using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Collections;
using System.Runtime.InteropServices;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal sealed class Bridge:IDisposable {
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".config","lrccli");
    const string HostProcess="Lightroom";
    const int Protocol=2,HostCheckMs=5000;
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    readonly int timeout;
    FileStream guard;
    string session;
    bool fineTimer;
    public Bridge(int seconds){timeout=seconds;}
    public int Seconds{get{return timeout;}}
    // Checked once per command: worker protocol, exclusive client lock, 1 ms sleep resolution.
    // Whether Lightroom runs is only checked when a request is not picked up (it costs ~20 ms).
    void Open(){
        if(guard!=null)return;
        string info=Path.Combine(Root,"worker.json"), sessionFile=Path.Combine(Root,"session");
        if(!File.Exists(sessionFile))throw new IOException("LRCCli plugin is offline");
        Map worker=File.Exists(info)?Json.Parse(File.ReadAllText(info)):null;
        var current=File.ReadAllText(sessionFile).Trim();
        if(worker==null || !current.Equals(Json.Get(worker,"session")) || !Equals(Protocol,Json.Get(worker,"protocol")))
            throw new IOException("LRCCli 插件版本过旧或未重载，请在增效工具管理器中重新载入 LRCCli 2。");
        session=current;
        try{guard=new FileStream(Path.Combine(Root,"client.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new HostBusyException("另一个 lr 命令仍在执行，本命令没有发送。请等它结束后再试。");}
        fineTimer=timeBeginPeriod(1)==0;
    }
    static Map Unwrap(object result){return result as Map ?? new Map{{"result",result}};}
    // catalog: the plugin refuses to run the action unless this catalog is still open.
    // wait: seconds for this call only; 0 uses the command's timeout.
    public Map Call(string action,object args,string catalog=null,int wait=0){
        return Unwrap(Send(new Map{{"action",action},{"params",args}},catalog,wait>0?wait:timeout,action));
    }
    // Runs steps inside one plugin request. Each entry is {result} or {error}; steps not started are absent.
    public IList Batch(IList steps,bool keepGoing,int budgetSeconds,string catalog,int waitSeconds){
        var request=new Map{{"action","lrccli.batch"},{"steps",steps},{"keep_going",keepGoing}};
        if(budgetSeconds>0)request["budget"]=budgetSeconds;
        var reply=Send(request,catalog,waitSeconds,"batch") as Map;
        return Json.Get(reply,"results") as IList ?? new object[0];
    }
    object Send(Map request,string catalog,int wait,string label){
        // Pin the first request too, before the CLI has discovered a catalog.
        string expected=Environment.GetEnvironmentVariable("LRCLI_EXPECT_CATALOG");
        if(!String.IsNullOrEmpty(expected)){
            if(catalog!=null && !String.Equals(expected,catalog,StringComparison.Ordinal))
                throw new IOException("LRCLI_EXPECT_CATALOG 与当前目录不符。");
            catalog=expected;
        }
        // LrC 有弹窗时增效工具不响应（启动时找不到目录也属于这种情况，此时插件还没加载），先报告弹窗。
        var dialog=new HostDialog(HostProcess,"Lightroom Classic",Root);
        if(Directory.Exists(Root))dialog.Gate();
        Open();
        var id=Guid.NewGuid().ToString("N");
        request["id"]=id;
        request["session"]=session;
        request["expires"]=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+Math.Min(10,wait);
        if(catalog!=null)request["catalog"]=catalog;
        string pending=Path.Combine(Root,"request"), temp=Path.Combine(Root,id+".tmp"), reply=Path.Combine(Root,id+".result");
        if(File.Exists(pending))throw new IOException("Pending request; check LRCCli plugin.");
        if(Directory.GetFiles(Root,"*.running").Length>0)throw new HostBusyException("Lightroom 仍在处理上一个请求，本命令没有发送。请等它完成后再试；若 Lightroom 已崩溃或重启过，按 Lightroom\\HANDOFF.md“故障与回退”处理残留的 *.running。");
        var clock=Stopwatch.StartNew();
        File.WriteAllText(temp,Json.Encode(request),new UTF8Encoding(false));
        File.Move(temp,pending);
        bool lightroomChecked=false;long hostCheck=HostCheckMs;
        try {
            while(clock.Elapsed.TotalSeconds<wait){
                if(!lightroomChecked && clock.Elapsed.TotalSeconds>1.5 && File.Exists(pending)){
                    lightroomChecked=true;
                    if(Process.GetProcessesByName(HostProcess).Length==0)throw new NoReplyException("LRCCli plugin is offline",!Withdraw(pending,temp));
                }
                if(File.Exists(reply) && !File.Exists(Path.Combine(Root,id+".running"))){
                    var line=File.ReadAllText(reply);
                    File.Delete(reply);
                    var msg=Json.Parse(line);
                    if(!id.Equals(Json.Get(msg,"id"))) throw new IOException("Reply mismatch");
                    if(msg.ContainsKey("error")){
                        if("Catalog changed".Equals(msg["error"]))throw new IOException("目录已切换，本批未执行。");
                        throw new IOException(label+" — "+msg["error"]);
                    }
                    return Json.Get(msg,"result");
                }
                // A long wait must not outlive Lightroom: once it has exited, no reply will come.
                if(clock.ElapsedMilliseconds>hostCheck && !File.Exists(pending)){
                    hostCheck=clock.ElapsedMilliseconds+HostCheckMs;
                    if(Process.GetProcessesByName(HostProcess).Length==0 && !File.Exists(reply))
                        throw new NoReplyException("Lightroom 在执行期间退出了，结果未知。",true);
                }
                if(clock.ElapsedMilliseconds>1000&&!File.Exists(reply))dialog.Watch(clock.ElapsedMilliseconds,!File.Exists(pending),!File.Exists(pending));
                if(clock.Elapsed.TotalSeconds>11 && File.Exists(pending))break;
                Thread.Sleep(fineTimer?1:8);
            }
            bool delivered=!Withdraw(pending,temp);
            dialog.AtTimeout(delivered);
            throw new NoReplyException(delivered?"No reply. Verify current operation in Lightroom before retrying."
                :"Lightroom 没有接收请求，本命令没有执行。",delivered);
        } finally { if(File.Exists(pending))File.Delete(pending); }
    }
    // Takes back a request the plugin has not claimed. The plugin claims by renaming the same file, so only one side wins.
    static bool Withdraw(string pending,string temp){
        try{File.Move(pending,temp);}catch(IOException){return false;}
        File.Delete(temp);
        return true;
    }
    public void Dispose(){
        if(guard!=null)guard.Dispose();
        if(fineTimer){timeEndPeriod(1);fineTimer=false;}
    }
}
