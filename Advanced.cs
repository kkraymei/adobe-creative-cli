using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Map=System.Collections.Generic.Dictionary<string,object>;
partial class Adobe {
    static readonly string Programs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Adobe");
    static string MeDir {get{string exe=InstalledApp("me");return exe==null?null:Path.GetDirectoryName(exe);}}
    static string Br {get{return InstalledApp("br");}}
    const string ExtraHelp=@"
adobe ps --backend uxp status|docs|layers|export ...   实验性 UXP 通道（仅 PS，默认仍为 cep）
adobe doctor --backends                 查看 CEP 与 UXP 后端安装及就绪状态
adobe lr review --ids 12,34 | --selected --expect 2
adobe ps subject | select 左 上 右 下 | mask | curve 中灰输出值 | tone 亮度 对比度
adobe ps smart | replace 图片 | duplicate 名称 | psd 新文件.psd
adobe ps actions | action 动作组 动作名
adobe ps batch 源文件夹|--files 清单|- 输出文件夹 [--format jpg|png] [--width 像素] [--action 动作组 动作名]
adobe pr create 序列名 已导入文件... | activate 序列ID | append 已导入文件
adobe pr effects V1 片段号 | opacity V1 片段号 百分比 | fade V1 片段号 秒
adobe pr trim V1 片段号 尾部缩短秒数 | move V1 片段号 偏移秒数
adobe pr export 新文件.mp4 预设.epr | save
adobe ae status | comps | layers 合成ID | comp 名称 宽 高 秒 帧率
adobe ae media 合成ID 文件 | text 合成ID 文字 | fade 合成ID 层号 秒
adobe ae frame 合成ID 秒 新文件.png | queue 合成ID 新文件 | jobs | render 新文件 | save-as 新文件.aep
adobe me status | formats | presets [关键词] | enqueue 源文件 预设.epr 新文件 | start all
adobe br status | selected | scan 文件夹 | open 文件夹
adobe pdf status | info 文件.pdf | extract 文件.pdf 起始页 结束页 新文件.pdf
修改默认预览，--apply 执行。写入结果的 outputs 列出实际写出的文件，可用管道交给 --files -。轨道和片段从 1 开始。me start all 将启动整个队列。";
    static readonly Dictionary<string,string> Specs=new Dictionary<string,string>{
        {"ae.status","?"},{"ae.comps","?"},{"ae.layers","?i"},{"ae.comp","swwdf"},{"ae.text","is"},{"ae.fade","iid"},
        {"ae.media","ip"},{"ae.frame","izn"},{"ae.queue","in"},{"ae.save-as","n"},{"ae.jobs","?"},{"ae.render","n"},
        {"me.status","?"},{"me.formats","?"},{"me.enqueue","pen"},{"me.start","s"},
        {"pr.create","sp"},{"pr.activate","s"},{"pr.append","p"},{"pr.effects","?ti"},{"pr.opacity","tio"},
        {"pr.trim","tid"},{"pr.move","tim"},{"pr.export","ne"},{"pr.save",""},
        {"pr.fade","tid"},{"ps.select","zzzz"},{"ps.subject",""},{"ps.mask",""},{"ps.curve","c"},{"ps.tone","bb"},{"ps.smart",""},{"ps.replace","p"},
        {"ps.duplicate","s"},{"ps.psd","n"},{"ps.actions","?"},{"ps.action","ss"},{"ps.batch","*"},{"br.status","?"},{"br.selected","?"},{"br.open","r"},{"br.scan","?r"},
        {"pdf.status","?"},{"pdf.info","?p"},{"pdf.extract","piin"}
    };
    static void ValidateArg(char key,ref string value){
        Need(!String.IsNullOrWhiteSpace(value)&&value.IndexOf('\0')<0,"参数为空。");
        if(key=='s')return;
        if(key=='t'){Need(System.Text.RegularExpressions.Regex.IsMatch(value,@"^[VA][1-9]\d*$"),"轨道格式 V1 或 A1");return;}
        if("penr".Contains(key)){
            value=Path.GetFullPath(value);
            if(key=='n')Need(!File.Exists(value)&&!Directory.Exists(value)&&Directory.Exists(Path.GetDirectoryName(value)),"目标已存在或父目录不存在。");
            else if(key=='r')Need(Directory.Exists(value),"目录不存在。");
            else Need(File.Exists(value),"找不到输入文件。");
            if(key=='e')Need(value.EndsWith(".epr",StringComparison.OrdinalIgnoreCase),"需要 .epr 预设。");
            return;
        }
        double n;
        Need(Double.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out n)&&!Double.IsNaN(n)&&Math.Abs(n)<=1000000000,"无效数字。");
        if("iwobc".Contains(key))Need(n==Math.Floor(n),"需要整数。");
        bool ok=key=='w'?n>=4&&n<=30000:key=='i'?n>=1:key=='f'?n>=1&&n<=99:key=='z'?n>=0&&n<=10800:
            key=='d'?n>0&&n<=10800:key=='b'?n>=-100&&n<=100:key=='c'?n>=1&&n<=254:key=='o'?n>=0&&n<=100:key=='m'&&n!=0;
        Need(ok,"数值超出范围 "+value);
    }
    static object Extra(string app,string[] argv){
        string op=argv[0],key=app+"."+op;
        var values=argv.Skip(1).ToList();
        bool apply=values.Remove("--apply");
        var x=values.ToArray();
        if(key=="me.presets"){
            Need(!apply&&x.Length<=1,"me presets [名称]");
            string meDir=MeDir;
            if(meDir==null)throw new InvalidOperationException("找不到 Adobe Media Encoder 安装。");
            var p=Directory.GetFiles(Path.Combine(meDir,"MediaIO","systempresets"),"*.epr",SearchOption.AllDirectories);
            return new {presets=p.Where(f=>x.Length==0||Path.GetFileName(f).IndexOf(x[0],StringComparison.OrdinalIgnoreCase)>=0).OrderBy(f=>f).ToArray()};
        }
        Need(Specs.ContainsKey(key),"未知操作 "+key);
        if(key=="ps.batch")return PsBatch(x,apply);
        string spec=Specs[key];bool read=spec.StartsWith("?");
        if(read)spec=spec.Substring(1);
        Need(!apply||!read,"查询不需要 --apply。");
        Need(x.Length==spec.Length||key=="pr.create"&&x.Length>2,"参数数量不符。请查看 adobe --help");
        for(int i=0;i<x.Length;i++)ValidateArg(i<spec.Length?spec[i]:'p',ref x[i]);
        string ext=key=="ae.frame"?".png":key=="ae.save-as"?".aep":key=="ps.psd"?".psd":key=="pdf.extract"?".pdf":null;
        if(ext!=null)Need(x.Last().EndsWith(ext,StringComparison.OrdinalIgnoreCase),"需要 "+ext);
        if(app=="pdf"&&op!="status")Need(x[0].EndsWith(".pdf",StringComparison.OrdinalIgnoreCase),"需要 PDF。");
        if(key=="me.start")Need(x[0]=="all","必须明确指定 all。");
        if(key=="br.status"&&Process.GetProcessesByName("Adobe Bridge").Length==0){
            string br=Br;
            return new {installed=br!=null,running=false,version=br==null?null:FileVersionInfo.GetVersionInfo(br).FileVersion};
        }
        if(key=="br.scan"){
            var files=Directory.GetFiles(x[0]);
            return new {directory=x[0],count=files.Length,formats=files.GroupBy(f=>Path.GetExtension(f).ToLowerInvariant()).Select(g=>new {extension=g.Key,count=g.Count()}).ToArray(),
                rawWithoutXmp=files.Where(f=>new[]{".arw",".cr2",".cr3",".nef",".raf",".rw2",".orf"}.Contains(Path.GetExtension(f).ToLowerInvariant())&&!File.Exists(Path.ChangeExtension(f,"xmp"))).Select(f=>Path.GetFileName(f)).ToArray()};
        }
        if(key=="br.open"){
            if(!apply)return new {preview=true,folder=x[0]};
            // ShellExecute：Bridge 不继承本进程的标准输出，管道不会被它一直占住。
            string br=Br;
            if(br==null)throw new InvalidOperationException("找不到 Adobe Bridge 安装。");
            using(var proc=Process.Start(new ProcessStartInfo(br,Quote(x[0])){UseShellExecute=true})){}
            return new {requested=x[0]};
        }
        if(app=="pdf")return Pdf(op,x,apply);
        bool ps=app=="ps";
        if(read&&op!="effects")return Call(ps,op,"","",0,"","",app,x);
        if(key=="ps.action"&&!apply)RequireAction(x[0],x[1]);
        var st=Call(ps,"status","","",0,"","",app);
        string project=Field(st,"path"),seq=Field(st,app=="ae"?"revision":"sequenceId"),doc="";
        if(ps){
            Need(st["active"] is Map,"请打开 Photoshop 文档。");
            doc=Field((Map)st["active"],"id");
        }
        if(app=="pr"){
            Need(project!="","需要已保存的工程。");
            if(op!="create"&&op!="activate"&&op!="save")Need(seq!="","请激活序列。");
        }
        if(!read&&!apply)return new {preview=true,operation=key,args=x,target=st};
        return Call(ps,op,"",doc,0,project,seq,app,x);
    }
    static readonly string[] PsImages={".psd",".psb",".tif",".tiff",".jpg",".jpeg",".png",".webp",".bmp"};
    const int BatchLimit=200;
    static void RequireAction(string set,string name){
        var sets=Call(true,"actions")["sets"] as System.Collections.IList;
        bool found=sets!=null&&sets.Cast<Map>().Any(s=>Field(s,"name")==set&&s["actions"] is System.Collections.IList&&((System.Collections.IList)s["actions"]).Cast<object>().Any(a=>Convert.ToString(a)==name));
        Need(found,"找不到动作「"+set+" / "+name+"」，请用 adobe ps actions 查看。");
    }
    // 文件清单：路径为 - 时读标准输入。内容可以是每行一个路径（# 开头为注释），
    // 也可以是上一条命令的 JSON：取 outputs、files、exported 或 paths 数组，元素为路径字符串，或带 output/file/path 字段的对象。
    static List<string> ReadFileList(string spec){
        string text;
        if(spec=="-"){
            Need(Console.IsInputRedirected,"--files - 需要从管道读取清单。");
            using(var r=new StreamReader(Console.OpenStandardInput(),new System.Text.UTF8Encoding(false)))text=r.ReadToEnd();
        }else{
            string path=Path.GetFullPath(spec);
            Need(File.Exists(path),"找不到清单文件 "+path);
            text=File.ReadAllText(path);
        }
        text=text.TrimStart('\ufeff').Trim();
        var items=new List<string>();
        if(text.StartsWith("{")||text.StartsWith("[")){
            Map data;
            try{data=Json.Parse(text.StartsWith("[")?"{\"files\":"+text+"}":text);}
            catch(FormatException e){throw new ArgumentException("清单不是有效的 JSON："+e.Message);}
            var list=new[]{"outputs","files","exported","paths"}.Select(k=>Json.Get(data,k) as System.Collections.IList).FirstOrDefault(l=>l!=null);
            Need(list!=null,"JSON 清单里没有 outputs、files、exported 或 paths 数组。");
            foreach(var item in list){
                var m=item as Map;
                string p=m==null?item as string:new[]{"output","file","path"}.Select(k=>Json.Get(m,k) as string).FirstOrDefault(v=>!String.IsNullOrEmpty(v));
                Need(!String.IsNullOrWhiteSpace(p),"JSON 清单里有无法识别的条目。");
                items.Add(p);
            }
        }else{
            foreach(var raw in text.Split('\n')){
                string line=raw.Trim().Trim('"');
                if(line.Length>0&&!line.StartsWith("#"))items.Add(line);
            }
        }
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<string>();
        foreach(var item in items){
            Need(item.IndexOf('\0')<0,"清单含无效字符。");
            string full=Path.GetFullPath(item);
            if(seen.Add(full))files.Add(full);
        }
        Need(files.Count>0,"文件清单为空。");
        return files;
    }
    // adobe ps batch 源文件夹|--files 清单|- 输出文件夹 [--format jpg|png] [--width 像素] [--action 动作组 动作名]
    // adobe ps batch --files 清单|- 输出文件夹 [...]
    // 预览和执行都在本地重新计算同一份文件清单，执行时把源文件和目标文件成对传给 Photoshop。
    static object PsBatch(string[] argv,bool apply){
        const string usage="adobe ps batch 源文件夹 输出文件夹 [--format jpg|png] [--width 像素] [--action 动作组 动作名]，或 adobe ps batch --files 清单|- 输出文件夹 [...]";
        var pos=new List<string>();string format="jpg",set="",name="",list=null;int width=0;
        for(int i=0;i<argv.Length;i++){
            string a=argv[i];
            if(a=="--files"){Need(i+1<argv.Length&&list==null,usage);list=argv[++i];}
            else if(a=="--format"){Need(i+1<argv.Length,usage);format=argv[++i].ToLowerInvariant().TrimStart('.');if(format=="jpeg")format="jpg";Need(format=="jpg"||format=="png","--format 只支持 jpg 或 png。");}
            else if(a=="--width"){Need(i+1<argv.Length&&int.TryParse(argv[i+1],out width)&&width>=1&&width<=30000,"宽度必须为 1 至 30000 像素。");i++;}
            else if(a=="--action"){Need(i+2<argv.Length,usage);set=argv[++i];name=argv[++i];Need(!String.IsNullOrWhiteSpace(set)&&!String.IsNullOrWhiteSpace(name),"动作组和动作名不能为空。");}
            else{Need(!a.StartsWith("--"),"未知选项 "+a);pos.Add(a);}
        }
        Need(pos.Count==(list==null?2:1),usage);
        string output=Path.GetFullPath(pos[pos.Count-1]).TrimEnd('\\');
        Need(Directory.Exists(output),"输出文件夹不存在，请先创建。");
        string[] files;
        if(list==null){
            string source=Path.GetFullPath(pos[0]).TrimEnd('\\');
            Need(Directory.Exists(source),"源文件夹不存在。");
            Need(!String.Equals(source,output,StringComparison.OrdinalIgnoreCase),"输出文件夹不能与源文件夹相同。");
            files=Directory.GetFiles(source).Where(f=>PsImages.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();
            Need(files.Length>0,"源文件夹里没有可打开的图像（"+String.Join(" ",PsImages)+"）。");
        }else{
            // 清单保持原顺序。逐个核对存在、格式，且不能位于输出文件夹。
            files=ReadFileList(list).ToArray();
            var missing=files.Where(f=>!File.Exists(f)).Select(Path.GetFileName).ToArray();
            Need(missing.Length==0,"清单中的文件不存在："+String.Join(", ",missing.Take(5)));
            var bad=files.Where(f=>!PsImages.Contains(Path.GetExtension(f).ToLowerInvariant())).Select(Path.GetFileName).ToArray();
            Need(bad.Length==0,"清单中有不支持的格式："+String.Join(", ",bad.Take(5)));
            Need(!files.Any(f=>String.Equals(Path.GetDirectoryName(f).TrimEnd('\\'),output,StringComparison.OrdinalIgnoreCase)),"输出文件夹不能包含清单里的源文件。");
        }
        Need(files.Length<=BatchLimit,"一次最多 "+BatchLimit+" 个文件，当前 "+files.Length+" 个，请分批。");
        var pairs=files.Select(f=>new {source=f,output=Path.Combine(output,Path.GetFileNameWithoutExtension(f)+"."+format)}).ToArray();
        var dup=pairs.GroupBy(p=>p.output,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).Select(g=>Path.GetFileName(g.Key)).ToArray();
        Need(dup.Length==0,"多个源文件会输出到同名文件："+String.Join(", ",dup.Take(5)));
        var exists=pairs.Where(p=>File.Exists(p.output)||Directory.Exists(p.output)).Select(p=>Path.GetFileName(p.output)).ToArray();
        Need(exists.Length==0,"输出文件已存在："+String.Join(", ",exists.Take(5))+(exists.Length>5?" 等 "+exists.Length+" 个":""));
        if(name!="")RequireAction(set,name);
        object action=name==""?null:new {set,name};
        if(!apply)return new {preview=true,count=pairs.Length,format,width,action,files=pairs};
        var args=new List<string>{format,width.ToString(),set,name};
        foreach(var p in pairs){args.Add(p.source);args.Add(p.output);}
        return Call(true,"batch","","",0,"","","ps",args.ToArray());
    }
    static object Pdf(string op,string[] x,bool apply){
        var type=Type.GetTypeFromProgID("AcroExch.PDDoc");
        if(op=="status")return new {registered=type!=null,running=Process.GetProcessesByName("Acrobat").Length>0};
        Need(type!=null,"Acrobat PDDoc unavailable.");
        dynamic source=Activator.CreateInstance(type);
        bool opened=false;
        try{
            opened=source.Open(x[0]);Need(opened,"无法打开 PDF。");
            int count=source.GetNumPages();
            if(op=="info")return new {file=x[0],pages=count,title=source.GetInfo("Title")};
            int start=int.Parse(x[1]),end=int.Parse(x[2]);
            Need(start<=end&&end<=count,"PDF 页码越界。");
            if(!apply)return new {preview=true,pages=count,start,end,output=x[3]};
            dynamic dst=Activator.CreateInstance(type);
            try{
                Need(dst.Create()&&dst.InsertPages(-1,source,start-1,end-start+1,0),"PDF 提取失败。");
                Need(!File.Exists(x[3])&&dst.Save(1,x[3]),"PDF 保存失败。");
                return new {file=x[3],pages=dst.GetNumPages(),outputs=new[]{x[3]}};
            }finally{dst.Close();Marshal.FinalReleaseComObject(dst);}
        }finally{if(opened)source.Close();Marshal.FinalReleaseComObject(source);}
    }
}
