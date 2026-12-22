using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// 在同一窗口站的私有桌面上运行子进程：它和它的窗口都不会出现在用户桌面，也抢不到键盘焦点。
// 子进程放进 kill-on-close 作业：CLI 自己被强杀时，不会留下看不见的宿主继续占用资源。
partial class Adobe {
    const string PrivateDesktopName="AdobeCLI-Render";
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct PdStartup{public int cb;public string reserved,desktop,title;public int x,y,xSize,ySize,xChars,yChars,fill,flags;public short show,reserved2;public IntPtr reserved3,stdIn,stdOut,stdErr;}
    [StructLayout(LayoutKind.Sequential)] struct PdProcess{public IntPtr process,thread;public int pid,tid;}
    [StructLayout(LayoutKind.Sequential)] struct PdSecurity{public int length;public IntPtr descriptor;public bool inherit;}
    [StructLayout(LayoutKind.Sequential)] struct PdBasicLimit{public long perProcessTime,perJobTime;public int flags;public UIntPtr minWs,maxWs;public int activeLimit;public UIntPtr affinity;public int priority,schedulingClass;}
    [StructLayout(LayoutKind.Sequential)] struct PdLimit{public PdBasicLimit basic;public ulong a,b,c,d,e,f;public UIntPtr processMemory,jobMemory,peakProcess,peakJob;}
    delegate bool PdWindow(IntPtr hwnd,IntPtr state);

    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktopW(string name,IntPtr device,IntPtr mode,int flags,uint access,IntPtr sa);
    [DllImport("user32")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32")] static extern bool EnumDesktopWindows(IntPtr desktop,PdWindow callback,IntPtr state);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hwnd,StringBuilder text,int max);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateJobObjectW(IntPtr sa,string name);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int kind,ref PdLimit info,int length);
    [DllImport("kernel32",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32",SetLastError=true)] static extern bool CreatePipe(out IntPtr read,out IntPtr write,ref PdSecurity sa,int size);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetHandleInformation(IntPtr handle,int mask,int flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcessW(string app,StringBuilder command,IntPtr pa,IntPtr ta,bool inherit,int flags,IntPtr env,string dir,ref PdStartup si,out PdProcess pi);
    [DllImport("kernel32")] static extern int ResumeThread(IntPtr thread);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr process,int code);
    [DllImport("kernel32")] static extern int WaitForSingleObject(IntPtr handle,int ms);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr handle,out int code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    sealed class PrivateRun {
        public int Exit;public bool TimedOut;public string Out="",Err="";
        public List<string> Windows=new List<string>(); // 超时时私有桌面上可见窗口的标题：用户看不到那些对话框，只能由这里报告。
    }
    static Exception PdError(string what){return new IOException(what+"："+new Win32Exception(Marshal.GetLastWin32Error()).Message);}
    static void PdLimitJob(IntPtr job,int flags){
        var info=new PdLimit();info.basic.flags=flags;
        if(!SetInformationJobObject(job,9,ref info,Marshal.SizeOf(typeof(PdLimit))))throw PdError("无法设置渲染进程作业");
    }
    static Task<string> PdRead(ref IntPtr read){
        var reader=new StreamReader(new FileStream(new SafeFileHandle(read,true),FileAccess.Read,4096,false),new UTF8Encoding(false));
        read=IntPtr.Zero;
        return Task.Factory.StartNew(()=>{
            var text=new StringBuilder();string line;
            try{using(reader)while((line=reader.ReadLine())!=null)lock(text)text.AppendLine(line);}catch(IOException){}
            return text.ToString();
        },TaskCreationOptions.LongRunning);
    }

    static PrivateRun RunOnPrivateDesktop(string exe,string arguments,string cwd,int timeoutMs){
        var run=new PrivateRun();
        IntPtr desktop=CreateDesktopW(PrivateDesktopName,IntPtr.Zero,IntPtr.Zero,0,0x10000000,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw PdError("无法创建私有桌面");
        IntPtr job=IntPtr.Zero,inRead=IntPtr.Zero,inWrite=IntPtr.Zero,outRead=IntPtr.Zero,outWrite=IntPtr.Zero,errRead=IntPtr.Zero,errWrite=IntPtr.Zero;
        var pi=new PdProcess();
        try{
            job=CreateJobObjectW(IntPtr.Zero,null);
            if(job==IntPtr.Zero)throw PdError("无法创建渲染进程作业");
            PdLimitJob(job,0x2000); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            var sa=new PdSecurity{length=Marshal.SizeOf(typeof(PdSecurity)),inherit=true};
            if(!CreatePipe(out inRead,out inWrite,ref sa,0)||!CreatePipe(out outRead,out outWrite,ref sa,0)||!CreatePipe(out errRead,out errWrite,ref sa,0))throw PdError("无法创建管道");
            foreach(var h in new[]{inWrite,outRead,errRead})SetHandleInformation(h,1,0); // 只让子进程继承它自己那一端
            var si=new PdStartup{cb=Marshal.SizeOf(typeof(PdStartup)),desktop="WinSta0\\"+PrivateDesktopName,flags=0x100,stdIn=inRead,stdOut=outWrite,stdErr=errWrite};
            // CREATE_SUSPENDED | CREATE_NO_WINDOW：先入作业再运行，子进程派生的宿主也在作业里。
            if(!CreateProcessW(exe,new StringBuilder(Quote(exe)+" "+arguments),IntPtr.Zero,IntPtr.Zero,true,0x4|0x08000000,IntPtr.Zero,cwd,ref si,out pi))throw PdError("无法启动 "+exe);
            if(!AssignProcessToJobObject(job,pi.process)){var e=PdError("无法把渲染进程放入作业");TerminateProcess(pi.process,1);throw e;}
            ResumeThread(pi.thread);
            CloseHandle(inRead);inRead=IntPtr.Zero;CloseHandle(inWrite);inWrite=IntPtr.Zero;
            CloseHandle(outWrite);outWrite=IntPtr.Zero;CloseHandle(errWrite);errWrite=IntPtr.Zero;
            var stdout=PdRead(ref outRead);var stderr=PdRead(ref errRead);
            if(WaitForSingleObject(pi.process,timeoutMs)!=0){
                run.TimedOut=true;
                EnumDesktopWindows(desktop,(h,s)=>{
                    var title=new StringBuilder(200);
                    if(IsWindowVisible(h)&&GetWindowTextW(h,title,title.Capacity)>0&&run.Windows.Count<5)run.Windows.Add(title.ToString());
                    return true;
                },IntPtr.Zero);
                AeRenderKillTree(pi.pid);
                WaitForSingleObject(pi.process,30000);
            }else{
                GetExitCodeProcess(pi.process,out run.Exit);
                // 正常结束后解除连带终止：Adobe 的后台服务（如 dynamiclinkmanager）可能由它拉起并已被别的软件共用。
                PdLimitJob(job,0);
            }
            // 留下的后台服务可能还握着管道，不无限等待。
            Task.WaitAll(new Task[]{stdout,stderr},5000);
            if(stdout.IsCompleted)run.Out=stdout.Result;
            if(stderr.IsCompleted)run.Err=stderr.Result;
            return run;
        }finally{
            foreach(var h in new[]{inRead,inWrite,outRead,outWrite,errRead,errWrite,pi.thread,pi.process,job})if(h!=IntPtr.Zero)CloseHandle(h);
            CloseDesktop(desktop);
        }
    }
}
