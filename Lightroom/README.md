与 Adobe CLI 同版本（1.0.0）· 照片统计和重复分组的参数与限制用 `adobe lr tools get_photo_stats`、`adobe lr tools find_duplicate_groups` 查看

# adobe lr · Lightroom Classic 命令行

适用于 Windows 上的 Lightroom Classic 15.2 和 LRCCli 1.0.0 插件。命令编在 `adobe.exe` 里，统一用 `adobe lr …` 运行；独立的 `lr.exe` 和全局 `lr` 命令已取消。stderr 每行一个 JSON：提醒为 `{"note":…}`，错误为 `{"error":…}`。

## 先检查连接

打开 Lightroom Classic 并载入目录，等增效工具启动。运行以下命令。

```powershell
adobe lr --help
adobe lr status
adobe lr selected --limit 20
adobe lr search --filename DSC --rating 4 --limit 50 --offset 0
adobe lr preset list --query "电影"
```

查询结果是 JSON，适合 PowerShell 7。用 `(adobe lr selected | ConvertFrom-Json).photos | Format-Table id,filename` 查看照片 ID。翻页时增加 `--offset`，每页 `--limit` 为 1 至 1000，默认 100。搜索可组合 --filename、--folder、--camera、--rating。预设列表可按 --folder 和 --query 筛选。

## 调色、评分、预设、导出

下列命令只预览。用你的实际照片 ID 和预设名称替换示例值。明确指定 ID 的预览只做本地参数检查，不检查照片、预设是否存在或导出目录能否写入。

```powershell
adobe lr develop --selected --exposure 0.5 --contrast 20 --highlights -30
adobe lr rate --ids "12,34" --rating 5 --flag pick
adobe lr preset apply "电影感" --folder "我的预设" --selected
adobe lr preset apply --uuid "预设UUID" --ids "12,34"
adobe lr export --selected --output "D:\Photos\Exports" --format jpeg --quality 95
```

**确认后才追加 `--apply`。** 选区执行还必须提供 `--expect`。例如，亲自确认选中的 3 张正是目标照片后，以下命令会实际修改它们。

```powershell
adobe lr develop --selected --expect 3 --exposure 0.5 --contrast 20 --apply
```

- 没有显式选择时 Lightroom 可能返回整条胶片栏。每次调用都会重新读取选区，--expect 只核对数量。需固定目标时，在当前目录中使用 --ids "12,34"。请勿在执行时切换目录或选区。ID 仅在所属目录有效。
- 曝光 --exposure 取 -5 至 5。其余 --contrast、--highlights、--shadows、--whites、--blacks、--texture、--clarity、--dehaze、--vibrance、--saturation 取 -100 至 100。数值为绝对值，会替换指定滑块的现有设置。
- 评分 0 至 5，0 清除评分。旗标 pick、reject、none，可单独设置。预设有重名时优先用 UUID。
- 导出默认 JPEG，支持 jpeg、png、tiff、original。JPEG 可设 --quality 0 至 100。jpeg、png、tiff 可用 --width 限制像素宽度，高度按比例，不放大小图。同名文件跳过，跳过会报告状态码 3。
- 调色每批最多 100 张，其余写入每批最多 1000 张。每条命令通过独立插件执行，不要求 Codex 运行。大批量先用少量副本试验。各批独立提交，出错停止，已生效的修改不会自动回滚。
- LrC 有弹窗（例如启动时找不到目录）时，命令约 3 秒后报错并给出文字、按钮和截图路径，不代为点击。写入已开始时要静止 30 秒才报错，此时先处理弹窗并核对，不要直接重跑。
- 标准输出为 JSON，提醒和错误走 stderr。用 PowerShell 的 `$LASTEXITCODE` 检查，0 表示成功，1 表示连接或运行错误，2 表示参数或选区检查失败，3 表示执行中断或部分完成。发生 3 时查看 completedBeforeBatch、batchIds、reports，在 Lightroom 核对后再处理，切勿盲目重跑。

## 审批计划（AI 批量调参）

develop、auto、preset apply、rate、import 会修改目录。AI 代理、脚本等非交互调用方直接加 `--apply` 会被拒绝，退出码 2，Lightroom 不会收到写入。这类调用方需要走计划：

```powershell
adobe lr develop --ids "12,34" --exposure 0.3 --contrast 15 --plan D:\plans\p1.json   # 读当前值，写计划
adobe lr approve D:\plans\p1.json     # 你本人在终端核对“旧值→新值”，输入摘要前 6 位
adobe lr approve D:\plans\p1.json --code 1a2b3c   # 或者：你在对话里批准后由 AI 记录（via: chat，仅此计划、执行一次）
adobe lr apply D:\plans\p1.json --apply      # 执行，只能执行一次；不带 --apply 只显示批准状态和照片 ID
adobe lr rollback D:\plans\p1.json --apply   # 需要时恢复
```

- **计划。** 计划记录目录路径、参数和照片 ID，以及每张照片的文件名、旧值和当前状态指纹。指纹的计算方式：调色类操作取全部显影设置的 SHA-256，评分取星级和旗标。计划文件不会被覆盖，有效期 24 小时，单个计划最多 3000 张。`--selected` 在生成计划时就解析成固定的 ID。
- **批准。** `approve` 在交互终端运行（stdin 和 stdout 不重定向），或在你于对话中批准该计划后由 AI 加 `--code 摘要前6位` 记录（批准记录带 `"via":"chat"`）。不连接 Lightroom，批准记录写入 `计划.json.approved`。
- **执行。** `apply` 先核对当前目录，再逐张核对状态指纹。只要有照片在计划生成后被改过，就拒绝执行，也不会消耗这份计划。核对通过后按以下顺序执行：
  1. 占用计划。
  2. 调色类操作给每张照片建一个名为 `lr-plan <摘要前12位>` 的显影快照。
  3. 分批写入，每批都附带目录核对。
  4. 回读校验：develop 逐键核对数值，rate 核对星级和旗标，auto 和 preset 统计实际变化的张数。

  回执写入 `计划.json.applied`，内容包括状态、快照 ID、执行后的指纹、不一致项和各批报告。回读不一致时状态为 `unverified`，退出码 3。
- **回滚。** `rollback` 只在照片的当前状态与执行后一致时才恢复：调色类用快照恢复，评分写回原值。恢复后再与计划中的旧状态核对。如果执行后你又改过照片，回滚会拒绝，以免覆盖你的修改；确认后可由你本人在终端加 `--force`。
- **导入。** `adobe lr import --path 文件或文件夹 [--collection 名称] --plan p.json` 原位导入（文件夹递归，不复制不移动）。也可用 `--files 清单|-` 代替 `--path`：清单每行一个路径，或上一条命令的 JSON（取 outputs、files、paths）；文件须在同一个文件夹，且恰好是该文件夹的全部可导入照片，否则拒绝生成计划。Flow 里写 `--files ${retouch.outputs}`，把刚写出的成品导回目录。计划记录每个文件的路径和 SHA-256；执行前文件夹里的文件有增减或内容变了都会拒绝。执行时先按文件名查出已在目录中的照片，导入后再查一次，差集就是本次新导入的 ID，写入回执 `imported_ids`，结果的 `ids` 按文件顺序列出全部照片供下一步使用。Lightroom 在 import_photos 返回后还会初始化新照片几秒（实测最后一张的显影设置在返回后才变），所以执行后每 2 秒读一次新照片的设置，连续两次相同才记录状态，最多等 60 秒，等待时长记入 `settle_ms`。回滚调用 remove_photos_from_catalog（LrC 14.3+）只移除 `imported_ids`，文件留在磁盘上；导入后照片又被调整过时拒绝，先回滚之后的计划，或由你本人在终端加 `--force`。`--collection`：LrC 的 import_photos 不接受不存在的收藏夹，所以生成计划时先查。已有的普通收藏夹直接使用；不存在的顶层收藏夹记入计划 `create_collection`，批准摘要注明新建，执行时先建后导入，并核对新照片都在收藏夹中。智能收藏夹、仅大小写不同的重名、不存在的嵌套路径在生成计划时拒绝。回滚时只删除本计划新建的收藏夹，里面还有计划之外的照片则保留；导入前已在目录中的照片不移出目录，若当时加入的是已有收藏夹，也仍留在该收藏夹中（结果 `collection`: deleted/kept）。
- **导入超时。** 未指定 `--timeout` 时，等待时间按张数放宽：至少 600 秒，每张 30 秒，例如 130 张最长 3960 秒。等不到结果时回执状态为 `unknown`，退出码 3；Lightroom 可能仍在导入，不要重新导入。需要撤销时等它完成再运行 `adobe lr rollback`：它按路径找回本次导入的照片。Lightroom 仍在忙时回滚会拒绝，不消耗回滚机会。这种情况没有导入后的状态可比对，所以只有 Lightroom 的编辑计数为 0，且没有星级、旗标、色标、关键字、说明和虚拟副本时才移除；有一张不满足就全部不动。计数要经收藏夹读取，大批量导入建议加 `--collection`。
- **防睡眠。** 带 `--apply` 的命令运行期间阻止系统空闲睡眠，屏幕仍可关闭。合盖、手动睡眠和电池供电时的系统策略不受此保证。
- **其他写入。** `call` 和 `workflow` 的写入步骤没有通用的前后状态，只能在交互终端执行，或由可信脚本设 `LR_DIRECT_APPLY=1`。export 只写新文件，不受门禁限制。
- **Flow。** 你在终端里启动的 `adobe flow` 会把放行变量传给子进程；AI 启动的 Flow 不会。
- **增量与上限。** develop 加 `--relative` 时参数是增量：计划按每张照片记录的当前值逐张算出目标值（写在 `items[].after`），并截断到滑块范围（曝光 ±5，其余 ±100），审批表显示每张的“旧值→新值”。无论绝对值还是增量，生成计划时都检查每张照片的改动幅度：曝光不超过 1.5 EV，其余滑块不超过 40；超出则不生成计划，列出超限的照片和参数。确有需要时用 `--max-change exposure=2,contrast=60` 调整列出的滑块，新上限写入计划并显示在审批表上。`--relative` 和 `--max-change` 只能与 `--plan` 同用，只适用于 develop。

  ```powershell
  adobe lr develop --ids "12,34" --exposure 0.3 --shadows -10 --relative --plan D:\plans\p2.json
  ```
- **边界。** 这道门禁用来防止误操作和越权，不是安全边界。没有用户对该计划的明确批准，AI 代理不得运行 `approve`；不得手写 `.approved` 文件，也不得设置 `LR_DIRECT_APPLY`。

## 故障处理

- 没有响应时，检查 Lightroom 是否加载完成、LRCCli 1.0.0 是否启用，再看日志 `%USERPROFILE%\Documents\LrClassicLogs\LRCCli.log`。
- 运行中断后，`%USERPROFILE%\.config\lrccli` 里可能残留 request 或 `*.running`。先核对实际结果，再完全退出 Lightroom 和 CLI，把残留文件移到别处，然后重启。不要盲目重放写入。

## 通用命令和工作流

```powershell
adobe lr tools
adobe lr tools get_selected_photos
'{"limit":10,"offset":0}' | Set-Content params.json -Encoding utf8
adobe lr call get_selected_photos --file params.json
adobe lr workflow query.json
```

`adobe lr tools NAME` 显示操作描述及 JSON 参数。通用调用和工作流默认超时为每步 60 秒，--timeout 接受 5 至 1800 秒。用下面的 JSON 格式创建自己的工作流文件，将照片 ID 换成当前目录中核对过的 ID。

```json
{"steps":[
  {"action":"set_rating_and_flag","params":{"photo_ids":[12,34],"rating":5}},
  {"action":"set_develop_settings","params":{"items":[{"photo_id":12,"settings":{"Exposure2012":0.3}}]}}
]}
```

保存为 plan.json，运行 `adobe lr workflow plan.json` 预览。加入 --apply 后会真实修改。任何一步涉及写入，整份计划默认预览。只读工作流会立即执行。工作流使用静态参数，不自动把上一步的结果填入下一步。只读工作流的连续步骤在插件内一次执行。各步独立提交，若失败请查看 completed 和 results。通用接口仅做基本参数检查，需自行按步骤限制分批。不要直接执行来源不明的计划。



在 Adobe CLI 1.0.0 中可运行 adobe lr review --ids 12,34 获取预览统计和相似组。adobe lr auto --ids 12,34 --mode both 默认只生成自动色调和白平衡计划，--apply 才修改。
## 预览像素检查

运行隔离任务时可将当前进程的环境变量 `LRCLI_EXPECT_CATALOG` 设为事先确认的 .lrcat 绝对路径。直接通信模式会让插件对每次请求逐字核对路径，包括 status，路径不符时拒绝执行。预览计划不会验证连接。

普通 `adobe lr export` 遇同名文件默认跳过，发生跳过会报告部分失败。reports 中的 requested_ids 对应本批输入。completed 要求宿主确认全部完成且导出数与输入数相同，普通模式不做逐文件解码。

需要同名文件映射时，可使用 `adobe lr export --ids 252376,252536 --output D:\Photos --format jpeg --by-id` 预览，核对当前图库的 ID 后加 `--apply`。示例 ID 请换成自己的。默认导出布局不变。

`--by-id` 仅支持 JPEG 和 PNG，每次生成独立的 `lr-<随机值>\<photo_id>\` 子目录，逐张发送。查看 reports 中的 photo_id、output_path、bytes、width、height。completed 表示宿主确认单张完成，file_verified 表示目录内恰有一个文件且格式和解码检查通过，无法证明蒙版效果。失败后停止并保留现场，不自动重试。

`adobe lr call get_photo_preview` 和 `get_photo_previews` 的成功项增加 `pixel_check`。内嵌图解码后 RGB 全为 255 标为 `white-indeterminate`（取代开发版的 `white-invalid`），其他为 `nonwhite`。纯白可能来自原稿或占位图。两者均保留原图数据并参与统计和查重，results 和 photos 项附带 pixel_check。解码失败标为 `decode-error`，无内嵌数据标为 `unchecked`，统计通过逐项 error 报告，查重通过 unprocessed 中的 reason 报告。像素无法证明缓存是否有效或已刷新，AI 蒙版调整请用完整导出验收。
