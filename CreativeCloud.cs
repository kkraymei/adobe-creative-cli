using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    static readonly string[] CcHosts={"ps","pr","ae","me","br","au"};
    const int CcReadyDefaultMs=3000, CcReadyMaxMs=60000;
    static void CcAddRoot(List<string> roots,string root){
        if(!String.IsNullOrEmpty(root)&&!roots.Contains(root,StringComparer.OrdinalIgnoreCase))roots.Add(root);
    }

    // Match the selected installation and ignore heartbeats from previous sessions.
    static DateTime? CcStarted(CcApp app){
        if(app.Path==null)return null;
        DateTime? start=null;
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app.Exe))){
            using(p)try{
                if(String.Equals(p.MainModule.FileName,app.Path,StringComparison.OrdinalIgnoreCase)){
                    var t=p.StartTime.ToUniversalTime();
                    if(!start.HasValue||t<start.Value)start=t;
                }
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        return start;
    }
    static bool CcRunning(CcApp app){return CcStarted(app).HasValue;}

    static Map CcState(CcApp app){
        var start=CcStarted(app);
        var row=new Map{{"id",app.Id},{"installed",app.Path!=null},{"path",app.Path},
            {"running",start.HasValue},{"ready",null}};
        if(CcHosts.Contains(app.Id)){
            var stamp=File.GetLastWriteTimeUtc(Path.Combine(Root,app.Id+"-ready"));
            double age=(DateTime.UtcNow-stamp).TotalMilliseconds;
            row["ready"]=start.HasValue && stamp>=start.Value && age>=0 && age<=6000;
            row["heartbeatAgeMs"]=stamp.Year>1601?(object)(long)age:null;
            if(app.Id=="ps"){
                row["uxpReady"]=start.HasValue && File.GetLastWriteTimeUtc(UxpReadyPath)>=start.Value && UxpPsReady();
            }
        }
        return row;
    }

    static FileVersionInfo CcFileVersion(string path){
        if(path==null)return null;
        try{return FileVersionInfo.GetVersionInfo(path);}catch(Exception){return null;}
    }

    static string CcText(FileVersionInfo info,bool product){
        if(info==null)return null;
        string text=product?info.ProductVersion:info.FileVersion;
        return String.IsNullOrWhiteSpace(text)?null:text.Trim();
    }

    // Readiness is a purely local, read-only heartbeat check. No process probes or host requests.
    static object CcUxpPlugin(string dir,string manifest){
        try{
            if(new FileInfo(manifest).Length>2097152)return null;
            Map data=Json.Parse(File.ReadAllText(manifest,new UTF8Encoding(false)));
            string id=Json.Get(data,"id") as string,version=Json.Get(data,"version") as string;
            if(String.IsNullOrWhiteSpace(id)||String.IsNullOrWhiteSpace(version))return null;
            string name=Json.Get(data,"name") as string;
            if(String.IsNullOrWhiteSpace(name))name=id;
            var hosts=new List<string>();
            object raw=Json.Get(data,"host");
            Map one=raw as Map;
            if(one!=null){
                string host=Json.Get(one,"app") as string;
                if(!String.IsNullOrWhiteSpace(host))hosts.Add(host);
            }else{
                IEnumerable many=raw as IEnumerable;
                if(many!=null&&!(raw is string))foreach(object item in many){
                    Map h=item as Map;
                    if(h==null)continue;
                    string host=Json.Get(h,"app") as string;
                    if(!String.IsNullOrWhiteSpace(host)&&!hosts.Contains(host,StringComparer.OrdinalIgnoreCase))hosts.Add(host);
                }
            }
            return new {id,name,version,kind="uxp",hosts=hosts.ToArray(),path=dir,manifest};
        }catch(Exception){return null;}
    }

    static object CcCepPlugin(string dir,string manifest){
        try{
            XDocument doc;
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2L*1024*1024};
            using(var reader=XmlReader.Create(manifest,settings))doc=XDocument.Load(reader);
            XElement root=doc.Root;
            if(root==null||root.Name.LocalName!="ExtensionManifest")return null;
            string id=(string)root.Attribute("ExtensionBundleId"),version=(string)root.Attribute("ExtensionBundleVersion");
            if(String.IsNullOrWhiteSpace(id))id=System.IO.Path.GetFileName(dir);
            if(String.IsNullOrWhiteSpace(version))version="";
            string name=(string)root.Attribute("ExtensionBundleName");
            if(String.IsNullOrWhiteSpace(name))name=id;
            string[] hosts=root.Descendants().Where(e=>e.Name.LocalName=="Host").Select(e=>(string)e.Attribute("Name")).Where(s=>!String.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return new {id,name,version,kind="cep",hosts,path=dir,manifest};
        }catch(Exception){return null;}
    }

    static List<object> CcPluginScan(out int uxp,out int cep){
        uxp=0;cep=0;
        var rows=new List<object>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string appData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string common=Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        string commonx=Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
        var uxpRoots=new List<string>();
        if(!String.IsNullOrEmpty(appData)){
            CcAddRoot(uxpRoots,Path.Combine(appData,"Adobe","UXP","Plugins","External"));
            CcAddRoot(uxpRoots,Path.Combine(appData,"Adobe","UXP","Plugins","Marketplace"));
        }
        if(!String.IsNullOrEmpty(common)){
            CcAddRoot(uxpRoots,Path.Combine(common,"Adobe","UXP","Plugins","External"));
            CcAddRoot(uxpRoots,Path.Combine(common,"Adobe","UXP","Plugins","Marketplace"));
        }
        if(!String.IsNullOrEmpty(commonx))CcAddRoot(uxpRoots,Path.Combine(commonx,"Adobe","UXP","Plugins","External"));
        foreach(string root in uxpRoots){
            string[] dirs;
            try{if(!Directory.Exists(root))continue;dirs=Directory.GetDirectories(root);}catch(Exception){continue;}
            Array.Sort(dirs,StringComparer.OrdinalIgnoreCase);
            foreach(string dir in dirs){
                string manifest=Path.Combine(dir,"manifest.json");
                if(!File.Exists(manifest)||!seen.Add(manifest))continue;
                object row=CcUxpPlugin(dir,manifest);
                if(row!=null){rows.Add(row);uxp++;}
            }
        }
        var cepRoots=new List<string>();
        if(!String.IsNullOrEmpty(appData))CcAddRoot(cepRoots,Path.Combine(appData,"Adobe","CEP","extensions"));
        if(!String.IsNullOrEmpty(common))CcAddRoot(cepRoots,Path.Combine(common,"Adobe","CEP","extensions"));
        if(!String.IsNullOrEmpty(commonx))CcAddRoot(cepRoots,Path.Combine(commonx,"Adobe","CEP","extensions"));
        foreach(string root in cepRoots){
            string[] dirs;
            try{if(!Directory.Exists(root))continue;dirs=Directory.GetDirectories(root);}catch(Exception){continue;}
            Array.Sort(dirs,StringComparer.OrdinalIgnoreCase);
            foreach(string dir in dirs){
                string manifest=Path.Combine(dir,"CSXS","manifest.xml");
                if(!File.Exists(manifest))manifest=Path.Combine(dir,"manifest.xml");
                if(!File.Exists(manifest)||!seen.Add(manifest))continue;
                object row=CcCepPlugin(dir,manifest);
                if(row!=null){rows.Add(row);cep++;}
            }
        }
        return rows;
    }

    public static object Cc(string[] args){
        Need(args!=null&&args.Length>0&&!String.IsNullOrWhiteSpace(args[0]),"用法：adobe cc list|status|versions|doctor|plugins|ready|launch ...");
        string op=args[0].Trim().ToLowerInvariant();
        var rest=args.Skip(1).ToList();
        int applyCount=rest.Count(x=>x=="--apply");
        Need(applyCount<=1,"--apply 只能出现一次。");
        bool apply=applyCount==1;
        if(apply)rest.Remove("--apply");
        Need(op=="launch"||!apply,"--apply 仅用于 launch。");

        if(op=="list"){
            Need(rest.Count==0,"用法：adobe cc list");
            var rows=new List<object>();int installed=0;
            foreach(CcApp app in CcApps()){
                bool found=app.Path!=null;
                if(found)installed++;
                rows.Add(new {id=app.Id,exe=app.Exe,path=app.Path,installed=found});
            }
            return new {apps=rows,count=rows.Count,installed};
        }

        if(op=="status"){
            Need(rest.Count==0,"用法：adobe cc status");
            var rows=CcApps().Select(CcState).ToArray();
            return new {apps=rows,runningCount=rows.Count(r=>true.Equals(r["running"])),
                readyCount=rows.Count(r=>true.Equals(r["ready"]))};
        }

        if(op=="versions"){
            Need(rest.Count==0,"用法：adobe cc versions");
            var rows=new List<object>();int installed=0;
            foreach(CcApp app in CcApps()){
                FileVersionInfo info=CcFileVersion(app.Path);
                string fileVersion=CcText(info,false),productVersion=CcText(info,true);
                string version=productVersion??fileVersion;
                if(app.Path!=null)installed++;
                rows.Add(new {id=app.Id,exe=app.Exe,path=app.Path,installed=app.Path!=null,version,fileVersion,productVersion});
            }
            return new {versions=rows,count=rows.Count,installed};
        }

        if(op=="doctor"){
            Need(rest.Count==0,"用法：adobe cc doctor");
            CcApp[] apps=CcApps();
            CcApp cc=apps.First(a=>a.Id=="cc");

            FileVersionInfo info=CcFileVersion(cc.Path);
            string ccVersion=CcText(info,true)??CcText(info,false);
            var issues=new List<string>();
            foreach(var a in apps)if(a.Path==null)issues.Add("未找到 "+a.Exe);
            int installed=apps.Count(a=>a.Path!=null),running=apps.Count(CcRunning);
            int uxp,cep;var plugins=CcPluginScan(out uxp,out cep);
            return new {ok=issues.Count==0,version=Version,
                creativeCloud=new {installed=cc.Path!=null,running=CcRunning(cc),path=cc.Path,version=ccVersion},
                counts=new {apps=apps.Length,installed,missing=apps.Length-installed,running,plugins=plugins.Count,uxp,cep},issues=issues.ToArray()};
        }

        if(op=="plugins"){
            Need(rest.Count==0,"用法：adobe cc plugins");
            int uxp,cep;var plugins=CcPluginScan(out uxp,out cep);
            return new {plugins,count=plugins.Count,uxp,cep};
        }

        if(op=="ready"){
            int timeoutMs=CcReadyDefaultMs;
            var known=CcApps();
            var targets=new List<CcApp>();
            bool hasTimeout=false;
            for(int i=0;i<rest.Count;i++){
                string raw=rest[i];
                if(raw=="--timeout"||raw.StartsWith("--timeout=",StringComparison.Ordinal)){
                    Need(!hasTimeout,"--timeout 只能指定一次。");
                    hasTimeout=true;
                    string value;
                    if(raw=="--timeout"){
                        Need(i+1<rest.Count,"--timeout 需要毫秒数。");
                        value=rest[++i];
                    }else value=raw.Substring("--timeout=".Length);
                    Need(Int32.TryParse(value,out timeoutMs)&&timeoutMs>=0&&timeoutMs<=CcReadyMaxMs,"--timeout 必须为 0 至 "+CcReadyMaxMs+" 毫秒。");
                }else{
                    Need(!raw.StartsWith("--"),"未知选项 "+raw);
                    string id=raw.Trim().ToLowerInvariant();
                    var app=known.FirstOrDefault(a=>a.Id==id);
                    Need(app!=null && CcHosts.Contains(id),"ready 仅支持 "+String.Join("、",CcHosts));
                    if(!targets.Contains(app))targets.Add(app);
                }
            }
            Need(targets.Count>0,"请指定至少一个 CEP 宿主。");
            var clock=Stopwatch.StartNew();
            Map[] rows;
            bool ready;
            while(true){
                rows=targets.Select(CcState).ToArray();
                ready=rows.All(r=>true.Equals(r["ready"]));
                if(ready||clock.ElapsedMilliseconds>=timeoutMs)break;
                long remaining=timeoutMs-clock.ElapsedMilliseconds;
                if(remaining<=0)break;
                Thread.Sleep((int)Math.Min(50L,remaining));
            }
            return new Map{{"ready",ready},{"timedOut",!ready},{"timeoutMs",timeoutMs},{"waitedMs",clock.ElapsedMilliseconds},{"apps",rows}};
        }

        if(op=="launch"){
            if(apply)RequireInteraction("adobe cc launch",Interaction.Launch);
            CcApp[] known=CcApps();
            var wanted=new List<CcApp>();
            Need(rest.Count>0,"launch 需要指定应用。");
            {
                var chosen=new HashSet<string>(StringComparer.Ordinal);
                foreach(string raw in rest){
                    Need(!String.IsNullOrWhiteSpace(raw)&&!raw.StartsWith("--"),"未知参数「"+raw+"」。用法：adobe cc launch [id...] [--apply]");
                    string id=raw.Trim().ToLowerInvariant();
                    CcApp app=known.FirstOrDefault(a=>a.Id==id);
                    Need(app!=null,"未知应用 id「"+raw+"」。可用 id："+String.Join("、",known.Select(a=>a.Id))+"。");
                    if(chosen.Add(id))wanted.Add(app);
                }
            }
            Need(wanted.Count>0,"没有找到可启动的 Adobe 应用。");
            foreach(CcApp app in wanted)Need(app.Path!=null&&File.Exists(app.Path),"未找到应用 "+app.Id+"（"+app.Exe+"）。");
            if(!apply){
                var planned=new List<object>();
                foreach(CcApp app in wanted)planned.Add(new {id=app.Id,exe=app.Exe,path=app.Path,running=CcRunning(app)});
                return new {preview=true,action="launch",apps=planned,count=planned.Count};
            }
            var launched=new List<object>();
            var skipped=new List<string>();
            foreach(CcApp app in wanted){
                if(CcRunning(app)){skipped.Add(app.Id);continue;}
                try{
                    using(Process p=Process.Start(new ProcessStartInfo{FileName=app.Path,WorkingDirectory=System.IO.Path.GetDirectoryName(app.Path),UseShellExecute=true})){
                        launched.Add(new {id=app.Id,exe=app.Exe,path=app.Path,pid=p==null?0:p.Id});
                    }
                }catch(Exception e){
                    throw new InvalidOperationException("启动 "+app.Id+" 失败："+e.Message+(launched.Count>0?"；此前已启动 "+launched.Count+" 个应用。":""),e);
                }
            }
            return new {preview=false,action="launch",apps=launched,count=launched.Count,skipped};
        }

        Need(false,"未知 cc 操作「"+args[0]+"」。用法：adobe cc list|status|versions|doctor|plugins|ready|launch ...");
        return null;
    }
}
