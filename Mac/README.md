# Adobe CLI macOS 版

**现状（2026-12-25）：能编译，离线测试通过。PDF 和 Sony `iedt` 不依赖 Adobe 软件，已经实测可用；其余涉及 Adobe 软件的部分只用模拟程序测过。** 软件查找已对照真实安装核对，读写操作还没有在真实软件上运行过。

需要 .NET SDK 和 PowerShell 7，均可用 Homebrew 安装。命令、参数、输出和退出码与 Windows 版相同，见[命令手册](../WINDOWS.md)。

## 构建

```bash
brew install dotnet powershell
```

```bash
pwsh -NoProfile -File build.ps1
```

生成项目根目录下的 `adobe`（约 78 MB，自带运行时，运行它不需要安装 .NET）。

## 在装有 Adobe 软件的 Mac 上安装

以下步骤还没有在真实软件上走过，脚本本身用临时文件夹测过。

**Photoshop 可以先不装扩展：** 扩展没有就绪时，`adobe ps` 用 AppleScript 的 `do javascript` 让 Photoshop 执行同一份脚本，Photoshop 没有运行时会被启动。第一次使用时 macOS 会询问是否允许控制 Photoshop，权限位置与 Illustrator、InDesign 相同。Flow 里的 PS 步骤，以及 `ADOBE_MAX_INTERACTION` 低于 `launch` 时，仍然需要扩展。

**CEP 扩展（PS、PR、AE、ME、AU、Bridge）：**

```bash
pwsh -NoProfile -File deploy-cep.ps1 -Install
```

扩展没有签名，Adobe 软件默认不加载。下面的命令打开 CEP 的调试开关（`com.adobe.CSXS.11` 和 `12` 的 `PlayerDebugMode`）。**这会让 Adobe 软件加载任何未签名的扩展，不只是本扩展**，所以安装时不会自动打开：

```bash
pwsh -NoProfile -File deploy-cep.ps1 -AllowUnsigned
```

撤销用 `-DisallowUnsigned`。改动后重启 Adobe 软件；仍不加载时注销再登录，macOS 会缓存这类设置。以后更新扩展运行 `deploy-cep.ps1 -IncludeBus`，旧文件备份在 `releases/`。

**Lightroom 插件：** 从 [lightroom-mcp](https://github.com/Automaat/lightroom-mcp) 下载 0.30.0 版的插件并解压，把 `LightroomMCP.lrplugin` 的位置传给脚本，不必安装它：

```bash
pwsh -NoProfile -File Lightroom/install-plugin.ps1 -Source ~/Downloads/LightroomMCP.lrplugin
```

然后重启 Lightroom Classic。改了 `Worker.lua` 后运行 `Lightroom/sync-worker.ps1`。

**Illustrator 与 InDesign：** 不用装扩展。第一次操作时，macOS 会问是否允许运行命令的程序控制它们，回答之前命令会一直等待。点了不允许的话，到 系统设置 → 隐私与安全性 → 自动化 里打开。

**Sony `iedt`：** `sony-imaging-edge-cli`（或 `IEDT`）文件夹与本项目并列时自动找到，其他位置用 `IEDT_EXE` 指定。显影需要在 系统设置 → 隐私与安全性 → 辅助功能 里允许运行命令的程序。Claude 桌面应用里，应用内终端归大写的 `Claude`，Claude Code 的 Bash 归小写的 `claude`，两项分开授权。用 `adobe iedt status` 看 `accessibility` 是否为 true。

## 能用到什么程度

| 部分 | 状态 |
|---|---|
| Flow、计划与审批、后台任务、重试、`pr inspect`、`acr read/write`、`br scan`、`me wait` | 离线测试通过，不需要 Adobe 软件 |
| PS、PR、AE、ME、AU、Bridge 命令 | 通信用模拟宿主测过，安装脚本用临时文件夹测过 |
| PS 不装扩展（AppleScript） | 用模拟文档跑过真实的 `Photoshop.jsx`，命令写法对照过 27.3.1 的脚本字典。**没有在真实软件上执行过** |
| `adobe lr` | 用模拟插件测过，插件安装脚本用替身源文件测过 |
| `ae aerender` | 用模拟程序测过。没有私有桌面，真实的 After Effects 是否会露出窗口不清楚 |
| 查找已安装的软件 | 已对照 2026 版真实安装核对：PS、PR、AE、ME、AU、Bridge、LrC、AI、ID 和 Creative Cloud 都能找到，`aerender`、Camera Raw、ME 预设文件夹的位置正确。Acrobat 未安装，未核对。包标识只要求以 `com.adobe.` 开头 |
| 弹窗检测、PS 导出错误框自动确认、Bridge 启动提示检测 | 未实现。宿主有弹窗时命令会等到超时 |
| `adobe ai`、`adobe id` | 已实现，经系统的 `osascript` 发送 AppleScript。**只用替身软件字典和模拟文档测过**，真实软件是否接受这些命令未核实 |
| `adobe pdf` | 可用，由系统的 PDFKit 处理，不需要 Acrobat。9 种操作的成品与 Windows 上 Acrobat 的成品逐页逐像素一致（样本为图片页），链接、表单和加密文件另有测试 |
| PS 的 UXP 后端 | 未移植 |
| `adobe iedt` | 已用真实的 Sony Edit 4.1.00 实测：读取参数、生成计划、批准、通过 Flow 执行，1 张 ARW 导出为 16 位 TIFF。JPG、多张批量、回滚没有通过 `adobe` 实测 |
