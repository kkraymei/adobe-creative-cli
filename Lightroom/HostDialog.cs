using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

// 宿主弹窗检测，adobe.exe 与 lr.exe 共用。只看窗口状态并截图，从不点击或关闭任何窗口。
// 实测 AE、PR 的“是否保存”与“正在编码”进度窗口结构相同（#32770，主窗口被禁用），文字是自绘的，窗口接口与 UIA 都读不到，
// 只能靠表现区分：等人点击时画面不变且宿主几乎不占 CPU（实测 0.04 核），进度窗口可能好几秒不动，但宿主在忙（导出 5 核以上）。
// 报错附截图，读不到的文字由看图的人或 AI 判断。
internal sealed class HostDialogException:IOException {
    public readonly bool Delivered;public readonly List<object> Dialogs;
    public HostDialogException(string message,bool delivered,List<object> dialogs):base(message){Delivered=delivered;Dialogs=dialogs;}
}
internal sealed class HostDialog {
    // 发送前与只读查询：弹窗持续这么久就报告（短暂出现的加载窗口不算）。写入执行中：画面静止且宿主空闲这么久才算在等人。
    public const int ShortMs=2500,StillMs=30000;
    const int PollMs=500;
    const double BusyCores=0.25;

    sealed class Win{public IntPtr Handle;public int Pid;public string Class,Title;public bool Enabled,Owned;public int Width,Height;}
    readonly string process,name,folder;
    readonly int shortMs,stillMs;
    IntPtr current;long since,quietSince,nextPoll;double cpu;
    readonly Dictionary<string,long> frames=new Dictionary<string,long>(); // 画面 -> 最近一次看到的时间

    // process：进程名（不含 .exe）；name：给人看的名字；folder：截图目录。
    public HostDialog(string process,string name,string folder,int shortMs=ShortMs,int stillMs=StillMs){
        this.process=process;this.name=name;this.folder=folder;this.shortMs=shortMs;this.stillMs=stillMs;
    }

    // 发送前调用。没有弹窗时只枚举一次顶层窗口（不到 1 毫秒）；有弹窗则等它自行消失，持续存在就拒绝发送。
    public void Gate(){
        var clock=Stopwatch.StartNew();
        List<Win> found;
        while((found=Find()).Count>0){
            if(clock.ElapsedMilliseconds>=shortMs)throw Report(found,false);
            Thread.Sleep(100);
        }
    }
    // 等待期间反复调用，自带节流。waitForStill：写入类操作，允许进度窗口存在。
    public void Watch(long nowMs,bool waitForStill,bool delivered){
        var found=Due(nowMs);
        if(found!=null&&(waitForStill?IsStill(found,nowMs):nowMs-since>=shortMs))throw Report(found,delivered);
    }
    // 等待已经超时：此刻有弹窗就说明是它，不再要求静止多久。
    public void AtTimeout(bool delivered){
        var found=Find();
        if(found.Count>0)throw Report(found,delivered);
    }
    List<Win> Due(long nowMs){
        if(nowMs<nextPoll)return null;
        nextPoll=nowMs+PollMs;
        var found=Find();
        if(found.Count==0){current=IntPtr.Zero;return null;}
        if(found[0].Handle!=current){current=found[0].Handle;since=nowMs;Restart(found[0],nowMs);frames.Clear();}
        return found;
    }
    // 没见过的画面说明有进展，重新计时。光标闪烁会在两三种画面间来回，因此只要最近一段时间不超过 4 种就算静止；再多就是循环动画。
    // 截不到图时不下结论。
    bool IsStill(List<Win> found,long nowMs){
        string hash=null;
        using(var image=Capture(found[0]))if(image!=null)using(var data=new MemoryStream()){
            image.Save(data,ImageFormat.Bmp);
            using(var sha=SHA256.Create())hash=Convert.ToBase64String(sha.ComputeHash(data.ToArray()));
        }
        if(hash==null){Restart(found[0],nowMs);return false;}
        if(!frames.ContainsKey(hash))Restart(found[0],nowMs);
        frames[hash]=nowMs;
        if(nowMs-quietSince<stillMs||frames.Values.Count(t=>nowMs-t<stillMs)>4)return false;
        if((Cpu(found[0].Pid)-cpu)/((nowMs-quietSince)/1000.0)<BusyCores)return true;
        Restart(found[0],nowMs);
        return false;
    }
    void Restart(Win w,long nowMs){quietSince=nowMs;cpu=Cpu(w.Pid);}
    static double Cpu(int pid){
        try{using(var p=Process.GetProcessById(pid))return p.TotalProcessorTime.TotalSeconds;}
        catch(ArgumentException){return 0;}catch(InvalidOperationException){return 0;}catch(System.ComponentModel.Win32Exception){return 0;}
    }

    HostDialogException Report(List<Win> found,bool delivered){
        var rows=new List<object>();var words=new List<string>();
        int n=0;
        foreach(var w in found.Take(3)){
            string text;var buttons=Controls(w.Handle,out text);
            string image=null;
            try{
                using(var shot=Capture(w))if(shot!=null){
                    image=Path.Combine(folder,"dialog-"+process.ToLowerInvariant().Replace(' ','-')+(n==0?"":"-"+(n+1))+".png");
                    shot.Save(image,ImageFormat.Png);
                }
            }catch(Exception e){if(!(e is ExternalException||e is IOException||e is UnauthorizedAccessException))throw;image=null;}
            n++;
            rows.Add(new Map{{"title",w.Title},{"text",text},{"buttons",buttons},{"width",w.Width},{"height",w.Height},{"image",image}});
            words.Add((w.Title!=""?"“"+w.Title+"”":"无标题")+(text!=""?"："+text:"")+(buttons.Count>0?"，按钮 "+String.Join(" / ",buttons):"")+(image!=null?"，截图 "+image:""));
        }
        return new HostDialogException(name+" 有弹窗在等待处理（"+String.Join("；",words)+"）。"+
            (delivered?"命令已交给宿主，关闭弹窗后可能继续执行：请先处理弹窗并核对结果，不要直接重发。":"本命令没有执行，处理弹窗后可以重试。"),delivered,rows);
    }

    // 弹窗 = 同一进程里主窗口被禁用、另有可操作的顶层窗口；或进程只剩标准对话框（启动失败、找不到目录等）。
    List<Win> Find(){
        var byPid=new Dictionary<uint,List<Win>>();
        EnumWindows((h,s)=>{
            if(!IsWindowVisible(h))return true;
            Rect r;if(!GetWindowRect(h,out r)||r.right-r.left<=1||r.bottom-r.top<=1)return true;
            uint pid;GetWindowThreadProcessId(h,out pid);
            List<Win> list;if(!byPid.TryGetValue(pid,out list))byPid[pid]=list=new List<Win>();
            list.Add(new Win{Handle=h,Pid=(int)pid,Enabled=IsWindowEnabled(h),Owned=GetWindow(h,4)!=IntPtr.Zero,Width=r.right-r.left,Height=r.bottom-r.top});
            return true;
        },IntPtr.Zero);
        foreach(var pair in byPid){
            var list=pair.Value;
            bool blocked=list.Any(w=>!w.Enabled&&!w.Owned)&&list.Any(w=>w.Enabled);
            foreach(var w in list)w.Class=Text(w.Handle,GetClassNameW);
            if(!blocked&&!list.All(w=>w.Class=="#32770"))continue;
            if(!IsHost((int)pair.Key))continue;
            foreach(var w in list)w.Title=Text(w.Handle,GetWindowTextW).Trim();
            return list.Where(w=>w.Enabled).ToList();
        }
        return new List<Win>();
    }
    bool IsHost(int pid){
        try{using(var p=Process.GetProcessById(pid))return String.Equals(p.ProcessName,process,StringComparison.OrdinalIgnoreCase);}
        catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}
    }
    static List<string> Controls(IntPtr window,out string text){
        var buttons=new List<string>();var lines=new List<string>();
        EnumChildWindows(window,(h,s)=>{
            if(!IsWindowVisible(h))return true;
            string kind=Text(h,GetClassNameW),value=Text(h,GetWindowTextW).Trim();
            if(value=="")return true;
            if(kind=="Button")buttons.Add(value.Replace("&",""));
            else if(kind=="Static")lines.Add(value);
            return true;
        },IntPtr.Zero);
        text=String.Join(" ",lines);
        if(text.Length>500)text=text.Substring(0,500);
        return buttons;
    }
    // PrintWindow 要宿主界面线程配合，界面卡死时会一直不返回；放到后台线程，2 秒取不到就放弃。
    static Bitmap Capture(Win w){
        Bitmap result=null;
        var worker=new Thread(()=>{
            try{
                SetThreadDpiAwarenessContext(new IntPtr(-4)); // 按物理像素取尺寸，高分屏缩放时截图才完整
                Rect r;if(!GetWindowRect(w.Handle,out r)||r.right<=r.left||r.bottom<=r.top)return;
                var image=new Bitmap(r.right-r.left,r.bottom-r.top,PixelFormat.Format32bppRgb);
                bool ok;
                using(var g=Graphics.FromImage(image)){
                    IntPtr dc=g.GetHdc();
                    try{ok=PrintWindow(w.Handle,dc,2);}finally{g.ReleaseHdc(dc);}
                }
                if(ok)Interlocked.Exchange(ref result,image);else image.Dispose();
            }catch(ArgumentException){}catch(ExternalException){}
        }){IsBackground=true};
        worker.Start();
        return worker.Join(2000)?result:null;
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect{public int left,top,right,bottom;}
    delegate bool WindowEnum(IntPtr hwnd,IntPtr state);
    delegate int TextCall(IntPtr hwnd,StringBuilder text,int max);
    static string Text(IntPtr hwnd,TextCall call){var b=new StringBuilder(1024);return call(hwnd,b,b.Capacity)>0?b.ToString():"";}
    [DllImport("user32")] static extern bool EnumWindows(WindowEnum callback,IntPtr state);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent,WindowEnum callback,IntPtr state);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr hwnd,uint relation);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hwnd,StringBuilder text,int max);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr hwnd,StringBuilder text,int max);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
