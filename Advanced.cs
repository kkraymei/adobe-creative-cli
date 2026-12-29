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
adobe pr volume A1 片段号|all 分贝 | audio-effects | audio-effect A1 片段号|all 效果名
adobe pr assemble 新序列名 --cuts 清单.json|-   按剪辑清单粗剪成新序列
adobe pr import-xml 序列.xml   导入 FCP7 XML 为新序列，回读片段入出点与离线状态
adobe pr new-project 新文件.prproj [--apply]    仅空会话；不覆盖文件，不关闭任何工程
adobe pr capabilities                      查询 native/ffmpeg 能力（不启动宿主）
adobe pr roughcut|mix-audio|deliver SPEC.json OUTPUT [--backend ffmpeg|auto] [--expect-plan SHA256] [--apply]
                                              离线媒体处理：纯切预览、混音、AAC/MP4 封装（不编辑 .prproj）
adobe pr verify-export 文件 [--audio-codec aac] [--container mp4|mov]  用本机 ffprobe 只读检查
adobe pr import-ae 工程.aep 合成名|*   以 Dynamic Link 导入 AE 合成（不渲染），已链接的跳过
adobe pr export 新文件.mp4 预设.epr | encode 新文件.mp4 预设.epr | save
adobe ae status | comps | layers 合成ID | comp 名称 宽 高 秒 帧率
adobe ae media 合成ID 文件 | text 合成ID 文字 | fade 合成ID 层号 秒
adobe ae frame 合成ID 秒 新文件.png | queue 合成ID 新文件 | jobs | render 新文件 | save-as 新文件.aep
adobe me status | formats | presets [关键词] | enqueue 源文件 预设.epr 新文件 | start all
adobe me wait 文件 [--timeout 秒] [--settle 秒]   等 ME 写完文件并核验，不需要任何 Adobe 界面
adobe br status | selected | scan 文件夹 | open 文件夹
adobe pdf status | info 文件.pdf | extract 文件.pdf 起始页 结束页 新文件.pdf
修改默认预览，--apply 执行。写入结果的 outputs 列出实际写出的文件，可用管道交给 --files -。轨道和片段从 1 开始。me start all 将启动整个队列。pr encode 把当前序列送进 Media Encoder 队列并开始编码，随后用 me wait 等成片。";
    // 每条命令只在这里登记一次：Args 供 Extra 校验参数，Flow 决定 Flow 步骤需要哪些宿主。
    enum CommandFlow{
        Offline,              // 本地查询或由子进程自行判断安装，不等待宿主
        OfflinePreviewAware,  // Lightroom 的本地只读命令；预览时沿用 offline-preview
        Host,                 // 默认宿主必须已安装并持续写入心跳
        HostOptional,         // 宿主运行时等待心跳；未运行时命令可本地回答
        PreviewOrHost,        // 预览在本地完成，执行前再等待宿主
        Installed,            // 默认宿主已安装即可，由命令自行启动或使用安装
        PreviewOrInstalled,   // 预览在本地完成，执行前核对默认宿主已安装
        PsBatch,              // 无动作的批处理预览离线；指定动作或执行时需要 PS
        AcrOpen,              // 预览离线；执行时先核对 Camera Raw，再等待 PS CEP
        LrPreset,             // list 需要 LR；apply 仅在执行或 --selected 时需要 LR
        LrSelected,           // 执行或 --selected 时需要 LR
        LrCall,               // 只读 SDK 方法、执行或 --selected 时需要 LR
        IedtTool,             // 只核对 IEDT 可执行文件
        AffinityTool,         // 只核对 affinity.exe；不接触 Affinity
        AffinityDoc           // 同上；加 --connect 才读写 Affinity 中打开的文档
    }
    sealed class CommandDef{
        public readonly string Args;
        public readonly bool Extra;
        public readonly CommandFlow Flow;
        public readonly string Backend;
        // false：只读本地文件，不发宿主请求，不占应用锁（me wait 可等一小时，期间其他 me 命令要能用）。
        // 不能由 Flow==Offline 推出：acr write 会写文件，ai artboards 会连接宿主。
        public readonly bool Locks;
        public CommandDef(string args,bool extra,CommandFlow flow,string backend,bool locks){Args=args;Extra=extra;Flow=flow;Backend=backend;Locks=locks;}
    }
    static CommandDef Def(string args,bool extra,CommandFlow flow,string backend=null,bool locks=true){return new CommandDef(args,extra,flow,backend,locks);}
    static Dictionary<string,CommandDef> BuildCommandMap(){
        var commands=new Dictionary<string,CommandDef>(StringComparer.Ordinal);
        Action<string,CommandDef> add=delegate(string key,CommandDef def){
            if(commands.ContainsKey(key))throw new InvalidOperationException("命令重复登记 "+key);
            commands.Add(key,def);
        };

        // After Effects / Media Encoder：Extra 的参数校验，执行前等待各自的 CEP 宿主。
        add("ae.status",Def("?",true,CommandFlow.Host));add("ae.comps",Def("?",true,CommandFlow.Host));add("ae.layers",Def("?i",true,CommandFlow.Host));
        add("ae.comp",Def("swwdf",true,CommandFlow.Host));add("ae.text",Def("is",true,CommandFlow.Host));add("ae.fade",Def("iid",true,CommandFlow.Host));
        add("ae.media",Def("ip",true,CommandFlow.Host));add("ae.frame",Def("izn",true,CommandFlow.Host));add("ae.queue",Def("in",true,CommandFlow.Host));
        add("ae.save-as",Def("n",true,CommandFlow.Host));add("ae.jobs",Def("?",true,CommandFlow.Host));add("ae.render",Def("n",true,CommandFlow.Host));
        // aerender 冷启动独立引擎：预览离线，执行前只核对 AE 安装，不等待 CEP 心跳。
        add("ae.aerender",Def(null,false,CommandFlow.PreviewOrInstalled,"native"));
        add("me.status",Def("?",true,CommandFlow.Host));add("me.formats",Def("?",true,CommandFlow.Host));add("me.presets",Def("?",true,CommandFlow.Offline,locks:false));
        add("me.enqueue",Def("pen",true,CommandFlow.Host));add("me.start",Def("s",true,CommandFlow.Host));
        // 只看文件：等 ME 写完并核验结构，不连接任何宿主。
        add("me.wait",Def(null,true,CommandFlow.Offline,locks:false));

        // Premiere Pro：Extra 命令检查参数；原生命令由 Execute/PrImport 校验。
        add("pr.create",Def("sp",true,CommandFlow.Host));add("pr.activate",Def("s",true,CommandFlow.Host));add("pr.append",Def("p",true,CommandFlow.Host));
        add("pr.effects",Def("?ti",true,CommandFlow.Host));add("pr.opacity",Def("tio",true,CommandFlow.Host));add("pr.trim",Def("tid",true,CommandFlow.Host));
        add("pr.move",Def("tim",true,CommandFlow.Host));// 音频：音量为片段增益（-96 至 +15 dB）；音频效果名用 pr audio-effects 查看（随界面语言）。
        add("pr.volume",Def("tkg",true,CommandFlow.Host));add("pr.audio-effects",Def("?",true,CommandFlow.Host));add("pr.audio-effect",Def("tks",true,CommandFlow.Host));
        add("pr.assemble",Def(null,false,CommandFlow.Host));add("pr.import-xml",Def(null,false,CommandFlow.Host));
        add("pr.import-ae",Def("ps",true,CommandFlow.Host));// AE 合成以 Dynamic Link 导入（AE-05 实测）
        add("pr.new-project",Def("n",true,CommandFlow.Host));add("pr.verify-export",Def("?",true,CommandFlow.Offline,"ffmpeg",locks:false));
        foreach(var op in new[]{"capabilities","roughcut","mix-audio","deliver"})add("pr."+op,Def(null,false,CommandFlow.Offline,"ffmpeg",locks:false));
        add("pr.export",Def("ne",true,CommandFlow.Host));add("pr.encode",Def("ne",true,CommandFlow.Host));add("pr.save",Def("",true,CommandFlow.Host));add("pr.fade",Def("tid",true,CommandFlow.Host));
        add("pr.status",Def(null,false,CommandFlow.Host));add("pr.sequences",Def(null,false,CommandFlow.Host));add("pr.bins",Def(null,false,CommandFlow.Host));
        add("pr.timeline",Def(null,false,CommandFlow.Host));add("pr.inspect",Def(null,false,CommandFlow.Offline,locks:false));add("pr.import",Def(null,false,CommandFlow.Host));add("pr.marker",Def(null,false,CommandFlow.Host));

        // Photoshop：动作、智能对象等走 Extra；基础读写走 Execute。
        add("ps.select",Def("zzzz",true,CommandFlow.Host));add("ps.subject",Def("",true,CommandFlow.Host));add("ps.mask",Def("",true,CommandFlow.Host));
        add("ps.curve",Def("c",true,CommandFlow.Host));add("ps.tone",Def("bb",true,CommandFlow.Host));add("ps.smart",Def("",true,CommandFlow.Host));
        add("ps.replace",Def("p",true,CommandFlow.Host));add("ps.duplicate",Def("s",true,CommandFlow.Host));add("ps.psd",Def("n",true,CommandFlow.Host));
        add("ps.actions",Def("?",true,CommandFlow.Host));add("ps.action",Def("ss",true,CommandFlow.Host));add("ps.batch",Def("*",true,CommandFlow.PsBatch));
        add("ps.status",Def(null,false,CommandFlow.Host));add("ps.docs",Def(null,false,CommandFlow.Host));add("ps.layers",Def(null,false,CommandFlow.Host));
        add("ps.open",Def(null,false,CommandFlow.Host));add("ps.export",Def(null,false,CommandFlow.Host));add("ps.show",Def(null,false,CommandFlow.Host));add("ps.hide",Def(null,false,CommandFlow.Host));

        // Bridge：status/scan 可离线；open 预览离线，执行前核对安装；其余查询依赖运行中的 Bridge。
        add("br.status",Def("?",true,CommandFlow.HostOptional));add("br.selected",Def("?",true,CommandFlow.Host));
        add("br.open",Def("r",true,CommandFlow.PreviewOrInstalled,"native"));add("br.scan",Def("?r",true,CommandFlow.Offline,locks:false));

        // PDF：旧 status/info/extract 由 Extra 执行；新增的本地 PDF 操作由 PdfPlus 执行。
        add("pdf.status",Def("?",true,CommandFlow.Offline));add("pdf.info",Def("?p",true,CommandFlow.Installed));add("pdf.extract",Def("piin",true,CommandFlow.Installed));
        foreach(var op in new[]{"merge","split","delete","rotate","reorder","insert","replace","metadata"})add("pdf."+op,Def(null,false,CommandFlow.PreviewOrInstalled));

        // Audition：formats 离线；status 在 AU 未运行时本地回答；其他写入预览离线、执行前等待 AU。
        add("au.status",Def(null,false,CommandFlow.HostOptional));add("au.documents",Def(null,false,CommandFlow.Host));add("au.formats",Def(null,false,CommandFlow.Offline,locks:false));
        foreach(var op in new[]{"open","save","save-as","export","close","play","pause","stop"})add("au."+op,Def(null,false,CommandFlow.PreviewOrHost));

        add("ai.artboards",Def(null,false,CommandFlow.Offline));
        add("id.preflight",Def(null,false,CommandFlow.Offline));
        // Illustrator / InDesign：查询离线；写入预览离线，执行前核对安装。
        foreach(var app in new[]{"ai","id"}){
            foreach(var op in new[]{"status","documents","docs"})add(app+"."+op,Def(null,false,CommandFlow.Offline));
            foreach(var op in new[]{"new","text","add-text","add","export","save"})add(app+"."+op,Def(null,false,CommandFlow.PreviewOrInstalled,"native"));
        }

        // Camera Raw：只有 open 需要 PS 与插件，其余操作直接读写本地文件。
        foreach(var op in new[]{"status","detect","read","inspect","write","save","create"})add("acr."+op,Def(null,false,CommandFlow.Offline));
        add("acr.open",Def(null,false,CommandFlow.AcrOpen));

        foreach(var op in new[]{"status","read","inspect","export","preset","batch","apply","rollback"})add("iedt."+op,Def(null,false,CommandFlow.IedtTool));
        foreach(var op in new[]{"doctor","capabilities","mcp-status","inspect","palette","script","v2"})add("affinity."+op,Def(null,false,CommandFlow.AffinityTool));
        foreach(var op in new[]{"doc","selection","layers","layer","shape","text"})add("affinity."+op,Def(null,false,CommandFlow.AffinityDoc));

        // Lightroom 的命令自带参数校验；这里登记哪些操作需要已安装的 Lightroom。
        add("lr.--version",Def(null,false,CommandFlow.OfflinePreviewAware));add("lr.tools",Def(null,false,CommandFlow.OfflinePreviewAware));
        foreach(var op in new[]{"status","selected","search","review","workflow","apply","rollback","import"})add("lr."+op,Def(null,false,CommandFlow.Installed));
        // 审批：人在交互终端输入摘要，或在对话中批准后由 AI 用 --code 记录；不接触 Lightroom。
        add("lr.approve",Def(null,false,CommandFlow.Offline));
        add("lr.preset",Def(null,false,CommandFlow.LrPreset));add("lr.call",Def(null,false,CommandFlow.LrCall));
        foreach(var op in new[]{"auto","develop","rate","export"})add("lr."+op,Def(null,false,CommandFlow.LrSelected));
        return commands;
    }
    static readonly Dictionary<string,CommandDef> CommandMap=BuildCommandMap();
    static bool IsExtraCommand(string key){CommandDef def;return CommandMap.TryGetValue(key,out def)&&def.Extra;}

    // 交互分级：告诉 AI 代理一条命令会不会占用桌面。等级从低到高：
    // headless 不需要任何 Adobe 界面；host 需要宿主已打开，只走脚本接口，不移动鼠标；
    // launch 会启动程序或把窗口带到前台（抢焦点）；human 可能出现必须由人处理的原生对话框。
    // 设置环境变量 ADOBE_MAX_INTERACTION 后，超过上限的命令在执行前以退出码 2 拒绝。
    enum Interaction{Headless=0,Host=1,Launch=2,Human=3}
    const string MaxInteractionVar="ADOBE_MAX_INTERACTION",InteractionKey="AdobeCli.Interaction",MaxInteractionKey="AdobeCli.MaxInteraction";
    static readonly string[] InteractionNames={"headless","host","launch","human"};
    static string InteractionName(Interaction level){return InteractionNames[(int)level];}
    static Interaction ParseInteraction(string text,string source){
        int i=Array.IndexOf(InteractionNames,(text??"").Trim().ToLowerInvariant());
        Need(i>=0,source+" 只能是 headless、host、launch 或 human。");
        return (Interaction)i;
    }
    static Interaction? MaxInteraction(){
        string v=Environment.GetEnvironmentVariable(MaxInteractionVar);
        if(String.IsNullOrWhiteSpace(v))return null;
        return ParseInteraction(v,MaxInteractionVar);
    }
    static readonly Dictionary<string,string> InteractionNotes=new Dictionary<string,string>(StringComparer.Ordinal){
        {"acr.open","通过 Photoshop 打开原片，Camera Raw 可能弹出显影对话框，需要人确认。"},
        {"br.open","Bridge 未运行时会启动它，可能出现「是否载入启动脚本」提示；已运行时会把 Bridge 窗口带到前台。"},
        {"ai.new","Illustrator 未运行时自动启动；已运行时按 host 处理。"},
        {"id.new","InDesign 未运行时自动启动；已运行时按 host 处理。"},
        {"cc.launch","--apply 启动 Adobe 程序，会抢焦点。"},
        {"ae.aerender","独立 aerender 进程，无窗口。"},
        {"pr.encode","--apply 时 Media Encoder 未运行会由 Premiere 启动它（launch）；已运行时按 host 处理。"},
        {"pr.import-ae","AE 合成以 Dynamic Link 导入当前工程；AE 以无窗口的 AfterFX -m 在后台运行（由 dynamiclinkmanager 启动）。已链接的合成跳过。"},
        {"me.wait","只轮询输出文件并做结构核验，不连接 Media Encoder。"},
        {"iedt","Sony Edit 运行在私有桌面，不占用用户桌面和焦点。"},
        {"iedt.apply","不带 --apply 只预览；--apply 执行已批准的 IEDT 计划（iedt batch|export|preset ... --plan 生成，iedt approve 批准）。"},
        {"iedt.rollback","不带 --apply 只预览；--apply 把计划新建的文件移到回收站，之后被改过的文件保留。"},
        {"affinity","写入须带 --approve <已批准预览的 planHash>；加 --connect 才接触 Affinity，它须已打开该 .af 文档并开启 MCP。"},
        {"lr.import","原位导入文件或文件夹（--path），或 --files 清单（须恰为所在文件夹的全部照片）；AI 与脚本用 --plan 生成计划，批准后 adobe lr apply，回滚从目录移除本次新导入的照片。"},
        {"lr.approve","由人在交互终端核对差异并输入摘要前 6 位；或在用户于对话中批准该计划后，由 AI 加 --code 摘要前6位 记录。"},
        {"lr.apply","--apply 执行已批准的计划：漂移检查、快照、写入、回读校验，只能执行一次；不带 --apply 只读批准状态。"},
        {"pdf","Windows 通过 Acrobat IAC 在后台处理，不打开文档窗口，焦点行为尚未逐项实测；macOS 用系统的 PDFKit，不启动任何软件。"},
        {"ps","Photoshop CEP 未就绪时，普通 ps 命令会以 JSX 方式启动 Photoshop（launch）；ADOBE_MAX_INTERACTION 低于 launch 或在 Flow 中时禁止这种启动。"}
    };
    static string InteractionNote(string key){
        string note;
        if(InteractionNotes.TryGetValue(key,out note))return note;
        int dot=key.IndexOf('.');
        return dot>0&&InteractionNotes.TryGetValue(key.Substring(0,dot),out note)?note:null;
    }
    // 最坏情况等级，不看宿主是否运行；Flow 解析计划时使用。
    static Interaction StaticInteraction(string key,CommandDef def){
        switch(key){
            case "acr.open":case "br.open":case "lr.approve":return Interaction.Human;
            case "ai.new":case "id.new":case "pr.encode":return Interaction.Launch;
            case "ae.aerender":return Interaction.Headless;
        }
        if(key.StartsWith("pdf.",StringComparison.Ordinal)||key.StartsWith("iedt.",StringComparison.Ordinal))return Interaction.Headless;
        if(key.StartsWith("ai.",StringComparison.Ordinal)||key.StartsWith("id.",StringComparison.Ordinal))return Interaction.Host;
        if(def!=null&&(def.Flow==CommandFlow.Offline||def.Flow==CommandFlow.OfflinePreviewAware||def.Flow==CommandFlow.IedtTool||def.Flow==CommandFlow.AffinityTool))return Interaction.Headless;
        return Interaction.Host;
    }
    // 不带 --apply 时在本地完成的预览，不接触宿主。
    static bool PreviewIsOffline(CommandDef def,IList<string> args){
        switch(def.Flow){
            case CommandFlow.PreviewOrHost:case CommandFlow.PreviewOrInstalled:case CommandFlow.AcrOpen:return true;
            case CommandFlow.LrSelected:return !args.Contains("--selected");
            case CommandFlow.PsBatch:return !args.Contains("--action");
            case CommandFlow.AffinityDoc:return !args.Contains("--connect");
        }
        return false;
    }
    static bool InteractionAppRunning(string id){
        try{
            var app=CcApps().FirstOrDefault(a=>a.Id==id);
            return app!=null&&CcRunning(app);
        }catch(Exception){return false;}
    }
    // args 为应用名之后的参数，args[0] 是操作名。dynamic=true 时按宿主当前是否运行细化等级。
    static Interaction CommandInteraction(string app,IList<string> args,bool apply,bool dynamic){
        if(args.Count==0)return Interaction.Headless;
        string op=args[0]??"";
        if(op.StartsWith("-",StringComparison.Ordinal)&&op!="--version"||op=="help")return Interaction.Headless;
        string key=app+"."+op;
        CommandDef def;
        if(!CommandMap.TryGetValue(key,out def))return Interaction.Host;
        if(!apply&&PreviewIsOffline(def,args))return Interaction.Headless;
        var level=StaticInteraction(key,def);
        if(dynamic&&(key=="ai.new"||key=="id.new")&&InteractionAppRunning(app))return Interaction.Host;
        // 预览只读 Premiere 状态；执行时 ME 已运行则不再启动程序。
        if(key=="pr.encode"&&(!apply||dynamic&&InteractionAppRunning("me")))return Interaction.Host;
        if(dynamic&&key=="br.open"&&InteractionAppRunning("br"))return Interaction.Launch;
        return level;
    }
    static ArgumentException InteractionError(string what,Interaction level,Interaction max){
        var e=new ArgumentException(what+" 的交互等级为 "+InteractionName(level)+"，超过 "+MaxInteractionVar+"="+InteractionName(max)+"。"+
            (level>=Interaction.Launch?"该操作会启动程序、抢焦点或需要人处理对话框。":"该操作需要宿主已打开。"));
        e.Data[InteractionKey]=InteractionName(level);
        e.Data[MaxInteractionKey]=InteractionName(max);
        return e;
    }
    static void RequireInteraction(string what,Interaction level){
        var max=MaxInteraction();
        if(max.HasValue&&level>max.Value)throw InteractionError(what,level,max.Value);
    }
    // 在分派前调用：超过上限的命令不会接触宿主或文件。
    static void GuardInteraction(string app,IList<string> args){
        var max=MaxInteraction();
        if(!max.HasValue||args.Count==0)return;
        var level=CommandInteraction(app,args,args.Contains("--apply"),true);
        if(level>max.Value)throw InteractionError("adobe "+app+" "+args[0],level,max.Value);
    }
    static object CommandsListing(string[] argv){
        Interaction? only=null;
        for(int i=0;i<argv.Length;i++){
            if(argv[i]=="--level"&&i+1<argv.Length&&!only.HasValue)only=ParseInteraction(argv[++i],"--level");
            else Need(false,"adobe commands [--level headless|host|launch|human]");
        }
        var rows=new List<Map>();
        foreach(var kv in CommandMap.OrderBy(k=>k.Key,StringComparer.Ordinal)){
            int dot=kv.Key.IndexOf('.');
            string app=kv.Key.Substring(0,dot),op=kv.Key.Substring(dot+1);
            var apply=StaticInteraction(kv.Key,kv.Value);
            var preview=PreviewIsOffline(kv.Value,new string[0])?Interaction.Headless:kv.Key=="pr.encode"?Interaction.Host:apply;
            if(only.HasValue&&apply!=only.Value)continue;
            var row=new Map{{"command",app+" "+op},{"interaction",InteractionName(apply)},{"preview",InteractionName(preview)}};
            if(app=="pr")row["backend"]=PrLocalCommand(op)?"ffmpeg":"native";
            string note=InteractionNote(kv.Key);
            if(note!=null)row["note"]=note;
            rows.Add(row);
        }
        if(!only.HasValue||only.Value==Interaction.Headless)
            rows.Add(new Map{{"command","job list|status|wait|cancel"},{"interaction","headless"},{"preview","headless"},{"note","读写 %APPDATA%\\AdobeCLI\\jobs；cancel 只终止 aerender、iedt 的进程树。"}});
        if(!only.HasValue||only.Value==Interaction.Launch)
            rows.Add(new Map{{"command","cc launch"},{"interaction","launch"},{"preview","headless"},{"note",InteractionNote("cc.launch")}});
        var max=MaxInteraction();
        return new Map{
            {"maxInteraction",max.HasValue?(object)InteractionName(max.Value):null},
            {"levels",new Map{
                {"headless","不需要任何 Adobe 界面"},
                {"host","宿主须已打开；只走脚本接口，不移动鼠标"},
                {"launch","会启动程序或把窗口带到前台"},
                {"human","可能出现必须由人处理的原生对话框"}}},
            {"count",rows.Count},{"commands",rows}};
    }
    // ---------- 选项解析公共函数 ----------
    // OptionHit/OptionValue 处理“--名 值”和“--名=值”两种写法；只接受空格写法的命令直接比较名字，不用 OptionHit。
    static bool OptionHit(string arg,string name){return arg==name||arg.StartsWith(name+"=",StringComparison.Ordinal);}
    // a[i] 须已由 OptionHit 命中。空格写法会把 i 移到值上；缺值返回 null，由调用方给出提示。
    static string OptionValue(IList<string> a,ref int i,string name){
        if(a[i].Length>name.Length)return a[i].Substring(name.Length+1);
        return i+1<a.Count?a[++i]:null;
    }
    static bool IntIn(string text,int min,int max,out int value){return Int32.TryParse(text,out value)&&value>=min&&value<=max;}
    // 从参数中取出“--名 值”并移除；没有该选项时返回 null。
    static string TakeOption(List<string> a,string name,string usage){
        int k=a.IndexOf(name);
        if(k<0)return null;
        Need(k+1<a.Count,usage);
        string value=a[k+1];a.RemoveRange(k,2);
        return value;
    }
    static string BackendOption(IList<string> a,ref int i){
        string mode=OptionValue(a,ref i,"--backend");
        Need(mode!=null,"--backend 需要 cep 或 uxp。");
        mode=mode.ToLowerInvariant();
        Need(mode=="cep"||mode=="uxp","--backend 只支持 cep 或 uxp。");
        return mode;
    }
    // --retries 与 --retry-delay-ms，宿主命令和 adobe flow 共用。usage 为 null 时逐项说明错误，否则一律提示用法。
    sealed class RetryOptions{
        public int Retries=HostDefaultRetries,DelayMs=HostDefaultRetryDelayMs;
        bool hasRetries,hasDelay;
        public static bool Hit(string arg){return OptionHit(arg,"--retries")||OptionHit(arg,"--retry-delay-ms");}
        public bool Take(IList<string> a,ref int i,string usage){
            if(OptionHit(a[i],"--retries")){Read(a,ref i,"--retries",HostMaxRetries,ref hasRetries,ref Retries,usage);return true;}
            if(OptionHit(a[i],"--retry-delay-ms")){Read(a,ref i,"--retry-delay-ms",HostMaxRetryDelayMs,ref hasDelay,ref DelayMs,usage);return true;}
            return false;
        }
        static void Read(IList<string> a,ref int i,string name,int max,ref bool seen,ref int target,string usage){
            Need(!seen,usage??name+" 只能指定一次。");
            seen=true;
            int value;
            Need(IntIn(OptionValue(a,ref i,name),0,max,out value),usage??name+" 需要 0 至 "+max+" 的整数。");
            target=value;
        }
    }
    static void ValidateArg(char key,ref string value){
        Need(!String.IsNullOrWhiteSpace(value)&&value.IndexOf('\0')<0,"参数为空。");
        if(key=='s')return;
        if(key=='k'){if(value=="all")return;key='i';}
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
            key=='d'?n>0&&n<=10800:key=='b'?n>=-100&&n<=100:key=='c'?n>=1&&n<=254:key=='o'?n>=0&&n<=100:key=='g'?n>=-96&&n<=15:key=='m'&&n!=0;
        Need(ok,"数值超出范围 "+value);
    }
    static object Extra(string app,string[] argv){
        string op=argv[0],key=app+"."+op;
        var values=argv.Skip(1).ToList();
        bool apply=values.Remove("--apply");
        var x=values.ToArray();
        CommandDef def;
        Need(CommandMap.TryGetValue(key,out def)&&def.Extra,"未知操作 "+key);
        if(key=="me.presets"){
            Need(!apply&&x.Length<=1,"me presets [名称]");
            string meExe=InstalledApp("me");
            if(meExe==null)throw new InvalidOperationException("找不到 Adobe Media Encoder 安装。");
            var p=Directory.GetFiles(Sys.MediaEncoderPresets(meExe),"*.epr",SearchOption.AllDirectories);
            return new {presets=p.Where(f=>x.Length==0||Path.GetFileName(f).IndexOf(x[0],StringComparison.OrdinalIgnoreCase)>=0).OrderBy(f=>f).ToArray()};
        }
        if(key=="me.wait"){Need(!apply,"me wait 只读，不需要 --apply。");return MeWait(x);}
        if(key=="pr.verify-export"){Need(!apply,"verify-export is read-only");return PrVerifyExport(x);}
        if(key=="ps.batch")return PsBatch(x,apply);
        string spec=def.Args;bool read=spec.StartsWith("?");
        if(read)spec=spec.Substring(1);
        Need(!apply||!read,"查询不需要 --apply。");
        Need(x.Length==spec.Length||key=="pr.create"&&x.Length>2,"参数数量不符。请查看 adobe --help");
        for(int i=0;i<x.Length;i++)ValidateArg(i<spec.Length?spec[i]:'p',ref x[i]);
        string ext=key=="ae.frame"?".png":key=="ae.save-as"?".aep":key=="ps.psd"?".psd":key=="pdf.extract"?".pdf":null;
        if(ext!=null)Need(x.Last().EndsWith(ext,StringComparison.OrdinalIgnoreCase),"需要 "+ext);
        if(app=="pdf"&&op!="status")Need(x[0].EndsWith(".pdf",StringComparison.OrdinalIgnoreCase),"需要 PDF。");
        if(key=="pr.new-project")Need(x[0].EndsWith(".prproj",StringComparison.OrdinalIgnoreCase),"需要新的 .prproj 路径。");
        if(key=="pr.encode")CheckPresetExtension(x[1],x[0]);
        if(key=="me.enqueue")CheckPresetExtension(x[1],x[2]);
        if(key=="me.start")Need(x[0]=="all","必须明确指定 all。");
        if(key=="pr.volume"||key=="pr.audio-effect")Need(x[0].StartsWith("A"),"需要音频轨道，如 A1。");
        if(key=="pr.import-ae")Need(x[0].EndsWith(".aep",StringComparison.OrdinalIgnoreCase),"需要 .aep 工程。");
        if(key=="br.status"&&!Sys.Running("Adobe Bridge")){
            string br=Br;
            return new {installed=br!=null,running=false,version=Sys.AppVersion(br,false)};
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
            Sys.OpenWith(br,Quote(x[0]));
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
            if(op=="new-project"){
                Need(project==""&&Field(st,"project")==""&&seq=="","请先自行关闭所有工程；new-project 不关闭或覆盖已打开的工程。");
                if(!apply)return new {preview=true,operation=key,args=x,target=st};
                return Call(false,op,"","",0,"","","pr",x);
            }
            Need(project!="","需要已保存的工程。");
            if(op!="create"&&op!="activate"&&op!="save"&&op!="import-ae")Need(seq!="","请激活序列。");
        }
        if(!read&&!apply)return new {preview=true,operation=key,args=x,target=st};
        bool meReady=key=="pr.encode"&&MeReady();string meState;
        if(meReady)DialogGate("me");
        bool meBusy=meReady&&MeRunning(out meState)==true;
        // ME 已在运行时告诉宿主脚本不必再启动它：launchEncoder() 会把 ME 窗口拉到前台。
        var done=Call(ps,op,"",doc,0,project,seq,app,meReady?x.Concat(new[]{"me-running"}).ToArray():x);
        if(key=="pr.encode")PrEncodeConfirm(done,Field(done,"pending")!=""?Field(done,"pending"):x[0],meReady,meBusy);
        return done;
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
        var seen=new HashSet<string>(Sys.Paths);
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
            else if(a=="--width"){Need(i+1<argv.Length&&IntIn(argv[i+1],1,30000,out width),"宽度必须为 1 至 30000 像素。");i++;}
            else if(a=="--action"){Need(i+2<argv.Length,usage);set=argv[++i];name=argv[++i];Need(!String.IsNullOrWhiteSpace(set)&&!String.IsNullOrWhiteSpace(name),"动作组和动作名不能为空。");}
            else{Need(!a.StartsWith("--"),"未知选项 "+a);pos.Add(a);}
        }
        Need(pos.Count==(list==null?2:1),usage);
        string output=Path.GetFullPath(pos[pos.Count-1]).TrimEnd(Path.DirectorySeparatorChar);
        Need(Directory.Exists(output),"输出文件夹不存在，请先创建。");
        string[] files;
        if(list==null){
            string source=Path.GetFullPath(pos[0]).TrimEnd(Path.DirectorySeparatorChar);
            Need(Directory.Exists(source),"源文件夹不存在。");
            Need(!Sys.SameFile(source,output),"输出文件夹不能与源文件夹相同。");
            files=Directory.GetFiles(source).Where(f=>!Sys.Junk(f)&&PsImages.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();
            Need(files.Length>0,"源文件夹里没有可打开的图像（"+String.Join(" ",PsImages)+"）。");
        }else{
            // 清单保持原顺序。逐个核对存在、格式，且不能位于输出文件夹。
            files=ReadFileList(list).ToArray();
            var missing=files.Where(f=>!File.Exists(f)).Select(Path.GetFileName).ToArray();
            Need(missing.Length==0,"清单中的文件不存在："+String.Join(", ",missing.Take(5)));
            var bad=files.Where(f=>!PsImages.Contains(Path.GetExtension(f).ToLowerInvariant())).Select(Path.GetFileName).ToArray();
            Need(bad.Length==0,"清单中有不支持的格式："+String.Join(", ",bad.Take(5)));
            Need(!files.Any(f=>Sys.SameFile(Path.GetDirectoryName(f).TrimEnd(Path.DirectorySeparatorChar),output)),"输出文件夹不能包含清单里的源文件。");
        }
        Need(files.Length<=BatchLimit,"一次最多 "+BatchLimit+" 个文件，当前 "+files.Length+" 个，请分批。");
        var pairs=files.Select(f=>new {source=f,output=Path.Combine(output,Path.GetFileNameWithoutExtension(f)+"."+format)}).ToArray();
        var dup=pairs.GroupBy(p=>p.output,Sys.Paths).Where(g=>g.Count()>1).Select(g=>Path.GetFileName(g.Key)).ToArray();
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
        var type=PdfDocType();
        if(op=="status")return new {registered=type!=null,running=Sys.Running("Acrobat"),engine=PdfEngine};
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
            }finally{dst.Close();PdfRelease(dst);}
        }finally{if(opened)source.Close();PdfRelease(source);}
    }
}
