# Adobe Creative CLI 1.0.0 · Windows 实用手册

导出前可按[导出文件规范](EXPORTS.md)选择目录、命名模板、版本和验收方式。

**macOS 版见 [Mac/README.md](Mac/README.md)，PDF 和 Sony 显影已实测，其余只通过离线测试，没有在真实 Adobe 软件上验证。** 以下内容针对 Windows 版。

先在项目目录运行 `.\build.ps1` 生成 `adobe.exe`，再用 `.\deploy-cep.ps1 -Install` 安装扩展。运行 `adobe --help` 可查看命令行格式。该工具由本地 C# 程序、Lightroom Lua 插件、Photoshop JSX 和 CEP 扩展组成。MCP 仍可单独使用，执行本工具无需启动 MCP 服务。

## Premiere：静默媒体后端

`adobe pr capabilities` 查看后端能力；`pr roughcut`（低分辨率粗剪预览）、`pr mix-audio`（增益、响度标准化、限幅与 AAC）、`pr deliver`（原 H.264 视频包复制与 AAC/MP4 交付）可通过本机 FFmpeg 后端运行，无需启动 Premiere。查看 [Premiere 工作流与 JSON 规格](PREMIERE-WORKFLOW.md)。原生工程、特效和 EPR 导出仍由 Premiere 执行；不自动降级。写入仍需 `--apply`。

## 更新 CLI

`adobe --version` 与 `adobe lr --version` 当前统一为 `1.0.0`。更新子命令把项目 ID `adobe` 和当前版本交给安装根目录的共享脚本 `creative_update.py`，面向用户的更新说明由共享文档 `UPDATE.md` 随安装包分发。

```powershell
adobe update                 # 默认升级，按共享更新器的提示操作
adobe update --check         # 只检查是否有新版本
adobe update --rollback      # 回滚到上一版本
adobe update --json          # 使用共享更新器的 JSON 输出
adobe update --yes           # 跳过确认（仅用于已经确认的自动化调用）
adobe update --auto          # 静默检查，stdout 留空，只在 stderr 显示提醒
```

`adobe update` 的普通调用沿用共享脚本的交互和退出码；参数错误由 CLI 在启动脚本前以退出码 2 拒绝。`--auto` 会丢弃共享脚本的 stdout，并把 stderr 原样留给用户。

自动检查采用显式启用。仅在进程使用交互终端（stdin 与 stderr 都未重定向）、环境变量 `CREATIVE_UPDATE_ADOBE` 为非空且不是 `0`、`false`、`off`、`no`（不区分大小写，推荐设为 `1`）时，普通命令才会在启动前调用 `creative_update.py adobe 1.0.0 --auto`；共享脚本再核对终端条件，并在有新版本时静默升级、仅在 stderr 提醒。帮助、版本、元数据查询、`update` 自身和 Flow 子进程不会触发自动检查；自动检查的退出码不会改变原命令。未配置变量、缺少共享脚本或 Python 时，普通命令照常运行。

Windows 上 PATH 中的 `python.exe` 若来自 `Microsoft\WindowsApps` 商店占位则会被跳过。CLI 接着使用 PATH 中的其他真实 Python，或查找 `CONDA_PREFIX`、`%USERPROFILE%\.conda\envs\adobecli\python.exe`、`%LOCALAPPDATA%\Programs\Python\Python314\python.exe` 及其他已安装的 Python 3。macOS 查找可用的 `python3`。Windows 的 `adobe.exe` 正在运行时，共享更新器可先重命名旧程序，再放入新版本；更新接入层不会长期占用 exe 文件句柄。

## 操作约定

- 用普通用户的 PowerShell 7 运行。含空格的路径加引号。命令返回 JSON。退出码 0 表示命令成功，1 表示运行错误，2 表示参数或目标不符合要求，LR 的 3 表示可能部分完成。
- 修改类操作通常默认预览，追加 `--apply` 执行。PS、PR 和 AE 执行时会重新获取当前目标。不要在预览和执行之间切换文档、项目、序列或图层。PS、PR 的编辑不会自动保存。超时后先检查现场，避免重复执行。建议先用副本。
- 带 `--apply` 的命令、`adobe flow` 和 `me wait` 运行期间阻止系统空闲睡眠，屏幕仍可关闭。**长任务请插电：** 用电池时 Windows 会在睡眠超时再过 5 分钟后终止这类请求，任务随电脑睡眠冻结，唤醒后才继续。按电源键、合盖或手动睡眠也不受阻止。这些命令用电池运行满 10 秒后，stderr 会出现一次 `{"note":…}` 提醒插电；之后才拔掉电源的，约一分钟内提醒。错误仍在 stderr 最后一行。
- 写入类命令执行后，结果里的 `outputs` 列出本次实际写出的文件，包括 ps export、psd、batch，ae frame、save-as、render，pr export、save 和 pdf extract。`ps batch` 和 `pr import` 的 `--files` 可读清单文件，`--files -` 从管道读取；清单可以是每行一个路径（`#` 开头为注释），也可以是上一条命令的 JSON，会取其中的 outputs、files、exported 或 paths。
- `adobe doctor` 仅检查文件或组件注册。实时查询需先打开对应软件并完成启动。PS 可由命令启动。CEP 扩展同时监听初始化与激活事件。若无回复，先检查模态对话框，再检查扩展部署状态。Premiere 里的 Adobe CLI 是不可见扩展，没有面板和菜单项，随 Premiere 自动启动。旧版留下的空白浮动面板关掉一次、正常退出 Premiere 即可。
- 默认使用本机已安装的 Adobe 应用，不绑定安装年份。仅在可信的 Windows 账户下运行。不要将通信目录、用户令牌、私人媒体和应用配置打包分享。

### 交互分级与无人值守

给 AI 代理调用时，先用 `adobe commands` 查看每条命令会不会占用桌面。每条命令登记一个交互等级，从低到高：

| 等级 | 含义 | 例子 |
|---|---|---|
| `headless` | 不需要任何 Adobe 界面 | `cc list`、`pr inspect`、`br scan`、`acr read/write`、`me presets`、`ae aerender`、`pdf` 页面操作、`iedt`、`affinity`（不带 `--connect`） |
| `host` | 宿主须已打开；只走脚本接口，不移动鼠标 | PS、PR、AE、ME、AU、Bridge 查询与编辑，`adobe lr`，AI/ID 查询与编辑 |
| `launch` | 会启动程序或把窗口带到前台（抢焦点） | `cc launch --apply`；AI/ID 未运行时的 `new --apply`；Bridge 已运行时的 `br open --apply`；PS CEP 未就绪时的 JSX 自动启动 |
| `human` | 可能出现必须由人处理的原生对话框 | `acr open --apply`；Bridge 未运行时的 `br open --apply` |

本地完成的预览（不带 `--apply`）按 `headless` 计。`adobe commands --level human` 只列某一级。

设置环境变量 `ADOBE_MAX_INTERACTION` 后，超过上限的命令在接触宿主或文件之前就以退出码 2 拒绝，错误 JSON 带 `interaction` 与 `maxInteraction`。AI 无人值守时建议设为 `host`：宿主须由你事先打开，CLI 不会启动程序、抢焦点或停在需要点击的对话框上。

~~~powershell
$env:ADOBE_MAX_INTERACTION = 'host'
adobe commands --level launch
adobe ps status        # PS CEP 未就绪时报 heartbeat-unavailable，不会自动启动 Photoshop
~~~

`adobe iedt` 总是让 Sony Edit 在私有桌面运行，与 `IEDT_SILENT` 的设置无关；想看到 Edit 界面时直接运行 `iedt.exe`。`adobe iedt batch --apply` 只完成一部分时退出码为 3，stdout 的 JSON 带 `outputs`、`failed` 和 `items`；一张都没完成时为 1，错误 JSON 带 `failed` 和 `items`。

`adobe affinity` 调用与本项目并列的 `affinity-creative-cli`（或 `AFFINITY_EXE` 指定的 `affinity.exe`），参数与原命令相同。只有带 `--connect` 的命令才接触 Affinity，它须已打开对应的 `.af` 文档并开启 MCP。写入先预览，把结果给用户看，得到批准后加 `--approve <planHash 前 12 位以上>`：

~~~powershell
adobe affinity layers inspect --document D:\设计\海报.af --connect
adobe affinity layer rename --document D:\设计\海报.af --node 0/1 --name 标题 --connect   # 返回 planHash
adobe affinity layer rename --document D:\设计\海报.af --node 0/1 --name 标题 --connect --approve <哈希> --apply
~~~

Flow 的 Affinity 写入步骤把 `--approve <哈希>` 写在 `run` 里，不写 `--apply`。只要有一个 Affinity 写入步骤没带哈希，`flow --apply` 就在第一步之前拒绝整份计划；批准后文档或参数变了，执行到该步时停止。`open`、`launch` 会占用桌面，不经 `adobe` 转发，请直接用 `affinity.exe`。

Flow 同样遵守：设置上限后，`flow --apply` 和预览在运行第一步之前就核对全部步骤，任何一步超限则整份计划不执行。不论是否设置上限，`human` 级步骤默认不能进入计划，确认有人值守时在该步写 `"allowHuman": true`。`flow --check` 和执行报告的每一步都带 `interaction`。

宿主脚本在每个请求期间关闭对话框，结束后恢复原设置：Photoshop 设 `displayDialogs=NO`，After Effects 用 `beginSuppressDialogs`，Illustrator 设 `DONTDISPLAYALERTS`，InDesign 设 `NEVER_INTERACT`。Premiere、Media Encoder、Audition 与 Bridge 没有对应的脚本开关，仍可能被原生对话框阻塞；CLI 会识别这类弹窗并报错（见下），但不会替你点击或关闭。CEP 端的改动需要重新部署 `Premiere\actions.jsx` 与 `Premiere\ps.jsx` 并重启宿主后生效。CLI 唯一主动关闭的窗口仍是带本次暂存前缀的 PS 导出错误框，用窗口消息完成，不移动鼠标。

宿主弹窗检测：

- 发送前已有弹窗：约 3 秒后报错，命令没有发出（`delivered: false`），处理弹窗后可以重试。
- 只读查询执行中出现弹窗：同样约 3 秒后报错。
- 写入、导出和 `me wait` 执行中：弹窗画面静止且宿主几乎不占 CPU 达 30 秒才报错，因此导出进度窗口不会被误报。命令已经交给宿主（`delivered: true`），先处理弹窗并核对结果，不要直接重发。
- 等到超时时仍有窗口开着，也会报告是哪个窗口。

`adobe lr` 的提醒与错误也是 JSON，每行一个：提醒为 `{"note":…}`，错误为 `{"error":…}`，在最后一行。Lightroom 只有 `adobe lr` 这一个入口，独立的 `lr.exe` 已取消。

错误带 `retryReason: "host-dialog"` 和 `dialogs`（标题、文字、按钮、截图路径）。Adobe 自绘的弹窗读不到文字，要看截图；截图在 `%APPDATA%\AdobeCLI\dialog-*.png`，每个应用只留最近一次，可能含工程名或画面内容。`ae aerender` 在私有桌面运行，不走这套检测。

### 完成凭证

带 `--apply` 的执行结果附带 `completion`，说明这一步完成到了哪个阶段。AI 只应在 `verified` 时把产物交给下一步：

| `stage` | 含义 |
|---|---|
| `submitted` | 请求已写出，但宿主没有认领（错误 JSON 中 `delivered:false`） |
| `claimed` | 宿主已认领，结果不明（错误 JSON 中 `delivered:true`）；先检查宿主再决定 |
| `completed` | 宿主报告成功；没有产物文件，或产物格式只能确认存在且非空（如 .aep、.prproj、.xmp） |
| `verified` | 每个 `outputs` 文件都通过独立的结构检查 |

结构检查只读文件头尾：JPEG 起止标记、PNG 签名与 IEND、MP4/MOV 的 ftyp/moov/mdat、PDF 的 `%PDF-` 与 `%%EOF`、PSD 的 `8BPS`、TIFF 字节序头、WAV 的 RIFF/WAVE。`completion.outputs` 列出每个文件的字节数、检查项和结果。任一产物未通过时结果照常输出，退出码为 3。这些检查不解码画面或音频，不能发现内容错误；需要像素或帧级确认时另行解码。`adobe lr` 有自己的回执与回读校验，不附带 `completion`。

### 异步任务

长任务可加 `--async` 在后台执行，命令立即返回任务 ID，不必让调用方阻塞几十分钟：

~~~powershell
adobe ae aerender D:\v\t.aep "合成 1" D:\v\t.mp4 --apply --async   # 返回 {"job":"…","stage":"submitted"}
adobe job wait <任务ID> --timeout 60000   # 结束后返回原命令的结果与退出码；超时返回 timedOut:true、退出码 1
adobe job status <任务ID>
adobe job list
adobe job cancel <任务ID>                 # 仅 aerender、iedt
~~~

适用命令：`ae aerender`、`ae render`、`pr export`、`ps batch`、`ps export`、`iedt batch`、`iedt export`，且必须同时带 `--apply`；预览请直接运行。任务记录在 `%APPDATA%\AdobeCLI\jobs\<ID>`，`result.json` 保存原命令的完整结果、退出码与 `stage`。后台进程用隐藏窗口启动，不继承调用方的输出管道，也不抢焦点；它与同步执行走同一条路径，锁、重试、交互上限和产物核验都不变。

`cancel` 只终止 CLI 自己拥有的进程树（aerender、IEDT）。被取消的 aerender 可能在输出目录留下 `adobecli-render-<ID>` 暂存文件，可按名称删除。PS、PR、AE 队列渲染在宿主内执行，无法安全取消：已认领的任务会继续运行，强行停止等待还可能留下宿主稍后才认领的请求，所以 CLI 拒绝取消，请等它结束或在宿主界面处理。执行进程意外退出且没有写回结果时状态为 `lost`，先检查宿主与输出再决定是否重新提交。Flow 步骤不能用 `--async`。

### 宿主瞬时重试与导出暂存

宿主命令和 `flow` 支持 `--retries 0..10` 与 `--retry-delay-ms 0..5000`。`--retries` 是首次尝试之外的最大重试次数，默认 3；延迟以毫秒计，默认 300，每次失败后加倍，单次最多等待 5000 毫秒。默认预算总计约 2.1 秒，用于覆盖宿主短暂启动竞争；更长的真实任务应显式提高预算或在任务结束后再提交。`--retries 0` 关闭额外重试。两个选项可写成 `--retries 3` 或 `--retries=3`，不能重复指定。

自动重试只用于两类情况：

- **请求尚未送达宿主。** 例如同一应用的另一条命令正在执行（先排队最多 10 秒，仍占用则报 `app-busy`；`me wait`、`me presets`、`pr inspect`、`br scan`、`au formats` 只读本地文件，不受影响）、同一应用还有 `*.running` 标记、UXP 请求已在队列中、Flow 等待 PS 心跳超时、CEP 扩展暂时未认领请求。CEP 到认领期限后，CLI 会先把本次 `*-request.json` 原子重命名到唯一的 `*-<id>.withdrawn` 路径。只有移动成功才确认宿主没有认领，清理私有文件后再按预算重试；移动时发现原请求已消失，说明宿主抢先认领，CLI 会继续等待结果。若文件仍存在却因共享冲突或权限无法撤回，CLI 返回 `retryReason: "withdraw-failed"`、`delivered: true`、`retryable: false`、`attempts: 1`，不会猜测请求未送达。已被宿主认领后发生的超时、结果不明或响应丢失不会自动重放，仍会保留运行标记供排查。
- **送达后仍可安全重放。** 只读查询收到宿主错误后可以在预算内重试。`ps export` 是唯一在受理后仍可重试的写入：每次尝试都写入目标目录下唯一的隐藏暂存文件 `.adobecli-export-<32位ID>.<扩展名>`，只有宿主报告成功且暂存文件存在时才将它移动到用户指定的最终路径。失败的尝试会尝试删除自己的暂存文件；若文件仍被宿主占用，可能留下隐藏文件，但不会占用最终路径。最终文件不会出现半成品，也不会覆盖执行期间他人新建的同名文件。

真实 Photoshop 在保存失败时可能先弹出原生模态错误框，ExtendScript 在错误框关闭前不会返回。`ps export` 在等待期间会低频检查 Photoshop 的 `PSDialogBox`。只有消息正文明确包含**本次尝试唯一暂存文件前缀**（至少 `.adobecli-export-` 加 8 位本次随机 ID），且提供“确定/OK”类确认按钮时才点击该按钮。这样 Photoshop 会把本次失败返回给 CLI，错误框不会一直阻塞重试；确认动作只会命中当前导出的唯一暂存名，不会关闭文档保存询问、其他脚本或其他应用的对话框。宿主连续失败时每次都会单独确认本次错误框，并用完预算后返回结构化错误。

`ps export` 的最终文件名、扩展名和 `outputs` 仍是用户指定的路径，暂存细节不会泄露到正常结果。若请求已被认领但超时，或导出完成时最终路径恰好被占用，CLI 不会重试该次结果，错误 JSON 的 `staging` 给出可能保留完整输出的隐藏文件位置。检查后再决定恢复或重新导出。`ps batch`、`pr export`、`ps tone`、图层编辑等已经交付的写入不会自动重放，因为它们可能已经部分生效；它们仍可享受未送达阶段的瞬时重试。

若 Photoshop 已完成导出，但文件占用、权限或其他 I/O 错误导致暂存文件无法移动到目标路径，CLI 返回 `retryReason: "staging-commit-failed"`、`delivered: true`、`retryable: false` 和 `staging`，不会再次导出。解除占用或修正权限后，检查暂存文件是否完整，并确认目标路径仍为空，再手动移动文件。

发生过重试且最终成功时，结果会多出 `attempts` 和 `retried`；关闭过本次导出错误框时还包含 `dialogsDismissed`。最终失败的结构化错误可以包含 `retryable`、`delivered`、`retryReason`、`attempts`、`retriesExhausted`、`staging`、`dialogs` 和 `dialogsDismissed`。例如 `delivered: true` 且 `retryable: false` 表示继续自动重发并不安全，应先检查 Photoshop 的实际状态。

## Creative Cloud 本机管理

这些查询只读本地注册表、文件和进程。无需打开 Creative Cloud，也不会向宿主发送命令。

~~~powershell
adobe cc list                     # 安装路径和应用代号
adobe cc versions                 # 读取 EXE 版本
adobe cc status                   # 区分已安装、运行中、CEP 心跳和 PS UXP 心跳
adobe cc plugins                  # 按清单路径列出 CEP 和 UXP，同一 ID 可能有多个副本
adobe cc doctor                   # 汇总安装缺失项和插件清单数
adobe cc ready ps pr --timeout 0  # 立即检查两款宿主，不启动它们
adobe cc launch ps pr             # 只预览
~~~

应用代号为 cc、ps、pr、ae、me、au、br、lr、ai、id、pdf。`cc`、`doctor`、Photoshop 的 JSX 回退以及 Media Encoder 预设、Bridge 等适配器共用同一套应用发现：每款优先使用本机注册的 App Paths，再查 Program Files 下的 Adobe 目录，只接受存在的程序文件。多版本共存时先核对 `adobe cc list` 返回的路径。

`ready` 仅适用于 ps、pr、ae、me、au、br。所有指定宿主都要运行，且各自的 CEP 心跳必须来自本次进程并在 6 秒内更新。默认等待 3000 毫秒，范围 0–60000，超时返回 JSON 和退出码 1。其余应用的 `status.ready` 为 null。PS 的 `uxpReady` 单列。心跳无法排除界面弹窗或脚本忙碌。

给 `cc launch` 追加 `--apply` 会实际启动指定程序，跳过已检测到运行的实例。Adobe 应用可能自行联网，需要保持离线时请仅使用预览。CLI 不修改网络设置。Flow 复用本地状态检查，不会自动执行 cc launch。

## CEP 重启排查

- 用 `adobe br status` 测试 Bridge。若主窗口被禁用，检查「是否要立即载入脚本」等提示，按实际信任情况自行处理。CLI 不会替你确认启动脚本。仅返回 running=false 表示宿主未运行。
- PS 会检查心跳时间是否晚于当前进程启动时间，避免沿用旧会话。普通 PS 命令仍可回退到 JSX。
- PS、PR、AE、ME、BR 的 status 最多等待 60 秒认领，AU 保留 20 秒。其他 CEP 请求有效期仍为 20 秒。已认领的导出和渲染沿用各自执行期限。已认领后的超时不会自动重放；未认领请求通过原子撤回确认归属，只有撤回成功才由外层重试预算决定是否等待后重新提交，无法撤回时按 `withdraw-failed` 停止。
- CEP 的请求、响应和在途标记都带应用前缀，例如 `pr-request.json`、`pr-<id>.running`、`pr-<id>.json`。CLI 只检查当前应用的请求文件和 `<app>-*.running`，一个应用导出中或残留锁不会挡住其他应用；同一应用的重复提交仍会被拒绝。超时后先核对宿主界面、日志和实际输出，不要盲目删除标记或重放写入。旧版扩展写无前缀的 `<id>.running`；切换时须同时部署新版 `Premiere\bus.js` 并重载扩展。UXP 继续使用独立的 `uxp-ps-request.running`。

## Photoshop UXP 概念验证（实验性 0.1.0）

默认命令继续使用已经验证的 CEP/JSX 通道，新增 `--backend uxp` 显式选择实验性 UXP 后端。目前只有 Photoshop 有 UXP 通道，已在真实 Photoshop 2026 27.4.0 与 UXP 9.2.0 上跑通只读查询和图片导出。它仍是范围有限的原型，不要作为生产默认值。

~~~powershell
adobe doctor --backends
adobe ps status --backend uxp
adobe ps docs --backend uxp
adobe ps layers --backend uxp
adobe ps export "D:\out\preview.jpg" --width 1280 --backend uxp --apply
adobe ps status --backend cep
~~~

`doctor --backends` 报告 CEP 是否安装、Photoshop CEP 心跳是否新鲜，以及 UXP 开发插件是否安装、是否写出心跳。`--backend` 可写在 `ps` 后任意位置，也支持 `--backend=uxp`。原型实现了 `status`、`docs`、`layers` 和 `export`，前三种只读动作返回结构与 CEP 版对齐。`export` 支持 `.jpg`、`.jpeg` 和 `.png`，只在副本上限宽、合并和保存，不放大原图，不覆盖已有输出，不修改源文档。Flow 步骤可显式指定这四种 UXP 操作。其余 Photoshop 动作和 `batch` 尚未迁移到 UXP，对它们使用 `--backend uxp` 会返回 `Unsupported action`。显式 UXP 未就绪时不会悄悄回退到 CEP，只有默认值或 `--backend cep` 才走现有通道。

通信目录仍是 `%APPDATA%\AdobeCLI`，UXP 使用独立的 `uxp-ps-ready.json`、`uxp-ps-request.json`、`uxp-ps-request.running`、`uxp-ps-response.json` 和 `uxp-ps.log`。插件启动后每 1 秒写心跳，每 30 ms 轮询；认领请求用原子改名，响应先写临时文件再发布，并用请求 ID 防止读到旧包。CLI 只有看到 6 秒内的合法心跳才选 UXP，`status` 认领窗口为 60 秒，其他动作 20 秒；已认领后绝不自动重试写操作。

插件源码在 `Uxp\Photoshop`，部署副本在 `%APPDATA%\Adobe\UXP\Plugins\External\io.github.kkraymei.adobecli.uxp_0.1.0`。文件夹名必须为 manifest 的 `id` 加下划线和版本号。UXP 的 `require('path')` 在本机不可用，多个 `fs` 同步方法也缺失，因此插件采用纯字符串路径、`fs.readFileSync/writeFileSync` 和 Promise 版 `fs.rename/mkdir/lstat/unlink`。它用 `os.homedir()` 定位用户目录，因为 UXP 中的 `process.env.APPDATA` 没有提供可用值。

本地开发加载需要开发者模式：在 Photoshop 的插件设置启用开发者模式，并由管理员创建 `C:\Program Files\Common Files\Adobe\UXP\developer\settings.json`，内容为 `{"developer":true}`。项目提供 `Uxp\Enable-DeveloperMode.ps1` 供管理员 PowerShell 运行，它会保留已有无关字段。该全局开关会放宽本机 UXP 开发插件的加载限制。撤销时关闭 Photoshop，删除或恢复该目录中的 `settings.json.adobecli-backup`，并将 `UIPrefs.psp.adobecli-before-uxp` 备份恢复为 `UIPrefs.psp`。

### Photoshop 重启后恢复 UXP

PS 重启后，未签名插件可能尚未就绪。首次直接使用 `adobe ps status --backend uxp` 等显式 UXP 命令时，CLI 会核对 PS 进程启动时间和插件心跳。若需要恢复，CLI 只对已经运行的 PS 尝试加载一次，默认最多等待 20 秒。无需常驻服务或手工开两个终端。

~~~powershell
adobe uxp recover                     # 只读诊断，查看 reason
adobe uxp recover --apply --timeout 20000
node Uxp\Loader\load.mjs --check       # 仅检查本机模块，需在项目根目录运行
~~~

PS 未开、上个请求仍在队列中、已有恢复任务或进程发生变化时不会继续重载。发生超时请检查心跳和日志，避免重复发送写请求。恢复使用项目的 `Uxp\Photoshop\manifest.json` 和 `Uxp\Loader` 下锁定的第三方社区包 `@adobe-fixed-uxp/uxp-devtools-cli@1.6.7` 及 core 1.6.6。开发服务仅临时监听 127.0.0.1 的 14001 端口，进程退出即停止。若端口被占用，不会连接或关闭其他服务。不会修改开发者模式、防火墙或 PS 首选项。

`node.path` 保存本机 Node.js 24 可执行文件的绝对路径。不要指向带版本号、更新后会失效的目录。路径改变时需同步该文件。重新部署需保留依赖目录或在 Loader 目录使用本机缓存运行 `pnpm install --offline --ignore-scripts --frozen-lockfile`，随后执行 helper 1.6.3 包内的 `scripts/devtools_setup.js` 解包 Windows 原生库。只使用可信的项目目录。

## 扩展适配

下列写入示例都先预览。确认目标后追加 --apply。具体参数见 adobe --help。预览主要检查参数与路径，不能保证宿主支持该格式或页码有效。执行时重新选择当前文档，自动化时请避免切换目标。

### Illustrator 与 InDesign

~~~powershell
adobe ai new "标题" --width 800 --height 600 --size 24
adobe ai documents
adobe ai artboards [--doc 文档]
adobe ai text "副标题" --doc "未标题-1"
adobe ai export "D:\out\title.svg" --doc "未标题-1"
adobe id new "样张"
adobe id documents
adobe id preflight [--doc 文档]
adobe id export "D:\out\sample.idml" --doc "未命名-1"
~~~

通过 Windows COM 连接，new 执行时可以启动宿主。宽高、字号用 pt。text 在首个画板或首页添加文本框，不自动排版。export 使用宿主的保存或导出接口，可能改变当前文档名称、路径和保存状态，尤其是 AI 的另存格式。请先保存原稿，优先对副本操作。宿主多页导出设置可能影响文件名。

`ai artboards` 读取所有画板的名称、序号、活动状态和边界（左、上、右、下，单位 pt）。`id preflight` 读取文档 textFrames 集合的溢出标记和溢出框数，以及字体与链接的原生状态。它不运行完整预检配置，也不推断页码或嵌套框覆盖率。两者要求已有打开的文档，默认读取活动文档，不接受 --apply。

### 操作范围与验收

| 命令 | 可验证的范围 |
|---|---|
| `br scan` | 扫描本地单层目录，不读取 Bridge 缩略图索引。 |
| `acr read/write` | 读取或生成 XMP，显影效果需用实际渲染图验证。 |
| `au export` | 单文件转换，不能据此确认多轨会话混缩。 |
| `pdf` 页面装配 | IAC 页复制可能丢失文档级书签、表单或动作，交付前需逐项检查。 |

### Audition

~~~powershell
adobe au status
adobe au documents
adobe au open "D:\audio\take.wav"
adobe au export "D:\out\mix.wav"
adobe au save-as "D:\out\copy.wav"
adobe au close
~~~

先启动 Audition。AU 26 在初始化时通过 com.adobe.csxs.events.ApplicationInitialized 自动加载 CEP，保留窗口激活事件作为备用。无需打开面板或切换窗口。未被扩展认领的请求约 20 秒后报错，已认领的导出等任务沿用各自时限。formats 列的是 CLI 接受的扩展名，实际编码能力取决于宿主。另有 play、pause、stop、save。save 会保存当前文件，close 拒绝关闭有未保存修改的文档。扩展源在 Premiere 目录，安装位置为 %APPDATA%\Adobe\CEP\extensions\io.github.kkraymei.adobecli，更新后需重启已加载旧扩展的宿主。


### Camera Raw

~~~powershell
adobe acr status
adobe acr read "D:\photos\take.nef"
adobe acr write "D:\photos\take.nef" --set Exposure2012=+0.35 --set Contrast2012=12
adobe acr write "D:\photos\take.nef" "D:\out\take.xmp" --from "D:\photos\reference.xmp"
adobe acr open "D:\photos\take.nef"
~~~

read 优先同名 XMP，内嵌 XMP 仅尽力查找。write 只生成新边车，已有同名文件时自动另取名称。非同名文件不会自动关联原片。--from 复制显影字段，--set 允许自定义 crs 字段，实际生效取决于版本和相机。open 通过 Photoshop 打开原片，可能需要手动确认显影。

### Acrobat Pro

~~~powershell
adobe pdf merge "D:\out\book.pdf" "D:\a.pdf" "D:\b.pdf"
adobe pdf split "D:\book.pdf" "D:\out" --every 2
adobe pdf rotate "D:\book.pdf" "D:\out\rotated.pdf" --pages 1,3 --angle 90
adobe pdf reorder "D:\book.pdf" "D:\out\reordered.pdf" --order 3,1-2
adobe pdf delete "D:\book.pdf" "D:\out\short.pdf" --pages 2
adobe pdf insert "D:\book.pdf" "D:\a.pdf" "D:\out\inserted.pdf" --at 1
adobe pdf replace "D:\book.pdf" "D:\a.pdf" "D:\out\replaced.pdf" --at 1
adobe pdf metadata "D:\book.pdf" "D:\out\named.pdf" --title "样刊"
~~~

页码从 1 开始。新增命令均创建新文件，delete 只从输出副本中去掉指定页。通过 Acrobat 页面复制生成的文件可能不保留原文档级信息、表单、书签和数字签名。拆分中途失败时检查 outputs 后再重试。

## 跨软件工作流 adobe flow

`examples/offline-ready.flow.json` 含三个只读步骤：Flow 等待 Audition 的 CEP 心跳后查询其文档列表，再分别通过 Photoshop CEP 和 UXP 读取状态。该计划不打开媒体或保存工程。只看依赖请使用 `adobe flow examples/offline-ready.flow.json --check`。

`adobe flow examples\photos-to-premiere.flow.json --check` 按实际执行需要逐步检查依赖，不调用步骤、不写续跑记录、不加载插件。退出码 0 表示依赖检查通过，1 表示尚有依赖未就绪，2 表示参数错误。检查不验证素材、工程、文档和前序步骤的实际输出。

实时步骤会等待对应 CEP 或 UXP 心跳，每次默认最多 20000 毫秒，用 `--wait-ms 0` 立即检查，最大 60000。宿主尚未就绪时按 Flow 的 `--retries` 和 `--retry-delay-ms` 重试就绪检查，重试信息出现在步骤的 `dependency`，包括 `previewCheck`。`--check` 始终只取一次被动快照。就绪重试耗尽后会在调用前停止，查看依赖并恢复后可用 `--apply --resume`。已完成步骤不会重复调用。写入前再次检查依赖。等待时限仅针对就绪检查，不改变宿主命令本身的执行时限。

Flow 的重试参数也会传给每个子命令，因此步骤内部的未送达重试、只读错误重试和 PS 导出失败重试使用同一预算。计划步骤的 `run` 数组不写 `--retries` 或 `--retry-delay-ms`，由 `flow` 统一控制。`flow --retries 0` 同时关闭外层就绪重试和子命令重试。重试成功前不会把该步记为完成；最终失败仍按原有 `--resume` / `--restart` 规则处理，导出重试耗尽时目标路径保持不存在，可修正故障后直接重跑该步。

`br scan`、`pr inspect`、`me presets` 和不带动作的 PS 批处理预览不等待宿主。非 CEP 应用按命令检查本地安装或交由各适配器处理。Flow 中 Photoshop 禁用自动启动的 JSX 回退。显式 UXP 步骤如 `["ps","docs","--backend","uxp"]` 只在 Flow 执行模式下按需恢复插件，普通预览只等心跳。需要完全被动检查时请用 `--check`，普通预览仍会执行查询，实际执行时部分原有命令如 `br open` 可启动应用。


```powershell
adobe flow examples\photos-to-premiere.flow.json
adobe flow examples\photos-to-premiere.flow.json --set width=1280 --apply
adobe flow 计划.json --apply --resume
```

计划是一个 JSON 文件：`vars` 声明变量，`steps` 按顺序列出步骤。每步的 `run` 就是一条 adobe 命令拆成的数组，第一项是 ps、pr、ae、me、br、pdf、lr、au、ai、id 或 acr，不写 `--apply`。参数里可以引用：

- `${vars.名}`：变量。命令行 `--set 名=值` 可以覆盖已声明的变量。
- `${步骤id.字段}`：前面某一步的结果字段，支持多级，比如 `${ps.active.id}`。如果整个参数就是一个指向数组的引用，会展开成多个参数；紧跟在 `--files` 后面时，会写成临时清单文件。写入类命令的结果里有 `outputs`，最常用的就是 `${步骤.outputs}`。

不加 `--apply` 时只做预览：查询类步骤照常执行；写入类步骤只预览；引用了写入步骤结果的后续步骤标为 deferred，不执行，参数里显示预计的文件数，比如 `ps batch` 计划写出的文件。

加 `--apply` 后，每一步先预览，确认是写入再执行，所以每步仍会经过该命令自己的全部检查。任何一步出错就停下，退出码沿用那一步的；部分完成（退出码 3）也会停下，除非该步写了 `"allowPartial": true`。每完成一步都会把状态记到 `%APPDATA%\AdobeCLI\flows`。计划中断后再次执行，会要求你选：`--resume` 跳过已完成的步骤继续，`--restart` 从头执行。计划或 `--set` 改过之后不能续跑。全部完成后可以再次执行，但各命令自己的保护仍然有效，比如输出文件已存在时会拒绝执行。

一份计划最多 50 步。不要直接执行来源不明的计划。示例见 `examples\photos-to-premiere.flow.json`：PS 批量缩图，导入 PR，建序列，保存工程。

## 照片工作流样例：选片 → 调色 → 修图 → 成品

`examples\sony-lr-1-raw.flow.json` 到 `sony-lr-4-export.flow.json` 把 Sony IEDT 显影接到 Lightroom Classic：1 生成 IEDT 显影计划（用 `--reuse` 整批共用一个 Edit 进程，期间其他 IEDT 导出排队）；2 执行显影并生成导入计划；3 执行导入并按新照片 ID 生成增量调色计划；4 执行调色并按 ID 导出。每段结尾产生一份待批准的计划，批准后再运行下一段，2 至 4 段加 `--apply`。

```powershell
adobe flow examples\sony-lr-1-raw.flow.json --set raw=D:\Photos\RAW --set developed=D:\Photos\Sony --set plans=D:\Work\plans\s1
adobe flow examples\sony-lr-2-import.flow.json --set developed=D:\Photos\Sony --set plans=D:\Work\plans\s1 --apply
adobe flow examples\sony-lr-3-develop.flow.json --set plans=D:\Work\plans\s1 --apply
adobe flow examples\sony-lr-4-export.flow.json --set plans=D:\Work\plans\s1 --set final=D:\Photos\Final --apply
```

`examples\photo-select.flow.json`、`photo-finish.flow.json` 与 `photo-return.flow.json` 把 Lightroom 与 Photoshop 串成一条照片流水线：LrC 选片调色 → PS 修图 → 成品导回 LrC。凡是改目录的步骤都要你本人先批准，所以分成三段，AI 可以独立运行每一段，但跑不过批准这一步：

1. **选片并生成计划（AI 运行，不改目录）。** `adobe lr review` 分析候选照片，结果中的 `pickIds` 是每组相似照片里预览最清晰的一张加上不相似的照片。几乎没有细节的画面（清晰度低于 5）不入选，列在 `rejected`；`--min-sharpness` 可调。随后对这些照片生成评级计划与增量调色计划（`--relative`，带单次改动上限）。这一段只写计划文件，计划目录须事先存在，每次运行用新目录。
2. **你批准评级与调色。** 在终端分别运行 `adobe lr approve`，核对每张的“旧值→新值”，输入摘要前 6 位。
3. **执行并出成品（AI 运行）。** `adobe lr apply` 执行两份计划并回读校验，`adobe lr export --by-id` 逐张导出 PNG 并核验文件（默认宽 4096 像素，变量 `exportWidth`；修图动作按像素半径调过时，设为原图宽度可保持全尺寸），`ps batch --files` 对导出的文件运行你的修图动作，缩放后输出 JPEG 成品，批处理结果附带完成凭证。最后一步 `adobe lr import --files ${retouch.outputs}` 为这批成品生成导入计划，只写计划，不改目录。
4. **你批准导入。** `adobe lr approve 计划目录\import.json`，核对要导入的文件名。
5. **导回 Lightroom（AI 运行）。** `photo-return` 执行导入计划：原位导入成品（不复制不移动），结果的 `ids` 是成品在目录中的 ID。

~~~powershell
New-Item -ItemType Directory D:\Work\plans\shoot-01, D:\Work\lr-export, D:\Work\final
adobe flow examples\photo-select.flow.json --set ids=101,102,103,104 --set plans=D:\Work\plans\shoot-01
adobe lr approve D:\Work\plans\shoot-01\rate.json        # 你本人
adobe lr approve D:\Work\plans\shoot-01\develop.json     # 你本人
adobe flow examples\photo-finish.flow.json --set plans=D:\Work\plans\shoot-01           # 预览
adobe flow examples\photo-finish.flow.json --set plans=D:\Work\plans\shoot-01 --apply   # 执行
adobe lr approve D:\Work\plans\shoot-01\import.json      # 你本人
adobe flow examples\photo-return.flow.json --set plans=D:\Work\plans\shoot-01 --apply   # 导回 LrC
~~~

需要事先打开 Lightroom Classic 与 Photoshop，并在 PS 动作面板里准备好修图动作（变量 `actionSet`、`action`）。`ADOBE_MAX_INTERACTION=host` 下整条流程可以运行：三段都只用 host 级命令。计划未批准时该段停在第一步，批准后加 `--resume` 再跑同一段（Flow 记得上次中断的位置，不加会提示）。计划只能执行一次，重复执行会被拒绝。调整不满意时用 `adobe lr rollback 计划.json --apply` 恢复；导入的回滚只把成品从目录移除，文件留在磁盘上。

成品文件夹（`final`）必须是本次新建的空文件夹：`import_photos` 按整个文件夹导入，所以 `adobe lr import --files` 要求清单恰好是该文件夹的全部照片，文件夹里还有别的照片时拒绝生成计划，以免把旧文件一并导入。导入计划还绑定了每个文件的 SHA-256，批准后成品被改动或增减，执行时会拒绝。

## 视频工作流样例：AE 片头（按需）→ Premiere → Media Encoder

`examples\video-finish.flow.json` 把三个程序串成一条成片流水线，全程只用脚本接口，不动鼠标：

1. **AE 片头（按需）。** `ae text` 在已打开的模板合成上加标题文字，`ae save-as` 另存为新工程，`ae aerender` 用无窗口的独立引擎把合成渲染成 `.mov` 并核验文件。不需要片头时删掉前三步，把 `import`、`append` 换成你自己的素材。
2. **接入 Premiere。** `pr import` 导入渲染好的片头，`pr append` 接到当前序列末尾，`pr save` 保存工程。
3. **交给 Media Encoder。** `pr encode 新文件.mp4 预设.epr` 把当前序列送进 ME 队列并开始编码，返回 `pending`（待写出的文件）。返回前会确认 ME 真的接手：文件开始写出或 ME 队列在跑即带 `started: true`；若提交前 ME 已在编码别的任务，则无法确认，返回 `started: false`、`confirm: me-busy`，由 `me wait` 定论；ME 连续空闲 20 秒（提交时 ME 尚未启动则为 60 秒）仍没开始（例如预设被 ME 静默拒收）则以 `encode-not-started` 报错，不让 `me wait` 空等。`me wait 文件` 只看文件：大小持续不变、结构核验通过（MP4/MOV 必须有 moov）才算完成，返回带 `verified` 的完成凭证；ME 连续 60 秒不在运行就提前失败。

~~~powershell
adobe flow examples\video-finish.flow.json --set title=第一集 --set final=D:\Work\video\成片.mp4 --set preset=D:\Work\presets\H264-1080p.epr           # 预览
adobe flow examples\video-finish.flow.json --set title=第一集 --set final=D:\Work\video\成片.mp4 --set preset=D:\Work\presets\H264-1080p.epr --apply   # 执行
~~~

需要事先打开 After Effects（载入模板工程）、Premiere（打开已保存工程并激活序列）。`pr encode` 的交互等级为 launch：ME 未运行时 Premiere 会启动它。先手动打开 ME，整条流程就能在 `ADOBE_MAX_INTERACTION=host` 下运行。

和 `pr export` 的区别：`pr export` 由 Premiere 自己同步导出，导出期间 Premiere 被占用；`pr encode` 交给 ME 后台编码，Premiere 可以继续接收命令。

**Dynamic Link 版本：** `examples\video-finish-dl.flow.json` 不渲染片头，而是用 `pr import-ae 工程.aep 合成名` 把另存后的 AE 合成以 Dynamic Link 接进 Premiere，再按 `.aep` 路径 `pr append`。编码时 Media Encoder 经 Dynamic Link 现场渲染合成。AE 在后台以无窗口的 `AfterFX -m` 运行（由 `dynamiclinkmanager` 启动，每个使用方一个实例，宿主退出后自动退出）。两种做法的取舍：

- aerender 版有 aerender 日志与退出状态，失败（缺素材、合成名写错）能直接判定；片头是独立文件，可复用。
- Dynamic Link 版少一次渲染和一个中间文件，AE 中改了合成再编码即可生效；但 AE 侧的错误只能从 ME 的结果看出来。ME 偶尔会停在「正在连接到动态链接服务器…」，没有事件也没有产物。`me wait` 超时且文件始终未出现时，先看 ME 编码面板是否停在这一步，是则重启 ME 后重新编码。

`pr import-ae` 详见 Premiere 一节。

## 粗剪与音频：剪辑清单 → 新序列 → 音量与音频效果

`examples\rough-cut.flow.json` 从一份剪辑清单出发，全程走 Premiere 脚本接口，不动鼠标，也不改动已有序列：

1. **粗剪。** `pr assemble 新序列名 --cuts 清单.json` 读取剪辑清单，缺的素材先导入，每段建一个子剪辑放进新素材箱「序列名 粗剪片段」，再按清单顺序建出新序列。清单可以是数组或 `{"cuts":[...]}`，每段 `{"file":路径,"in":入点秒,"out":出点秒}`，相对路径按清单所在目录解析；`--cuts -` 从管道读取。不带 `--apply` 只校验清单并预览段数和总时长。
2. **音量。** `pr volume A1 片段号|all 分贝` 设置片段音量（-96 至 +15 dB），回读后换算成分贝返回。片段已有音量关键帧时拒绝修改。
3. **音频效果。** `pr audio-effects` 列出可用的音频效果名（随 Premiere 界面语言，中文界面用中文名）；`pr audio-effect A1 片段号|all 效果名` 逐个片段添加，并核对片段的效果数确实加了一个。
4. **出样片。** 与视频成片样例相同，`pr encode` 交给 Media Encoder，`me wait` 等文件写完并核验。

~~~json
{"cuts":[
  {"file":"A001.mp4","in":12.0,"out":18.5},
  {"file":"A003.mp4","in":3.2,"out":9.0},
  {"file":"A001.mp4","in":40.0,"out":44.0}
]}
~~~

~~~powershell
adobe pr audio-effects                                   # 先查效果名，填到变量 effect
adobe flow examples\rough-cut.flow.json --set cuts=D:\Work\video\cuts.json --set effect=降噪           # 预览
adobe flow examples\rough-cut.flow.json --set cuts=D:\Work\video\cuts.json --set effect=降噪 --apply   # 执行
~~~

剪辑清单由谁来写：可以是你自己挑的入出点，也可以由 AI 根据字幕、场记或标记生成，再交给你确认。CLI 不做语音识别或静音检测。音量和效果命令与其他 PR 写入命令一样默认只预览，`--apply` 才执行；批量用 `all`。

限制：
- 音频效果通过 Premiere 的非公开 QE 接口添加；效果参数无法设置，只能用默认值。
- 音量换算公式 `dB = 20·log10(内部值) + 15` 来自社区实测，不是 Adobe 文档。
- **`pr volume`、`pr audio-effect(s)` 尚未在真实 Premiere 上验证。** 先用工程副本试。
- Audition 的脚本接口只有打开、保存、导出和播放，无法做降噪、响度匹配等处理，所以音频处理放在 Premiere 里做。

### 以 Dynamic Link 导入 AE 合成：pr import-ae

~~~powershell
adobe pr import-ae D:\Work\片头.aep 片头            # 预览
adobe pr import-ae D:\Work\片头.aep 片头 --apply    # 导入一个合成
adobe pr import-ae D:\Work\片头.aep * --apply       # 导入工程中的全部合成
~~~

调用 Premiere 的 `Project.importAEComps`（`*` 时 `importAllAEComps`），放在工程根素材箱，不渲染。Premiere 把项命名为「合成名/工程文件名」，媒体路径就是 `.aep`，所以之后可用 `pr append 工程.aep` 或 `pr create 序列名 工程.aep` 按路径取用（该 aep 只链接了一个合成时）。返回 `linked`（新链接项的 `comp`、`name`、`nodeId`、`mediaPath`、`offline`）与 `skipped`：同名合成已链接时跳过，重试不产生重复项；`*` 在工程里已有该 aep 的链接时拒绝。Premiere 接受了请求却没有新增项（例如合成名写错）时报错，不会静默成功。只需要已保存的工程，不要求激活序列。

### 导入 FCP XML 序列：pr import-xml

其他软件（DaVinci Resolve、Final Cut、各类自动粗剪工具）导出的 FCP7 XML（`xmeml`）可以直接导入当前工程，由 Premiere 自带的 XML 导入器建出序列，序列的帧率、尺寸、各片段入出点和音视频链接都按 XML 原样还原：

~~~powershell
adobe pr import-xml D:\Work\rough.xml            # 预览：只在本地读 XML
adobe pr import-xml D:\Work\rough.xml --apply    # 导入并回读
~~~

- **预览**不连接写入接口，只解析 XML：列出每个序列的名称与视频/音频片段数，以及引用的素材路径（`file://localhost/C:/…` 与 `C%3a` 两种写法都识别）。不是 xmeml、没有序列、引用了非本地路径或素材文件不存在时以退出码 2 拒绝，因为那样导入只会得到离线片段。
- **执行**后按导入前后的序列 ID 找出新建的序列，返回每个序列的尺寸、帧率（`fps`，由 `timebase` 换算）、时长，以及每个片段的轨道、在序列中的起止、源入出点、素材路径和是否离线。素材链接是异步的，刚导入时可能短暂显示离线，脚本最多等约 10 秒再定论；仍有离线片段时 `partial: true`、退出码 3。
- 不改动已有序列；XML 会在工程里新建一个素材箱。没有输出文件，完成凭证为 `completed`。同一个 XML 导入两次会得到两个同名序列。

## Lightroom Classic

```powershell
adobe lr selected --limit 10
adobe lr review --ids "248736,248735"
adobe lr auto --ids "248736,248735" --mode both
adobe lr tools
adobe lr --help
```

将示例 ID 换为当前目录内的照片。review 一次最多分析 100 张，返回 JPEG 预览的亮度、锐度、近似组及组内锐度最高的候选。近白像素达到 2% 或近黑像素达到 5% 时标记为值得检查。汽车反光、背景纹理和追焦会影响数据，分析不会写入评级或删片。auto 支持 tone、wb、both，每批上限 100 张。选区操作应先核对 ID，review 及选区实际写入需要 --expect 数量，未显式选中时 Lightroom 可能返回整个胶片栏。原 lr 命令和 81 个工具入口保留。

## Photoshop

```powershell
adobe ps status
adobe ps docs
adobe ps open "D:\Photos\car.psd"
adobe ps layers
adobe ps duplicate "车身调整"
adobe ps tone 8 12
adobe ps curve 140
adobe ps select 100 100 900 600
adobe ps mask
adobe ps smart
adobe ps replace "D:\Photos\badge.png"
adobe ps psd "D:\Photos\car-v2.psd"
adobe ps export "D:\Photos\preview.jpg" --width 2048
```

### 动作与批处理

```powershell
adobe ps actions
adobe ps action "默认动作" "木质画框 - 50 像素"
adobe ps batch "D:\Photos\in" "D:\Photos\out" --format jpg --width 2048
adobe ps batch "D:\Photos\in" "D:\Photos\out" --action "我的动作" "锐化导出" --apply
```

`--files 清单|-` 可代替源文件夹，按清单顺序处理任意位置的图片，清单里的文件不能位于输出文件夹。例如把 Bridge 选中的文件或上一次批处理的结果交给下一次批处理：

```powershell
adobe br selected | adobe ps batch --files - "D:\Photos\out" --width 2048 --apply
adobe ps batch "D:\in" "D:\mid" --apply | adobe ps batch --files - "D:\out" --format png --apply
```

actions 列出 PS 动作面板里的动作组和动作名。action 在当前文档上执行一个动作，预览时会核对动作是否存在。执行时关闭动作里的对话框，并合并为一条历史记录，可在 PS 里一步撤销。

batch 只处理源文件夹第一层的 PSD、PSB、TIFF、JPEG、PNG、WebP 和 BMP，按文件名排序，一次最多 200 个。每个文件依次打开、执行可选动作、按 --width 缩小、导出到输出文件夹的同名 jpg 或 png，再不保存直接关闭，所以源文件不会被改写。输出文件夹须事先存在且不能与源文件夹相同。任一目标文件已存在、或多个源文件会输出到同一文件名时，整批拒绝执行。已在 PS 里打开的源文件会跳过，以免关掉你未保存的修改。动作若关闭或切换文档、打开新文档、或改写了源文件，该文件记为失败。部分文件失败时，其余文件照常完成，退出码为 3，失败原因见 errors。**动作可以执行任意步骤，包括存储和删除，只运行你了解的动作。**

tone 在当前像素层的副本上设置亮度和对比度，curve 在副本上将 128 映射到指定输出值。select 的参数为左、上、右、下像素坐标。mask 用选区创建显示选区蒙版。smart 将当前层转换为智能对象，replace 替换当前智能对象的内容。psd 保存分层副本。hide 和 show 使用层 ID。subject 调用 Photoshop 的选择主体功能，依赖本机模型及设置，若无响应不要重复提交。新通信扩展需要 PS 重启后加载，未加载时仍使用原 JSX 启动方式。

## Premiere Pro

```powershell
adobe pr inspect "D:\Video\film.prproj"
adobe pr status
adobe pr bins
adobe pr sequences
adobe pr import "D:\Video\car.mp4" "D:\Video\road.mp4"
adobe pr import-xml "D:\Video\rough.xml"
Get-ChildItem D:\Video\*.mp4 | ForEach-Object FullName | adobe pr import --files - --apply
adobe pr create "汽车剪辑" "D:\Video\car.mp4"
adobe pr activate "序列ID"
adobe pr timeline
adobe pr append "D:\Video\car.mp4"
adobe pr effects V1 1
adobe pr opacity V1 1 85
adobe pr trim V1 1 0.25
adobe pr move V1 1 0.5
adobe pr fade V1 1 0.2
adobe pr marker "车头"
adobe pr save
adobe pr export "D:\Video\film.mp4" "D:\Video\preset.epr"
```

inspect 可离线读工程。import 一次请求导入多个文件，最多 500 个，已在工程里的文件列入 skipped 不重复导入，导入后找不到的列入 failed 并返回退出码 3；imported 现在是数组。其余命令需打开 PR，编辑需已保存工程。create 可按顺序指定多条已导入且唯一的媒体路径。append 从序列末尾插入。轨道和片段都从 1 开始。trim 缩短尾部，move 以秒为相对偏移，按单轨片段工作，请核对链接音频同步。fade 写四个不透明度关键帧实现片头片尾淡变，时长须小于片段的一半，已有动画时拒绝写入。这里没有跨片段交叉溶解。export 使用 EPR 预设导出整个序列。保存工程请明确执行 save --apply。

## After Effects

```powershell
adobe ae status
adobe ae comps
adobe ae comp "标题" 1920 1080 5 25
adobe ae media 1 "D:\Video\car.mp4"
adobe ae text 1 "汽车展示"
adobe ae layers 1
adobe ae fade 1 1 0.4
adobe ae frame 1 0.5 "D:\Video\frame.png"
adobe ae save-as "D:\Video\titles.aep"
adobe ae queue 1 "D:\Video\titles.mp4"
adobe ae jobs
adobe ae render "D:\Video\titles.mp4"
adobe ae aerender "D:\Video\titles.aep" "标题" "D:\Video\titles.mp4" --apply
```

使用 comps 返回的实际合成 ID。comp 的数值为宽、高、时长秒、帧率。fade 在指定层上设置透明度淡入，已有动画或表达式时拒绝。save-as 会切换到新文件。queue 使用当前默认输出模块，不根据扩展名切换编码器。render 只在队列恰好有一个启用任务、一个输出模块、路径匹配且文件尚不存在时执行。

### 无界面渲染 ae aerender

```powershell
adobe ae aerender <工程.aep> <合成名> <新文件.mp4|.mov> [--start 帧] [--end 帧] [--mfr on|off] [--rs 渲染设置模板] [--om 输出模块模板] [--timeout 秒] [--apply]
```

用 AE 自带的 `aerender.exe` 冷启动独立引擎渲染**已保存**的工程，不需要打开 AE 界面，也不经过 CEP。渲染在私有桌面进行，不出现窗口、不抢键盘焦点（AE 26.0x67 实测），2 秒合成约 9 秒完成。默认预览，`--apply` 执行；可用 `ADOBE_AERENDER` 指定 aerender 路径。

- 从不使用 `-reuse`。研究 AE-01 证实 `-reuse` 会早于成片返回，并把已打开的 GUI 工程重置为空白。冷启动不连接、也不修改正在编辑的 AE 会话。
- 退出码 0 不代表成功。缺素材、合成名写错时 aerender 都以 0 退出且不出成片。CLI 只有在“退出码 0、日志无 `WARNING:`/`ERROR:`/错误计数/错误代码、MP4/MOV 顶层结构含 ftyp/moov/mdat”同时成立时才提交，失败的 `retryReason` 为 `render-exit`、`render-log-errors`、`render-log-missing`、`render-output-invalid`、`render-unexpected-output` 或 `render-timeout`。
- 先渲染到目标目录下的 `adobecli-render-<32位ID>.<扩展名>`，通过后再移动到目标路径。AE 会把以点开头的文件名改成下划线，因此暂存文件不是隐藏文件；归属按唯一 ID 判断。失败时删除本次暂存，目标路径不变；错误 JSON 的 `log` 指向 `%APPDATA%\AdobeCLI\aerender-<ID>.log` 供排查，成功时日志删除。
- 输出模块决定实际格式。默认模板是 H.264，请求 `.mov` 实测得到 `.mp4`：结果按真实扩展名提交，并给出 `extensionChanged:true` 与 `requested`。要得到真正的 MOV，请用 `--om` 指定对应输出模块模板。
- 结果里的 `lastLoggedFrame` 是日志最后一条进度的帧序号。进度是抽样记录的，不等于总帧数；CLI 不做完整解码，需要帧级确认时请另用 ffprobe。
- AE 会在工程旁自建“工程名 日志”文件夹，这是 aerender 自身行为。渲染使用独立的 `aerender.lock`，不会阻塞 `ae status` 等 CEP 查询；超时会终止整个 aerender 进程树。表达式错误、缺失插件、Dynamic Link 工程尚未实测。

## Media Encoder

```powershell
adobe me status
adobe me formats
adobe me presets "Match Source"
adobe me enqueue "D:\Video\source.mp4" "D:\Video\preset.epr" "D:\Video\final.mp4"
adobe me start all
adobe me wait "D:\Video\final.mp4" --timeout 3600
```

presets 检索本机系统预设。enqueue 将任务加入 ME。ME 一律写成预设自己的扩展名，所以 `me enqueue` 和 `pr encode` 会先按预设核对目标扩展名，不匹配时（如 `.mp4` 配 QuickTime 预设）以退出码 2 拒绝并给出应改成的文件名；不认识的预设格式不拦，`me wait` 超时时会列出同名的其他文件。`pr export` 按给定文件名写出，不受此限制。**start all --apply 会启动整个 ME 队列，包括之前已经存在的任务。** 运行前请核对队列。返回 running 代表已启动；用 `me wait 文件` 等文件写完并核验结构。

## Bridge 与 Acrobat DC

```powershell
adobe br status
adobe br selected
adobe br scan "D:\Photos"
adobe br open "D:\Photos"
adobe pdf status
adobe pdf info "D:\Docs\input.pdf"
adobe pdf extract "D:\Docs\input.pdf" 1 3 "D:\Docs\pages.pdf"
```

scan 在本地扫描单层目录，统计格式并列出未找到同名 XMP 的常见 RAW 文件。selected 读取 Bridge 当前选区。pdf 通过 Acrobat COM 操作，页码从 1 开始，包含首尾两页，提取写到新文件。请用未在其他窗口编辑的 PDF 副本测试。

## 从旧版扩展迁移

新版 CEP 目录名为 io.github.kkraymei.adobecli，UXP 插件 ID 为 io.github.kkraymei.adobecli.uxp。旧 ID 的已安装扩展不能直接与新程序配对。先退出所有相关 Adobe 程序，备份旧扩展并将其移出 CEP 扫描目录，避免两个版本同时监听请求。重新构建 adobe.exe 和 Premiere/ps.jsx。

首次部署可运行 PowerShell 命令 `.\deploy-cep.ps1 -Install`。这会新建扩展目录，不覆盖任何已安装版本。现有版本的增量部署仍使用原命令。使用 UXP 时，把 `Uxp\Photoshop` 复制为 `%APPDATA%\Adobe\UXP\Plugins\External\io.github.kkraymei.adobecli.uxp_0.1.0`，并移走旧 ID 的目录；首次执行 `--backend uxp` 命令时 CLI 会自动加载。若曾在 UXP 开发工具中加载旧版，先在那里卸载。重启宿主并执行 adobe doctor 核对状态。
