using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

// 与 Illustrator、InDesign 的连接，以及 Photoshop 的 JSX 启动：Windows 通过 COM 和打开文件。macOS 用 Mac\DesignHost.cs，成员必须一致。
partial class Adobe {
    // CEP 扩展未就绪时让 Photoshop 执行一个 JSX 文件，结果由脚本写入响应文件。这里无从得知是否送达，只能等响应。
    sealed class PsScript:IDisposable {
        public const string Hint="";
        public PsScript(string file){Sys.OpenWith(Ps,Quote(file));}
        public void Check(){}
        public void Dispose(){}
    }

    sealed class DesignConnection {
        public string App;
        public object Instance;
        public string Target; // ProgID
    }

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

    static bool DesignInstalled(string app){
        foreach(var id in DesignProgIds(app))if(Type.GetTypeFromProgID(id)!=null)return true;
        return false;
    }

    static DesignConnection DesignConnect(string app,bool launch){
        var ids=DesignProgIds(app);
        foreach(var id in ids){
            try{
                var active=Marshal.GetActiveObject(id);
                if(active!=null)return new DesignConnection{App=app,Instance=active,Target=id};
            }catch(Exception){}
        }
        // InDesign 2026 可能未在 ROT 中登记，进程存在时重新获取单实例 COM 接口。
        if(!launch&&(app!="id"||!Sys.Running("InDesign")))return null;
        Exception last=null;
        foreach(var id in ids){
            var type=Type.GetTypeFromProgID(id);
            if(type==null)continue;
            try{
                var instance=Activator.CreateInstance(type);
                if(instance!=null)return new DesignConnection{App=app,Instance=instance,Target=id};
            }catch(Exception e){last=e;}
        }
        if(last!=null)throw new InvalidOperationException("无法通过 COM 启动 "+DesignProduct(app)+"："+last.Message);
        throw new InvalidOperationException("未注册 "+DesignProduct(app)+" 的 COM 自动化接口。");
    }

    static void DesignRelease(DesignConnection connection){
        if(connection==null||connection.Instance==null)return;
        try{if(Marshal.IsComObject(connection.Instance))Marshal.FinalReleaseComObject(connection.Instance);}catch(Exception){}
    }

    // 执行一段 ExtendScript，返回它最后一个表达式的文字。
    static string DesignSend(DesignConnection connection,string script){
        object raw;
        try{
            dynamic application=connection.Instance;
            // idScriptLanguage.idJavascript = 1246973031。
            if(connection.App=="ai")raw=application.DoJavaScript(script);
            else raw=application.DoScript(script,1246973031);
        }catch(Exception e){
            Exception inner=e.InnerException!=null?e.InnerException:e;
            throw new InvalidOperationException(DesignProduct(connection.App)+" COM 调用失败："+inner.Message);
        }
        return raw==null?"":Convert.ToString(raw,CultureInfo.InvariantCulture);
    }
}
