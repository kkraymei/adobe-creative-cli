using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

// macOS 上的 PDF 文档对象：用系统自带的 PDFKit，不需要 Acrobat。方法与参数同 AcroExch.PDDoc 中用到的那几个，
// 因此 PdfPlus.cs 与 Advanced.cs 的命令两边共用。页码从 0 开始。
partial class Adobe {
    const string PdfEngine="PDFKit";
    static Type PdfDocType(){return typeof(PdfDocument);}
    static void PdfRelease(object o){}

    static class ObjC {
        const string Lib="/usr/lib/libobjc.A.dylib";
        [DllImport(Lib)] static extern IntPtr objc_getClass(string name);
        [DllImport(Lib)] static extern IntPtr sel_registerName(string name);
        [DllImport(Lib,EntryPoint="objc_msgSend")] static extern IntPtr Send0(IntPtr o,IntPtr sel);
        [DllImport(Lib,EntryPoint="objc_msgSend")] static extern IntPtr Send1(IntPtr o,IntPtr sel,IntPtr a);
        [DllImport(Lib,EntryPoint="objc_msgSend")] static extern IntPtr Send2(IntPtr o,IntPtr sel,IntPtr a,IntPtr b);
        [DllImport(Lib,EntryPoint="objc_msgSend")] static extern IntPtr SendPoint(IntPtr o,IntPtr sel,IntPtr a,PdfPoint b);
        [DllImport(Lib,EntryPoint="objc_msgSend")] static extern PdfPoint GetPoint(IntPtr o,IntPtr sel);
        [DllImport("libSystem.dylib")] static extern IntPtr dlopen(string path,int mode);
        static ObjC(){
            if(dlopen("/System/Library/Frameworks/PDFKit.framework/PDFKit",2)==IntPtr.Zero)throw new InvalidOperationException("无法载入系统的 PDFKit。");
        }
        public static IntPtr Class(string name){return objc_getClass(name);}
        public static IntPtr Send(IntPtr o,string sel){return Send0(o,sel_registerName(sel));}
        public static IntPtr Send(IntPtr o,string sel,IntPtr a){return Send1(o,sel_registerName(sel),a);}
        public static IntPtr Send(IntPtr o,string sel,IntPtr a,IntPtr b){return Send2(o,sel_registerName(sel),a,b);}
        public static IntPtr Send(IntPtr o,string sel,IntPtr a,PdfPoint b){return SendPoint(o,sel_registerName(sel),a,b);}
        public static PdfPoint Point(IntPtr o,string sel){return GetPoint(o,sel_registerName(sel));}
        // BOOL 只有最低字节有效。
        public static bool Is(IntPtr o,string sel){return ((long)Send(o,sel)&0xff)!=0;}
        public static bool Is(IntPtr o,string sel,IntPtr a){return ((long)Send(o,sel,a)&0xff)!=0;}
        public static IntPtr Text(string s){
            IntPtr p=Marshal.StringToCoTaskMemUTF8(s);
            try{return Send(Class("NSString"),"stringWithUTF8String:",p);}finally{Marshal.FreeCoTaskMem(p);}
        }
        public static string Text(IntPtr s){return s==IntPtr.Zero?null:Marshal.PtrToStringUTF8(Send(s,"UTF8String"));}
    }

    // PDFKit 会把无关紧要的提示写到标准错误，混进命令的错误输出。只在载入和写出时挡住。
    sealed class QuietErrors:IDisposable {
        [DllImport("libc")] static extern int dup(int fd);
        [DllImport("libc")] static extern int dup2(int from,int to);
        [DllImport("libc")] static extern int open(string path,int flags);
        [DllImport("libc")] static extern int close(int fd);
        readonly int saved=dup(2);
        public QuietErrors(){int none=open("/dev/null",1);if(saved>=0&&none>=0)dup2(none,2);if(none>=0)close(none);}
        public void Dispose(){if(saved>=0){dup2(saved,2);close(saved);}}
    }

    [StructLayout(LayoutKind.Sequential)] public struct PdfPoint{public double X,Y;}

    // 对象不主动释放：页面可能仍被别的文档引用，命令结束时随进程一起回收。
    public sealed class PdfDocument {
        // 页面来自哪个来源的第几页；页内链接原来指向该来源的第几页。
        sealed class Origin {public PdfDocument From;public int Index;}
        sealed class Link {public IntPtr Page,Annotation;public PdfDocument From;public int Target;public PdfPoint Point;}

        IntPtr doc;string path;
        PdfDocument first;IntPtr[] firstPages; // 第一批页面的来源，以及它的全部页面对象
        readonly Dictionary<IntPtr,Origin> origins=new Dictionary<IntPtr,Origin>();
        readonly List<Link> links=new List<Link>();
        bool detachedFields;

        static IntPtr Load(string path){
            using(new QuietErrors()){
                IntPtr url=ObjC.Send(ObjC.Class("NSURL"),"fileURLWithPath:",ObjC.Text(path));
                return ObjC.Send(ObjC.Send(ObjC.Class("PDFDocument"),"alloc"),"initWithURL:",url);
            }
        }
        static int Count(IntPtr d){return (int)ObjC.Send(d,"pageCount");}
        static IntPtr PageAt(IntPtr d,int i){return ObjC.Send(d,"pageAtIndex:",(IntPtr)i);}
        static List<IntPtr> Annotations(IntPtr page){
            IntPtr all=ObjC.Send(page,"annotations");var list=new List<IntPtr>();
            for(int i=0,n=(int)ObjC.Send(all,"count");i<n;i++)list.Add(ObjC.Send(all,"objectAtIndex:",(IntPtr)i));
            return list;
        }

        public bool Create(){doc=ObjC.Send(ObjC.Send(ObjC.Class("PDFDocument"),"alloc"),"init");return doc!=IntPtr.Zero;}
        public bool Open(string file){
            doc=Load(file);
            if(doc==IntPtr.Zero)return false;
            // 写出的文件不带原来的加密，所以限制了装配或复制的文档不处理。
            if(ObjC.Is(doc,"isLocked")||ObjC.Is(doc,"isEncrypted")&&!(ObjC.Is(doc,"allowsDocumentAssembly")&&ObjC.Is(doc,"allowsCopying"))){
                doc=IntPtr.Zero;
                throw new InvalidOperationException("PDF 有密码或限制了页面操作，不能处理："+file);
            }
            path=file;
            return true;
        }
        public bool Close(){doc=IntPtr.Zero;return true;}
        public int GetNumPages(){return Count(doc);}

        // 记下 page 的来历。original 是来源文档里的同一页，链接的目标从那里读。
        void Track(PdfDocument from,IntPtr source,IntPtr original,int index,IntPtr page){
            origins[page]=new Origin{From=from,Index=index};
            var before=Annotations(original);var after=original==page?before:Annotations(page);
            if(before.Count!=after.Count)throw new InvalidOperationException("复制页面时注释数量发生变化。");
            for(int i=0;i<before.Count;i++){
                string type=ObjC.Text(ObjC.Send(before[i],"type"));
                if(type=="Widget"&&original!=page)detachedFields=true;
                if(type!="Link")continue;
                IntPtr to=ObjC.Send(before[i],"destination"),target=to==IntPtr.Zero?IntPtr.Zero:ObjC.Send(to,"page");
                if(target==IntPtr.Zero)continue;
                links.Add(new Link{Page=page,Annotation=after[i],From=from,Target=(int)ObjC.Send(source,"indexForPage:",target),Point=ObjC.Point(to,"point")});
            }
        }

        // 插到第 after 页之后，-1 表示最前。
        public bool InsertPages(int after,object source,int start,int count,int bookmarks){
            var from=(PdfDocument)source;int total=from.GetNumPages(),have=GetNumPages();
            if(count<1||start<0||start+count>total||after<-1||after>=have&&have>0)return false;
            if(have==0){
                // 第一批页面直接取自重新打开的来源，再移走不要的页。逐页复制会丢掉表单的字段表。
                IntPtr whole=Load(from.path);
                if(whole==IntPtr.Zero||Count(whole)!=total)return false;
                first=from;firstPages=new IntPtr[total];
                for(int i=0;i<total;i++)firstPages[i]=ObjC.Send(PageAt(whole,i),"retain");
                for(int i=0;i<total;i++)Track(from,whole,firstPages[i],i,firstPages[i]);
                for(int i=total-1;i>=0;i--)if(i<start||i>=start+count)ObjC.Send(whole,"removePageAtIndex:",(IntPtr)i);
                doc=whole;
                return true;
            }
            for(int i=0;i<count;i++){
                IntPtr page;
                // 同一来源还没用上的页放回原对象，表单和链接不受影响；其余的复制。
                if(from==first&&ObjC.Send(firstPages[start+i],"document")==IntPtr.Zero)page=firstPages[start+i];
                else{
                    IntPtr original=PageAt(from.doc,start+i);
                    page=ObjC.Send(original,"copy");
                    Track(from,from.doc,original,start+i,page);
                }
                ObjC.Send(doc,"insertPage:atIndex:",page,(IntPtr)(after+1+i));
            }
            return true;
        }
        public bool DeletePages(int from,int to){
            if(from<0||to<from||to>=GetNumPages())return false;
            for(int i=to;i>=from;i--)ObjC.Send(doc,"removePageAtIndex:",(IntPtr)i);
            return true;
        }
        public bool ReplacePages(int at,object source,int start,int count,bool mergeAnnotations){
            return at+count<=GetNumPages()&&InsertPages(at+count-1,source,start,count,0)&&DeletePages(at,at+count-1);
        }
        public PdfPage AcquirePage(int i){
            if(i<0||i>=GetNumPages())throw new ArgumentOutOfRangeException("i");
            return new PdfPage(PageAt(doc,i));
        }

        public string GetInfo(string key){
            IntPtr all=ObjC.Send(doc,"documentAttributes"),value=all==IntPtr.Zero?IntPtr.Zero:ObjC.Send(all,"objectForKey:",ObjC.Text(key));
            if(value==IntPtr.Zero)return "";
            // 关键词读出来是数组，每个元素是一段原文。
            if(ObjC.Is(value,"isKindOfClass:",ObjC.Class("NSArray")))value=ObjC.Send(value,"componentsJoinedByString:",ObjC.Text(", "));
            return ObjC.Is(value,"isKindOfClass:",ObjC.Class("NSString"))?ObjC.Text(value):"";
        }
        public bool SetInfo(string key,string value){
            IntPtr old=ObjC.Send(doc,"documentAttributes"),all=ObjC.Send(ObjC.Class("NSMutableDictionary"),"dictionary");
            if(old!=IntPtr.Zero)ObjC.Send(all,"addEntriesFromDictionary:",old);
            ObjC.Send(all,"setObject:forKey:",ObjC.Text(value),ObjC.Text(key));
            ObjC.Send(doc,"setDocumentAttributes:",all);
            return true;
        }

        // PDFKit 按原来的页码写出链接，页面变动后会指错。改指目标页的新位置；目标页不在文档里时去掉链接。
        void FixLinks(){
            var now=new HashSet<IntPtr>();bool same=firstPages!=null&&firstPages.Length==GetNumPages();
            for(int i=0;i<GetNumPages();i++){
                IntPtr page=PageAt(doc,i);now.Add(page);
                if(same&&firstPages[i]!=page)same=false;
            }
            foreach(var link in links){
                if(!now.Contains(link.Page))continue;
                IntPtr target=IntPtr.Zero;
                foreach(var o in origins)if(o.Value.From==link.From&&o.Value.Index==link.Target&&now.Contains(o.Key)){target=o.Key;break;}
                if(target==IntPtr.Zero){ObjC.Send(link.Page,"removeAnnotation:",link.Annotation);continue;}
                IntPtr old=ObjC.Send(link.Annotation,"destination");
                if(old!=IntPtr.Zero&&ObjC.Send(old,"page")==target)continue;
                ObjC.Send(link.Annotation,"setDestination:",ObjC.Send(ObjC.Send(ObjC.Class("PDFDestination"),"alloc"),"initWithPage:atPoint:",target,link.Point));
            }
            // 书签也按页码记录。与 Windows 版一样不带到页面有变动的文件里。
            if(!same)ObjC.Send(doc,"setOutlineRoot:",ObjC.Send(ObjC.Send(ObjC.Class("PDFOutline"),"alloc"),"init"));
        }
        public bool Save(int flags,string file){
            FixLinks();
            // 关键词以数组写出时会多一个苹果专用的键，这里统一成文字。
            string keywords=GetInfo("Keywords");
            if(keywords!="")SetInfo("Keywords",keywords);
            bool ok;
            using(new QuietErrors())ok=ObjC.Is(doc,"writeToFile:",ObjC.Text(file))&&File.Exists(file);
            if(ok&&detachedFields)Console.Error.WriteLine(Json.Encode(new {note="从其他 PDF 加入的页面含表单域。填写的内容会显示，但这些域没有登记到新文件的表单里，可能无法继续填写。"}));
            return ok;
        }
    }
    public sealed class PdfPage {
        readonly IntPtr page;
        internal PdfPage(IntPtr p){page=p;}
        public int GetRotate(){return (int)ObjC.Send(page,"rotation");}
        public bool SetRotate(int angle){ObjC.Send(page,"setRotation:",(IntPtr)angle);return true;}
    }
}
