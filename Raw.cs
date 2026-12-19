using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    const string RawHelp=@"Adobe Camera Raw（acr）
  adobe acr status                         检测 Camera Raw 插件及 Photoshop
  adobe acr read <RAW或XMP文件>             读取内嵌/同名边车 XMP 中的显影参数
  adobe acr write <RAW或XMP> [新文件.xmp] [--from 参考RAW或XMP] [--set 参数=值]... [--apply]
                                            生成一份新的 XMP；默认只预览，--apply 才写入
  adobe acr open <RAW> [--apply]            经 Photoshop 打开 RAW，由 Camera Raw 接管；默认只预览

status、read 只读，不需要 --apply。write 省略输出名时自动选择不存在的名称：
优先 <原文件名>.xmp，已有同名边车时改用 <原文件名>_edit.xmp、_edit-2.xmp 等。
显式指定的输出若已存在会报错，任何模式都不覆盖文件。--set 可重复，参数名可带 crs: 前缀，
例如 --set Exposure2012=+0.35 --set Contrast2012=12。--from 可把另一份 XMP 的显影参数
作为模板（读取 RAW 时先查同名边车，再查内嵌 XMP）。--apply 写入成功后返回 outputs 数组。
open 需要已安装 Camera Raw；实际打开 RAW 后请在 Camera Raw 中确认，命令会等待 Photoshop 返回文档信息。";

    static readonly XNamespace RawCrs="http://ns.adobe.com/camera-raw-settings/1.0/";
    static readonly XNamespace RawRdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    static readonly XNamespace RawX="adobe:ns:meta/";
    static readonly string[] RawExts={".3fr",".ari",".arw",".bay",".cr2",".cr3",".crw",".dcr",".dng",".erf",".fff",".iiq",".kdc",".mef",".mos",".mrw",".nef",".nrw",".orf",".pef",".raf",".raw",".rw2",".rwl",".sr2",".srw",".x3f"};

    sealed class RawXmp {
        public bool Found;
        public string Kind="none", XmpFile="";
        public XDocument Doc;
    }

    static object Raw(string app,string[] args){
        if(args==null||args.Length==0||args[0]=="--help"||args[0]=="help"||args[0]=="-h")return new {preview=true,help=RawHelp};
        string op=args[0].ToLowerInvariant();
        if(op!="status"&&op!="detect"&&op!="read"&&op!="inspect"&&op!="write"&&op!="save"&&op!="create"&&op!="open")Need(false,"未知 acr 操作「"+args[0]+"」。\n"+RawHelp);
        var pos=new List<string>();
        var sets=new List<KeyValuePair<string,string>>();
        string from=null,output=null;bool apply=false;
        for(int i=1;i<args.Length;i++){
            string a=args[i];
            if(a=="--apply"){apply=true;continue;}
            if(a=="--help"||a=="-h")return new {preview=true,help=RawHelp};
            if(a=="--set"||a=="--from"||a=="--output"||a=="-o"){
                Need(i+1<args.Length,"选项 "+a+" 后缺少值。");
                string v=args[++i];
                if(a=="--set"){
                    int eq=v.IndexOf('=');Need(eq>0,"--set 需要 参数=值，例如 --set Exposure2012=+0.35。");
                    string k=v.Substring(0,eq).Trim();if(k.StartsWith("crs:",StringComparison.OrdinalIgnoreCase))k=k.Substring(4);
                    Need(System.Text.RegularExpressions.Regex.IsMatch(k,@"^[A-Za-z_][A-Za-z0-9_]*$"),"无效的显影参数名："+k);
                    string val=v.Substring(eq+1).Trim();
                    Need(val.Length>0&&val.IndexOf('\0')<0,"显影参数 "+k+" 的值为空或无效。");
                    sets.RemoveAll(x=>x.Key==k);sets.Add(new KeyValuePair<string,string>(k,val));
                }else if(a=="--from"){Need(from==null,"--from 只能指定一次。");from=v;}
                else{Need(output==null&&pos.Count<2,"输出文件已指定。");output=v;}
                continue;
            }
            Need(!a.StartsWith("--"),"未知选项 "+a+"。\n"+RawHelp);
            pos.Add(a);
        }
        if(op=="status"||op=="detect"){
            Need(!apply&&pos.Count==0&&sets.Count==0&&from==null&&output==null,"acr status 不接受参数。");
            return RawDetect();
        }
        if(op=="read"||op=="inspect"){
            Need(!apply,"读取是只读操作，不需要 --apply。");
            Need(pos.Count==1&&sets.Count==0&&from==null&&output==null,"用法：adobe acr read <RAW或XMP文件>");
            string file=RawPath(pos[0],"输入文件");Need(File.Exists(file),"找不到输入文件 "+file);
            return RawReadResult(file);
        }
        if(op=="open"){
            Need(pos.Count==1&&sets.Count==0&&from==null&&output==null,"用法：adobe acr open <RAW> [--apply]");
            string file=RawPath(pos[0],"RAW 文件");Need(File.Exists(file),"找不到 RAW 文件 "+file);
            Need(IsRawFile(file),"不是受支持的 RAW 格式："+Path.GetExtension(file));
            Map info=RawDetect();
            if(!apply)return new {preview=true,operation="open",raw=file,plugin=info["plugin"],version=info["version"],photoshop=info["photoshop"]};
            Need(true.Equals(info["installed"]),"未检测到 Camera Raw 插件，无法通过 Photoshop 打开 RAW。");
            Need((bool)((Map)info["photoshop"])["installed"],"找不到 Photoshop，无法调用 Camera Raw。");
            Directory.CreateDirectory(Root);
            // Photoshop 的 app.open(RAW) 会交给已安装的 Camera Raw 插件载入和显影；
            // 这里沿用现有 PS 调用通道，不向 Photoshop 发送任意脚本。
            Map opened=Call(true,"open",file);
            opened["raw"]=file;opened["cameraRaw"]=true;opened["plugin"]=info["plugin"];opened["version"]=info["version"];return opened;
        }
        // write / save / create
        Need(pos.Count>=1&&pos.Count<=2,"用法：adobe acr write <RAW或XMP> [新文件.xmp] [--from 参考文件] [--set 参数=值]... [--apply]");
        if(pos.Count==2){Need(output==null,"输出文件只需指定一次。");output=pos[1];}
        string input=RawPath(pos[0],"输入文件");Need(File.Exists(input),"找不到输入文件 "+input);
        Need(IsRawFile(input)||IsXmpFile(input),"输入需要 RAW 或 XMP 文件："+Path.GetExtension(input));
        RawXmp target=null;
        if(from!=null){
            string refPath=RawPath(from,"--from 文件");Need(File.Exists(refPath),"找不到参考文件 "+refPath);
            Need(IsRawFile(refPath)||IsXmpFile(refPath),"--from 需要 RAW 或 XMP 文件："+Path.GetExtension(refPath));
            target=RawLoadXmp(refPath);
            Need(target.Found,"参考文件中没有找到 XMP。");
            // 模板仅传递显影字段，保留目标照片自己的版权、评级和其他元数据。
            var original=RawLoadXmp(input);
            var merged=original.Found?new XDocument(original.Doc):RawNewXmp();
            var dest=RawDescription(merged);
            foreach(var src in target.Doc.Descendants(RawRdf+"Description").Where(d=>d.Parent!=null&&d.Parent.Name==RawRdf+"RDF")){
                foreach(var attr in src.Attributes().Where(a=>a.Name.Namespace==RawCrs&&a.Name.LocalName!="RawFileName"))
                    RawSet(merged,attr.Name.LocalName,attr.Value);
                foreach(var child in src.Elements().Where(e=>e.Name.Namespace==RawCrs&&e.Name.LocalName!="RawFileName")){
                    dest.SetAttributeValue(child.Name,null);
                    dest.Elements(child.Name).Remove();
                    dest.Add(new XElement(child));
                }
            }
            target.Doc=merged;
        }else{
            target=RawLoadXmp(input);
        }
        string outFile;
        if(output!=null){
            Need(!String.IsNullOrWhiteSpace(output),"输出文件名不能为空。");
            outFile=RawPath(output,"输出文件");
            Need(outFile.EndsWith(".xmp",StringComparison.OrdinalIgnoreCase),"输出文件需要使用 .xmp 扩展名。");
            Need(Directory.Exists(Path.GetDirectoryName(outFile)),"输出目录不存在："+Path.GetDirectoryName(outFile));
            Need(!File.Exists(outFile)&&!Directory.Exists(outFile),"输出文件已存在，拒绝覆盖："+outFile);
            Need(!String.Equals(outFile,input,StringComparison.OrdinalIgnoreCase)&&(from==null||!String.Equals(outFile,RawPath(from,"--from 文件"),StringComparison.OrdinalIgnoreCase)),"输出文件不能是输入文件。");
        }else outFile=RawNextXmp(input);

        bool generated=!target.Found;
        XDocument doc=generated?RawNewXmp():new XDocument(target.Doc);
        RawEnsureCr(doc);
        // 即使显影参数来自另一份参考 XMP，边车指向的仍是目标 RAW。
        if(IsRawFile(input))RawSet(doc,"RawFileName",Path.GetFileName(input));
        Map detected=RawDetect();string version=((string[])detected["versions"]).FirstOrDefault();
        RawDefault(doc,"HasSettings","True");RawDefault(doc,"AlreadyApplied","False");
        if(version!=null)RawDefault(doc,"Version",version);RawDefault(doc,"ProcessVersion","15.4");
        foreach(var kv in sets)RawSet(doc,kv.Key,kv.Value);
        var changes=new List<object>();
        foreach(var kv in sets)changes.Add(new {name=kv.Key,value=kv.Value});
        if(!apply){
            return new {preview=true,operation="write",input=input,output=outFile,generatedFromScratch=generated,source=target.Kind=="none"?"new":target.Kind,sourceXmp=target.XmpFile,settings=RawSettingsMap(doc),changes};
        }
        RawWriteNew(outFile,doc);
        return new {file=outFile,source=generated?"new":target.Kind,settings=RawSettingsMap(doc),changes,outputs=new[]{outFile}};
    }

    static string RawPath(string p,string what){
        Need(!String.IsNullOrWhiteSpace(p)&&p.IndexOf('\0')<0,what+"不能为空或含有无效字符。");
        try{return Path.GetFullPath(p);}catch(Exception e){if(e is ArgumentException||e is NotSupportedException||e is PathTooLongException)throw new ArgumentException(what+"路径无效："+e.Message);throw;}
    }
    static bool IsRawFile(string p){return RawExts.Contains(Path.GetExtension(p).ToLowerInvariant());}
    static bool IsXmpFile(string p){return Path.GetExtension(p).Equals(".xmp",StringComparison.OrdinalIgnoreCase);}

    static Map RawDetect(){
        var dirs=new List<string>();
        string env=Environment.GetEnvironmentVariable("ADOBE_ACR_PLUGIN");
        Action<string> addDir=delegate(string d){if(!String.IsNullOrWhiteSpace(d)&&!dirs.Contains(d,StringComparer.OrdinalIgnoreCase))dirs.Add(d);};
        addDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),@"Adobe\Plug-Ins\CC\File Formats"));
        string pf=Environment.GetEnvironmentVariable("ProgramFiles"),pf86=Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        addDir(Path.Combine(pf==null?"":pf,@"Common Files\Adobe\Plug-Ins\CC\File Formats"));
        if(!String.IsNullOrEmpty(pf86))addDir(Path.Combine(pf86,@"Common Files\Adobe\Plug-Ins\CC\File Formats"));
        string adobe=Path.Combine(pf==null?"":pf,"Adobe");
        try{
            if(Directory.Exists(adobe))foreach(string d in Directory.GetDirectories(adobe,"Adobe Photoshop*")){
                addDir(Path.Combine(d,@"Plug-ins\File Formats"));addDir(Path.Combine(d,@"Plug-ins"));addDir(Path.Combine(d,@"Required\Plug-ins\File Formats"));
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        addDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Adobe\CameraRaw\Plug-ins"));
        var candidates=new List<string>();
        if(!String.IsNullOrWhiteSpace(env))candidates.Add(env);
        foreach(string d in dirs){
            try{
                if(!Directory.Exists(d))continue;
                foreach(string f in Directory.GetFiles(d)){
                    string n=Path.GetFileName(f).Replace(" ","").Replace("-","");
                    string ext=Path.GetExtension(f).ToLowerInvariant();
                    if(n.IndexOf("cameraraw",StringComparison.OrdinalIgnoreCase)>=0&&(ext==".8bi"||ext==".8ba"||ext==".dll"))candidates.Add(f);
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string direct=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),@"Adobe\Plug-Ins\CC\File Formats\Camera Raw.8bi");
        candidates.Insert(0,direct);
        var plugins=new List<object>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string best="",version=null,product=null;
        foreach(string c in candidates){
            if(String.IsNullOrWhiteSpace(c))continue;
            string full;try{full=Path.GetFullPath(c);}catch(Exception){continue;}
            if(!seen.Add(full)||!File.Exists(full))continue;
            string fv=null,pv=null;long size=0;
            try{var fi=new FileInfo(full);size=fi.Length;var vi=FileVersionInfo.GetVersionInfo(full);fv=vi.FileVersion;pv=vi.ProductVersion;}catch(Exception){}
            plugins.Add(new {path=full,version=fv,productVersion=pv,size=size});
            if(best==""){best=full;version=fv??"";product=pv??"";}
        }
        string norm=System.Text.RegularExpressions.Regex.Match(version??"",@"\d+(?:\.\d+){0,3}").Value;
        
        var versions=String.IsNullOrEmpty(norm)?new string[0]:new[]{norm};
        string prefs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"Adobe\CameraRaw");
        bool ps=File.Exists(Ps);int running=0;try{running=Process.GetProcessesByName("Photoshop").Length;}catch(Exception){}
        var m=new Map();
        m["installed"]=plugins.Count>0;m["plugin"]=best==""?null:best;m["version"]=version;m["productVersion"]=product;m["plugins"]=plugins;
        m["versions"]=versions;m["preferences"]=Directory.Exists(prefs)?prefs:null;m["photoshop"]=new Map{{"installed",ps},{"running",running>0},{"path",Ps}};return m;
    }

    static Map RawReadResult(string file){
        RawXmp x=RawLoadXmp(file);
        var m=new Map();m["file"]=file;m["source"]=x.Kind;m["xmpFile"]=x.XmpFile==""?null:x.XmpFile;m["hasXmp"]=x.Found;var settings=x.Doc==null?new Map():RawSettingsMap(x.Doc);m["hasDevelop"]=settings.Count>0;
        m["settingsCount"]=settings.Count;m["develop"]=settings;return m;
    }

    static RawXmp RawLoadXmp(string input){
        var x=new RawXmp();
        if(IsXmpFile(input)){RawParseInto(x,XmlReader.Create(new StreamReader(input,new System.Text.UTF8Encoding(false),true),RawXmlSettings()));x.Kind="xmp";x.XmpFile=input;return x;}
        string sidecar=RawSidecar(input);
        if(sidecar!=null){RawParseInto(x,XmlReader.Create(new StreamReader(sidecar,new System.Text.UTF8Encoding(false),true),RawXmlSettings()));x.Kind="sidecar";x.XmpFile=sidecar;return x;}
        string text=RawEmbedded(input);
        if(text!=null){RawParseInto(x,XmlReader.Create(new StringReader(text),RawXmlSettings()));x.Kind="embedded";}
        return x;
    }
    static XmlReaderSettings RawXmlSettings(){return new XmlReaderSettings{CloseInput=true,DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=64L*1024*1024,MaxCharactersFromEntities=0};}
    static string RawSidecar(string raw){
        string a=Path.ChangeExtension(raw,".xmp"),b=raw+".xmp";
        if(File.Exists(a))return a;if(File.Exists(b))return b;return null;
    }
    static void RawParseInto(RawXmp x,XmlReader reader){
        using(reader){
            try{x.Doc=XDocument.Load(reader,LoadOptions.PreserveWhitespace);}
            catch(XmlException e){throw new ArgumentException("XMP 不是有效的 XML："+e.Message);}
        }
        XElement root=x.Doc.Root;
        bool shape=root!=null&&(root.Name.LocalName=="xmpmeta"||root.Name.LocalName=="RDF"||x.Doc.Descendants(RawRdf+"Description").Any());
        Need(shape,"文件不是有效的 XMP/RDF 文档。");x.Found=true;
    }
    static int RawIndex(byte[] data,int start,int count,byte[] needle){
        int last=start+count-needle.Length;if(last<start)return -1;
        for(int i=start;i<=last;i++){if(data[i]!=needle[0])continue;int j=1;while(j<needle.Length&&data[i+j]==needle[j])j++;if(j==needle.Length)return i;}return -1;
    }
    // 流式寻找 RAW 内嵌的 XMP 包（兼容 TIFF/DNG 标签区、JPEG APP1 与 CR3 中的明文包）。
    static string RawEmbedded(string path){
        byte[] s1=System.Text.Encoding.ASCII.GetBytes("<x:xmpmeta"),s2=System.Text.Encoding.ASCII.GetBytes("<rdf:RDF"),e1=System.Text.Encoding.ASCII.GetBytes("</x:xmpmeta>"),e2=System.Text.Encoding.ASCII.GetBytes("</rdf:RDF>");
        using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
            byte[] chunk=new byte[256*1024],tail=new byte[63];int tailLen=0;MemoryStream packet=null;byte[] close=null;
            while(true){
                int n=fs.Read(chunk,0,chunk.Length);if(n<=0)break;int before=packet==null?0:(int)packet.Length;
                if(packet==null){
                    byte[] scan=new byte[tailLen+n];Buffer.BlockCopy(tail,0,scan,0,tailLen);Buffer.BlockCopy(chunk,0,scan,tailLen,n);
                    int a=RawIndex(scan,0,scan.Length,s1),b=RawIndex(scan,0,scan.Length,s2),at=a<0?b:(b<0?a:Math.Min(a,b));
                    if(at>=0){packet=new MemoryStream();close=a>=0&&a<=at?e1:e2;packet.Write(scan,at,scan.Length-at);}
                    else{int keep=Math.Min(tail.Length,scan.Length);Buffer.BlockCopy(scan,scan.Length-keep,tail,0,keep);tailLen=keep;}
                }else packet.Write(chunk,0,n);
                if(packet!=null){
                    int len=(int)packet.Length;Need(len<=64*1024*1024,"内嵌 XMP 超过 64 MiB 上限。");
                    byte[] data=packet.GetBuffer();int find=RawIndex(data,Math.Max(0,before-close.Length+1),len-Math.Max(0,before-close.Length+1),close);
                    if(find>=0){packet.SetLength(find+close.Length);return System.Text.Encoding.UTF8.GetString(packet.ToArray()).TrimStart('\ufeff');}
                }
            }
        }
        return null;
    }
    static object RawScalar(string s){
        if(String.Equals(s,"True",StringComparison.OrdinalIgnoreCase))return true;if(String.Equals(s,"False",StringComparison.OrdinalIgnoreCase))return false;
        decimal d;if(Decimal.TryParse(s,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint|NumberStyles.AllowExponent|NumberStyles.AllowLeadingWhite|NumberStyles.AllowTrailingWhite,CultureInfo.InvariantCulture,out d))return d;return s;
    }
    static Map RawSettingsMap(XDocument doc){
        var vals=new Dictionary<string,string>(StringComparer.Ordinal);var lists=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        if(doc.Root!=null){
            foreach(var el in doc.Root.DescendantsAndSelf()){
                foreach(var a in el.Attributes())if(a.Name.Namespace==RawCrs){vals[a.Name.LocalName]=a.Value;lists.Remove(a.Name.LocalName);}
                if(el.Name.Namespace==RawCrs){var li=el.Descendants(RawRdf+"li").ToList();if(li.Count>0){lists[el.Name.LocalName]=li.Select(v=>v.Value).ToList();vals.Remove(el.Name.LocalName);}else if(!el.HasElements){vals[el.Name.LocalName]=el.Value;lists.Remove(el.Name.LocalName);}}
            }
        }
        var m=new Map();foreach(string k in vals.Keys.Union(lists.Keys).OrderBy(v=>v,StringComparer.Ordinal)){if(lists.ContainsKey(k))m[k]=lists[k].Select(RawScalar).ToList();else m[k]=RawScalar(vals[k]);}return m;
    }
    static XDocument RawNewXmp(){
        return new XDocument(new XElement(RawX+"xmpmeta",new XAttribute(XNamespace.Xmlns+"x",RawX),new XAttribute(RawX+"xmptk","Adobe CLI"),
            new XElement(RawRdf+"RDF",new XAttribute(XNamespace.Xmlns+"rdf",RawRdf),new XElement(RawRdf+"Description",new XAttribute(RawRdf+"about",""),new XAttribute(XNamespace.Xmlns+"crs",RawCrs)))));
    }
    static XElement RawDescription(XDocument doc){
        XElement d=doc.Descendants(RawRdf+"Description").FirstOrDefault();
        if(d!=null)return d;
        XElement rdf=doc.Root;if(rdf==null||rdf.Name!=RawRdf+"RDF"){rdf=new XElement(RawRdf+"RDF",new XAttribute(XNamespace.Xmlns+"rdf",RawRdf));if(doc.Root==null)doc.Add(rdf);else doc.Root.Add(rdf);}
        d=new XElement(RawRdf+"Description",new XAttribute(RawRdf+"about",""));rdf.Add(d);return d;
    }
    static void RawEnsureCr(XDocument doc){
        XElement d=RawDescription(doc);
        bool declared=doc.Root.Attributes().Any(a=>a.IsNamespaceDeclaration&&a.Value==RawCrs.NamespaceName)||d.Attributes().Any(a=>a.IsNamespaceDeclaration&&a.Value==RawCrs.NamespaceName);
        if(!declared)d.Add(new XAttribute(XNamespace.Xmlns+"crs",RawCrs));
    }
    static void RawDefault(XDocument doc,string name,string value){
        if(doc.Root.DescendantsAndSelf().Any(e=>e.Name.Namespace==RawCrs&&e.Name.LocalName==name)||doc.Root.DescendantsAndSelf().SelectMany(e=>e.Attributes()).Any(a=>a.Name.Namespace==RawCrs&&a.Name.LocalName==name))return;
        RawDescription(doc).SetAttributeValue(RawCrs+name,value);
    }
    static void RawSet(XDocument doc,string name,string value){
        XElement d=RawDescription(doc);XAttribute a=d.Attributes().FirstOrDefault(v=>v.Name.Namespace==RawCrs&&v.Name.LocalName==name);
        if(a!=null){a.Value=value;return;}XElement el=doc.Descendants(RawCrs+name).FirstOrDefault();if(el!=null){el.RemoveNodes();el.Add(new XText(value));return;}d.SetAttributeValue(RawCrs+name,value);
    }
    static string RawNextXmp(string input){
        string stem=Path.Combine(Path.GetDirectoryName(input),Path.GetFileNameWithoutExtension(input));
        if(IsRawFile(input)){
            string side=stem+".xmp";if(!File.Exists(side)&&!Directory.Exists(side))return side;
            for(int i=1;;i++){string p=stem+"_edit"+(i==1?"":"-"+i.ToString(CultureInfo.InvariantCulture))+".xmp";if(!File.Exists(p)&&!Directory.Exists(p))return p;}
        }
        for(int i=1;;i++){string p=stem+(i==1?"_copy":"_copy-"+i.ToString(CultureInfo.InvariantCulture))+".xmp";if(!File.Exists(p)&&!Directory.Exists(p))return p;}
    }
    static void RawWriteNew(string output,XDocument doc){
        // 同目录写完再发布。目标被其他程序抢先创建时拒绝覆盖，也不删除目标。
        string temp=Path.Combine(Path.GetDirectoryName(output),Guid.NewGuid().ToString("N")+".tmp");
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            try{
                using(var writer=XmlWriter.Create(stream,new XmlWriterSettings{
                    Encoding=new System.Text.UTF8Encoding(false),Indent=true,OmitXmlDeclaration=true
                }))doc.Save(writer);
            }catch{stream.Dispose();File.Delete(temp);throw;}
        }
        try{File.Move(temp,output);}finally{File.Delete(temp);}
    }
}


