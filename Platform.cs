using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

// 两个系统做法不同的地方都集中在 Sys：Windows 用本文件，macOS 用 Mac\Platform.cs，成员必须一致。
// 选哪一份由 compile.ps1 决定。共用代码须能用 C# 5 编译。
internal static class Sys {
    public static readonly bool Mac=false; // 不用 const，否则编译器对另一系统的分支报“无法访问的代码”
    public const string Name="Windows";

    // 比较两个路径是否为同一个文件时用它，不要直接用 OrdinalIgnoreCase。
    public static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    public static bool SameFile(string a,string b){return Paths.Equals(a,b);}
    // .NET Framework 的 SHA256.Create() 是托管实现，慢得多。
    public static System.Security.Cryptography.SHA256 NewSha256(){return new System.Security.Cryptography.SHA256Cng();}
    // 系统自己放进文件夹、不是用户照片的文件。
    public static bool Junk(string path){return false;}

    // 改名，目标已存在时失败，绝不覆盖。
    public static void MoveNew(string from,string to){File.Move(from,to);}
    // 文件正被另一个进程占用（区别于磁盘或权限错误）。
    public static bool InUse(IOException e){int code=e.HResult&0xffff;return code==32||code==33;}

    // name 为 Windows 上的进程名。
    public static Process[] Processes(string name){return Process.GetProcessesByName(name);}
    public static bool Running(string name){
        var found=Processes(name);
        foreach(var p in found)p.Dispose();
        return found.Length>0;
    }
    public static void KillTree(int pid){
        try{
            using(var k=Process.Start(new ProcessStartInfo("taskkill.exe","/PID "+pid.ToString(CultureInfo.InvariantCulture)+" /T /F"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                k.WaitForExit(15000);
        }catch(Exception){}
    }

    // 启动宿主。ShellExecute 不让它继承本进程的标准输出，管道不会被它一直占住。返回 0 表示不知道 PID。
    public static int Launch(string app){
        using(var p=Process.Start(new ProcessStartInfo{FileName=app,WorkingDirectory=Path.GetDirectoryName(app),UseShellExecute=true}))return p==null?0:p.Id;
    }
    public static void OpenWith(string app,string quotedFile){
        using(Process.Start(new ProcessStartInfo(app,quotedFile){UseShellExecute=true})){}
    }
    // 后台运行本程序：不继承句柄，窗口隐藏。
    public static Process StartDetached(string exe,string arguments,string cwd){
        return Process.Start(new ProcessStartInfo(exe,arguments){UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=cwd});
    }

    // 应用文件的版本，读不到时为 null。
    public static string AppVersion(string app,bool product){
        if(app==null)return null;
        try{
            var info=FileVersionInfo.GetVersionInfo(app);
            string text=product?info.ProductVersion:info.FileVersion;
            return String.IsNullOrWhiteSpace(text)?null:text.Trim();
        }catch(Exception){return null;}
    }
    // app 为宿主主程序的路径。
    public static string AeRender(string app){return Path.Combine(Path.GetDirectoryName(app),"aerender.exe");}
    public static string MediaEncoderPresets(string app){return Path.Combine(Path.GetDirectoryName(app),"MediaIO","systempresets");}
    // 所有用户共用的 Adobe 组件所在目录，其下有 Adobe\。
    public static string[] SharedFolders(){
        return new[]{Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86)};
    }
    public static bool IsCameraRaw(string file){
        string ext=Path.GetExtension(file).ToLowerInvariant();
        return ext==".8bi"||ext==".8ba"||ext==".dll";
    }
    // 没有设 IEDT_EXE 时改用的程序。Windows 由 IedtAdapter.cs 自己查找，返回 null。
    public static string DefaultIedt(string programDir){return null;}
    // 固定磁盘上名为 name 的本地程序。
    public static bool IsLocalProgram(string path,string name){
        return path.Length>3 && path[1]==':' && path[2]=='\\' &&
             Path.GetFileName(path).Equals(name+".exe",StringComparison.OrdinalIgnoreCase) &&
             new DriveInfo(path.Substring(0,3)).DriveType==DriveType.Fixed && File.Exists(path);
    }

    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    // 阻止空闲睡眠，返回交给 ReleaseAwake 的状态。请求属于当前线程。
    public static uint HoldAwake(){return SetThreadExecutionState(0x80000001);}
    public static void ReleaseAwake(uint state){SetThreadExecutionState(0x80000000|state);}
    // 把休眠精度调到 1 毫秒，成功返回 true。
    public static bool FineTimer(){return timeBeginPeriod(1)==0;}
    public static void EndFineTimer(){timeEndPeriod(1);}

    // 解码成每像素 B、G、R 三字节、逐行无填充。不是图像时抛 ArgumentException。
    public static byte[] DecodeBgr(byte[] encoded,out int width,out int height){
        using(var input=new MemoryStream(encoded))
        using(var bmp=new Bitmap(input)){
            int w=width=bmp.Width,h=height=bmp.Height;
            var pixels=new byte[checked(3*w*h)];
            var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            try{for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,3*w*y,3*w);}
            finally{bmp.UnlockBits(data);}
            return pixels;
        }
    }
    // 完整解码一次，返回 jpeg、png 或 other。
    public static string InspectImage(Stream stream,out int width,out int height){
        using(var image=Image.FromStream(stream,false,true))
        using(var decoded=new Bitmap(image)){
            width=decoded.Width;height=decoded.Height;
            var format=image.RawFormat.Guid;
            return format==ImageFormat.Jpeg.Guid?"jpeg":format==ImageFormat.Png.Guid?"png":"other";
        }
    }
}
