using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// macOS 上的 Sys，成员与根目录 Platform.cs 一致。只调用系统框架，没有第三方依赖。
internal static class Sys {
    public static readonly bool Mac=true;
    public const string Name="macOS";

    // Mac 的磁盘默认不区分大小写，也把同一个字的两种 Unicode 写法（é 一个或两个码位）当成同一个文件名；
    // 访达、终端和 Adobe 软件给出的写法并不一致。
    sealed class PathComparer:StringComparer {
        static string Key(string s){try{return s?.Normalize(NormalizationForm.FormC);}catch(ArgumentException){return s;}}
        public override int Compare(string a,string b){return OrdinalIgnoreCase.Compare(Key(a),Key(b));}
        public override bool Equals(string a,string b){return OrdinalIgnoreCase.Equals(Key(a),Key(b));}
        public override int GetHashCode(string s){return OrdinalIgnoreCase.GetHashCode(Key(s));}
    }
    public static readonly StringComparer Paths=new PathComparer();
    public static bool SameFile(string a,string b){return Paths.Equals(a,b)||a!=null&&b!=null&&Paths.Equals(RealPath(a),RealPath(b));}
    // 这里的 Create() 已是系统实现；SHA256Cng 只有 Windows 有。
    public static System.Security.Cryptography.SHA256 NewSha256(){return System.Security.Cryptography.SHA256.Create();}
    // exFAT 存储卡和网络盘上，Mac 会给每个文件配一个同扩展名的 ._ 附属文件，它不是照片。
    public static bool Junk(string path){return Path.GetFileName(path).StartsWith("._",StringComparison.Ordinal);}

    [DllImport("libc",SetLastError=true)] static extern int renamex_np([MarshalAs(UnmanagedType.LPUTF8Str)] string from,[MarshalAs(UnmanagedType.LPUTF8Str)] string to,uint flags);
    [DllImport("libc",SetLastError=true)] static extern IntPtr realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path,IntPtr buffer);
    [DllImport("libc")] static extern void free(IntPtr p);
    const int ENOENT=2,EEXIST=17,EXDEV=18,EINVAL=22,EWOULDBLOCK=35,ENOTSUP=45;

    // 普通的 rename 会静默覆盖目标；File.Move 先检查再改名，中间有空档。RENAME_EXCL 由系统一步完成。
    public static void MoveNew(string from,string to){
        from=Path.GetFullPath(from);to=Path.GetFullPath(to);
        if(renamex_np(from,to,4)==0)return;
        int code=Marshal.GetLastPInvokeError();
        if(code==ENOENT){
            if(Directory.Exists(Path.GetDirectoryName(to)))throw new FileNotFoundException("找不到文件 "+from,from);
            throw new DirectoryNotFoundException("找不到目录 "+Path.GetDirectoryName(to));
        }
        if(code==EXDEV){MoveAcross(from,to);return;}
        if(code!=ENOTSUP&&code!=EINVAL)throw new IOException((code==EEXIST?"目标已存在 ":"无法移动到 ")+to+"："+Marshal.GetPInvokeErrorMessage(code),code);
        // exFAT 与部分网络盘不支持：先占住目标名，再替换自己占位的空文件。
        using(new FileStream(to,FileMode.CreateNew,FileAccess.Write)){}
        try{File.Move(from,to,true);}catch{File.Delete(to);throw;}
    }
    // 跨磁盘：在目标磁盘写完整份副本，再以最终名称出现。
    static void MoveAcross(string from,string to){
        string part=to+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.Copy(from,part,false);MoveNew(part,to);}catch{File.Delete(part);throw;}
        File.Delete(from);
    }
    public static bool InUse(IOException e){return (e.HResult&0xffff)==EWOULDBLOCK;}
    public static string RealPath(string path){
        IntPtr p=realpath(path,IntPtr.Zero);
        if(p==IntPtr.Zero)return path;
        try{return Marshal.PtrToStringUTF8(p);}finally{free(p);}
    }

    // Mac 上的进程名带版本年份。右侧名称来自公开资料，尚未对照真实安装核实；也接受 Windows 的名称，供离线测试的替身使用。
    static readonly Dictionary<string,string> Hosts=new Dictionary<string,string>{
        {"Photoshop","Adobe Photoshop"},{"Adobe Premiere Pro","Adobe Premiere( Pro)?"},{"AfterFX","(Adobe )?After Effects"},
        {"Adobe Media Encoder","Adobe Media Encoder"},{"Adobe Audition","Adobe Audition"},{"Adobe Bridge","Adobe Bridge"},
        {"Lightroom","Adobe Lightroom Classic"},{"Illustrator","Adobe Illustrator"},{"InDesign","Adobe InDesign"},{"Acrobat","AdobeAcrobat"}};
    public static Process[] Processes(string name){
        string pattern;
        if(!Hosts.TryGetValue(name,out pattern))return Process.GetProcessesByName(name);
        var match=new Regex("^(?:"+Regex.Escape(name)+"|"+pattern+@"(?: \d{4}| \(Beta\))?)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var found=new List<Process>();
        foreach(var p in Process.GetProcesses()){
            bool keep=false;
            try{keep=match.IsMatch(p.ProcessName);}catch(InvalidOperationException){}
            if(keep)found.Add(p);else p.Dispose();
        }
        return found.ToArray();
    }
    public static bool Running(string name){
        var found=Processes(name);
        foreach(var p in found)p.Dispose();
        return found.Length>0;
    }
    public static void KillTree(int pid){
        try{using(var p=Process.GetProcessById(pid)){p.Kill(true);p.WaitForExit(15000);}}catch(Exception){}
    }

    // X.app/Contents/MacOS/X -> X.app；不在应用包里时原样返回。
    internal static string Bundle(string app){
        string contents=Path.GetDirectoryName(Path.GetDirectoryName(app)??"");
        string bundle=Path.GetFileName(contents)=="Contents"?Path.GetDirectoryName(contents):null;
        return bundle!=null&&bundle.EndsWith(".app",StringComparison.OrdinalIgnoreCase)?bundle:null;
    }
    // 经 open 启动，宿主由系统拉起，不继承本进程的输出，也不随终端关闭。
    static void Open(params string[] args){
        var info=new ProcessStartInfo("/usr/bin/open"){UseShellExecute=false,RedirectStandardError=true};
        foreach(var a in args)info.ArgumentList.Add(a);
        using(var p=Process.Start(info)){
            string error=p.StandardError.ReadToEnd().Trim();
            p.WaitForExit();
            if(p.ExitCode!=0)throw new InvalidOperationException(error);
        }
    }
    public static int Launch(string app){
        string bundle=Bundle(app);
        if(bundle==null){using(var p=StartDetached(app,"",Path.GetDirectoryName(app)))return p.Id;}
        Open("-a",bundle);
        return 0;
    }
    public static void OpenWith(string app,string quotedFile){
        string file=quotedFile.Trim('"'),bundle=Bundle(app);
        if(bundle==null)using(StartDetached(app,quotedFile,Path.GetDirectoryName(app))){}
        else Open("-a",bundle,file);
    }
    // 输入输出都接到 /dev/null，并忽略终端关闭信号。exec 保持 PID 不变。
    public static Process StartDetached(string exe,string arguments,string cwd){
        return Process.Start(new ProcessStartInfo("/bin/sh","-c \"trap '' HUP; exec \\\"$0\\\" \\\"$@\\\" </dev/null >/dev/null 2>&1\" \""+exe+"\" "+arguments){UseShellExecute=false,WorkingDirectory=cwd});
    }

    public static string AppVersion(string app,bool product){
        string bundle=app==null?null:Directory.Exists(app)?app:Bundle(app);
        return bundle==null?null:BundleInfo(bundle,product?"CFBundleShortVersionString":"CFBundleVersion");
    }
    // aerender 与 After Effects 的应用包并列。
    public static string AeRender(string app){return Path.Combine(Path.GetDirectoryName(Bundle(app)??app),"aerender");}
    public static string MediaEncoderPresets(string app){return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(app)),"MediaIO","systempresets");}
    public static string[] SharedFolders(){return new[]{"/Library/Application Support"};}
    public static bool IsCameraRaw(string file){return Path.GetExtension(file).ToLowerInvariant()==".plugin";}
    // IedtAdapter.cs 须与 IEDT 项目的副本相同，它只找 Windows 的 iedt.exe，所以在这里找与本项目并列的 Mac 版。
    public static string DefaultIedt(string programDir){
        string parent=Path.GetDirectoryName(programDir);
        return parent==null?null:new[]{"sony-imaging-edge-cli","IEDT"}.Select(d=>Path.Combine(parent,d,"iedt")).FirstOrDefault(File.Exists);
    }
    public static bool IsLocalProgram(string path,string name){return Path.IsPathRooted(path)&&Path.GetFileName(path)==name&&File.Exists(path);}

    // ---------- CoreFoundation ----------
    const string CF="/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation",CG="/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics",
        IO="/System/Library/Frameworks/ImageIO.framework/ImageIO",Kit="/System/Library/Frameworks/IOKit.framework/IOKit";
    const uint Utf8=0x08000100;
    [DllImport(CF)] static extern void CFRelease(IntPtr o);
    [DllImport(CF)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator,[MarshalAs(UnmanagedType.LPUTF8Str)] string s,uint encoding);
    [DllImport(CF)] static extern byte CFStringGetCString(IntPtr s,byte[] buffer,nint size,uint encoding);
    [DllImport(CF)] static extern nuint CFGetTypeID(IntPtr o);
    [DllImport(CF)] static extern nuint CFStringGetTypeID();
    [DllImport(CF)] static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator,byte[] path,nint length,byte isDirectory);
    [DllImport(CF)] static extern IntPtr CFBundleCopyInfoDictionaryInDirectory(IntPtr url);
    [DllImport(CF)] static extern IntPtr CFDictionaryGetValue(IntPtr dictionary,IntPtr key);
    [DllImport(CF)] static extern IntPtr CFDataCreate(IntPtr allocator,byte[] bytes,nint length);
    static string Text(IntPtr s){
        if(s==IntPtr.Zero||CFGetTypeID(s)!=CFStringGetTypeID())return null;
        var buffer=new byte[4096];
        if(CFStringGetCString(s,buffer,buffer.Length,Utf8)==0)return null;
        return Encoding.UTF8.GetString(buffer,0,Array.IndexOf(buffer,(byte)0));
    }
    // 应用包 Info.plist 里的一个文字值，没有时为 null。
    internal static string BundleInfo(string bundle,string key){
        var path=Encoding.UTF8.GetBytes(bundle);
        IntPtr url=CFURLCreateFromFileSystemRepresentation(IntPtr.Zero,path,path.Length,1);
        if(url==IntPtr.Zero)return null;
        IntPtr info=CFBundleCopyInfoDictionaryInDirectory(url),name=CFStringCreateWithCString(IntPtr.Zero,key,Utf8);
        try{
            string value=info==IntPtr.Zero?null:Text(CFDictionaryGetValue(info,name));
            return String.IsNullOrWhiteSpace(value)?null:value.Trim();
        }finally{CFRelease(name);if(info!=IntPtr.Zero)CFRelease(info);CFRelease(url);}
    }

    // ---------- 防睡眠 ----------
    [DllImport(Kit)] static extern int IOPMAssertionCreateWithName(IntPtr type,uint level,IntPtr name,out uint id);
    [DllImport(Kit)] static extern int IOPMAssertionRelease(uint id);
    // 只阻止空闲睡眠，屏幕仍可关闭；合上笔记本仍会睡眠。进程被强杀时由系统释放。返回 0 表示没有取得。
    public static uint HoldAwake(){
        IntPtr type=CFStringCreateWithCString(IntPtr.Zero,"PreventUserIdleSystemSleep",Utf8),name=CFStringCreateWithCString(IntPtr.Zero,"adobe command running",Utf8);
        try{uint id;return IOPMAssertionCreateWithName(type,255,name,out id)==0?id:0;}
        finally{CFRelease(type);CFRelease(name);}
    }
    public static void ReleaseAwake(uint state){if(state!=0)IOPMAssertionRelease(state);}
    public static bool FineTimer(){return false;}
    public static void EndFineTimer(){}

    // ---------- 图像 ----------
    [StructLayout(LayoutKind.Sequential)] struct Rect{public double x,y,width,height;}
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateWithData(IntPtr data,IntPtr options);
    [DllImport(IO)] static extern IntPtr CGImageSourceGetType(IntPtr source);
    [DllImport(IO)] static extern int CGImageSourceGetStatusAtIndex(IntPtr source,nuint index);
    [DllImport(IO)] static extern IntPtr CGImageSourceCreateImageAtIndex(IntPtr source,nuint index,IntPtr options);
    [DllImport(CG)] static extern nuint CGImageGetWidth(IntPtr image);
    [DllImport(CG)] static extern nuint CGImageGetHeight(IntPtr image);
    [DllImport(CG)] static extern IntPtr CGImageGetColorSpace(IntPtr image);
    [DllImport(CG)] static extern int CGColorSpaceGetModel(IntPtr space);
    [DllImport(CG)] static extern IntPtr CGColorSpaceCreateDeviceRGB();
    [DllImport(CG)] static extern void CGColorSpaceRelease(IntPtr space);
    [DllImport(CG)] static extern void CGImageRelease(IntPtr image);
    [DllImport(CG)] static extern IntPtr CGBitmapContextCreate(IntPtr data,nuint width,nuint height,nuint bits,nuint stride,IntPtr space,uint info);
    [DllImport(CG)] static extern void CGContextDrawImage(IntPtr context,Rect rect,IntPtr image);
    [DllImport(CG)] static extern void CGContextRelease(IntPtr context);

    // 逐像素画一遍，不完整或损坏的图像在这里暴露。画布沿用图像自己的 RGB 色彩空间，因此像素值不经换算，与 Windows 版一致。
    static byte[] Decode(byte[] encoded,out int width,out int height,out string type){
        IntPtr data=CFDataCreate(IntPtr.Zero,encoded,encoded.Length),source=IntPtr.Zero,image=IntPtr.Zero,device=IntPtr.Zero,context=IntPtr.Zero;
        try{
            source=CGImageSourceCreateWithData(data,IntPtr.Zero);
            if(source!=IntPtr.Zero)image=CGImageSourceCreateImageAtIndex(source,0,IntPtr.Zero);
            if(image==IntPtr.Zero||CGImageSourceGetStatusAtIndex(source,0)!=0)throw new ArgumentException("不是完整的图像。");
            type=Text(CGImageSourceGetType(source));
            int w=width=checked((int)CGImageGetWidth(image)),h=height=checked((int)CGImageGetHeight(image));
            var pixels=new byte[checked(4*w*h)];
            IntPtr space=CGImageGetColorSpace(image);
            if(space==IntPtr.Zero||CGColorSpaceGetModel(space)!=1)space=device=CGColorSpaceCreateDeviceRGB();
            var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try{
                const uint Bgrx=6|2<<12; // kCGImageAlphaNoneSkipFirst | kCGBitmapByteOrder32Little
                context=CGBitmapContextCreate(pin.AddrOfPinnedObject(),(nuint)w,(nuint)h,8,(nuint)(4*w),space,Bgrx);
                if(context==IntPtr.Zero){
                    if(device==IntPtr.Zero)device=CGColorSpaceCreateDeviceRGB();
                    context=CGBitmapContextCreate(pin.AddrOfPinnedObject(),(nuint)w,(nuint)h,8,(nuint)(4*w),device,Bgrx);
                }
                if(context==IntPtr.Zero)throw new ArgumentException("无法解码图像。");
                CGContextDrawImage(context,new Rect{width=w,height=h},image);
            }finally{if(context!=IntPtr.Zero)CGContextRelease(context);pin.Free();}
            return pixels;
        }finally{
            if(device!=IntPtr.Zero)CGColorSpaceRelease(device);
            if(image!=IntPtr.Zero)CGImageRelease(image);
            if(source!=IntPtr.Zero)CFRelease(source);
            CFRelease(data);
        }
    }
    public static byte[] DecodeBgr(byte[] encoded,out int width,out int height){
        string type;
        var four=Decode(encoded,out width,out height,out type);
        var three=new byte[four.Length/4*3];
        for(int i=0,j=0;i<four.Length;i+=4,j+=3){three[j]=four[i];three[j+1]=four[i+1];three[j+2]=four[i+2];}
        return three;
    }
    public static string InspectImage(Stream stream,out int width,out int height){
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        string type;
        Decode(bytes,out width,out height,out type);
        return type=="public.jpeg"?"jpeg":type=="public.png"?"png":"other";
    }
}
