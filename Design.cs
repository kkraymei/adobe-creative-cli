using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Adobe {
    const string DesignHelp=@"Adobe 设计与排版命令（Windows COM）
  adobe ai status | documents
  adobe ai artboards [--doc 文档]
  adobe ai new <文本> [--text 文本] [--width 宽] [--height 高] [--size 字号]
  adobe ai text <文本> [--text 文本] [--doc 文档] [--size 字号]
  adobe ai export <新文件.ai|pdf|eps|svg|png|jpg|jpeg> [--doc 文档]
  adobe id status | documents
  adobe id preflight [--doc 文档]
  adobe id new <文本> [--text 文本] [--width 宽] [--height 高] [--size 字号]
  adobe id text <文本> [--text 文本] [--doc 文档] [--size 字号]
  adobe id export <新文件.indd|idml|pdf|eps|png|jpg|jpeg> [--doc 文档]

ai 为 Adobe Illustrator，id 为 Adobe InDesign。status 与 documents 查询当前应用和已打开的文档；new 新建含文本的文档（默认 800×600 pt、24 pt 字号）；text 向当前或 --doc 指定的文档追加文本；export 把当前或 --doc 指定的文档导出到尚不存在的新文件，返回 outputs 数组。save 可作为 export 的别名。--doc 可写文档名、文档 ID（InDesign）或从 1 开始的序号。
new、text、export 默认为预览，只校验参数并返回 preview=true；追加 --apply 才通过 COM 实际操作。所有操作都不会关闭文档。
";

    sealed class DesignParsed {
        public bool Apply;
        public readonly List<string> Positionals=new List<string>();
        public readonly Dictionary<string,string> Options=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    }

    sealed class DesignConnection {
        public string App;
        public object Instance;
        public string ProgId;
    }

    static string DesignProduct(string app){return app=="ai"?"Adobe Illustrator":"Adobe InDesign";}

    static string[] DesignProgIds(string app){
        if(app=="ai"){
            var ids=new List<string>{"Illustrator.Application"};
            for(int i=30;i>=24;i--)ids.Add("Illustrator.Application."+i.ToString(CultureInfo.InvariantCulture));
            return ids.ToArray();
        }
        var id=new List<string>{"InDesign.Application"};
        for(int i=2026;i>=2020;i--)id.Add("InDesign.Application."+i.ToString(CultureInfo.InvariantCulture));
        return id.ToArray();
    }

    static string DesignRegisteredProgId(string app){
        foreach(var id in DesignProgIds(app))if(Type.GetTypeFromProgID(id)!=null)return id;
        return null;
    }

    static DesignConnection DesignConnect(string app,bool launch){
        var ids=DesignProgIds(app);
        foreach(var id in ids){
            try{
                var active=Marshal.GetActiveObject(id);
                if(active!=null)return new DesignConnection{App=app,Instance=active,ProgId=id};
            }catch(Exception){}
        }
        // InDesign 2026 可能未在 ROT 中登记，进程存在时重新获取单实例 COM 接口。
        if(!launch&&(app!="id"||Process.GetProcessesByName("InDesign").Length==0))return null;
        Exception last=null;
        foreach(var id in ids){
            var type=Type.GetTypeFromProgID(id);
            if(type==null)continue;
            try{
                var instance=Activator.CreateInstance(type);
                if(instance!=null)return new DesignConnection{App=app,Instance=instance,ProgId=id};
            }catch(Exception e){last=e;}
        }
        if(last!=null)throw new InvalidOperationException("无法通过 COM 启动 "+DesignProduct(app)+"："+last.Message);
        throw new InvalidOperationException("未注册 "+DesignProduct(app)+" 的 COM 自动化接口。");
    }

    static void DesignRelease(DesignConnection connection){
        if(connection==null||connection.Instance==null)return;
        try{if(Marshal.IsComObject(connection.Instance))Marshal.FinalReleaseComObject(connection.Instance);}catch(Exception){}
    }

    // ExtendScript 没有可靠的 JSON.stringify，这里只输出 ASCII，避免 COM 传输时的代码页问题。
    const string DesignJsPrelude=
        "function j(v){\n"+
        "    var bs=String.fromCharCode(92);\n"+
        "    if(v===null||v===undefined)return \"null\";\n"+
        "    var t=typeof v;\n"+
        "    if(t==\"string\"){\n"+
        "        var r='\"';\n"+
        "        for(var i=0;i<v.length;i++){\n"+
        "            var c=v.charCodeAt(i);\n"+
        "            if(c===34)r+=bs+'\"';\n"+
        "            else if(c===92)r+=bs+bs;\n"+
        "            else if(c===8)r+=bs+'b';\n"+
        "            else if(c===12)r+=bs+'f';\n"+
        "            else if(c===10)r+=bs+'n';\n"+
        "            else if(c===13)r+=bs+'r';\n"+
        "            else if(c===9)r+=bs+'t';\n"+
        "            else if(c<32||c>126){\n"+
        "                var h=c.toString(16);\n"+
        "                while(h.length<4)h='0'+h;\n"+
        "                r+=bs+'u'+h;\n"+
        "            }else r+=v.charAt(i);\n"+
        "        }\n"+
        "        return r+'\"';\n"+
        "    }\n"+
        "    if(t==\"number\")return isFinite(v)?String(v):\"null\";\n"+
        "    if(t==\"boolean\")return v?\"true\":\"false\";\n"+
        "    var a=[];\n"+
        "    if(v instanceof Array){\n"+
        "        for(var n=0;n<v.length;n++)a.push(j(v[n]));\n"+
        "        return '['+a.join(',')+']';\n"+
        "    }\n"+
        "    for(var k in v){if(v.hasOwnProperty(k))a.push(j(k)+':'+j(v[k]));}\n"+
        "    return '{'+a.join(',')+'}';\n"+
        "}\n";

    static Map DesignRun(DesignConnection connection,string body){
        // 请求期间不让 Illustrator / InDesign 弹出警告或对话框，结束后恢复用户原设置。
        bool ai=connection.App=="ai";
        string level=ai?"app.userInteractionLevel":"app.scriptPreferences.userInteractionLevel";
        string quiet=ai?"UserInteractionLevel.DONTDISPLAYALERTS":"UserInteractionLevels.NEVER_INTERACT";
        string script=DesignJsPrelude+"\n(function(){var __adobecliUi;try{__adobecliUi="+level+";"+level+"="+quiet+";}catch(e0){__adobecliUi=undefined;}"+
            "try{return (function(){\n"+body+"\n})();}catch(e){return j({error:String(e&&e.message?e.message:e)});}"+
            "finally{if(__adobecliUi!==undefined)try{"+level+"=__adobecliUi;}catch(e1){}}})();";
        object raw;
        try{
            if(connection.App=="ai"){
                dynamic application=connection.Instance;
                raw=application.DoJavaScript(script);
            }else{
                dynamic application=connection.Instance;
                // idScriptLanguage.idJavascript = 1246973031。
                raw=application.DoScript(script,1246973031);
            }
        }catch(Exception e){
            Exception inner=e.InnerException!=null?e.InnerException:e;
            throw new InvalidOperationException(DesignProduct(connection.App)+" COM 调用失败："+inner.Message);
        }
        string text=raw==null?"":Convert.ToString(raw,CultureInfo.InvariantCulture);
        Map result;
        try{result=Json.Parse(text);}
        catch(FormatException){throw new InvalidOperationException(DesignProduct(connection.App)+" 返回了无法识别的内容："+text);}
        if(result.ContainsKey("error"))throw new InvalidOperationException(DesignProduct(connection.App)+"："+Convert.ToString(result["error"]));
        return result;
    }

    static string DesignTextArg(DesignParsed p){
        string explicitText;
        if(p.Options.TryGetValue("--text",out explicitText)&&p.Positionals.Count>0)throw new ArgumentException("文本只能提供一次，请直接写出或使用 --text。");
        string text=explicitText!=null?explicitText:(p.Positionals.Count==0?null:String.Join(" ",p.Positionals.ToArray()));
        Need(text!=null&&text.Length>0,"需要非空文本。");
        Need(text.IndexOf('\0')<0,"文本不能包含空字符。");
        Need(text.Length<=100000,"文本过长，最多 100000 个字符。");
        return text;
    }

    static DesignParsed DesignParse(string[] argv,string[] valueOptions,string[] flagOptions){
        Need(argv!=null&&argv.Length>0&&!String.IsNullOrWhiteSpace(argv[0]),"缺少操作名。");
        var p=new DesignParsed();
        bool literal=false;
        for(int i=1;i<argv.Length;i++){
            string a=argv[i];
            if(a==null)throw new ArgumentException("参数不能为空。");
            if(literal){p.Positionals.Add(a);continue;}
            if(a=="--"){literal=true;continue;}
            if(a=="--apply"){p.Apply=true;continue;}
            if(a.StartsWith("--",StringComparison.Ordinal)){
                string name=a,value=null;
                int eq=a.IndexOf('=');
                if(eq>2){name=a.Substring(0,eq);value=a.Substring(eq+1);}
                bool takes=false;
                foreach(var v in valueOptions)if(String.Equals(v,name,StringComparison.OrdinalIgnoreCase)){takes=true;break;}
                bool flag=false;
                foreach(var v in flagOptions)if(String.Equals(v,name,StringComparison.OrdinalIgnoreCase)){flag=true;break;}
                if(takes){
                    if(value==null){Need(i+1<argv.Length,name+" 需要一个值。");value=argv[++i];}
                    p.Options[name]=value;
                    continue;
                }
                if(flag&&value==null){p.Options[name]="true";continue;}
                throw new ArgumentException("未知选项 "+name+"。");
            }
            p.Positionals.Add(a);
        }
        return p;
    }

    static string DesignOption(DesignParsed p,string name){
        string value;
        return p.Options.TryGetValue(name,out value)?value:null;
    }

    static double DesignNumber(DesignParsed p,string name,double fallback,double min,double max){
        string raw=DesignOption(p,name);
        if(raw==null)return fallback;
        double value;
        Need(Double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&!Double.IsNaN(value)&&!Double.IsInfinity(value),name+" 需要数字。");
        Need(value>=min&&value<=max,name+" 超出范围 "+min.ToString(CultureInfo.InvariantCulture)+" 至 "+max.ToString(CultureInfo.InvariantCulture)+"。");
        return value;
    }

    static string DesignNum(double value){return value.ToString("0.########",CultureInfo.InvariantCulture);}

    static string DesignSelector(DesignParsed p){
        string doc=DesignOption(p,"--doc");
        if(doc==null)return "";
        Need(!String.IsNullOrWhiteSpace(doc),"--doc 不能为空。");
        return doc;
    }

    static string DesignInfoJs=@"
function docInfo(d,app,withId){
    var path="""";
    try{if(d.saved)path=String(d.fullName.fsName);}catch(e){}
    var active=false;
    try{var ad=app.activeDocument;active=(d===ad||String(d.name)===String(ad.name));}catch(e){}
    var info={name:String(d.name),path:path,saved:!!d.saved,active:active};
    if(withId){try{info.id=d.id;}catch(e){}}
    return info;
}
";

    static string DesignPickJs=DesignInfoJs+@"
function pickDoc(app,sel,withId){
    var docs=app.documents;
    if(!docs||docs.length===0)throw new Error(""No open document."");
    var i,d;
    if(sel===null||String(sel).length===0)return app.activeDocument;
    for(i=0;i<docs.length;i++)if(String(docs[i].name)===String(sel))return docs[i];
    if(withId){
        for(i=0;i<docs.length;i++){
            try{if(String(docs[i].id)===String(sel))return docs[i];}catch(e){}
        }
    }
    var n=Number(sel);
    if(isFinite(n)&&Math.floor(n)===n&&n>=1&&n<=docs.length)return docs[n-1];
    throw new Error(""Document not found: ""+sel);
}
";

    static Map DesignStatus(string app){
        bool running=false;
        try{running=Process.GetProcessesByName(app=="ai"?"Illustrator":"InDesign").Length>0;}catch(Exception){}
        string registered=DesignRegisteredProgId(app);
        string product=DesignProduct(app);
        if(registered==null)return new Map{{"app",app},{"product",product},{"registered",false},{"running",running},{"connected",false}};
        if(!running)return new Map{{"app",app},{"product",product},{"registered",true},{"running",false},{"connected",false}};
        DesignConnection connection=null;
        try{
            connection=DesignConnect(app,false);
            if(connection==null)return new Map{{"app",app},{"product",product},{"registered",true},{"running",true},{"connected",false}};
            string body=@"
var active=null;
try{
    if(app.documents.length>0){
        var d=app.activeDocument,path="""";
        try{if(d.saved)path=String(d.fullName.fsName);}catch(e){}
        active={name:String(d.name),path:path,saved:!!d.saved};
    }
}catch(e){}
return j({version:String(app.version),documents:Number(app.documents.length),active:active});";
            var result=DesignRun(connection,body);
            result["app"]=app;result["product"]=product;result["registered"]=true;result["running"]=true;result["connected"]=true;result["progId"]=connection.ProgId;
            return result;
        }finally{DesignRelease(connection);}
    }

    const string ArtboardQuery=@"
var boards=[],active=d.artboards.getActiveArtboardIndex();
for(var i=0;i<d.artboards.length;i++){
    var b=d.artboards[i],r=b.artboardRect;
    boards.push({index:i+1,name:String(b.name),active:i===active,
        rect:[r[0],r[1],r[2],r[3]],width:Math.abs(r[2]-r[0]),height:Math.abs(r[1]-r[3])});
}
return j({document:docInfo(d,app,false),unit:'pt',artboards:boards});";

    const string LayoutQuery=@"
function statuses(items){
    var rows=[];
    for(var i=0;i<items.length;i++){
        var item=items[i],s=item.status;
        rows.push({name:String(item.name),status:String(s),code:Number(s)});
    }
    return rows;
}
var frames=[],overflowCount=0,items=d.textFrames;
for(var i=0;i<items.length;i++){
    var f=items[i],overflow=f.overflows;
    if(typeof overflow!=='boolean')throw new Error('Missing TextFrame.overflows');
    if(overflow)overflowCount++;
    frames.push({id:f.id,overflows:overflow});
}
return j({document:docInfo(d,app,true),textFrames:frames,overflowCount:overflowCount,
    fonts:statuses(d.fonts),links:statuses(d.links)});";

    static Map DesignInspect(string app,string selector){
        bool ai=app=="ai";
        var connection=DesignConnect(app,false);
        if(connection==null)throw new InvalidOperationException(DesignProduct(app)+" 未连接，请先打开文档。");
        try{
            string body=DesignPickJs+"var d=pickDoc(app,"+Literal(selector)+","+(ai?"false":"true")+");"+
                (ai?ArtboardQuery:LayoutQuery);
            var result=DesignRun(connection,body);
            result["app"]=app;
            return result;
        }finally{DesignRelease(connection);}
    }

    static Map DesignDocuments(string app){
        bool running=false;
        try{running=Process.GetProcessesByName(app=="ai"?"Illustrator":"InDesign").Length>0;}catch(Exception){}
        string product=DesignProduct(app);
        DesignConnection connection=null;
        try{
            connection=running?DesignConnect(app,false):null;
            if(connection==null)return new Map{{"app",app},{"product",product},{"running",running},{"connected",false},{"count",0},{"documents",new List<object>()}};
            bool ai=app=="ai";
            var body=new StringBuilder();
            body.Append(DesignPickJs).Append("\nvar rows=[],i,d,info;\nfor(i=0;i<app.documents.length;i++){\nd=app.documents[i];\ninfo=docInfo(d,app,").Append(ai?"false":"true").Append(");\n");
            if(ai){
                body.Append("info.index=i+1;\n");
                body.Append("try{var r=d.artboards[0].artboardRect;info.width=Math.abs(Number(r[2])-Number(r[0]));info.height=Math.abs(Number(r[1])-Number(r[3]));info.artboards=d.artboards.length;}catch(e){}\n");
                body.Append("try{info.textFrames=d.textFrames.length;}catch(e){}\n");
            }else{
                body.Append("try{info.index=i+1;info.pages=d.pages.length;info.textFrames=d.textFrames.length;info.stories=d.stories.length;var old=app.scriptPreferences.measurementUnit;try{app.scriptPreferences.measurementUnit=MeasurementUnits.POINTS;info.width=Number(d.documentPreferences.pageWidth);info.height=Number(d.documentPreferences.pageHeight);}finally{app.scriptPreferences.measurementUnit=old;}}catch(e){}\n");
            }
            body.Append("rows.push(info);\n}\nreturn j({count:rows.length,documents:rows});");
            var result=DesignRun(connection,body.ToString());
            result["app"]=app;result["product"]=product;result["running"]=true;result["connected"]=true;
            return result;
        }finally{DesignRelease(connection);}
    }

    static Map DesignNew(string app,string text,double width,double height,double size){
        DesignConnection connection=null;
        try{
            connection=DesignConnect(app,true);
            string body;
            if(app=="ai"){
                body=@"
var doc=app.documents.add(DocumentColorSpace.RGB,__D_WIDTH__,__D_HEIGHT__);
var tf=doc.textFrames.add();
tf.contents=__D_TEXT__;
tf.textRange.characterAttributes.size=__D_SIZE__;
var r=doc.artboards[0].artboardRect;
var left=Math.min(Number(r[0]),Number(r[2])),right=Math.max(Number(r[0]),Number(r[2]));
var top=Math.max(Number(r[1]),Number(r[3])),bottom=Math.min(Number(r[1]),Number(r[3]));
var m=Math.min(36,(right-left)*0.1,(top-bottom)*0.1);if(m<4)m=4;
tf.position=[left+m,top-m];
var idx=Number(app.documents.length);
return j({id:String(idx),index:idx,name:String(doc.name),path:"""",saved:false,active:true,width:right-left,height:top-bottom,text:String(tf.contents),textFrames:Number(doc.textFrames.length),artboards:Number(doc.artboards.length)});
".Replace("__D_WIDTH__",DesignNum(width)).Replace("__D_HEIGHT__",DesignNum(height)).Replace("__D_SIZE__",DesignNum(size)).Replace("__D_TEXT__",Literal(text));
            }else{
                body=@"
var oldUnit=app.scriptPreferences.measurementUnit;
try{
    app.scriptPreferences.measurementUnit=MeasurementUnits.POINTS;
    var doc=app.documents.add();
    doc.documentPreferences.facingPages=false;
    doc.documentPreferences.pageWidth=__D_WIDTH__;
    doc.documentPreferences.pageHeight=__D_HEIGHT__;
    var page=doc.pages[0];
    var m=Math.min(36,__D_WIDTH__*0.1,__D_HEIGHT__*0.1);if(m<4)m=4;
    var tf=page.textFrames.add();
    tf.geometricBounds=[m,m,__D_HEIGHT__-m,__D_WIDTH__-m];
    tf.contents=__D_TEXT__;
    tf.parentStory.texts[0].pointSize=__D_SIZE__;
    var idx=1;
    for(var i=0;i<app.documents.length;i++){if(app.documents[i].id===doc.id){idx=i+1;break;}}
    return j({id:doc.id,index:idx,name:String(doc.name),path:"""",saved:false,active:true,width:__D_WIDTH__,height:__D_HEIGHT__,text:String(tf.contents),textFrames:Number(doc.textFrames.length),stories:Number(doc.stories.length),pages:Number(doc.pages.length)});
}finally{try{app.scriptPreferences.measurementUnit=oldUnit;}catch(e){}}
".Replace("__D_WIDTH__",DesignNum(width)).Replace("__D_HEIGHT__",DesignNum(height)).Replace("__D_SIZE__",DesignNum(size)).Replace("__D_TEXT__",Literal(text));
            }
            var result=DesignRun(connection,body);
            result["app"]=app;result["action"]="new";
            return result;
        }finally{DesignRelease(connection);}
    }

    static Map DesignAddText(string app,string text,string selector,double size){
        DesignConnection connection=null;
        try{
            connection=DesignConnect(app,false);
            if(connection==null)throw new InvalidOperationException("请先打开 "+DesignProduct(app)+"，再向现有文档追加文本。");
            string body;
            if(app=="ai"){
                body=DesignPickJs+@"
var doc=pickDoc(app,__D_SELECTOR__,false);
var r=doc.artboards[0].artboardRect;
var left=Math.min(Number(r[0]),Number(r[2])),right=Math.max(Number(r[0]),Number(r[2]));
var top=Math.max(Number(r[1]),Number(r[3])),bottom=Math.min(Number(r[1]),Number(r[3]));
var m=Math.min(36,(right-left)*0.1,(top-bottom)*0.1);if(m<4)m=4;
var count=doc.textFrames.length;
var tf=doc.textFrames.add();
tf.contents=__D_TEXT__;
tf.textRange.characterAttributes.size=__D_SIZE__;
var ox=(count%4)*Math.min(24,(right-left)*0.04);
var oy=Math.min(count*__D_SIZE__*1.4,Math.max(0,(top-bottom)-2*m-__D_SIZE__));
tf.position=[left+m+ox,top-m-oy];
var info=docInfo(doc,app,false);
for(var i=0;i<app.documents.length;i++){if(app.documents[i]===doc||String(app.documents[i].name)===String(doc.name)){info.index=i+1;info.id=String(i+1);break;}}
info.textFrames=Number(doc.textFrames.length);
return j({document:info,added:true,text:String(tf.contents),textFrames:Number(doc.textFrames.length)});
".Replace("__D_SELECTOR__",Literal(selector)).Replace("__D_SIZE__",DesignNum(size)).Replace("__D_TEXT__",Literal(text));
            }else{
                body=DesignPickJs+@"
var oldUnit=app.scriptPreferences.measurementUnit;
try{
    app.scriptPreferences.measurementUnit=MeasurementUnits.POINTS;
    var doc=pickDoc(app,__D_SELECTOR__,true);
    var page=doc.pages[0];
    var w=Number(doc.documentPreferences.pageWidth),h=Number(doc.documentPreferences.pageHeight);
    var m=Math.min(36,w*0.1,h*0.1);if(m<4)m=4;
    var count=doc.textFrames.length;
    var tf=page.textFrames.add();
    var ox=(count%4)*Math.min(24,w*0.04);
    var oy=Math.min(count*__D_SIZE__*1.4,Math.max(0,h-2*m-__D_SIZE__));
    tf.geometricBounds=[m+oy,m+ox,h-m,w-m];
    tf.contents=__D_TEXT__;
    tf.parentStory.texts[0].pointSize=__D_SIZE__;
    var info=docInfo(doc,app,true);
    for(var i=0;i<app.documents.length;i++){if(app.documents[i].id===doc.id){info.index=i+1;break;}}
    info.textFrames=Number(doc.textFrames.length);info.stories=Number(doc.stories.length);
    return j({document:info,added:true,text:String(tf.contents),textFrames:Number(doc.textFrames.length)});
}finally{try{app.scriptPreferences.measurementUnit=oldUnit;}catch(e){}}
".Replace("__D_SELECTOR__",Literal(selector)).Replace("__D_SIZE__",DesignNum(size)).Replace("__D_TEXT__",Literal(text));
            }
            var result=DesignRun(connection,body);
            result["app"]=app;result["action"]="text";
            return result;
        }finally{DesignRelease(connection);}
    }

    static Map DesignExport(string app,string output,string selector){
        string ext=Path.GetExtension(output).ToLowerInvariant();
        DesignConnection connection=null;
        try{
            connection=DesignConnect(app,false);
            if(connection==null)throw new InvalidOperationException("请先打开 "+DesignProduct(app)+" 和目标文档，再导出。");
            var body=new StringBuilder();
            body.Append(DesignPickJs);
            body.Append("\nvar d=pickDoc(app,").Append(Literal(selector)).Append(",").Append(app=="ai"?"false":"true").Append(");\n");
            body.Append("var f=new File(").Append(Literal(output)).Append(");\n");
            body.Append("if(f.exists||f.parent.exists===false)throw new Error(\"Output already exists or parent is missing.\");\n");
            if(app=="ai"){
                if(ext==".ai")body.Append("var o=new IllustratorSaveOptions();o.pdfCompatible=true;d.saveAs(f,o);\n");
                else if(ext==".pdf")body.Append("var o=new PDFSaveOptions();o.preserveEditability=false;d.saveAs(f,o);\n");
                else if(ext==".eps")body.Append("var o=new EPSSaveOptions();d.saveAs(f,o);\n");
                else if(ext==".svg")body.Append("var o=new ExportOptionsSVG();d.exportFile(f,ExportType.SVG,o);\n");
                else if(ext==".png")body.Append("var o=new ExportOptionsPNG24();o.artBoardClipping=true;o.transparency=false;o.antiAliasing=true;d.exportFile(f,ExportType.PNG24,o);\n");
                else if(ext==".jpg"||ext==".jpeg")body.Append("var o=new ExportOptionsJPEG();o.artBoardClipping=true;o.qualitySetting=90;o.antiAliasing=true;d.exportFile(f,ExportType.JPEG,o);\n");
            }else{
                if(ext==".indd")body.Append("d.saveACopy(f);\n");
                else if(ext==".idml")body.Append("d.exportFile(ExportFormat.INDESIGN_MARKUP,f,false);\n");
                else if(ext==".pdf")body.Append("d.exportFile(ExportFormat.PDF_TYPE,f,false);\n");
                else if(ext==".eps")body.Append("d.exportFile(ExportFormat.EPS_TYPE,f,false);\n");
                else if(ext==".png")body.Append("d.exportFile(ExportFormat.PNG_FORMAT,f,false);\n");
                else if(ext==".jpg"||ext==".jpeg")body.Append("d.exportFile(ExportFormat.JPG,f,false);\n");
            }
            body.Append("if(!f.exists)throw new Error(\"Export did not create the output file.\");\n");
            body.Append("var info=docInfo(d,app,").Append(app=="ai"?"false":"true").Append(");return j({document:info,format:").Append(Literal(ext)).Append("});");
            var result=DesignRun(connection,body.ToString());
            result["app"]=app;result["action"]="export";result["file"]=output;result["output"]=output;result["outputs"]=new[]{output};
            return result;
        }finally{DesignRelease(connection);}
    }

    static object Design(string app,string[] args){
        app=(app??"").Trim().ToLowerInvariant();
        Need(app=="ai"||app=="id","Design 仅支持 ai（Illustrator）或 id（InDesign）。");
        Need(args!=null&&args.Length>0,"缺少操作名。运行 adobe "+app+" --help 查看用法。");
        string op=args[0].Trim().ToLowerInvariant();

        if(op=="help"||op=="--help"||op=="-h")return DesignHelp;
        if(op=="status"){
            var p=DesignParse(args,new string[0],new string[0]);
            Need(!p.Apply&&p.Positionals.Count==0&&p.Options.Count==0,"status 不接受额外参数。");
            return DesignStatus(app);
        }
        if(op=="documents"||op=="docs"){
            var p=DesignParse(args,new string[0],new string[0]);
            Need(!p.Apply&&p.Positionals.Count==0&&p.Options.Count==0,"documents 不接受额外参数。");
            return DesignDocuments(app);
        }

        if((app=="ai"&&op=="artboards")||(app=="id"&&op=="preflight")){
            var p=DesignParse(args,new[]{"--doc"},new string[0]);
            Need(!p.Apply&&p.Positionals.Count==0,op+" 只接受 --doc。");
            return DesignInspect(app,DesignSelector(p));
        }
        if(op=="new"){
            var p=DesignParse(args,new[]{"--text","--width","--height","--size"},new string[0]);
            string text=DesignTextArg(p);
            double width=DesignNumber(p,"--width",800,36,20000);
            double height=DesignNumber(p,"--height",600,36,20000);
            double size=DesignNumber(p,"--size",24,1,1000);
            if(!p.Apply)return new {preview=true,app,action="new",text,width,height,size};
            return DesignNew(app,text,width,height,size);
        }

        if(op=="text"||op=="add-text"||op=="add"){
            var p=DesignParse(args,new[]{"--text","--doc","--size"},new string[0]);
            string text=DesignTextArg(p);
            string selector=DesignSelector(p);
            double size=DesignNumber(p,"--size",24,1,1000);
            if(!p.Apply)return new {preview=true,app,action="text",text,size,doc=selector};
            return DesignAddText(app,text,selector,size);
        }

        if(op=="export"||op=="save"){
            var p=DesignParse(args,new[]{"--doc"},new string[0]);
            Need(p.Positionals.Count==1&&!String.IsNullOrWhiteSpace(p.Positionals[0]),"需要一个新的输出文件路径。");
            string output=p.Positionals[0];
            Need(output.IndexOf('\0')<0,"输出路径无效。");
            output=Path.GetFullPath(output);
            string ext=Path.GetExtension(output).ToLowerInvariant();
            string[] allowed=app=="ai"?new[]{".ai",".pdf",".eps",".svg",".png",".jpg",".jpeg"}:new[]{".indd",".idml",".pdf",".eps",".png",".jpg",".jpeg"};
            bool ok=false;
            foreach(var e in allowed)if(ext==e){ok=true;break;}
            Need(ok,DesignProduct(app)+" 不支持导出扩展名 "+ext+"，可用："+String.Join(" ",allowed)+"。");
            string dir=Path.GetDirectoryName(output);
            Need(!String.IsNullOrEmpty(dir)&&Directory.Exists(dir),"输出目录不存在。");
            Need(!File.Exists(output)&&!Directory.Exists(output),"输出文件已存在："+output);
            string selector=DesignSelector(p);
            if(!p.Apply)return new {preview=true,app,action="export",file=output,output=output,format=ext.TrimStart('.'),doc=selector};
            return DesignExport(app,output,selector);
        }

        throw new ArgumentException("未知操作 "+op+"。运行 adobe "+app+" --help 查看用法。");
    }
}

