# 追更已下载番剧（update-downloaded / ud）

实现日期：2026-10-11。目标是让 `-p ALL -dd` 下载过的番剧可以一条命令补新集，且能只刷新弹幕或元数据。

## 功能与入口

- CLI：`BBDownT update-downloaded [<目录>] [根命令的全部选项]`，短名 `ud`。`<目录>` 缺省为当前目录（回落顺序：位置参数 → `--work-dir` → 当前目录）。
- 无 HTTP 入口：扫描目录不落在 `MyOption` 上，`ServeRequestOptions` 继承不到它，服务器任务无法触发追更。
- 独占刷新模式：`--danmaku-only`（只刷弹幕）、`--metadata-only`（只刷元数据）、`--export-metadata`（只把元数据写到视频外部，见后文）与 `--json-only`（只迁移 bbdown.json，见下文）。`--sub-only`/`--cover-only`/`--video-only`/`--audio-only`/`--download-all`/`--interactive` 在 `UpdateDownloaded.Validate` 里直接拒绝；`--only-show-info` 允许当干跑。

## bbdown.json 的两个新字段

`Program.WriteBbdownMetadata` 新增 `BbdownMarkers(SelectPage, DanmakuFormats)` 入参，只在有值时写键：

| 键 | 值 | 来源 |
|---|---|---|
| `selectPage` | 用户传入的 `-p` 原串 | `myOption.SelectPageSpecified` |
| `danmakuFormats` | 生效格式串，如 `xml,ass` | `downloadDanmaku`（`-dd` 或 `--danmaku-only`）+ `ParseDownloadDanmakuFormats` |

不写 `null`/`false`：写元数据总是先读回既有 JSON 再合并，缺省即保留历史值，因此一次不带 `-dd` 的重跑不会把已记录的弹幕标记抹掉。`selectPage` 额外只增不降级（`ShouldRecordSelectPage`）：记成 `ALL` 之后，用户单独补下一集（`-p 3`）会把 `3` 写回来，但那等于把目录从"按全集下载过"里踢出去，之后 `ud` 不再自动追更它，所以 `ALL` 粘性保留。三个调用点（`--danmaku-only` 分支、正常下载完成、`HandleExistingOutput`）都收到同一份 markers，所以旧目录在首次追更时即被补写新字段。

`BbdownMarkers` 挂在 `DownloadPagesAsync` 里构造，因为"本次是否覆盖全部分P"只有在那里才知道（`GetSelectedPages` 返回 `null` 即 ALL）；`downloadDanmaku` 本来就是 `DownloadPageAsync` 的入参。

## bbdown.json v2 结构（2026-10-11 扩展）

写键核心收敛为 `Program.UpdateBbdownMetadata(dir, sourceId, title, markers, details, pageUpdates)`，`WriteBbdownMetadata` 是它的"单文件条目"封装。新增键与写值规则：

| 键 | 值 | 来源 | 写值规则 |
|---|---|---|---|
| `version` | `2` | 固定 | 每次写出都置 2，旧 v1 文件合并写入时自动升级 |
| `media.aid/bvid/epid/ownerName/pubTime` | view 级媒体元数据 | `Page`（view/season 接口） | 非空/`pubTime>0` 才写；合并进既有子对象 |
| `download.filePattern/multiFilePattern/encodingPriority/dfnPriority/audioLanguage/subtitleLanguage/aria2c` | 可重放参数快照 | `BbdownDownloadOptions.From(MyOption)` | 空串/false 不写；"最新非默认值覆盖"，第二次没给则保留旧值 |
| `pages[].title/cid/dur/res` | view 级分P数据 | `Page` | 始终可写（json-only/试看响应也有） |
| `pages[].quality/fps/codecs/audioCodecs` | 实际选中流 | playurl 选中的 `Video`/`Audio` | 试看响应（`parsedResult.IsPreviewOnly`）时不写，保留旧值 |
| `extra` | 自由扩展位 | — | 程序从不生成、从不删除 |

合并兼容性：`pages[]` 条目替换改为"克隆旧 JsonObject → 覆盖本次有值键 → 放回"，所以本次缺席的键（旧 `file`、旧流级信息）与双方都不认识的键（顶层与条目两级）都原样保留，外部脚本写入的数据不会被洗掉。

载体类型（均在 `Program` 内）：`BbdownPageDetails(Media, Stream, Download)` 每分P构造一次，`From(p, video, audio, includeStream, option)`；`includeStream=false` 表示本次没有可信的流信息。`DownloadPageAsync` 在试看校验之后构造，DASH 分支用选中轨道、DURL 分支没有轨道信息。

## --json-only 迁移模式

`BBDownT ud <目录> --json-only`（或根命令 `BBDownT <视频> --json-only`）：只更新 `bbdown.json`，不调 playurl、不写任何媒体文件。

- **实现**：`DownloadPagesAsync` 在 plan 计算后、runner 之前早退（`Program.UpdateBbdownJsonOnly`）。页集合复用 `plan.Pages`（显式 `-p` 可收窄，缺省全集，新集也会建无 `file` 条目）。
- **目标目录**：ud 场景由 `BuildChild` 直通 `metadata.Dir`（`MyOption.BbdownJsonDir`，`ForBatchVideo` 会重置），免疫 `-F/-M` 漂移；根命令场景回落 `FormatSavePath` 推导。
- **语义**：迁移不改写用法标记（markers 传 `default`，`selectPage`/`danmakuFormats` 保留历史值）；`--only-show-info` 下是干跑不落盘；与 `--danmaku-only`/`--metadata-only` 互斥（`UpdateDownloaded.Validate`），与其他独占模式同给时 `HandleConflictingOptions` 显式忽略。它不算 artifact-only 模式，更新的是全部分P。

## 大会员门槛分析（为什么 json-only 无需大会员）

`bbdown.json` 的全部数据只有两个来源，都不经过 playurl：

1. **view/season 接口**（`VInfo`/`PagesInfo`）：`media` 各键与 `pages[].title/cid/dur/res`。`Page` 自带 `aid/cid/epid/title/dur/res/pubTime/ownerName/bvid`（`Entity.cs`），这些不是会员门槛数据。
2. **本地命令行参数**（`MyOption`）：`download` 快照与 markers。

playurl（`ExtractTracksAsync`，每分P内调用）才是会员门槛：无大会员时会员番剧返回 `IsPreviewOnly` 试看片段。因此：

- `--json-only` 全程不进 playurl → 无大会员（甚至无登录）即可完成旧目录迁移。
- `--metadata-only` 借 `CheckPreviewMetadataRefresh` 的 ffprobe 时长校验（既有文件时长 ≥ 整集，1% 容差）对完整正片放行 ffmpeg 元数据刷新，同样可用。
- 反向场景（接口能拿到完整正片、已存在文件却是旧版留下的试看片段）由 `HandlePreviewExistingOutput` 处理：时长不足整集即重新下载覆盖；`--metadata-only` 无法修复试看片段，返回 Failed 并提示去掉该参数重下。判定与 `CheckPreviewMetadataRefresh` 共用 `IsDurationShorterThanEpisode`（1% 容差，≥3s），接口未给整集时长或 ffprobe 不可用时保守维持跳过。
- 唯一拿不到的是流级字段（`quality/fps/codecs/audioCodecs`）；试看响应绝不能把这些值写进 bbdown.json（它们不代表当初下载的流），合并语义下旧值保留、无值缺省，不影响追更。

## 扫描与筛选

`BbdownMetadataReader.TryRead` 是纯 IO：坏 JSON、无 `bbdown.json`、既无 `url` 又无 `sourceId` 都返回 `null`，绝不抛给调用方。`Scan` 对返回 `null` 的目录分两种口径播报：目录里**有** `bbdown.json` 却读不出来源 → `LogWarn`（这种目录整目录零产出，静默跳过只会被当成"莫名其妙被落下"）；根本没有该文件 → `LogDebug`（追更仓库根时 `logs/`、编码目录这类兄弟目录属正常）。

- 目录入选按模式分三条线（`IsEligibleDirectory(metadata, parent)`）：
  - `--json-only` 是迁移，页集合来自接口，只要目录有可读的 `bbdown.json` 就入选，不受全集证据限制。
  - `--danmaku-only`/`--metadata-only` 的作用范围是 `pages[]` 记过的分P，因此只要求 `pages.Count > 0`；一条记录也没有就跳过（空范围会退回 `GetSelectedPages`，"只刷元数据"会变质成"下载整季"），显式 `-p ALL` 也不能凭空造出刷新范围。
  - 常规追更要补新集，才需要"当初按全集下载"的证据：`pages.Count > 1`（旧版文件没有 `selectPage`，多P目录本身就是证据）或 `selectPage == ALL`。显式 `-p ALL` 或显式 `-dd` 令该筛选作废——单P目录重放出的分P集合由 url 自己决定：`ep`/`ss`/`?p=N` 都被接口锁定到那一集，只有裸 `BV`/`av` 与 `md` 链接才会展开成全集追更；记录里写着更窄 `-p` 的目录不作废（当初刻意只下了某几集，补弹幕请用 `--danmaku-only`）。
- 弹幕刷新：`danmakuFormats` 存在，或每个 `pages[]` 条目都记载了 `xml`/`ass`。显式 `-dd` 强制刷新；`--danmaku-only` 更是无条件刷新（`Program.cs` 里 `downloadDanmaku = DownloadDanmaku || DanmakuOnly`），故 `WillRefreshDanmaku` 与逐目录日志都用它，否则会把真要刷的弹幕标成"跳过"。
- 分P选择：入选原因是 `ALL` 或旧文件多P时，重放 `-p ALL` 以取到新集；显式 `-p` 优先。
- `--danmaku-only`/`--metadata-only` 把 `pages[]` 的页号交给 `MyOption.UpdateRecordedPages`，`DownloadPagesAsync` 用 `Program.RetainRecordedPages` 与接口当前分P取交集。不能拼成 `"1,2,3"` 丢给 `PageSelectionParser`：它对越界集号抛 `ArgumentException`，而撤集、`ss` 重新映射到别的季、目录改名都会让记载页号越界。

## 执行目录不变式

`ExecDir` 恒为"含 `bbdown.json` 的目录的父目录"。默认多P模板是 `<videoTitle>/[P<pageNumber>]<pageTitle>`，成品写在 `<父>/<标题>/` 下，`bbdown.json` 就在其中；只有 CWD 为父目录时 `ShouldUseMuxedOutputCache` 才命中既有成品，"跳过已下完的集"才成立。

默认模板过去用 `<pageNumberWithZero>`，而它的补零宽度是 `pagesCount.ToString().Length`（`Program.cs` 里 `pagesCount = vInfo.PagesInfo.Count`）——番剧更新集数跨过 9→10 就换宽度，同一集拼出另一个文件名，"已存在"检查失效而重下一遍（追更时集数一直在长，所以番剧最容易踩）。改用 `<pageNumber>` 后文件名与分P总数无关，这条漂移路径从源头消失；仍用 `-M` 自选 `<pageNumberWithZero>` 的用户得自己保证每次模板一致。

因此 `<目录>` 传仓库根还是传番剧目录本身只影响处理范围，不影响落盘路径。产物文件名仍由**当前** `-F/-M` 决定，`pages[].file` 只用于页选择，不回填旧文件名——自定义模板时应保持与当初一致，否则会重下一遍。例外：`--export-metadata` 用 `pages[].file` 定位已存在的成片（模板漂移也能找到），`--apply-metadata` 干脆完全不碰模板，只按 sidecar 里记的名字配对，且全程不 chdir，因此与执行目录无关。

逐目录串行，目录间等待 `--delay-per-video`（ud 没写该参数时由 `UpdateDownloadedBinder` 补成 3 秒默认，见 `UpdateDownloaded.DefaultDirectoryDelaySeconds`）；单项失败只计数不中断，末尾抛 `InvalidOperationException` 汇总，错误展示与根命令共用 `Program.RunWithFailureReportingAsync`。

## 外挂元数据两步化（--export-metadata / --apply-metadata / --concurrent-mux）

实现日期：2026-10-13。动机是 `ud --metadata-only` 太慢：它把"取元数据"和"重写视频"绑在一次执行里，每个文件都要整读一遍再写出第二份完整容器（`-c copy` 只是不重编码，搬运照旧），`-movflags faststart` 还要再重写一遍全文件，前后各加一次 ffprobe，而且全程串行、目录之间默认等 10 秒。

| | `--export-metadata` (`-em`) | `--apply-metadata` (`-am`) |
|---|---|---|
| 网络 | view/season + 章节 + 字幕 + 封面；**不调 playurl 取流地址**，但番剧在 `view_points` 为空时会读一次播放响应取 `clip_info` 分段 | 零 |
| ffprobe | 原文件一次（结果落进 sidecar） | 每文件一次只读文件头的比对（`MetadataFingerprint`）+ 暂存文件时长守卫 |
| 写视频 | 从不 | 每文件 ffmpeg `-c copy` 重封装 |
| 调度 | 逐目录串行，沿用 `--delay-per-video` | `(目录 × 文件)` 扁平扇出，`--concurrent-mux` 限并发 |

### 参数

三个全局选项（`CommandLineInvoker.cs`，紧跟 `--metadata-only`）：`--export-metadata/-em`、`--apply-metadata/-am`、`--concurrent-mux/-cm`（int，默认 4，1-16，带 `AddValidator`）。`MyOption` 上对应 `MetadataExport`/`MetadataApply`/`ConcurrentMux` 一律 **internal**：`ServeRequestOptions : MyOption` + `[JsonSerializable(typeof(MyOption))]` 会把每个 public 属性变成 HTTP 任务可设置的字段，而"整目录并发重封装"不能有 API 入口（同 `BbdownJsonDir`/`SelectPageSpecified` 的先例）。副作用：`SetUpWork` 那行 `JsonSerializer.Serialize(myOption…)` 调试输出不再显示这三个开关，改由 `HandleConflictingOptions`/导出侧各补一条 `LogDebug`。

校验集中在 `UpdateDownloaded.Validate`（任何文件系统操作之前）：`-em` 与 `-am` 互斥；两者都与 `--metadata-only`/`--json-only`/`--danmaku-only`/`--sub-only`/`--cover-only`/`--video-only`/`--audio-only` 互斥；`-am` 额外拒绝 `--skip-mux`（写回就是混流，`--metadata-only + --skip-mux` 今天只警告，但那样等于什么都没做）；`-cm` 越界拒绝。`--scratch-dir/-sd` 是第四个写回选项（`Option<string>`，值必填，紧挨 `-cm` 归入同一族，见下节）：它不进 `UpdateDownloaded.Validate`（与任何模式都不冲突，用不到也只是白给），也不加 `AddValidator`（合法性取决于磁盘现状而不是字面量）；值必须必填是 `ZeroOrOne` 的教训——那样 `--scratch-dir -cm 2` 会把 `-cm` 吞成目录名，而 binder 补默认值也救不回这种歧义。根命令只允许 `-em`（与 `--json-only` 同款早退，天然可用）；`-am` 在 `ExecuteWorkAsync` 开头直接抛 `ArgumentException`——它按目录扫描，与"给出一个视频链接"的入口语义不符，也省掉一份扫描根回退逻辑的重复。`-am + --use-mp4box` 只 `LogDebug` 忽略（mp4box 不能原地重写）。

### sidecar 形态

每个视频旁：`<视频名>.meta.json` + `<视频名>.meta/`（`cover.jpg`、`sub-N.srt|ass`）。**没有**复用 `bbdown.json`：后者是"这个目录当初怎么下的"的登记簿（目录级、读-改-写、全局锁），sidecar 是"待办工作"，而且并发时以 `(sidecar → 视频)` 为工作单元才是"一个工人、一个输入、一个输出、零共享文件"，否则 N 个工人要抢同一份目录级 JSON。读写走 `JsonNode` DOM（抄 `BbdownMetadataReader` 的"任何异常都只当没有元数据"），写经 `MediaOutput.Write` 原子落盘，`MetadataSidecarIO.Read` 把 `media.file` 与附属文件名解析成绝对路径。

关键是 `original.formatTags`/`original.streams`：`BBDownTMuxer.UpdateMetadata` 用 `-map_metadata:g -1 -map_metadata:s -1` 关闭了继承，音频语言、字幕标题这些接口拿不到的标签必须透传，今天靠 `MediaProbe.ReadTags(savePath)` 现读（`Program.cs:1420`）。导出时把它读回来落盘，写回阶段才可能"零探测原文件"。章节同理：导出侧就把"三层来源"算成最终值（见下），写回只认一个数组，`preserved.Chapters` 恒为空。`media.hasVideoStream` 由流级标签推出 `audioOnly`，`media.sizeBytes` 用于陈旧判定。

### 导出路径

挂在 `DownloadPagesAsync` 里 `--json-only` 早退的同款位置（`Program.cs:672-677` 之后），调 `Program.ExportMetadataSidecars`。**没有**把开关塞进 `DownloadPageAsync`：那个 489 行的函数带 `goto downloadPage` 重试态，要在 ≥5 处判分支，还要顺带走一遍轨道选择、PCDN 替换、试看门控这些与刷新无关的流程。早退位置已经有 `vInfo`、被 `RetainRecordedPages` 收窄过的 `plan.Pages`、`input`、`apiType`、`lang`、`aidOri`、`firstEncoding`，`SetUpWork` 也已跑完凭据与二进制定位，导出阶段仍是串行，不存在 chdir 竞争。

导出**不下载任何媒体、不解析可选流**，但会为章节读一次播放响应（见下），所以"导出完全不碰 playurl"的说法只在不需要番剧分段时成立。

每步都尽力而为、单分P失败只记日志：定位成片（优先 `UpdateRecordedFiles[page]` 拼 `BbdownJsonDir`，免疫 `-F/-M` 漂移；退回 `BuildMetadataRefreshPath`，两个候选的完整路径都会在跳过日志里给出）→ `ReadTags` → 时长不足整集则跳过（`IsDurationShorterThanEpisode`，替掉会员门控的 `CheckPreviewMetadataRefresh`）→ 整体重建附属目录 → 章节 → 字幕按 `sub-N` 序号命名（`lan` 里可能带 `/`，序号让写读两侧顺序天然一致）→ 封面 → 写 sidecar。`pubTime` 取 `p.pubTime`（与刷新路径一致，注意首次混流用的是 `vInfo.PubTime`，两者不同源）。

**章节必须与混流同源**：`ExportOnePageSidecar` 的取章节顺序是 `FetchPointsAsync`（player 接口 `view_points`）→ 播放响应的 `ExtraPoints`（`Parser.ExtractTracksAsync(...)`，`aidOri` 形如 `ep:` 才认得出番剧，必须透传原串）→ 文件已有章节，与 `Program.cs:727`+`:805-808`+`UpdateMetadata` 的 `preserved.Chapters` 回退逐层对应。第二层缺失时的表现是"刷新看起来没生效"：番剧的 `view_points` 基本为空，于是直接退到第三层，把改名之前写进文件的 `正片`/空标题原样抄回 sidecar（2026-10-13 线上实测：BLOOM 章节停在 1332 而整集 1415、成龙历险记 4 段全空标题）。第二层只在第一层为空时才发请求，失败（会员受限/风控）只警告并继续走第三层，不中断该页导出；分段与是否登录、是否试看无关（`devdocs/bangumi-chapters.md` 实测）。

因为导出不进 `HandleExistingOutput`，`Program.cs:1403-1406` 那段"刷新后删除封面/字幕"的逻辑一行都不用改——这是将产物直接下载到附属目录、而不是先下临时目录再搬的最大理由。`NeedsMuxer` 加了 `|| MetadataExport`（导出不需要 ffmpeg），`FindBinaries` 的 ffprobe 门放宽到 `(MetadataOnly || MetadataExport) && !SkipMux`（ffmpeg 门保持原样，否则导出会被无 ffmpeg 的环境卡住）。

### 写回路径

`MetadataApply.RunAsync` 在 `UpdateDownloaded.RunAsync` 里 `ResolveTargets` 之前分派（扫描根先抽成 `ResolveScanDir`）。它绕开 `ExecuteWorkAsync`/`SetUpWork`：那条链每次都 `CheckLogin` + view/season、写 `Config.*`、写 `HTTPUtil.UserAgent`，尤其 `Environment.CurrentDirectory = dir`（`Program.Methods.cs:576`）是进程全局的，`(目录 × 文件)` 并发必然互相踩——`UpdateDownloaded.cs` 里"必须在任何一次 chdir 之前定住扫描根"的注释就是同一条约束。因此写回全程绝对路径、不 chdir、不写 `bbdown.json`、不起 HTTP；ffmpeg/ffprobe 在扇出前解析一次，worker 内只读。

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

机制是一个暂存名、两个家：`MediaOutput.Write` 新增可选第三参 `MediaScratch?`，同一个 `StagedNameFor` 出的名字既用在暂存卷（`working`）也用在目标卷（`staged`），于是清扫规则两处只有一条、投递只是同名跨目录复制、所有靠文件名判据的既有测试桩不用改。`working != staged` 时先 `scratch.Deliver` 再比对长度（O(1) 兜住半截拷贝），最后照旧 `File.Move`。暂存路径是 ffmpeg 的最后一个输出参数，所以 `BBDownTMuxer` 零改动；`StagedDurationDiffers` 只 ffprobe 传入的路径，跨卷无感。写 `Write` 加参数而不是读全局，是因为现有约 10 个调用点里 sidecar/bbdown.json/分片合并/首次混流都继续用二参形式——"这些小写入绝不走暂存卷"因此是编译期事实，不靠人记。

`MediaScratch.Resolve(optionValue, destinationDir, freeSpaceProbe)` 决定要不要真的换卷，返回 null 就等于今天的行为，且顺序固定、每种只打一行：值空白（完全静默）→ 展开环境变量并 `GetFullPath` → 与目标只比 `Path.GetPathRoot`（同卷 `LogDebug` 退回；Windows 用 `OrdinalIgnoreCase`，沿用 `MediaOutput.DeleteInput` 的比较写法；不引入 `GetVolumeNameForVolumeMountPoint` 之类的 P/Invoke，两个分区同物理盘会判成不同卷从而白拷一遍，只慢不错）→ `CreateDirectory` + 试探写一字节再删（建目录对已存在的只读目录会静默成功，"可写不可删"是企业策略机的真实场景）→ 每次运行一次的 `SweepStaleScratch`。余量用 `DriveInfo(GetPathRoot(dir)).AvailableFreeSpace`（尊重配额与保留块，不是 `TotalFreeSpace`），UNC 会让它抛 `ArgumentException`，包 try/catch 后 null 表示"测不出 = 不设限"，失败开放。解析结果按 `(暂存目录, 目标卷根)` 记忆：正常下载链路每个视频都跑一次 `SetUpWork`，没有这张表就会在每个文件上重扫暂存目录（真实 `%TEMP%` 上是 O(n²)），还会把同一句退回警告刷几十遍。

两个使用点各加一个可选参数：`Program.ApplyMetadataFromSidecar`（并发写回，`MetadataApply.RunAsync` 里解析一次并注入）与 `Program.RefreshExistingMetadata`（`--metadata-only`，在 `HandleExistingOutput` 里就地按该文件的实际目录解析——穿一个 `MediaScratch` 参数到整条下载链不如查一次表准）。`MyOption.ScratchDir` 也是 **internal**，理由同 `MetadataApply`：`ServeRequestOptions : MyOption` + `[JsonSerializable(typeof(MyOption))]` 会把 public 属性变成 HTTP 可设字段，不能让远程请求在本地任意路径建目录写大文件；副作用是 `serve` 任务用不了该参数、`SetUpWork` 的参数 dump 不显示它。`ForBatchVideo` 走 `MemberwiseClone`，命令行给的值自然随批量复制下去，不进重置表。

**空间不足按失败处理**（不静默退回）：整批预检在扫描后、扇出前，按最大一集要求 `size + Max(64MB, size/16)`（`-c copy` 输出约等于输入），连一集都放不下就抛 `InvalidOperationException` 走红色失败块 + 退出码 1；够单集却不够 `jobs` 份则保留暂存并 `LogWarn` 建议降到几。逐文件在指纹判定"确实要重写整集"之后、起 ffmpeg 之前再探一次（并发 worker 会互相吃掉余量，解析时的快照只够看趋势），不足则该文件计 `Outcome.Failed` 并点名暂存盘与这一集的需求。跑途中真写满则是 `IOException` → 既有 catch → 该文件 Failed。拷贝回写同时还需要目标卷有 `size` 的余量，这个需求今天就存在（ffmpeg 原本就往那里写），本次不把守卫扩展到它。

**投递是可取消的**：`Deliver` 手写 1MB 分块循环而不是 `Stream.CopyTo`，因为取消检查必须落在同一个 1.36GB 文件内部（`CombineMultipleFilesIntoSingleFile` 的先例只在文件之间检查）；它读环境式 `CallCancel.Token`（同 `MediaOutput` 深处没有 token 参数的处境），所以没给 `Write` 加第四个参数。被打断时抛 `OperationCanceledException`，`MetadataApply.ApplyOne` 为此补了 `catch (OperationCanceledException) when (cancel.IsCancellationRequested) → Outcome.Interrupted`，否则中断路径的"在跑被掐断"计数会漏。拷贝后不做 `Flush(true)`：与今天一致（ffmpeg 自己的写也没强制刷盘）、rename 是日志型元数据操作、暂存按定义不在 SMR 上。

**测试口径**：CI 只有一个卷，所以 `MediaScratch.Resolve` 在 CI 上只能测到"什么时候不该用"（同卷/不可写/空白 → null）与拷贝、余量算法本身；`MediaScratch.ForDirectory` 跳过卷判定，让单测能在同一个临时卷上跑完整套"跨目录暂存 + 拷回 + 同卷改名"，它另带 `freeSpaceProbe` 与 `deliver` 两个注入位（半截拷贝与拷贝失败只有注入能造出来）。真跨卷由 `ScratchMuxFactAttribute` 门控：需要 `BBDOWN_SCRATCH_TEST_DIR` + ffmpeg/ffprobe + 该目录与 `Path.GetTempPath()` 真的不同根，否则 Skip——它是唯一能抓"跨卷 `File.Move` 退化"的用例，本机已用真 200MB mp4 端到端验证过（标签/章节/时长齐全、两处 `.partial` 事后皆空、模拟硬杀残留下次运行各自被清）。

## 命令行基础设施改动

`System.CommandLine 2.0.0-beta4` 不允许同一 `Option` 实例挂到两个命令（`AddOption` 会设置 `Parent`），因此根命令的 60+ 个选项改由 `foreach (var o in AllOptions) rootCommand.AddGlobalOption(o)` 注册。global option 递归作用于子命令，子命令于是复用同一批实例，`MyOptionBinder.Bind(ParseResult, url)` 抽出来供两条入口共用（追更没有 url，传 `""`）。

两处连带改动：

- `BBDownTConfigParser` 的配置文件白名单原本读 `rootCommand.Options`，而 global option 不在其中，必须并入 `CommandLineInvoker.OptionAliases`，否则 `BBDownT.config` 里的 `-dd`/`-p` 会集体被判成无法识别的配置项（`ConfigParserTests.ConfigFile_SelectPageAndDanmaku_AreRecognisedAndMerged` 守这条）。
- `Program.InvokeCommandLineAsync` 的子命令分派：原先只有 `serve` 会转传完整 arg 列表，现在 `update-downloaded` 同走该分支（并把 `commandName` 传给 `HandleConfig` 以便按子命令上下文校验配置）。副作用是 `login`/`logintv`/`serve` 现在也接受全部根选项。
