using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

partial class Adobe {
    sealed class CcApp {
        public readonly string Id, Exe, Path;
        public CcApp(string id,string folder,string relative) {
            Id=id;
            Exe=System.IO.Path.GetFileName(relative);
            Path=FindAdobeApp(folder,relative,Exe);
        }
    }

    static CcApp[] CcApps() {
        return new [] {
            new CcApp("cc","Adobe Creative Cloud",@"ACC\Creative Cloud.exe"),
            new CcApp("ps","Adobe Photoshop","Photoshop.exe"),
            new CcApp("pr","Adobe Premiere Pro","Adobe Premiere Pro.exe"),
            new CcApp("ae","Adobe After Effects",@"Support Files\AfterFX.exe"),
            new CcApp("me","Adobe Media Encoder","Adobe Media Encoder.exe"),
            new CcApp("au","Adobe Audition","Adobe Audition.exe"),
            new CcApp("br","Adobe Bridge","Adobe Bridge.exe"),
            new CcApp("lr","Adobe Lightroom Classic","Lightroom.exe"),
            new CcApp("ai","Adobe Illustrator",@"Support Files\Contents\Windows\Illustrator.exe"),
            new CcApp("id","Adobe InDesign","InDesign.exe"),
            new CcApp("pdf","Acrobat DC",@"Acrobat\Acrobat.exe")
        };
    }

    static string FindAdobeApp(string folder,string relative,string exe) {
        // Only machine registrations on fixed local drives, never user-supplied paths.
        string key=@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exe;
        try {
            string p=(Registry.GetValue(key,"",null) as string ?? "").Trim().Trim('"');
            if(p.Length>3 && p[1]==':' && p[2]=='\\' &&
               String.Equals(Path.GetFileName(p),exe,StringComparison.OrdinalIgnoreCase) &&
               new DriveInfo(p.Substring(0,3)).DriveType==DriveType.Fixed && File.Exists(p))
                return p;
        } catch(ArgumentException){} catch(IOException){} catch(UnauthorizedAccessException){}
        string x86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach(string root in new[]{Programs,Path.Combine(x86,"Adobe")}) {
            if(!Directory.Exists(root))continue;
            foreach(string dir in Directory.GetDirectories(root,folder+"*").OrderByDescending(d=>d,StringComparer.OrdinalIgnoreCase)) {
                string suffix=Path.GetFileName(dir).Substring(folder.Length);
                if(suffix!="" && !(suffix.Length==5 && suffix[0]==' ' && suffix.Skip(1).All(Char.IsDigit)))continue;
                string candidate=Path.Combine(dir,relative);
                if(File.Exists(candidate))return candidate;
            }
        }
        return null;
    }
}
