using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

partial class Adobe {
    const string PdfPlusHelp = @"PDF 实用操作（Acrobat Pro COM，默认只预览，追加 --apply 才写入文件）
  adobe pdf merge <输出.pdf> <输入1.pdf> <输入2.pdf>... [--files 清单|-]
      按顺序合并多个 PDF；清单可为每行一个路径，或上一条命令的 JSON。
  adobe pdf split <输入.pdf> <已有输出目录> [--every N | --ranges 范围] [--prefix 文件名前缀]
      默认逐页拆分；--every 2 每两页一份；--ranges 1-3,5,8-10 按范围各存一份。
  adobe pdf delete <输入.pdf> <输出.pdf> --pages 范围
      删除指定页，至少保留一页。
  adobe pdf rotate <输入.pdf> <输出.pdf> --angle 90|180|270 [--pages 范围]
      顺时针旋转指定页；省略 --pages 时旋转全部页面。
  adobe pdf reorder <输入.pdf> <输出.pdf> --order 新顺序
      重排全部页面，例如 3,1-2 或 3-1（降序）；不能遗漏或重复页面。
  adobe pdf insert <原文档.pdf> <来源.pdf> <输出.pdf> [--at 位置] [--pages 来源页范围]
      把来源页插到原文档的指定页之前；位置为 1 起始，省略时追加到末尾。
  adobe pdf replace <原文档.pdf> <来源.pdf> <输出.pdf> --at 原文档起始页 [--count N] [--source-page 来源起始页]
      用来源 PDF 的连续 N 页替换原文档从 --at 开始的 N 页；默认各为 1 页。
  adobe pdf metadata <输入.pdf> <输出.pdf> [--title 文本] [--author 文本] [--subject 文本] [--keywords 文本]
      写入标题、作者、主题或关键词，至少提供一个选项；空字符串可清空字段。

页码从 1 开始，范围包含首尾，多项用逗号分隔，例如 1,3-5,8-10；允许开放尾端 8-。
输入文件不会被修改，输出文件已存在时拒绝覆盖。成功写入返回 outputs 数组。
旧 status、info、extract 继续由原实现处理。";

    sealed class PdfPlusRange {
        public readonly int Start;
        public readonly int End;
        public PdfPlusRange(int start,int end){Start=start;End=end;}
    }

    static object PdfPlus(string app,string[] args){
        Need(args!=null&&args.Length>0,"缺少 PDF 操作名。\r\n"+PdfPlusHelp);
        string op=args[0].ToLowerInvariant();
        if(op=="--help"||op=="-h"||op=="help")return new {help=PdfPlusHelp};
        var a=new List<string>();
        bool apply=false;
        for(int i=1;i<args.Length;i++){
            if(args[i]=="--apply")apply=true;
            else a.Add(args[i]);
        }
        if(op=="merge")return PdfPlusMerge(a,apply);
        if(op=="split")return PdfPlusSplit(a,apply);
        if(op=="delete")return PdfPlusDelete(a,apply);
        if(op=="rotate")return PdfPlusRotate(a,apply);
        if(op=="reorder")return PdfPlusReorder(a,apply);
        if(op=="insert")return PdfPlusInsert(a,apply);
        if(op=="replace")return PdfPlusReplace(a,apply);
        if(op=="metadata")return PdfPlusMetadata(a,apply);
        throw new ArgumentException("未知 PDF 操作「"+op+"」。\r\n"+PdfPlusHelp);
    }

    static string PdfPlusPdfPath(string raw,string label){
        Need(!String.IsNullOrWhiteSpace(raw),label+"路径不能为空。");
        Need(raw.IndexOf('\0')<0,label+"路径含无效字符。");
        string full=Path.GetFullPath(raw);
        Need(String.Equals(Path.GetExtension(full),".pdf",StringComparison.OrdinalIgnoreCase),label+"必须是 .pdf 文件："+full);
        return full;
    }

    static string PdfPlusInput(string raw,string label){
        string full=PdfPlusPdfPath(raw,label);
        Need(File.Exists(full),label+"文件不存在："+full);
        return full;
    }

    static string PdfPlusOutput(string raw,string label,IEnumerable<string> inputs){
        string full=PdfPlusPdfPath(raw,label);
        Need(!File.Exists(full)&&!Directory.Exists(full),"输出文件已存在："+full);
        string dir=Path.GetDirectoryName(full);
        Need(!String.IsNullOrEmpty(dir)&&Directory.Exists(dir),"输出目录不存在："+dir);
        foreach(string input in inputs)Need(!String.Equals(full,input,StringComparison.OrdinalIgnoreCase),"输出文件不能覆盖输入文件："+full);
        return full;
    }

    static int PdfPlusPositive(string raw,string label){
        int n;
        Need(int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n>0,label+"必须是正整数："+raw);
        return n;
    }

    static List<PdfPlusRange> PdfPlusParseRanges(string text,string option,bool allowDescending,bool allowOpen){
        Need(!String.IsNullOrWhiteSpace(text),option+" 的范围不能为空。");
        var result=new List<PdfPlusRange>();
        foreach(string raw in text.Split(',')){
            string part=raw.Trim();
            Need(part.Length>0,option+" 的范围含空项："+text);
            int dash=part.IndexOf('-');
            if(dash<0){
                int n=PdfPlusPositive(part,option+" 页码");
                result.Add(new PdfPlusRange(n,n));
                continue;
            }
            Need(part.IndexOf('-',dash+1)<0,option+" 的范围格式无效："+part);
            string left=part.Substring(0,dash).Trim(),right=part.Substring(dash+1).Trim();
            Need(left.Length>0,option+" 的范围缺少起始页："+part);
            int start=PdfPlusPositive(left,option+" 起始页");
            if(right.Length==0){
                Need(allowOpen,option+" 不支持开放尾端："+part);
                result.Add(new PdfPlusRange(start,0));
                continue;
            }
            int end=PdfPlusPositive(right,option+" 结束页");
            Need(start<=end||allowDescending,option+" 的范围必须从小到大："+part);
            result.Add(new PdfPlusRange(start,end));
        }
        return result;
    }

    static List<int> PdfPlusExpand(List<PdfPlusRange> ranges,int pageCount,string option,bool sort){
        var pages=new List<int>();
        foreach(var r in ranges){
            int end=r.End==0?pageCount:r.End;
            Need(r.Start<=pageCount&&end<=pageCount,option+" 页码越界，文档共 "+pageCount+" 页。");
            if(r.Start<=end)for(int p=r.Start;p<=end;p++)pages.Add(p);
            else for(int p=r.Start;p>=end;p--)pages.Add(p);
        }
        if(sort)pages.Sort();
        return pages;
    }

    static List<int> PdfPlusSelected(List<PdfPlusRange> ranges,int pageCount,string option,bool sort){
        var pages=PdfPlusExpand(ranges,pageCount,option,sort);
        var seen=new HashSet<int>();
        foreach(int p in pages)Need(seen.Add(p),option+" 不能重复选择第 "+p+" 页。");
        return pages;
    }

    static string PdfPlusPrefix(string raw,string fallback){
        string p=String.IsNullOrEmpty(raw)?fallback:raw;
        Need(p!=null&&p.Length>0&&p!="."&&p!="..","文件名前缀无效。");
        Need(p.IndexOfAny(Path.GetInvalidFileNameChars())<0&&p.IndexOf('/')<0&&p.IndexOf('\\')<0,"文件名前缀不能包含路径分隔符或无效字符："+p);
        return p;
    }

    static string PdfPlusNumber(int n){return n.ToString("D3",CultureInfo.InvariantCulture);}

    static string PdfPlusSegmentName(string prefix,int start,int end){
        return prefix+"-"+(start==end?PdfPlusNumber(start):PdfPlusNumber(start)+"-"+PdfPlusNumber(end))+".pdf";
    }

    static Type PdfPlusComType(){
        Type type=Type.GetTypeFromProgID("AcroExch.PDDoc");
        Need(type!=null,"找不到 Acrobat Pro 的 AcroExch.PDDoc COM 组件，请确认已安装 Acrobat Pro。");
        return type;
    }

    static object PdfPlusNewDoc(Type type){
        object doc=null;
        try{
            doc=Activator.CreateInstance(type);
            Need((bool)((dynamic)doc).Create(),"Acrobat 无法新建 PDF 文档。");
            return doc;
        }catch{PdfPlusDrop(doc,false);throw;}
    }

    static object PdfPlusOpenDoc(Type type,string path){
        object doc=null;
        try{
            doc=Activator.CreateInstance(type);
            Need((bool)((dynamic)doc).Open(path),"Acrobat 无法打开 PDF："+path);
            return doc;
        }catch{PdfPlusDrop(doc,false);throw;}
    }

    static void PdfPlusDrop(object doc,bool close){
        if(doc==null)return;
        try{if(close)((dynamic)doc).Close();}catch{}finally{try{Marshal.FinalReleaseComObject(doc);}catch{}}
    }

    static void PdfPlusAppend(object dst,object src,int start,int count,string what){
        Need(count>0,what+"没有可写入的页面。");
        bool ok=(bool)((dynamic)dst).InsertPages((int)((dynamic)dst).GetNumPages()-1,src,start,count,0);
        Need(ok,"Acrobat "+what+"失败。");
    }

    static object PdfPlusCopyDoc(Type type,object src,string what){
        int count=(int)((dynamic)src).GetNumPages();
        Need(count>0,what+"没有页面，无法处理。");
        object dst=PdfPlusNewDoc(type);
        try{PdfPlusAppend(dst,src,0,count,what+"复制页面");return dst;}
        catch{PdfPlusDrop(dst,true);throw;}
    }

    static void PdfPlusSave(object doc,string output){
        string temp=Path.Combine(Path.GetDirectoryName(output),Guid.NewGuid().ToString("N")+".pdf");
        try{
            Need((bool)((dynamic)doc).Save(1,temp),"Acrobat 保存 PDF 失败："+output);
            ((dynamic)doc).Close();
            File.Move(temp,output);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    static object PdfPlusMerge(List<string> a,bool apply){
        const string usage="用法：merge <输出.pdf> <输入1.pdf> <输入2.pdf>... [--files 清单|-]";
        var pos=new List<string>();string listSpec=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--files"){
                Need(listSpec==null&&i+1<a.Count,"merge 的 --files 只能指定一次。");
                listSpec=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count>=1,"合并需要输出路径。\r\n"+usage);
        var inputs=new List<string>();
        for(int i=1;i<pos.Count;i++)inputs.Add(PdfPlusInput(pos[i],"输入"));
        if(listSpec!=null)foreach(string f in ReadFileList(listSpec))inputs.Add(PdfPlusInput(f,"清单输入"));
        Need(inputs.Count>=2,"合并至少需要两个输入 PDF。");
        string output=PdfPlusOutput(pos[0],"输出",inputs);
        if(!apply)return new {preview=true,action="merge",output,inputs,count=inputs.Count};

        Type type=PdfPlusComType();object dst=null;
        try{
            dst=PdfPlusNewDoc(type);int total=0;
            foreach(string input in inputs){
                object src=null;
                try{
                    src=PdfPlusOpenDoc(type,input);
                    int n=(int)((dynamic)src).GetNumPages();
                    PdfPlusAppend(dst,src,0,n,"合并 "+input+" ");
                    total+=n;
                }finally{PdfPlusDrop(src,true);}
            }
            PdfPlusSave(dst,output);
            return new {action="merge",output,inputs,count=inputs.Count,pages=total,outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);}
    }

    static object PdfPlusSplit(List<string> a,bool apply){
        const string usage="用法：split <输入.pdf> <已有输出目录> [--every N | --ranges 1-3,5] [--prefix 前缀]";
        var pos=new List<string>();string rangesText=null,prefixRaw=null;bool everySet=false;int every=1;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--every"){
                Need(!everySet&&rangesText==null&&i+1<a.Count,"split 只能选择 --every 或 --ranges 之一。");
                every=PdfPlusPositive(a[++i],"--every");everySet=true;
            }else if(v=="--ranges"||v=="--pages"){
                Need(rangesText==null&&!everySet&&i+1<a.Count,"split 只能指定一次页码范围，且不能与 --every 同用。");
                rangesText=a[++i];
            }else if(v=="--prefix"){
                Need(prefixRaw==null&&i+1<a.Count,"split 的 --prefix 只能指定一次且需要值。");
                prefixRaw=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count==2,usage);
        string input=PdfPlusInput(pos[0],"输入");
        Need(!String.IsNullOrWhiteSpace(pos[1]),"输出目录不能为空。");
        string outDir=Path.GetFullPath(pos[1]);
        Need(Directory.Exists(outDir),"输出目录不存在，请先创建："+outDir);
        string prefix=PdfPlusPrefix(prefixRaw,Path.GetFileNameWithoutExtension(input));
        List<PdfPlusRange> ranges=rangesText==null?null:PdfPlusParseRanges(rangesText,"--ranges",false,false);
        if(ranges!=null){
            foreach(var r in ranges){
                string target=Path.Combine(outDir,PdfPlusSegmentName(prefix,r.Start,r.End));
                Need(!String.Equals(target,input,StringComparison.OrdinalIgnoreCase),"拆分输出不能覆盖输入文件："+target);
                Need(!File.Exists(target)&&!Directory.Exists(target),"输出文件已存在："+target);
            }
        }
        if(!apply){
            if(ranges!=null)return new {preview=true,action="split",mode="ranges",input,outputDir=outDir,prefix,
                ranges=ranges.Select(r=>new {start=r.Start,end=r.End,output=Path.Combine(outDir,PdfPlusSegmentName(prefix,r.Start,r.End))}).ToArray()};
            return new {preview=true,action="split",mode="every",input,outputDir=outDir,prefix,every};
        }

        Type type=PdfPlusComType();object src=null;
        try{
            src=PdfPlusOpenDoc(type,input);
            int pageCount=(int)((dynamic)src).GetNumPages();
            Need(pageCount>0,"输入 PDF 没有页面。");
            var segments=new List<PdfPlusRange>();
            if(ranges!=null){
                foreach(var r in ranges){
                    Need(r.End<=pageCount,"--ranges 页码越界，文档共 "+pageCount+" 页。");
                    segments.Add(r);
                }
            }else{
                for(int start=1;start<=pageCount;start+=every)segments.Add(new PdfPlusRange(start,Math.Min(pageCount,start+every-1)));
            }
            var targets=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var seg in segments){
                string target=Path.Combine(outDir,PdfPlusSegmentName(prefix,seg.Start,seg.End));
                target=PdfPlusOutput(target,"拆分输出",new[]{input});
                Need(seen.Add(target),"多个拆分片段会产生同名输出："+target);
                targets.Add(target);
            }
            var written=new List<string>();
            for(int i=0;i<segments.Count;i++){
                object dst=null;
                try{
                    dst=PdfPlusNewDoc(type);
                    var seg=segments[i];
                    PdfPlusAppend(dst,src,seg.Start-1,seg.End-seg.Start+1,"拆分第 "+seg.Start+" 页起");
                    PdfPlusSave(dst,targets[i]);
                    written.Add(targets[i]);
                }catch(Exception e){
                    if(written.Count==0)throw;
                    return new Dictionary<string,object>{{"partial",true},{"error",e.Message},{"outputs",written.ToArray()},{"failed",targets[i]}};
                }finally{PdfPlusDrop(dst,true);}
            }
            return new {action="split",input,outputDir=outDir,pages=pageCount,files=segments.Count,outputs=written.ToArray()};
        }finally{PdfPlusDrop(src,true);}
    }

    static object PdfPlusDelete(List<string> a,bool apply){
        const string usage="用法：delete <输入.pdf> <输出.pdf> --pages 范围";
        var pos=new List<string>();string pagesText=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--pages"){
                Need(pagesText==null&&i+1<a.Count,"delete 的 --pages 只能指定一次且需要范围。");
                pagesText=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count==2&&pagesText!=null,usage);
        string input=PdfPlusInput(pos[0],"输入"),output=PdfPlusOutput(pos[1],"输出",new[]{input});
        var ranges=PdfPlusParseRanges(pagesText,"--pages",false,true);
        if(!apply)return new {preview=true,action="delete",input,output,pages=ranges.Select(r=>r.End==0?r.Start+"-":r.Start==r.End?r.Start.ToString(CultureInfo.InvariantCulture):r.Start+"-"+r.End).ToArray()};

        Type type=PdfPlusComType();object src=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);
            int count=(int)((dynamic)src).GetNumPages();
            var remove=PdfPlusSelected(ranges,count,"--pages",true);
            Need(count-remove.Count>0,"不能删除全部页面，至少保留一页。");
            dst=PdfPlusCopyDoc(type,src,"删除前");
            foreach(int p in remove.OrderByDescending(x=>x)){
                Need((bool)((dynamic)dst).DeletePages(p-1,p-1),"Acrobat 删除第 "+p+" 页失败。");
            }
            Need((int)((dynamic)dst).GetNumPages()==count-remove.Count,"删除后的页数校验失败。");
            PdfPlusSave(dst,output);
            return new {action="delete",input,output,removed=remove.ToArray(),pages=count-remove.Count,outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(src,true);}
    }

    static object PdfPlusRotate(List<string> a,bool apply){
        const string usage="用法：rotate <输入.pdf> <输出.pdf> --angle 90|180|270 [--pages 范围]";
        var pos=new List<string>();string angleRaw=null,pagesText=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--angle"){
                Need(angleRaw==null&&i+1<a.Count,"rotate 的 --angle 只能指定一次且需要角度。");
                angleRaw=a[++i];
            }else if(v=="--pages"){
                Need(pagesText==null&&i+1<a.Count,"rotate 的 --pages 只能指定一次且需要范围。");
                pagesText=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count==2&&angleRaw!=null,usage);
        int angle;
        Need(int.TryParse(angleRaw,NumberStyles.Integer,CultureInfo.InvariantCulture,out angle),"--angle 必须是整数："+angleRaw);
        int turn=((angle%360)+360)%360;
        Need(turn==90||turn==180||turn==270,"--angle 必须为 90、180 或 270 度。");
        string input=PdfPlusInput(pos[0],"输入"),output=PdfPlusOutput(pos[1],"输出",new[]{input});
        var ranges=pagesText==null?null:PdfPlusParseRanges(pagesText,"--pages",false,true);
        if(!apply)return new {preview=true,action="rotate",input,output,angle=turn,pages=ranges==null?"全部":pagesText.Trim()};

        Type type=PdfPlusComType();object src=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);
            int count=(int)((dynamic)src).GetNumPages();
            var pages=ranges==null?Enumerable.Range(1,count).ToList():PdfPlusSelected(ranges,count,"--pages",true);
            dst=PdfPlusCopyDoc(type,src,"旋转前");
            foreach(int p in pages){
                object pageObj=null;
                try{
                    pageObj=((dynamic)dst).AcquirePage(p-1);
                    dynamic page=pageObj;
                    int old=(int)page.GetRotate();
                    page.SetRotate((old+turn)%360);
                    Need((int)page.GetRotate()==(old+turn)%360,"页面旋转校验失败。");
                }finally{if(pageObj!=null){try{Marshal.FinalReleaseComObject(pageObj);}catch{}}}
            }
            PdfPlusSave(dst,output);
            return new {action="rotate",input,output,angle=turn,pages=pages.ToArray(),outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(src,true);}
    }

    static object PdfPlusReorder(List<string> a,bool apply){
        const string usage="用法：reorder <输入.pdf> <输出.pdf> --order 3,1-2";
        var pos=new List<string>();string orderText=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--order"){
                Need(orderText==null&&i+1<a.Count,"reorder 的 --order 只能指定一次且需要顺序。");
                orderText=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count==2&&orderText!=null,usage);
        string input=PdfPlusInput(pos[0],"输入"),output=PdfPlusOutput(pos[1],"输出",new[]{input});
        var ranges=PdfPlusParseRanges(orderText,"--order",true,true);
        if(!apply)return new {preview=true,action="reorder",input,output,order=orderText.Trim()};

        Type type=PdfPlusComType();object src=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);
            int count=(int)((dynamic)src).GetNumPages();
            var order=PdfPlusExpand(ranges,count,"--order",false);
            var seen=new HashSet<int>();
            foreach(int p in order)Need(seen.Add(p),"--order 不能重复包含第 "+p+" 页。");
            Need(order.Count==count,"--order 必须且只能使用全部 "+count+" 页，每个新顺序应包含所有原页一次。");
            dst=PdfPlusNewDoc(type);
            foreach(int p in order)PdfPlusAppend(dst,src,p-1,1,"重排第 "+p+" 页");
            Need((int)((dynamic)dst).GetNumPages()==count,"重排后的页数校验失败。");
            PdfPlusSave(dst,output);
            return new {action="reorder",input,output,order=order.ToArray(),pages=count,outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(src,true);}
    }

    static object PdfPlusInsert(List<string> a,bool apply){
        const string usage="用法：insert <原文档.pdf> <来源.pdf> <输出.pdf> [--at 位置] [--pages 来源页范围]";
        var pos=new List<string>();string atRaw=null,pagesText=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--at"){
                Need(atRaw==null&&i+1<a.Count,"insert 的 --at 只能指定一次且需要位置。");
                atRaw=a[++i];
            }else if(v=="--pages"){
                Need(pagesText==null&&i+1<a.Count,"insert 的 --pages 只能指定一次且需要范围。");
                pagesText=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);
                pos.Add(v);
            }
        }
        Need(pos.Count==3,usage);
        int at=atRaw==null?0:PdfPlusPositive(atRaw,"--at");
        string input=PdfPlusInput(pos[0],"原文档"),source=PdfPlusInput(pos[1],"来源"),output=PdfPlusOutput(pos[2],"输出",new[]{input,source});
        var ranges=pagesText==null?null:PdfPlusParseRanges(pagesText,"--pages",false,true);
        if(!apply)return new {preview=true,action="insert",input,source,output,at=at==0?"末尾":at.ToString(CultureInfo.InvariantCulture),pages=pagesText==null?"全部":pagesText.Trim()};

        Type type=PdfPlusComType();object src=null,extra=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);extra=PdfPlusOpenDoc(type,source);
            int baseCount=(int)((dynamic)src).GetNumPages(),sourceCount=(int)((dynamic)extra).GetNumPages();
            int position=at==0?baseCount+1:at;
            Need(position<=baseCount+1,"--at 必须在 1 至 "+(baseCount+1)+" 之间，文档共 "+baseCount+" 页。");
            var pages=ranges==null?Enumerable.Range(1,sourceCount).ToList():PdfPlusSelected(ranges,sourceCount,"--pages",false);
            dst=PdfPlusNewDoc(type);
            if(position>1)PdfPlusAppend(dst,src,0,position-1,"插入前复制原文档");
            foreach(int p in pages)PdfPlusAppend(dst,extra,p-1,1,"插入来源第 "+p+" 页");
            if(position<=baseCount)PdfPlusAppend(dst,src,position-1,baseCount-position+1,"插入后复制原文档");
            int total=baseCount+pages.Count;
            Need((int)((dynamic)dst).GetNumPages()==total,"插入后的页数校验失败。");
            PdfPlusSave(dst,output);
            return new {action="insert",input,source,output,at=position,inserted=pages.ToArray(),pages=total,outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(extra,true);PdfPlusDrop(src,true);}
    }

    static object PdfPlusReplace(List<string> a,bool apply){
        const string usage="用法：replace <原文档.pdf> <来源.pdf> <输出.pdf> --at 起始页 [--count N] [--source-page 起始页]";
        var pos=new List<string>();string atRaw=null,countRaw=null,sourceRaw=null;
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            if(v=="--at"){
                Need(atRaw==null&&i+1<a.Count,"replace 的 --at 只能指定一次且需要起始页。");atRaw=a[++i];
            }else if(v=="--count"){
                Need(countRaw==null&&i+1<a.Count,"replace 的 --count 只能指定一次且需要页数。");countRaw=a[++i];
            }else if(v=="--source-page"){
                Need(sourceRaw==null&&i+1<a.Count,"replace 的 --source-page 只能指定一次且需要起始页。");sourceRaw=a[++i];
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);pos.Add(v);
            }
        }
        Need(pos.Count==3&&atRaw!=null,usage);
        int at=PdfPlusPositive(atRaw,"--at");
        int count=countRaw==null?1:PdfPlusPositive(countRaw,"--count");
        int sourcePage=sourceRaw==null?1:PdfPlusPositive(sourceRaw,"--source-page");
        string input=PdfPlusInput(pos[0],"原文档"),source=PdfPlusInput(pos[1],"来源"),output=PdfPlusOutput(pos[2],"输出",new[]{input,source});
        if(!apply)return new {preview=true,action="replace",input,source,output,at,count,sourcePage};

        Type type=PdfPlusComType();object src=null,extra=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);extra=PdfPlusOpenDoc(type,source);
            int baseCount=(int)((dynamic)src).GetNumPages(),sourceCount=(int)((dynamic)extra).GetNumPages();
            Need(at<=baseCount&&at+count-1<=baseCount,"替换范围越界：原文档共 "+baseCount+" 页，请求从第 "+at+" 页替换 "+count+" 页。");
            Need(sourcePage<=sourceCount&&sourcePage+count-1<=sourceCount,"来源范围越界：来源 PDF 共 "+sourceCount+" 页，请求从第 "+sourcePage+" 页取 "+count+" 页。");
            dst=PdfPlusCopyDoc(type,src,"替换前");
            Need((bool)((dynamic)dst).ReplacePages(at-1,extra,sourcePage-1,count,false),"Acrobat 替换页面失败。");
            Need((int)((dynamic)dst).GetNumPages()==baseCount,"替换后的页数校验失败。");
            PdfPlusSave(dst,output);
            return new {action="replace",input,source,output,at,count,sourcePage,pages=baseCount,outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(extra,true);PdfPlusDrop(src,true);}
    }

    static object PdfPlusMetadata(List<string> a,bool apply){
        const string usage="用法：metadata <输入.pdf> <输出.pdf> [--title 文本] [--author 文本] [--subject 文本] [--keywords 文本]";
        var pos=new List<string>();var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<a.Count;i++){
            string v=a[i];
            string key=null;
            if(v=="--title")key="Title";
            else if(v=="--author")key="Author";
            else if(v=="--subject")key="Subject";
            else if(v=="--keywords")key="Keywords";
            if(key!=null){
                Need(!fields.ContainsKey(key)&&i+1<a.Count,"metadata 的 "+v+" 只能指定一次且需要文本值。");
                fields.Add(key,a[++i]);
            }else{
                Need(!v.StartsWith("--"),"未知选项 "+v+"。\r\n"+usage);pos.Add(v);
            }
        }
        Need(pos.Count==2&&fields.Count>0,usage);
        string input=PdfPlusInput(pos[0],"输入"),output=PdfPlusOutput(pos[1],"输出",new[]{input});
        if(!apply)return new {preview=true,action="metadata",input,output,fields=fields.Keys.ToArray()};

        Type type=PdfPlusComType();object src=null,dst=null;
        try{
            src=PdfPlusOpenDoc(type,input);
            dst=PdfPlusCopyDoc(type,src,"元数据修改前");
            foreach(string key in new[]{"Title","Author","Subject","Keywords"})if(!fields.ContainsKey(key)){
                string value=((dynamic)src).GetInfo(key);
                if(!String.IsNullOrEmpty(value))((dynamic)dst).SetInfo(key,value);
            }
            foreach(var kv in fields)((dynamic)dst).SetInfo(kv.Key,kv.Value);
            PdfPlusSave(dst,output);
            return new {action="metadata",input,output,fields=fields.Keys.ToArray(),outputs=new[]{output}};
        }finally{PdfPlusDrop(dst,true);PdfPlusDrop(src,true);}
    }
}


