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
    const int Protocol=2;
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
        guard=new FileStream(Path.Combine(Root,"client.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        fineTimer=timeBeginPeriod(1)==0;
    }
    static Map Unwrap(object result){return result as Map ?? new Map{{"result",result}};}
    // catalog: the plugin refuses to run the action unless this catalog is still open.
    public Map Call(string action,object args,string catalog=null){
        return Unwrap(Send(new Map{{"action",action},{"params",args}},catalog,timeout,action));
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
        var dialog=new HostDialog("Lightroom","Lightroom Classic",Root);
        if(Directory.Exists(Root))dialog.Gate();
        Open();
        var id=Guid.NewGuid().ToString("N");
        request["id"]=id;
        request["session"]=session;
        request["expires"]=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+Math.Min(10,wait);
        if(catalog!=null)request["catalog"]=catalog;
        string pending=Path.Combine(Root,"request"), temp=Path.Combine(Root,id+".tmp"), reply=Path.Combine(Root,id+".result");
        if(File.Exists(pending))throw new IOException("Pending request; check LRCCli plugin.");
        if(Directory.GetFiles(Root,"*.running").Length>0)throw new IOException("Previous operation unfinished. Check Lightroom.");
        var clock=Stopwatch.StartNew();
        File.WriteAllText(temp,Json.Encode(request),new UTF8Encoding(false));
        File.Move(temp,pending);
        bool lightroomChecked=false;
        try {
            while(clock.Elapsed.TotalSeconds<wait){
                if(!lightroomChecked && clock.Elapsed.TotalSeconds>1.5 && File.Exists(pending)){
                    lightroomChecked=true;
                    if(Process.GetProcessesByName("Lightroom").Length==0)throw new IOException("LRCCli plugin is offline");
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
                if(clock.ElapsedMilliseconds>1000&&!File.Exists(reply))dialog.Watch(clock.ElapsedMilliseconds,!File.Exists(pending),!File.Exists(pending));
                if(clock.Elapsed.TotalSeconds>11 && File.Exists(pending))break;
                Thread.Sleep(fineTimer?1:8);
            }
            dialog.AtTimeout(!File.Exists(pending));
            throw new TimeoutException("No reply. Verify current operation in Lightroom before retrying.");
        } finally { if(File.Exists(pending))File.Delete(pending); }
    }
    public void Dispose(){
        if(guard!=null)guard.Dispose();
        if(fineTimer){timeEndPeriod(1);fineTimer=false;}
    }
}
