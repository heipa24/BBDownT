# 追更已下载番剧（update-downloaded / ud）

实现日期：2026-10-11。目标是让 `-p ALL -dd` 下载过的番剧可以一条命令补新集，且能只刷新弹幕或元数据。

## 功能与入口

- CLI：`BBDownT update-downloaded [<目录>] [根命令的全部选项]`，短名 `ud`。`<目录>` 缺省为当前目录（回落顺序：位置参数 → `--work-dir` → 当前目录）。
- 无 HTTP 入口：扫描目录不落在 `MyOption` 上，`ServeRequestOptions` 继承不到它，服务器任务无法触发追更。
- 独占刷新模式：`--danmaku-only`（只刷弹幕）、`--metadata-only`（只刷元数据）、`--export-metadata`（只把元数据写到视频外部，见后文）与 `--json-only`（只迁移 bbdownt.json，见下文）。`--sub-only`/`--cover-only`/`--video-only`/`--audio-only`/`--download-all`/`--interactive` 在 `UpdateDownloaded.Validate` 里直接拒绝；`--only-show-info` 允许当干跑。

## bbdownt.json 的两个新字段

`Program.WriteBbdowntMetadata` 新增 `BbdowntMarkers(SelectPage, DanmakuFormats)` 入参，只在有值时写键：

| 键 | 值 | 来源 |
|---|---|---|
| `selectPage` | 用户传入的 `-p` 原串 | `myOption.SelectPageSpecified` |
| `danmakuFormats` | 生效格式串，如 `xml,ass` | `downloadDanmaku`（`-dd` 或 `--danmaku-only`）+ `ParseDownloadDanmakuFormats` |

不写 `null`/`false`：写元数据总是先读回既有 JSON 再合并，缺省即保留历史值，因此一次不带 `-dd` 的重跑不会把已记录的弹幕标记抹掉。`selectPage` 额外只增不降级（`ShouldRecordSelectPage`）：记成 `ALL` 之后，用户单独补下一集（`-p 3`）会把 `3` 写回来，但那等于把目录从"按全集下载过"里踢出去，之后 `ud` 不再自动追更它，所以 `ALL` 粘性保留。三个调用点（`--danmaku-only` 分支、正常下载完成、`HandleExistingOutput`）都收到同一份 markers，所以旧目录在首次追更时即被补写新字段。

`BbdowntMarkers` 挂在 `DownloadPagesAsync` 里构造，因为"本次是否覆盖全部分P"只有在那里才知道（`GetSelectedPages` 返回 `null` 即 ALL）；`downloadDanmaku` 本来就是 `DownloadPageAsync` 的入参。

## bbdownt.json v2 结构（2026-10-11 扩展）

写键核心收敛为 `Program.UpdateBbdowntMetadata(dir, sourceId, title, markers, details, pageUpdates)`，`WriteBbdowntMetadata` 是它的"单文件条目"封装。新增键与写值规则：

| 键 | 值 | 来源 | 写值规则 |
|---|---|---|---|
| `version` | `2` | 固定 | 每次写出都置 2，旧 v1 文件合并写入时自动升级 |
| `media.aid/bvid/epid/ownerName/pubTime` | view 级媒体元数据 | `Page`（view/season 接口） | 非空/`pubTime>0` 才写；合并进既有子对象 |
| `download.filePattern/multiFilePattern/encodingPriority/dfnPriority/audioLanguage/subtitleLanguage/aria2c` | 可重放参数快照 | `BbdowntDownloadOptions.From(MyOption)` | 空串/false 不写；"最新非默认值覆盖"，第二次没给则保留旧值 |
| `pages[].title/cid/dur/res` | view 级分P数据 | `Page` | 始终可写（json-only/试看响应也有） |
| `pages[].quality/fps/codecs/audioCodecs` | 实际选中流 | playurl 选中的 `Video`/`Audio` | 试看响应（`parsedResult.IsPreviewOnly`）时不写，保留旧值 |
| `extra` | 自由扩展位 | — | 程序从不生成、从不删除 |

合并兼容性：`pages[]` 条目替换改为"克隆旧 JsonObject → 覆盖本次有值键 → 放回"，所以本次缺席的键（旧 `file`、旧流级信息）与双方都不认识的键（顶层与条目两级）都原样保留，外部脚本写入的数据不会被洗掉。

载体类型（均在 `Program` 内）：`BbdowntPageDetails(Media, Stream, Download)` 每分P构造一次，`From(p, video, audio, includeStream, option)`；`includeStream=false` 表示本次没有可信的流信息。`DownloadPageAsync` 在试看校验之后构造，DASH 分支用选中轨道、DURL 分支没有轨道信息。

## --json-only 迁移模式

`BBDownT ud <目录> --json-only`：只更新 `bbdownt.json`，不调 playurl、不写任何媒体文件；根命令不接受这个参数。

- **实现**：`DownloadPagesAsync` 在 plan 计算后、runner 之前早退（`Program.UpdateBbdowntJsonOnly`）。页集合复用 `plan.Pages`（显式 `-p` 可收窄，缺省全集，新集也会建无 `file` 条目）。
- **目标目录**：由 `BuildChild` 直通 `metadata.Dir`（`MyOption.BbdowntJsonDir`，`ForBatchVideo` 会重置），免疫 `-F/-M` 漂移；该模式不再有根命令入口，不需要 `FormatSavePath` 回退。
- **语义**：迁移不改写用法标记（markers 传 `default`，`selectPage`/`danmakuFormats` 保留历史值）；`--only-show-info` 下是干跑不落盘；与 `--danmaku-only`/`--metadata-only` 互斥（`UpdateDownloaded.Validate`），与其他独占模式同给时 `HandleConflictingOptions` 显式忽略。它不算 artifact-only 模式，更新的是全部分P。

## 大会员门槛分析（为什么 json-only 无需大会员）

`bbdownt.json` 的全部数据只有两个来源，都不经过 playurl：

1. **view/season 接口**（`VInfo`/`PagesInfo`）：`media` 各键与 `pages[].title/cid/dur/res`。`Page` 自带 `aid/cid/epid/title/dur/res/pubTime/ownerName/bvid`（`Entity.cs`），这些不是会员门槛数据。
2. **本地命令行参数**（`MyOption`）：`download` 快照与 markers。

playurl（`ExtractTracksAsync`，每分P内调用）才是会员门槛：无大会员时会员番剧返回 `IsPreviewOnly` 试看片段。因此：

- `--json-only` 全程不进 playurl → 无大会员（甚至无登录）即可完成旧目录迁移。
- `--metadata-only` 借 `CheckPreviewMetadataRefresh` 的 ffprobe 时长校验（既有文件时长 ≥ 整集，1% 容差）对完整正片放行 ffmpeg 元数据刷新，同样可用。
- 反向场景（接口能拿到完整正片、已存在文件却是旧版留下的试看片段）由 `HandlePreviewExistingOutput` 处理：时长不足整集即重新下载覆盖；`--metadata-only` 无法修复试看片段，返回 Failed 并提示去掉该参数重下。判定与 `CheckPreviewMetadataRefresh` 共用 `IsDurationShorterThanEpisode`（1% 容差，≥3s），接口未给整集时长或 ffprobe 不可用时保守维持跳过。
- 唯一拿不到的是流级字段（`quality/fps/codecs/audioCodecs`）；试看响应绝不能把这些值写进 bbdownt.json（它们不代表当初下载的流），合并语义下旧值保留、无值缺省，不影响追更。

## 扫描与筛选

`BbdowntMetadataReader.TryRead` 是纯 IO：坏 JSON、无 `bbdownt.json`、既无 `url` 又无 `sourceId` 都返回 `null`，绝不抛给调用方。`Scan` 对返回 `null` 的目录分两种口径播报：目录里**有** `bbdownt.json` 却读不出来源 → `LogWarn`（这种目录整目录零产出，静默跳过只会被当成"莫名其妙被落下"）；根本没有该文件 → `LogDebug`（追更仓库根时 `logs/`、编码目录这类兄弟目录属正常）。

- 目录入选按模式分三条线（`IsEligibleDirectory(metadata, parent)`）：
  - `--json-only` 是迁移，页集合来自接口，只要目录有可读的 `bbdownt.json` 就入选，不受全集证据限制。
  - `--danmaku-only`/`--metadata-only` 的作用范围是 `pages[]` 记过的分P，因此只要求 `pages.Count > 0`；一条记录也没有就跳过（空范围会退回 `GetSelectedPages`，"只刷元数据"会变质成"下载整季"），显式 `-p ALL` 也不能凭空造出刷新范围。
  - 常规追更要补新集，才需要"当初按全集下载"的证据：`pages.Count > 1`（旧版文件没有 `selectPage`，多P目录本身就是证据）或 `selectPage == ALL`。显式 `-p ALL` 或显式 `-dd` 令该筛选作废——单P目录重放出的分P集合由 url 自己决定：`ep`/`ss`/`?p=N` 都被接口锁定到那一集，只有裸 `BV`/`av` 与 `md` 链接才会展开成全集追更；记录里写着更窄 `-p` 的目录不作废（当初刻意只下了某几集，补弹幕请用 `--danmaku-only`）。
- 弹幕刷新：`danmakuFormats` 存在，或每个 `pages[]` 条目都记载了 `xml`/`ass`。显式 `-dd` 强制刷新；`--danmaku-only` 更是无条件刷新（`Program.cs` 里 `downloadDanmaku = DownloadDanmaku || DanmakuOnly`），故 `WillRefreshDanmaku` 与逐目录日志都用它，否则会把真要刷的弹幕标成"跳过"。
- 弹幕文件的"已存在则跳过"判定只在 ud 之外生效：`Program.ShouldSkipDanmakuDownload(myOption, savePath, formats)` 在 `DownloadPageAsync` 的 DASH 分支里先于下载检查本次要写出的每种格式（`-ddf` 决定），齐全就整段跳过并打日志，缺任意一个就走正常下载流程补齐（不复用已有 xml 转 ass）。ud 的 child 一律带 `MyOption.RefreshExistingDanmaku`（由 `BuildChild` 置真，与 `DownloadDanmaku` 是否开启无关），所以那里永远重新下载覆盖——刷新弹幕正是追更的语义，也是根命令与 ud 在这条链上唯一的差异点。该字段是 internal（`ServeRequestOptions` 继承 `MyOption`，但 source-gen 只收 public 属性），serve 任务拿不到 ud 语义，因此它们与根命令一样会跳过齐全的弹幕文件。跳过时 `--danmaku-only` 仍写 bbdownt.json 并返回 `ExclusiveArtifact`（**不能**返回 `AlreadyExists`：后者被 `ShouldArchive` 收进归档，等于把"只下载弹幕"标记成"整集已下载"）。
- 分P选择：入选原因是 `ALL` 或旧文件多P时，重放 `-p ALL` 以取到新集；显式 `-p` 优先。
- `--danmaku-only`/`--metadata-only` 把 `pages[]` 的页号交给 `MyOption.UpdateRecordedPages`，`DownloadPagesAsync` 用 `Program.RetainRecordedPages` 与接口当前分P取交集。不能拼成 `"1,2,3"` 丢给 `PageSelectionParser`：它对越界集号抛 `ArgumentException`，而撤集、`ss` 重新映射到别的季、目录改名都会让记载页号越界。

## 执行目录不变式

`ExecDir` 恒为"含 `bbdownt.json` 的目录的父目录"。默认多P模板是 `<videoTitle>/[P<pageNumber>]<pageTitle>`，成品写在 `<父>/<标题>/` 下，`bbdownt.json` 就在其中；只有 CWD 为父目录时 `ShouldUseMuxedOutputCache` 才命中既有成品，"跳过已下完的集"才成立。

默认模板过去用 `<pageNumberWithZero>`，而它的补零宽度是 `pagesCount.ToString().Length`（`Program.cs` 里 `pagesCount = vInfo.PagesInfo.Count`）——番剧更新集数跨过 9→10 就换宽度，同一集拼出另一个文件名，"已存在"检查失效而重下一遍（追更时集数一直在长，所以番剧最容易踩）。改用 `<pageNumber>` 后文件名与分P总数无关，这条漂移路径从源头消失；仍用 `-M` 自选 `<pageNumberWithZero>` 的用户得自己保证每次模板一致。

因此 `<目录>` 传仓库根还是传番剧目录本身只影响处理范围，不影响落盘路径。产物根始终钉在记录目录（`PinOutputToMetadataDir`）：用户没写 `-F/-M` 的那一侧直接钉成记录目录下的默认模板——默认模板会在 WorkDir 下再拼一层 `<videoTitle>`，季目录嵌在系列里、或目录名与标题不一致（同名电影顺延出的 "xxx1"、手工改过名的目录）时会在别处拼出新目录把整季重下一遍；显式给出了的那一侧保持原样，`pages[].file` 只用于页选择，不回填旧文件名——自定义模板时应保持与当初一致，否则会重下一遍。追更子任务同时禁用同名目录分流（`MyOption.SkipOutputDirectorySplit`，`ShouldSplitOutputDirectory` 与 `BuildMetadataRefreshPath` 都认这个标记）：记录目录本身就是本次追更目标，旧版 json 没有 `seasonId` 时按文件探测分流会把电影改道进 `原名1` 这类嵌套目录，让"已存在则跳过"失效。例外：`--export-metadata` 用 `pages[].file` 定位已存在的成片（模板漂移也能找到），`--apply-metadata` 干脆完全不碰模板，只按 sidecar 里记的名字配对，且全程不 chdir，因此与执行目录无关。

逐目录串行，目录间等待 `--delay-per-video`（ud 没写该参数时由 `UpdateDownloadedBinder` 补成 3 秒默认，见 `UpdateDownloaded.DefaultDirectoryDelaySeconds`）；单项失败只计数不中断，末尾抛 `InvalidOperationException` 汇总，错误展示与根命令共用 `Program.RunWithFailureReportingAsync`。

## 外挂元数据两步化（--export-metadata / --apply-metadata / --concurrent-mux）

实现日期：2026-10-13。动机是 `ud --metadata-only` 太慢：它把"取元数据"和"重写视频"绑在一次执行里，每个文件都要整读一遍再写出第二份完整容器（`-c copy` 只是不重编码，搬运照旧），`-movflags faststart` 还要再重写一遍全文件，前后各加一次 ffprobe，而且全程串行、目录之间默认等 10 秒。

| | `--export-metadata` (`-em`) | `--export-metadata-local` (`-eml`) | `--apply-metadata` (`-am`) |
|---|---|---|---|
| 网络 | view/season + 章节 + 字幕 + 封面；**不调 playurl 取流地址**，但番剧在 `view_points` 为空时会读一次播放响应取 `clip_info` 分段 | 零 | 零 |
| ffprobe | 原文件一次（结果落进 sidecar） | 原文件一次，含 `codec_name` 与 `disposition.attached_pic` | 每文件一次只读文件头的比对（`MetadataFingerprint`）+ 暂存文件时长守卫 |
| ffmpeg | 不需要 | 抽封面与内嵌字幕（每文件 1+N 次） | 每文件 `-c copy` 重封装 |
| 写视频 | 从不 | 从不 | 每文件一次 |
| 调度 | 逐目录串行，沿用 `--delay-per-video` | 单棵目录树扇出，`--concurrent-mux` 限并发 | `(目录 × 文件)` 扁平扇出，`--concurrent-mux` 限并发 |

### 参数

三个全局选项（`CommandLineInvoker.cs`，紧跟 `--metadata-only`）：`--export-metadata/-em`、`--apply-metadata/-am`、`--concurrent-mux/-cm`（int，默认 4，1-16，带 `AddValidator`）。`MyOption` 上对应 `MetadataExport`/`MetadataApply`/`ConcurrentMux` 一律 **internal**：`ServeRequestOptions : MyOption` + `[JsonSerializable(typeof(MyOption))]` 会把每个 public 属性变成 HTTP 任务可设置的字段，而"整目录并发重封装"不能有 API 入口（同 `BbdowntJsonDir`/`SelectPageSpecified` 的先例）。副作用：`SetUpWork` 那行 `JsonSerializer.Serialize(myOption…)` 调试输出不再显示这三个开关，改由 `HandleConflictingOptions`/导出侧各补一条 `LogDebug`。

校验集中在 `UpdateDownloaded.Validate`（任何文件系统操作之前）：`-em`/`-eml`/`-am` 三者互斥（同一个流程的三步，实现里收成一次 `sidecarSteps` 计数，免得两两列规则长成一堆分支）；三者都与 `--metadata-only`/`--json-only`/`--danmaku-only`/`--sub-only`/`--cover-only`/`--video-only`/`--audio-only` 互斥；`-am` 额外拒绝 `--skip-mux`（写回就是混流，`--metadata-only + --skip-mux` 今天只警告，但那样等于什么都没做）；`-cm` 越界拒绝。`--scratch-dir/-sd` 是第四个写回选项（`Option<string>`，值必填，紧挨 `-cm` 归入同一族，见下节）：它不进 `UpdateDownloaded.Validate`（与任何模式都不冲突，用不到也只是白给），也不加 `AddValidator`（合法性取决于磁盘现状而不是字面量）；值必须必填是 `ZeroOrOne` 的教训——那样 `--scratch-dir -cm 2` 会把 `-cm` 吞成目录名，而 binder 补默认值也救不回这种歧义。`-em`/`--json-only`/`-sd` 现在也只接受 ud：根命令在 `DoWorkAsync` 里、进 `ExecuteWorkAsync` 之前直接 `ArgumentException`（单视频导出、单视频登记、根命令 `--metadata-only` 配暂存都取消）；`-am` 与 `-eml` 仍在 `ExecuteWorkAsync` 开头拒绝——它们按目录扫描整棵目录树，与"给出一个视频链接"的入口语义不符，也省掉一份扫描根回退逻辑的重复。`-am + --use-mp4box` 只 `LogDebug` 忽略（mp4box 不能原地重写），`-eml + --use-mp4box` 同理（抽流只有 ffmpeg 会做）。

命令行帮助按这条边界标注归属：`-em`/`-eml`/`-am`/`-cm`/`-sd`/`--json-only`/`-ns` 都标【仅 ud】，且只出现在 `BBDownT ud --help` 的 Options 里（根命令、`login`/`logintv`/`serve` 的帮助都过滤掉）。`CommandLineHelp.cs` 另外替换了 Usage/Arguments/Options 三个分区，`BBDownT ud --help` 只列 ud 自己的 `<dir>`，不会再显示根命令的 `<url>`。

### sidecar 形态

每个视频旁：`<视频名>.meta.json` + `<视频名>.meta/`（`cover.jpg`、`sub-N.srt|ass`）。**没有**复用 `bbdownt.json`：后者是"这个目录当初怎么下的"的登记簿（目录级、读-改-写、全局锁），sidecar 是"待办工作"，而且并发时以 `(sidecar → 视频)` 为工作单元才是"一个工人、一个输入、一个输出、零共享文件"，否则 N 个工人要抢同一份目录级 JSON。读写走 `JsonNode` DOM（抄 `BbdowntMetadataReader` 的"任何异常都只当没有元数据"），写经 `MediaOutput.Write` 原子落盘，`MetadataSidecarIO.Read` 把 `media.file` 与附属文件名解析成绝对路径。

关键是 `original.formatTags`/`original.streams`：`BBDownTMuxer.UpdateMetadata` 用 `-map_metadata:g -1 -map_metadata:s -1` 关闭了继承，音频语言、字幕标题这些接口拿不到的标签必须透传，今天靠 `MediaProbe.ReadTags(savePath)` 现读（`Program.cs:1420`）。导出时把它读回来落盘，写回阶段才可能"零探测原文件"。章节同理：导出侧就把"三层来源"算成最终值（见下），写回只认一个数组，`preserved.Chapters` 恒为空。`media.hasVideoStream` 由流级标签推出 `audioOnly`，`media.sizeBytes` 用于陈旧判定。

### 导出路径

挂在 `DownloadPagesAsync` 里 `--json-only` 早退的同款位置（`Program.cs:672-677` 之后），调 `Program.ExportMetadataSidecars`。**没有**把开关塞进 `DownloadPageAsync`：那个 489 行的函数带 `goto downloadPage` 重试态，要在 ≥5 处判分支，还要顺带走一遍轨道选择、PCDN 替换、试看门控这些与刷新无关的流程。早退位置已经有 `vInfo`、被 `RetainRecordedPages` 收窄过的 `plan.Pages`、`input`、`apiType`、`lang`、`aidOri`、`firstEncoding`，`SetUpWork` 也已跑完凭据与二进制定位，导出阶段仍是串行，不存在 chdir 竞争。

导出**不下载任何媒体、不解析可选流**，但会为章节读一次播放响应（见下），所以"导出完全不碰 playurl"的说法只在不需要番剧分段时成立。

每步都尽力而为、单分P失败只记日志：定位成片（优先 `UpdateRecordedFiles[page]` 拼 `BbdowntJsonDir`，免疫 `-F/-M` 漂移；退回 `BuildMetadataRefreshPath`，两个候选的完整路径都会在跳过日志里给出）→ `ReadTags` → 时长不足整集则跳过（`IsDurationShorterThanEpisode`，替掉会员门控的 `CheckPreviewMetadataRefresh`）→ 整体重建附属目录 → 章节 → 字幕按 `sub-N` 序号命名（`lan` 里可能带 `/`，序号让写读两侧顺序天然一致）→ 封面 → 写 sidecar。`pubTime` 取 `p.pubTime`（与刷新路径一致，注意首次混流用的是 `vInfo.PubTime`，两者不同源）。

**章节必须与混流同源**：`ExportOnePageSidecar` 的取章节顺序是 `FetchPointsAsync`（player 接口 `view_points`）→ 播放响应的 `ExtraPoints`（`Parser.ExtractTracksAsync(...)`，`aidOri` 形如 `ep:` 才认得出番剧，必须透传原串）→ 文件已有章节，与 `Program.cs:727`+`:805-808`+`UpdateMetadata` 的 `preserved.Chapters` 回退逐层对应。第二层缺失时的表现是"刷新看起来没生效"：番剧的 `view_points` 基本为空，于是直接退到第三层，把改名之前写进文件的 `正片`/空标题原样抄回 sidecar（2026-10-13 线上实测：BLOOM 章节停在 1332 而整集 1415、成龙历险记 4 段全空标题）。第二层只在第一层为空时才发请求，失败（会员受限/风控）只警告并继续走第三层，不中断该页导出；分段与是否登录、是否试看无关（`devdocs/bangumi-chapters.md` 实测）。

因为导出不进 `HandleExistingOutput`，`Program.cs:1403-1406` 那段"刷新后删除封面/字幕"的逻辑一行都不用改——这是将产物直接下载到附属目录、而不是先下临时目录再搬的最大理由。`NeedsMuxer` 加了 `|| MetadataExport`（导出不需要 ffmpeg），`FindBinaries` 的 ffprobe 门放宽到 `(MetadataOnly || MetadataExport) && !SkipMux`（ffmpeg 门保持原样，否则导出会被无 ffmpeg 的环境卡住）。

### 写回路径

`MetadataApply.RunAsync` 在 `UpdateDownloaded.RunAsync` 里 `ResolveTargets` 之前分派（扫描根先抽成 `ResolveScanDir`）。它绕开 `ExecuteWorkAsync`/`SetUpWork`：那条链每次都 `CheckLogin` + view/season、写 `Config.*`、写 `HTTPUtil.UserAgent`，尤其 `Environment.CurrentDirectory = dir`（`Program.Methods.cs:576`）是进程全局的，`(目录 × 文件)` 并发必然互相踩——`UpdateDownloaded.cs` 里"必须在任何一次 chdir 之前定住扫描根"的注释就是同一条约束。因此写回全程绝对路径、不 chdir、不写 `bbdownt.json`、不起 HTTP；ffmpeg/ffprobe 在扇出前解析一次，worker 内只读。

配对方式是**枚举 sidecar 而不是枚举视频**：`Directory.EnumerateFiles(root, "*.meta.json", AllDirectories)` → 解析出绝对视频路径 → 按视频路径去重（两个工人动同一个文件时 ffmpeg 会锁输入）。坏 JSON、视频不存在、视频在导出后大小变了（`media.sizeBytes` 对不上）都只记录并跳过。用大小而不是修改时间做陈旧判定：拷贝、改属性、目录迁移都会刷新 mtime 而内容没变，误报太多；大小变了则一定是重下过。

扇出用 `Parallel.ForEachAsync` + `MaxDegreeOfParallelism`（仓库里唯一的真并发先例是 `BBDownTDownloadUtil.MultiThreadDownloadFileAsync`），差别是**不做 fail-fast**：一个文件坏了不能停掉其余几百个，语义对齐 `PageDownloadRunner`/`UpdateDownloaded` 的"单项失败只计数"。`RunExe` 是同步 `WaitForExit`，所以每个 worker 包一层 `Task.Run`。日志按文件成块输出（`LogGate` 一把锁），`--debug` 时强制串行——`Logger` 的调试缓冲与 `Console` 颜色都是进程全局的，并行会错归属（`PageDownloadRunner` 里已记录过同一个问题）。

失败语义沿用 `MediaOutput`：写失败只留暂存文件，`finally` 清掉，原文件字节级不变，sidecar 保留可直接重试。写回成功后删除该视频的 `.meta.json` 与 `.meta/`（字幕此刻已封进容器），删除范围严格限定为由视频名推导出的那两个路径，附属目录必须以 `.meta` 结尾才允许整体删除；删除失败只降级成一行提示，不影响成功计数。末尾 `Log("写回完成：共 N 个，成功 s，已是最新 u，失败 f，跳过 k，耗时 …")`（与 `PageDownloadRunner`/`SpaceBatchDownload`/`UpdateDownloaded` 三条链路的汇总同形，`Stopwatch` + `BBDownTUtil.FormatTime`），`f > 0` 抛 `InvalidOperationException` 交给 `RunWithFailureReportingAsync`。

### 已知边界

- `-c copy` 重封装仍是整文件读写，`-cm` 只在磁盘跟得上时有收益；NAS/机械盘建议 1-2，README 已注明。
- `UpdateMetadata` 里没有首次混流那套 macOS `hvc1` 标签修正（对比 `BBDownTMuxer.cs:214`），HEVC + macOS 播客应用可能显示 `hev1`。这是 `--metadata-only` 已有的缺口，本次继承不改。
- 硬退出（第二次 Ctrl+C、`--update` 流程、崩溃）时 `MediaOutput` 的 `finally` 跑不到，会残留 `.*.partial.*`；这类孤儿有三处收口——`MediaOutput.Write` 开头按目标文件定向清、`MetadataApply.Collect` 对每个入选视频再清一次、`MediaScratch.Resolve` 每次运行对整个暂存目录清一次，都不参与 `*.meta.json` 扫描，无害。第一次 Ctrl+C 走协作收尾，两处半截文件当场就删了（见 `devdocs/interrupt.md`）。

### 写回提速与可中断（--no-faststart / 已是最新跳过 / Ctrl+C 续跑）

实现日期：2026-10-13。三件事各自解决 `-am` 的一类成本，都不改变"用 ffmpeg `-c copy` 重新封装"这个不可省的核心。

**少写一遍（`--no-faststart`）**。`-movflags faststart` 让 ffmpeg 写完之后再为把 `moov` 挪到文件开头整体重写一次 `mdat`，于是每集等于两遍全量写入。参数按 `--simply-mux` 的四点套路接入（`CommandLineInvoker` 声明/Bind/AllOptions + `MyOption.NoFaststart`），`BBDownTMuxer.UpdateMetadata` 新增 `bool faststart = true` 并条件渲染那一行；`MuxAV`（首次混流）不动，避免改变所有新下载产物的容器布局。1 GB 实测 6.1s → 4.9s，且 `moov` 偏移从 36 变成 39416（确证第二遍没跑）。不写进 sidecar：这是写回时刻的偏好，不是元数据内容。

**已经是最新就不重写（`MetadataFingerprint`）**。写回前对目标做一次 `MediaProbe.ReadTags`（只读头部），与"按 sidecar 算出的写回结果"比对，一致就跳过 ffmpeg 并清理 sidecar，计为"已是最新"。判定：期望方向是 **"期望 ⊆ 现状"**（现状多出来的键如 ffmpeg 自动补的轨道 `creation_time` 不算不符），但期望点名的每条流必须存在；流数量只在本次会主动增删流时才是约束（有封面 → `-map 0:v:0` 只留主流再加新封面；有新字幕 → 旧字幕流整体丢弃），无封面/无新字幕时 `-map 0:v?/0:a?/0:s?` 原样搬运，拿导出时的快照去要求现状只会永远误判——这一点是实测打出来的（sidecar 的附属文件在上一次成功后已随清理消失，若按导出快照约束视频流数量就再也跳不过去）。章节要求全等（写回是整体替换）。`--simply-mux` 的期望是"清空"，因此改为要求现状不含用户标签，且必须把 ffmpeg 必然补写的 `language=und` 当占位忽略，否则该模式的文件每次都会白重写一遍。时长差 > 0.5s、探测失败、解析不出 → 一律保守重写。

关键在于**期望值不能另写一份规则**：`BBDownMuxMetadata`（新文件）把 `-metadata` 写入收敛成 `MetadataWrite(Stream, Key, Value)` 列表，`BuildContainerWrites`/`BuildPreservedWrites`/`BuildSubtitleWrites`/`BuildRefreshWrites` 是唯一定义处，`UpdateMetadata` 与 `MuxAV` 从中渲染参数、指纹从同一份折叠出期望值；`MetadataSidecar.BuildMuxPlan()` 再把"这次到底有没有封面可封、哪些字幕文件存在"定死一次供两边使用（`UsableSubtitles` 也在此统一）。`MetadataFingerprintTests.TheExpectedTagsAreExactlyTheArgumentsFfmpegReceives` 把实际下发的 `-metadata` 参数对与期望值逐条对齐，规则一旦漂移该测试立刻失败。`MuxAV` 的角色音频标签等仍留在原处，因为它不是刷新路径、不参与指纹。

**Ctrl+C 安全中断与续跑（`InterruptGate`）**。该闸门最初是为写回造的：当时 `Console_CancelKeyPress` 只有 `Environment.Exit(0)` 硬退这一条路，`MediaOutput` 的 `finally` 跑不到，既留孤儿暂存文件也无法续跑。做法是给写回一个"让路"闸门：`MetadataApply.RunAsync` 进入时 `Begin()` 拿到 token、`finally` 里 `End()`；`Program.Console_CancelKeyPress` 开头 `if (InterruptGate.DeferToOwner(e)) return;` —— 闸门未开时行为与以前逐字相同，闸门开着时第一次按键置 `e.Cancel = true` 并取消 token，**第二次按键返回 false**，原来的 Force Exit 继续当逃生舱。此后闸门已被推广到全部长任务（下载、追更、批量、serve、login），`Begin/End` 也改成引用计数以便嵌套，细节见 `devdocs/interrupt.md`；本节的写回语义不变。`ParallelOptions.CancellationToken` 让取消后不再为新文件起 ffmpeg，`RunExe` 新增可选 `CancellationToken`：无 token 时保持原来的阻塞 `WaitForExit()`（首次混流等一字不改），有 token 时 `WaitForExit(100)` 轮询并 `Kill(entireProcessTree: true)`（抄 `DotnetCli.cs:64-125` 与 `MediaProbe.cs:152-156` 的既有范式）。Windows 上子进程共享控制台，第一次 Ctrl+C 时 ffmpeg 通常自己就收到 `CTRL_C_EVENT` 退出，显式 kill 是非控制台场景的兜底；两种情况下 ffmpeg 都只写过暂存文件，`MediaOutput` 丢弃它并保住原文件。计数分成 已写回 / 已是最新 / 剩余 / 失败，中断路径打两行提示后抛 `OperationCanceledException`，`RunWithFailureReportingAsync` 只对 `InterruptGate.WasRequested` 为真的取消打普通提示并按 **130** 退出（网络超时同样以取消异常冒上来，那些仍走原来的红色失败路径 + 退出码 1）。`RequestStop()` 是内部钩子，测试借此验证"取消后不再起新 ffmpeg、sidecar 全留、报告剩余"。

**孤儿 `.partial` 清扫**。`MediaOutput` 的暂存命名收敛成 `StagedNameFor`（生成）+ `IsStagedShape`（形状判定），`SweepStaleStaged(destination)` 用"主干 + 扩展名 + 形状"三重严格匹配定向清扫，`SweepStaleScratch(directory)` 则按形状扫整个暂存目录；都只删一分钟以前写过的（正在被另一个实例使用的绝不出手）。`MetadataApply.Collect` 对每个入选目标调用前者并把数量计入扫描日志，后者每次运行只调一次（见下）。注意 `--apply-metadata` 自己正常收尾时不需要它们——清理由 `MediaOutput` 的 `finally` 完成，这两处专门服务于硬杀/断电那一次。

### 跨卷暂存（--scratch-dir / -sd）

实现日期：2026-10-13。动机是"媒体库在机械/SMR 盘、系统盘是 NVMe"这个常见布局：`MediaOutput` 的暂存文件原本恒在目标旁边，于是同一根磁头一边顺序读源文件、一边顺序写整集输出，SMR 上互相踩踏。本机实测（X: = Seagate ST4000VX015 SMR，`%TEMP%` 在 KIOXIA NVMe，`WriteThrough + Flush(true)` 量得的真实落盘速率 X: 40 MB/s / C: 1420 MB/s，单集 1.36 GB）：同卷 + faststart 252s、同卷 + `--no-faststart` 161s、NVMe 暂存 + `--no-faststart` 33s、NVMe 暂存 + faststart 37s。33s 已贴着"无论如何都要往 HDD 写一遍"的地板，所以收益全部来自读写分流；附带结论是暂存换到固态后 faststart 只贵 4 秒（原本贵 91 秒）。

**两条不变量**：发布永远是一次同卷 rename（原文件只被打开这一次，拷贝没跑完绝不可能伤到它）；不启用该选项时行为与今天逐字相同。后者是验收线——`MediaOutputTests.SuccessPublishesOnlyAfterWriterCompletes` 那句"暂存必须在目标目录"以及全套既有用例一字未改地继续通过。

机制是一个暂存名、两个家：`MediaOutput.Write` 新增可选第三参 `MediaScratch?`，同一个 `StagedNameFor` 出的名字既用在暂存卷（`working`）也用在目标卷（`staged`），于是清扫规则两处只有一条、投递只是同名跨目录复制、所有靠文件名判据的既有测试桩不用改。`working != staged` 时先 `scratch.Deliver` 再比对长度（O(1) 兜住半截拷贝），最后照旧 `File.Move`。暂存路径是 ffmpeg 的最后一个输出参数，所以 `BBDownTMuxer` 零改动；`StagedDurationDiffers` 只 ffprobe 传入的路径，跨卷无感。写 `Write` 加参数而不是读全局，是因为现有约 10 个调用点里 sidecar/bbdownt.json/分片合并/首次混流都继续用二参形式——"这些小写入绝不走暂存卷"因此是编译期事实，不靠人记。

`MediaScratch.Resolve(optionValue, destinationDir, freeSpaceProbe)` 决定要不要真的换卷，返回 null 就等于今天的行为，且顺序固定、每种只打一行：值空白（完全静默）→ 展开环境变量并 `GetFullPath` → 与目标只比 `Path.GetPathRoot`（同卷 `LogDebug` 退回；Windows 用 `OrdinalIgnoreCase`，沿用 `MediaOutput.DeleteInput` 的比较写法；不引入 `GetVolumeNameForVolumeMountPoint` 之类的 P/Invoke，两个分区同物理盘会判成不同卷从而白拷一遍，只慢不错）→ `CreateDirectory` + 试探写一字节再删（建目录对已存在的只读目录会静默成功，"可写不可删"是企业策略机的真实场景）→ 每次运行一次的 `SweepStaleScratch`。余量用 `DriveInfo(GetPathRoot(dir)).AvailableFreeSpace`（尊重配额与保留块，不是 `TotalFreeSpace`），UNC 会让它抛 `ArgumentException`，包 try/catch 后 null 表示"测不出 = 不设限"，失败开放。解析结果按 `(暂存目录, 目标卷根)` 记忆：正常下载链路每个视频都跑一次 `SetUpWork`，没有这张表就会在每个文件上重扫暂存目录（真实 `%TEMP%` 上是 O(n²)），还会把同一句退回警告刷几十遍。

两个使用点各加一个可选参数：`Program.ApplyMetadataFromSidecar`（并发写回，`MetadataApply.RunAsync` 里解析一次并注入）与 `Program.RefreshExistingMetadata`（`--metadata-only`，在 `HandleExistingOutput` 里就地按该文件的实际目录解析——穿一个 `MediaScratch` 参数到整条下载链不如查一次表准）。`MyOption.ScratchDir` 也是 **internal**，理由同 `MetadataApply`：`ServeRequestOptions : MyOption` + `[JsonSerializable(typeof(MyOption))]` 会把 public 属性变成 HTTP 可设字段，不能让远程请求在本地任意路径建目录写大文件；副作用是 `serve` 任务用不了该参数、`SetUpWork` 的参数 dump 不显示它。`ForBatchVideo` 走 `MemberwiseClone`，命令行给的值自然随批量复制下去，不进重置表。

**空间不足按失败处理**（不静默退回）：整批预检在扫描后、扇出前，按最大一集要求 `size + Max(64MB, size/16)`（`-c copy` 输出约等于输入），连一集都放不下就抛 `InvalidOperationException` 走红色失败块 + 退出码 1；够单集却不够 `jobs` 份则保留暂存并 `LogWarn` 建议降到几。逐文件在指纹判定"确实要重写整集"之后、起 ffmpeg 之前再探一次（并发 worker 会互相吃掉余量，解析时的快照只够看趋势），不足则该文件计 `Outcome.Failed` 并点名暂存盘与这一集的需求。跑途中真写满则是 `IOException` → 既有 catch → 该文件 Failed。拷贝回写同时还需要目标卷有 `size` 的余量，这个需求今天就存在（ffmpeg 原本就往那里写），本次不把守卫扩展到它。

**投递是可取消的**：`Deliver` 手写 1MB 分块循环而不是 `Stream.CopyTo`，因为取消检查必须落在同一个 1.36GB 文件内部（`CombineMultipleFilesIntoSingleFile` 的先例只在文件之间检查）；它读环境式 `CallCancel.Token`（同 `MediaOutput` 深处没有 token 参数的处境），所以没给 `Write` 加第四个参数。被打断时抛 `OperationCanceledException`，`MetadataApply.ApplyOne` 为此补了 `catch (OperationCanceledException) when (cancel.IsCancellationRequested) → Outcome.Interrupted`，否则中断路径的"在跑被掐断"计数会漏。拷贝后不做 `Flush(true)`：与今天一致（ffmpeg 自己的写也没强制刷盘）、rename 是日志型元数据操作、暂存按定义不在 SMR 上。

**测试口径**：CI 只有一个卷，所以 `MediaScratch.Resolve` 在 CI 上只能测到"什么时候不该用"（同卷/不可写/空白 → null）与拷贝、余量算法本身；`MediaScratch.ForDirectory` 跳过卷判定，让单测能在同一个临时卷上跑完整套"跨目录暂存 + 拷回 + 同卷改名"，它另带 `freeSpaceProbe` 与 `deliver` 两个注入位（半截拷贝与拷贝失败只有注入能造出来）。真跨卷由 `ScratchMuxFactAttribute` 门控：需要 `BBDOWN_SCRATCH_TEST_DIR` + ffmpeg/ffprobe + 该目录与 `Path.GetTempPath()` 真的不同根，否则 Skip——它是唯一能抓"跨卷 `File.Move` 退化"的用例，本机已用真 200MB mp4 端到端验证过（标签/章节/时长齐全、两处 `.partial` 事后皆空、模拟硬杀残留下次运行各自被清）。

## 本地导出（--export-metadata-local / -eml）

实现日期：2026-10-15。`-em` 的元数据来自 B 站接口，于是三类文件它处理不了：从未被 BBDown 写过的第三方视频、当前无网络/无登录态的环境、以及"把手头这份文件的元数据取出来、改完再塞回去"的离线编辑需求。`-eml` 形式与产物与 `-em` 完全一致（同一个 `MetadataSidecar`、同一套 `.meta.json` + `.meta/`、`MetadataApply.cs` 的消费逻辑一行没改），只把数据源换成文件本身：ffprobe 读容器/流标签与章节，ffmpeg 抽封面与内嵌字幕流。

### 为什么导出也要 ffmpeg，而 `-em` 不要

`-em` 的封面和字幕是接口给的 URL，下载即可；`-eml` 的这两样是容器里的**流**，必须用 ffmpeg 把它们抽成文件。所以它需要 ffmpeg 与 ffprobe 两个二进制，但仍**不改动视频**。定位复用 `MetadataApply.ResolveBinaries`（提为 internal，把写死那句提示抽成参数），在扇出之前一次；`--only-show-info` 干跑只做 ffprobe，因此那道 ffmpeg 门跳过（纯 ffprobe 的机器也能预览）。**刻意没改** `NeedsMuxer`/`FindBinaries`/`SpaceBatchDownload.IsExportOnly`：`-eml` 和 `-am` 一样在 `UpdateDownloaded.RunAsync` 里 `ResolveTargets` 之前分派，从不进 `SetUpWork`，那条链上的二进制定位与它无关。

### 字段映射是 `BuildContainerWrites` 的逆运算（本节的验收标准）

`BBDownMuxMetadata.cs` 的写出规则是单射可逆的：`episodeId == ""` 时只写 `title`；否则写 `title=episodeId` + `album=title`；`comment` 与 `description` 同写 desc；`artist` 非空才写；`a:0 language` 非空才写；`creation_time` 由 `pubTime` 秒数按 `...Z` 写出。`MetadataExportLocal.BuildSidecar` 逐条读回来（看到 `album` 就把 `title`/`album` 对调回 EpisodeTitle/Title；描述按 `comment`→`description`→`synopsis`；语言取 `a:0` 且把 mp4 的占位 `und` 当没有；`creation_time` 无偏移时按 UTC 理解）。

于是对一个本来就带着这些标签的文件，`-eml` 之后紧接 `-am` 必然被 `MetadataFingerprint.Compare`（比对方向是"期望 ⊆ 现状"）判成"已是最新"，一次 ffmpeg 都不起。真 ffmpeg 实测过：`容器标签 6 项、流标签 6 项、章节 2 个全部一致`，视频 md5 与 mtime 一字不变。**这条不靠断言字面量维持，靠 `MetadataExportLocalRoundTripTests` 用 lavfi 现造的成片跑完整往返维持**；改动 `BuildContainerWrites` 或 `BuildSidecar` 任何一侧都要看它是否还绿。

它因此不是"补全信息"的工具：文件里没有的简介、UP 主、分P标题它给不出。它的用处是离线导出、手工编辑 sidecar 再写回、以及把第三方文件的标签规范化补齐到 mp4 的规范键位。

### 三条无损门

导出的 sidecar 会被 `-am` 消费，而封装侧的几个分支会让"少导一项"变成"删掉一项"，所以导出侧必须保守：

- **只收 mp4 家族容器**（`.mp4/.m4a/.m4v`）。`BBDownTMuxer.UpdateMetadata` 固定 `-f mp4` 输出，给 `.mkv/.webm/.mov/.mp3` 导出的 sidecar 一旦被写回，容器会被原地换成 mp4——那是转格式。这类文件在枚举阶段就告警跳过，连 ffprobe 都不起。不限**来源**，只限**能被无损写回的容器**。
- **字幕全有或全无**。`BBDownTMuxer.cs:319` `if (usableSubs.Count == 0) -map 0:s?`：一条都不导时原字幕流连同标签被 `-c:s copy` 逐字搬运；导了 N 条（N>0）时旧字幕流整体丢弃。所以只要有一条不能精确还原（位图字幕 `hdmv_pgs/dvd_subtitle/dvb_subtitle/xsub` 转 srt 需要 OCR、未知编码、ffmpeg 失败、或语言标签还原不出 lan 键）就整批不导，并点名是哪一条；单条抽失败时已抽成的几条一并删掉，绝不留"素材在、清单没记"的半份状态。lan 键的反查按 `(ISO 码, 显示名)` **整对**匹配：只对得上码而对不上名，说明这条轨不是本程序写的，硬还原会把原作者起的轨名改掉。
- **封面只在"恰好两条视频流、`attached_pic` 排在最后一条"时才导**。`BBDownTMuxer.cs:317` 有封面时 `-map 0:v:0?` 只留主流再加新封面，若封面在 `v:0` 而正片在 `v:1`，写回会把正片丢掉。判不过就 `CoverFileName=""`，写回于是走 `-map 0:v?` 把两条视频流原样保留——宁可少一个可编辑的封面文件，不可丢正片。

另外**附属目录永远是"先写临时、再整体改名"**：`<名>.meta.tmp-<guid>` 里抽完，全部成功后才 `Delete(target)` + `Directory.Move`。反过来（先删旧的再抽）中途崩掉会让旧 sidecar 指向已消失的封面，而 `BuildMuxPlan()` 把 `File.Exists == false` 静默当成"本次没有封面"，一次 `-am` 就把封面洗掉了——那是真实的数据退化。孤儿 `.meta.tmp-*` 由扫描阶段清扫，沿用 `MediaOutput.SweepStaleStaged` 的纪律（严格匹配命名形状 + 一分钟新鲜度 + 只删不抛）。

### 探测扩项为什么加在 ReadTags 而不是新起一次探测

`MediaProbe.ReadTags` 的 `-show_entries` 加了 `stream=index,codec_name,codec_type` 与 `stream_disposition=attached_pic`，`StreamTag` 补 `CodecName`/`AttachedPic` 两个**带默认值的尾字段**（所有既有位置构造与 sidecar JSON 都不受影响，`MetadataSidecarIO.Version` 仍是 1，新字段不落盘）。另起一次 `DetectCoverStream` 会破"每个文件只读一次文件头"这条不变式，更糟的是要复制第二份"按 codec_type 分组的序号"——`IndexInType` 是 `-map 0:v:N`、`-metadata:s:X:N` 与 `MetadataFingerprint.present` 三处共用的编号口径，两处各自解析一旦漂号，`-eml` 会抽错流而指纹看不出来。注意 `JsonElement.TryGetProperty` 在未初始化节点上会抛 `InvalidOperationException` 而不是返回 false，所以 `disposition` 必须先验 `ValueKind`（老文件与别的调用方都不带这个对象）。

### 扫描与调度

`MetadataExportLocal.Collect` 与 `MetadataApply.Collect` 方向相反（那里"有 sidecar 才找视频"，这里"有视频就产 sidecar"），所以不复用。幂等跳过这里敢用 mtime 而 `MetadataApply` 刻意不用：那边判"导出后视频是否被换过"（拷贝会白刷 mtime，误报率高，只用 size）；这边判"自上次导出后有没有再被写过"，`updatedAt` 取的是导出那一刻，mtime 早于它就必然没被写过，方向上偏保守（只会多跑一次，不会误当已导出现），再叠 size 与素材存在性三道闸门。同目录有 `bbdownt.json` 时按 `pages[].file` 命中顺带填 `sourceUrl`/`page`（纯本地、读不出就留空），但**它的缺失绝不改变处理范围**。

扇出照 `MetadataApply.FanOutAsync` 的形状（`Parallel.ForEachAsync` + `Math.Clamp(ConcurrentMux,1,16)`，`--debug` 强制串行，每 worker 成块日志）。全程绝对路径、不 chdir，每个工作单元"一个视频 → 它自己的 sidecar 与附属目录"，零共享文件，因此并发安全；`-cm` 的既有语义（NAS/机械盘建议 1-2）同样适用。不做暂存盘预检：产物只是几百 KB 的 srt 与几十 KB 的图，空间预检收益为 0。

**与 `-em` 的章节三层链无关**：`-eml` 的章节只有第三层（文件里已有的），这是刻意的——本地导出不该为了章节去读一次播放响应。别把 `-em` 的 `clip_info` 逻辑"修"过来（见 `devdocs/bangumi-chapters.md`）。

**测试口径**：单测用假 ffprobe JSON 喂 `readProbe`、`Func<IEnumerable<string>, CancellationToken, int>` 桩替掉抽流（`MetadataExportLocalTests`，37 例，覆盖字段映射、三条无损门、容器门、幂等、干跑、缺 ffmpeg）。真 ffmpeg 的往返在 `MetadataExportLocalRoundTripTests`，复用 `ChapterMuxFact` 门控与 lavfi 现场造素材（正片 + 尾部 `attached_pic` 封面 + 中文字幕 + 两个中文章节 + 全套容器标签），断言"导出 → 写回是 no-op"与"手改 sidecar → 写回后章节/封面标记/字幕轨名/音频语言都还在"。

## 命令行基础设施改动

`System.CommandLine 2.0.0-beta4` 不允许同一 `Option` 实例挂到两个命令（`AddOption` 会设置 `Parent`），因此根命令的 60+ 个选项改由 `foreach (var o in AllOptions) rootCommand.AddGlobalOption(o)` 注册。global option 递归作用于子命令，子命令于是复用同一批实例，`MyOptionBinder.Bind(ParseResult, url)` 抽出来供两条入口共用（追更没有 url，传 `""`）。

两处连带改动：

- `BBDownTConfigParser` 的配置文件白名单原本读 `rootCommand.Options`，而 global option 不在其中，必须并入 `CommandLineInvoker.OptionAliases`，否则 `BBDownT.config` 里的 `-dd`/`-p` 会集体被判成无法识别的配置项（`ConfigParserTests.ConfigFile_SelectPageAndDanmaku_AreRecognisedAndMerged` 守这条）。
- `Program.InvokeCommandLineAsync` 的子命令分派：原先只有 `serve` 会转传完整 arg 列表，现在 `update-downloaded` 同走该分支（并把 `commandName` 传给 `HandleConfig` 以便按子命令上下文校验配置）。副作用是 `login`/`logintv`/`serve` 现在也接受全部根选项。
