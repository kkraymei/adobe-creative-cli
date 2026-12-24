using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// macOS 上的软件查找：在应用程序文件夹里按名称找应用包，再按包内标识确认。
// 文件夹、应用名和标识来自公开资料，尚未对照真实安装核实。
partial class Adobe {
    sealed class CcApp {
        public readonly string Id, Exe, Path;
        public CcApp(string id,string name,string identifier) {
            Id=id;
            Path=FindAdobeApp(name,identifier);
            Exe=Path==null?name:System.IO.Path.GetFileName(Path);
        }
    }

    static CcApp[] CcApps() {
        return new [] {
            new CcApp("cc","Creative Cloud","com.adobe.acc."),
            new CcApp("ps","Adobe Photoshop","com.adobe.Photoshop"),
            new CcApp("pr","Adobe Premiere Pro","com.adobe.Premiere"),
            new CcApp("ae","Adobe After Effects","com.adobe.AfterEffects"),
            new CcApp("me","Adobe Media Encoder","com.adobe.ame."),
            new CcApp("au","Adobe Audition","com.adobe.Audition"),
            new CcApp("br","Adobe Bridge","com.adobe.bridge"),
            new CcApp("lr","Adobe Lightroom Classic","com.adobe.LightroomClassic"),
            new CcApp("ai","Adobe Illustrator","com.adobe.illustrator"),
            new CcApp("id","Adobe InDesign","com.adobe.InDesign"),
            new CcApp("pdf","Adobe Acrobat","com.adobe.Acrobat")
        };
    }

    // 返回包内主程序的路径；多个年份并存时取最新。
    static string FindAdobeApp(string name,string identifier) {
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Premiere 从 2026 起也以“Adobe Premiere”为名。
        var title=new Regex("^"+(name=="Adobe Premiere Pro"?"Adobe Premiere(?: Pro)?":Regex.Escape(name))+@"(?: DC)?(?: \d{4})?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var found=new List<string>();
        foreach(string root in new[]{"/Applications",System.IO.Path.Combine(home,"Applications"),"/Applications/Utilities/Adobe Creative Cloud/ACC"}) {
            foreach(string dir in Folders(root)) {
                if(dir.EndsWith(".app",StringComparison.OrdinalIgnoreCase)) {
                    if(title.IsMatch(System.IO.Path.GetFileNameWithoutExtension(dir)))found.Add(dir);
                } else if(title.IsMatch(System.IO.Path.GetFileName(dir))) {
                    found.AddRange(Folders(dir).Where(d=>d.EndsWith(".app",StringComparison.OrdinalIgnoreCase)&&title.IsMatch(System.IO.Path.GetFileNameWithoutExtension(d))));
                }
            }
        }
        foreach(string bundle in found.OrderByDescending(Year).ThenByDescending(d=>d,StringComparer.OrdinalIgnoreCase)) {
            string id=Sys.BundleInfo(bundle,"CFBundleIdentifier"),exe=Sys.BundleInfo(bundle,"CFBundleExecutable");
            if(id==null||exe==null||!id.StartsWith(identifier,StringComparison.OrdinalIgnoreCase))continue;
            string path=System.IO.Path.Combine(bundle,"Contents","MacOS",exe);
            if(File.Exists(path))return path;
        }
        return null;
    }
    static int Year(string bundle){
        var m=Regex.Match(bundle,@" (\d{4})(?:/|\.app$)");
        return m.Success?Int32.Parse(m.Groups[1].Value):0;
    }
    static string[] Folders(string root){
        try{return Directory.Exists(root)?Directory.GetDirectories(root):new string[0];}
        catch(IOException){return new string[0];}catch(UnauthorizedAccessException){return new string[0];}
    }
}
