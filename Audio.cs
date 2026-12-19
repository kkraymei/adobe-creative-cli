using Map=System.Collections.Generic.Dictionary<string,object>;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

partial class Adobe {
    public const string AudioHelp = @"Adobe CLI · Adobe Audition
  adobe au status                         版本、当前文档与打开数量
  adobe au documents                      列出所有已打开的音频和会话
  adobe au formats                        支持的音频与工程格式
  adobe au open <文件>... [--apply]        打开音频、视频或 .sesx 会话
  adobe au save [--apply]                 保存当前文档
  adobe au save-as <新文件> [--apply]      另存为音频文件或 .sesx 会话
  adobe au export <新文件> [--apply]       导出/转换当前文档为音频文件
  adobe au close [--apply]                 仅关闭没有未保存更改的文档
  adobe au play | pause | stop [--apply]  控制当前文档播放
查询直接执行；写操作默认只预览，追加 --apply 才执行。
生成文件的结果含 outputs 数组。save-as/export 不覆盖已有文件。
需要 Audition 正在运行，且 io.github.kkraymei.adobecli 扩展已部署并启用。";

    static readonly string[] AudioExtensions={".wav",".mp3",".flac",".aif",".aiff",".m4a",".aac",".ogg",".wma",".mp2",".bwf",".w64",".caf"};
    static readonly string[] AuOpenExtensions=AudioExtensions.Concat(new[]{".sesx",".mp4",".mov",".mxf",".m4v",".avi",".mkv"}).ToArray();

    static void AuNeedInput(string path,string[] allowed,string what){
        AuNeed(File.Exists(path),"找不到输入文件："+path);
        AuNeed(allowed.Contains(Path.GetExtension(path).ToLowerInvariant()),what+"不支持格式 "+Path.GetExtension(path));
    }
    static void AuNeedOutput(string path,string[] allowed,string what){
        AuNeed(!String.IsNullOrWhiteSpace(path)&&path.IndexOf('\0')<0,"需要输出路径。");
        AuNeed(allowed.Contains(Path.GetExtension(path).ToLowerInvariant()),what+"不支持格式 "+Path.GetExtension(path)+"，可用："+String.Join(" ",allowed));
        string parent;
        try{parent=Path.GetDirectoryName(path);}catch(Exception){throw new ArgumentException("输出路径无效。");}
        AuNeed(!String.IsNullOrEmpty(parent)&&Directory.Exists(parent),"输出目录不存在："+parent);
        AuNeed(!File.Exists(path)&&!Directory.Exists(path),"输出文件已存在："+path);
    }
    static void AuNeed(bool ok,string message){if(!ok)throw new ArgumentException(message);}
    static Map AuBridge(string action,string path,string[] files=null){
        return Call(false,action,path??"","",0,"","","au",files??new string[0]);
    }
    static Map AuWithOutputs(Map result,string path){
        result["outputs"]=new List<object>{path};return result;
    }

    public static object Audio(string app,string[] argv){
        if(argv==null||argv.Length==0)return new {help=AudioHelp};
        string op=argv[0];
        if(op=="--help"||op=="help"||op=="-h"){
            AuNeed(argv.Length==1,"帮助命令不接受额外参数。");return new {help=AudioHelp};
        }
        var a=argv.Skip(1).ToList();int applyCount=a.Count(x=>x=="--apply");
        AuNeed(applyCount<=1,"--apply 只能出现一次。");bool apply=applyCount==1;if(apply)a.Remove("--apply");
        if(op=="status"||op=="documents"){
            AuNeed(!apply&&a.Count==0,op+" 是只读查询，不接受 --apply 或额外参数。");
            if(op=="status"&&Process.GetProcessesByName("Adobe Audition").Length==0)return new {running=false};
            Map r=AuBridge(op,null);r["running"]=true;
            if(op=="status"&&!r.ContainsKey("documents")&&r.ContainsKey("active")){
                var list=new List<object>();if(r["active"] is Map)list.Add(r["active"]);r["documents"]=list;
            }
            return r;
        }
        if(op=="formats"){
            AuNeed(!apply&&a.Count==0,"formats 是只读查询，不接受 --apply 或额外参数。");
            return new {audio=AudioExtensions,session=new[]{".sesx"},open=AuOpenExtensions,export=AudioExtensions};
        }
        if(op=="open"){
            AuNeed(a.Count>0,"adobe au open <文件>... [--apply]");
            var files=new List<string>();
            foreach(string raw in a){AuNeed(!raw.StartsWith("--"),"未知选项 "+raw);string p=Path.GetFullPath(raw);AuNeedInput(p,AuOpenExtensions,"打开");files.Add(p);}
            files=files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(!apply)return new {preview=true,action="open",files};
            Map r=AuBridge("open",files[0],files.ToArray());
            r["requested"]=files;return r;
        }
        if(op=="save"){
            AuNeed(a.Count==0,"adobe au save [--apply]");
            if(!apply)return new {preview=true,action="save"};
            return AuBridge("save",null);
        }
        if(op=="save-as"||op=="export"){
            AuNeed(a.Count==1&&!String.IsNullOrWhiteSpace(a[0]),"adobe au "+op+" <新文件> [--apply]");
            AuNeed(!a[0].StartsWith("--"),"未知选项 "+a[0]);
            string p=Path.GetFullPath(a[0]);
            AuNeedOutput(p,op=="save-as"?AudioExtensions.Concat(new[]{".sesx"}).ToArray():AudioExtensions,op=="save-as"?"另存为":"导出");
            if(!apply)return new {preview=true,action=op,output=p};
            Map r=AuBridge(op,p);Need(File.Exists(p)&&new FileInfo(p).Length>0,"Audition 没有生成预期文件。");return AuWithOutputs(r,p);
        }
        if(op=="close"){
            AuNeed(a.Count==0,"adobe au close [--apply]");
            if(!apply)return new {preview=true,action="close"};
            return AuBridge("close",null);
        }
        if(op=="play"||op=="pause"||op=="stop"){
            AuNeed(a.Count==0,"adobe au "+op+" [--apply]");
            if(!apply)return new {preview=true,action=op};
            return AuBridge(op,null);
        }
        throw new ArgumentException("未知 Au 操作："+op+"。运行 adobe au --help 查看帮助。");
    }
}



