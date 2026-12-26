# Adobe Creative CLI

用一个命令行入口编排 Lightroom Classic、Photoshop、Premiere Pro 和 After Effects。可以先预览操作，再用 JSON 计划串联步骤并跟踪导出。

Use one CLI for Lightroom Classic, Photoshop, Premiere Pro and After Effects. Preview changes, connect steps in a JSON workflow and track exports.

## 从哪里开始 / Where to start

| 素材 / Source | 上游工具 / Start with | 交给 Adobe / Bring into Adobe |
| --- | --- | --- |
| Sony ARW | [Sony Imaging Edge CLI](https://github.com/kkraymei/sony-imaging-edge-cli) | TIFF → Lightroom Classic / Photoshop |
| DJI OSV、普通视频 / standard video | [DJI Studio CLI](https://github.com/kkraymei/dji-studio-cli) | FCP 7 XML + media → Premiere Pro |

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

## 视频 / DJI → Premiere Pro → After Effects

从 DJI 工作流的 `outputs` 命令取得 `xml` 列表中的 FCP 7 XML，保留它引用的媒体。打开并保存目标 Premiere 工程，预览导入。确认后加 `--apply` 执行，检查序列、切点及离线媒体，再按需用 After Effects 制作合成。

Choose the FCP 7 XML from the `xml` list returned by DJI’s `outputs` command. Keep the referenced media in place. Open and save the target Premiere project, then preview the import. Add `--apply` after review. Check the sequence, cuts and offline media before moving on to any After Effects work.

```powershell
adobe pr import-xml "D:\Harbour\Video\rough-cut.xml"
```

---

[第三方许可声明 / Third-party notices](THIRD_PARTY_NOTICES.md)
