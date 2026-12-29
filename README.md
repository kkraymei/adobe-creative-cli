# Adobe Creative CLI

**把一组照片从 Lightroom Classic 送到 Photoshop，或把 After Effects 片头接入 Premiere Pro 时间线。** 用 JSON 保存步骤，执行前检查依赖，导出后核对文件。

Plan photo and video jobs across Adobe apps from one command line. Check dependencies, pass outputs between steps and track the files delivered by each job.

[Windows x64 下载 / Release](https://github.com/kkraymei/adobe-creative-cli/releases/latest) · [Windows 命令手册](WINDOWS.md) · [macOS 源码](Mac/README.md) · [JSON 示例](examples/) · [导出检查](EXPORTS.md)

**关联项目 / Related CLIs** · [DJI Studio CLI](https://github.com/kkraymei/dji-studio-cli) · [Sony Imaging Edge CLI](https://github.com/kkraymei/sony-imaging-edge-cli) · [Affinity Creative CLI](https://github.com/kkraymei/affinity-creative-cli)

![两条工作流示例，照片从 Lightroom 到 Photoshop，视频从 After Effects 到 Premiere 和 Media Encoder。Example photo and video workflows.](docs/overview.svg)

## 按任务选择命令 / Choose a workflow

| 任务 / Task | 可以做什么 / Capabilities | 从这里开始 / Start here |
| --- | --- | --- |
| 选片与调色 / Photo review | Lightroom 预览分析、近似照片分组、白平衡和色调调整，Camera Raw 读写 XMP | [Lightroom](Lightroom/README.md) · [选片计划](examples/photo-select.flow.json) |
| 精修 / Retouching | Photoshop 图层、曲线、蒙版、智能对象替换与批量导出 | [照片交付示例](examples/photo-finish.flow.json) |
| 剪辑与合成 / Video | Premiere Pro 导入 FCP XML 或 AE 合成，After Effects 建合成、渲染单帧或排队 | [视频计划](examples/video-finish.flow.json) · [Dynamic Link](examples/video-finish-dl.flow.json) |
| 粗剪与混音 / Rough cuts and audio | 用 FFmpeg 生成粗剪预览、混音和封装 MP4，核对响度与视频完整性 | [JSON 规格](PREMIERE-WORKFLOW.md) |
| 交付 / Delivery | Media Encoder 预设与队列、Audition 音频导出、Bridge 素材检查 | [导出与验收](EXPORTS.md) |
| 平面与文档 / Design and PDF | Illustrator 画板、InDesign 预检、Acrobat PDF 提取与合并 | [Windows 手册](WINDOWS.md) |

## 第一次运行 / First run

解压 Windows 包，在 `adobe.exe` 所在目录用 PowerShell 检查环境。第三条命令需要[源码示例](examples/photos-to-premiere.flow.json)，从源码根目录运行。它只检查步骤依赖，不执行计划。

Run these checks in PowerShell from the CLI folder. The last command uses the source checkout’s sample workflow and checks dependencies without executing its steps.

```powershell
.\adobe.exe doctor
.\adobe.exe pr capabilities
.\adobe.exe flow examples\photos-to-premiere.flow.json --check
```

下文使用 `adobe` 简写。未加入 PATH 时请继续使用 `.\adobe.exe`。Flow 运行中断后可查看已完成步骤，解决依赖问题再用 `--resume` 配合 `--apply` 续跑。

## v1.0.0 / 安装与版本 / Installation and version

- Windows：从 [Releases](https://github.com/kkraymei/adobe-creative-cli/releases) 下载 Windows x64 ZIP 和 SHA256SUMS.txt，核对 SHA-256 后解压至专用安装目录。也可用源码中的 `build.ps1` 构建。运行 `adobe --version`、`adobe --help`。
- Windows: download the Windows x64 ZIP and checksum from Releases, verify it, and extract to a dedicated installation directory. Alternatively build from source. Run `adobe --version` and `adobe --help`.
- [Windows 命令手册 / Command reference](WINDOWS.md) · [macOS 构建 / macOS build](Mac/README.md) · [Lightroom](Lightroom/README.md) · [导出验收 / Export workflow](EXPORTS.md) · [第三方许可 / Third-party notices](THIRD_PARTY_NOTICES.md)。
- Adobe 软件及原生插件/宿主需要用户自行安装并授权；Windows ZIP 不包含 Adobe 软件、FFmpeg、第三方二进制依赖或本机目录。macOS 提供源码构建说明，不代表本次发布已验收全部 macOS 原生宿主。
- Adobe host applications, any required extensions and external dependencies must be installed and authorized separately. The Windows ZIP contains no Adobe host, FFmpeg binaries or machine-specific user data. macOS source build support is documented; native host coverage is not claimed for this release.

## Premiere FFmpeg backend / 静默媒体处理

`adobe pr capabilities` 显示实际后端；`pr roughcut`、`pr mix-audio`、`pr deliver` 在显式 JSON 清单与本地 FFmpeg/ffprobe 下可无需 Premiere 运行。先看预览，再经确认加 `--apply --expect-plan <planId>`。交付检查精确 AAC 样本时轴、响度/真峰值、视频包哈希、全解码与 faststart。不会编辑任意 .prproj、模拟 Adobe 原生特效或默默降级；原生编辑、FCP XML 导入及 EPR 导出仍需要已运行的 Premiere/CEP。当前规则 `pr-ffmpeg-2` 的确认指纹与旧规则不互换，更新后须重新预览。

`adobe pr capabilities` reports the available backends. With an explicit local-media JSON specification and separately installed FFmpeg/ffprobe, `roughcut`, `mix-audio` and `deliver` can run without Premiere. Preview first and apply the reviewed plan. Delivery verifies exact AAC sample timing, loudness and true peak, the copied H.264 video packet hash, full decoding and faststart. It is not a headless replacement for .prproj editing, native effects or EPR rendering. Those operations still require the supported running host/CEP. The updated render rule requires a fresh preview; existing plan fingerprints cannot be replayed.

详见 / See [Premiere workflow and JSON specifications](PREMIERE-WORKFLOW.md).

## 从哪里开始 / Where to start

| 素材 / Source | 上游工具 / Start with | 交给 Adobe / Bring into Adobe |
| --- | --- | --- |
| Sony ARW | [Sony Imaging Edge CLI](https://github.com/kkraymei/sony-imaging-edge-cli) | TIFF → Lightroom Classic / Photoshop |
| DJI OSV、普通视频 / standard video | [DJI Studio CLI](https://github.com/kkraymei/dji-studio-cli) | FCP 7 XML + media → Premiere Pro |
| Affinity 图层与色板 / Layers and palettes | [Affinity Creative CLI](https://github.com/kkraymei/affinity-creative-cli) | 检查图层或生成 SVG 色板 / Inspect layers or generate an SVG palette |

只处理已有文件时，可以直接从 Adobe CLI 开始。部分命令需要相应的 Adobe 桌面应用运行。安装后先检查本机环境，按需查看 Lightroom 目录或 Premiere 工程。

If your media is ready, start here. Some commands require a running Adobe desktop app. After installation, check the environment, then query the catalog or project you intend to use.

```powershell
adobe doctor
adobe lr status
adobe pr status
```

## 照片 / Sony → Lightroom Classic → Photoshop

1. 安装 IEDT 和 Sony Edit 后，用 `adobe iedt status` 检查连接。将 ARW 批量显影为 TIFF，输出到独立目录。Adobe Flow 可从 IEDT 步骤的 `outputs` 获取实际文件路径。
2. 核对成功数量和目标图库。Lightroom 会递归导入目录内的照片，先确认其中只有本批成片。生成导入计划，审核并执行后再选片、调色或送到 Photoshop 精修。

**English**

1. With IEDT and Sony Edit installed, check the connection with `adobe iedt status`. Develop the ARW files into a dedicated TIFF folder. Adobe Flow can read the resulting paths from the IEDT step’s `outputs`.
2. Check the file count and target catalog. Lightroom scans subfolders too, so keep unrelated photos out of the import folder. Review and apply the import plan before selecting, grading or retouching photos in Photoshop.

以下命令只生成计划文件。请换成实际路径。
This writes a plan file only. Substitute your own paths.

```powershell
adobe lr import --path "D:\Harbour\TIFF" --plan "D:\Harbour\import.json"
```

## 设计 / Affinity → Adobe Flow

Windows 用户可将 `affinity-creative-cli` 和 `adobe-creative-cli` 放在同一父目录，或用 `AFFINITY_EXE` 指定 `affinity.exe` 的完整路径。先检查配置，再用 [Windows 命令手册](WINDOWS.md) 中的示例查看图层。修改文档前需在 Affinity CLI 中预览并批准计划。

On Windows, place the two CLI folders side by side or set `AFFINITY_EXE` to the full path of `affinity.exe`. Check the setup first, then follow the [Windows guide](WINDOWS.md) to inspect layers. Preview and approve edits before applying them.

```powershell
.\adobe.exe affinity doctor
```

## 视频 / DJI → Premiere Pro → After Effects

从 DJI 工作流的 `outputs` 命令取得 `xml` 列表中的 FCP 7 XML，保留它引用的媒体。打开并保存目标 Premiere 工程，预览导入。确认后加 `--apply` 执行，检查序列、切点及离线媒体，再按需用 After Effects 制作合成。

Choose the FCP 7 XML from the `xml` list returned by DJI’s `outputs` command. Keep the referenced media in place. Open and save the target Premiere project, then preview the import. Add `--apply` after review. Check the sequence, cuts and offline media before moving on to any After Effects work.

```powershell
adobe pr import-xml "D:\Harbour\Video\rough-cut.xml"
```

---

[第三方许可声明 / Third-party notices](THIRD_PARTY_NOTICES.md)
