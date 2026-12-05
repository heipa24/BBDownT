# 按系列批量下载番剧（--select-series / -S）

实现日期：2026-12-05。目标：给任意一集链接，只下这个 PGC 系列里的指定季或电影，落盘成 `系列名/季名/视频`，并在系列目录留一份清单。

## 数据来源

番剧页顶部的 `SectionTabs` 不是服务端渲染的按钮，页面是 Next.js，SSR 数据放在 `<script id="__NEXT_DATA__">` 的 react-query `dehydratedState` 里，`queryKey` 为 `pgc/view/web/simple/season`；hydration 后才按数据渲染按钮，所以首屏 HTML 里 `data-item-id` 出现 0 次。

- 菜单数据：`https://api.bilibili.com/pgc/view/web/simple/season?ep_id={ep}` → `result.seasons[]`，`season_id` 对应按钮的 `data-item-id`，`season_title` 是按钮文字，当前季带 `SectionTabs_menuActive`。
- 完整季：`https://api.bilibili.com/pgc/view/web/season?season_id={id}` → `result.title`、`result.media_id`。

`seasons[]` 只有菜单短名，没有 `title`；完整作品名（`明日方舟：黎明前奏`）必须按 season_id 另查。菜单名与 title 是两套字符串：`TV` ↔ `葬送的芙莉莲`、`立志篇` ↔ `鬼灭之刃`、`动画` ↔ `罗小黑战记`。

`VInfo` 新增 `SeriesId`、`SeriesTitle`、`Seasons`（`PgcSeasonRef`），`BangumiInfoFetcher` 从 `result.series.series_id` / `series_title` / `result.seasons[]` 解析，按 season_id 去重，菜单名缺失回退成 `season {id}`。

## 参数与语法

`-S, --select-series`，绑定到 `MyOption.SelectSeries` / `SelectSeriesSpecified`，`ForBatchVideo` 会清空，避免子任务再展开系列。`-S` 与 `-sd`（`--scratch-dir`）在 System.CommandLine 下按精确短名解析，不冲突。

```
-S ALL
-S "小刻的画图写话 中配版"
-S "黎明前奏 日配版=1-3,U探泰拉=ALL"
```

`SeriesSelectionParser.Parse` 返回 `(All, Picks)`：`ALL`（忽略大小写）表示全系列；否则按逗号分项，每项 `季名[=选集]`。用 `=` 分栏而不是 `:`，因为 B 站标题里几乎不出现半角等号，全角冒号却常见。空项、缺季名、`=` 后空、同名重复都直接报错。

选集优先级：项内 `=选集` > 全局 `-p` > `ALL`（`SeriesBatchDownload.DescribePages`）。所以不带 `-p` 的季默认下整季正片——这是显式纠正过的行为，不能退化成"第 1 集"。

## 名称匹配

`SeriesSelection.MatchAsync`：先按菜单短名精确匹配（`OrdinalIgnoreCase`，两端 `Trim`）；短名没命中才逐季调单季接口补查 `title`，结果按 season_id 缓存，同一季只查一次。命中多季抛 `ArgumentException` 并列出候选的 season_id / 菜单名 / 标题；完全没命中列出该系列全部可选季。不静默挑一个——`罗小黑战记` 的动画（1733）和电影（28198）`title` 完全相同，猜错就是下错一整季。

同一季被两项指定了不同选集也报错（`Select` 里的 `pagesBySeason` 检查）。

## 输出结构与系列目录定位

系列/季两层目录可以用 `-M`（或 `-F`）里的 `<seriesTitle>` / `<seasonTitle>` 完全自定义：

```
-M "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>"
```

不给 `-F`/`-M`（默认模板）时，程序会在工作目录下自动准备 `<seriesTitle>/`（见下文），默认模板也产出"系列/季"两层；显式给了模板则由用户负责结构。

`SeriesOutputPlan.ApplyTemplateVariables` 是预替换：在模板交给 `Program.FormatSavePath` 之前，就把两个变量换成清洗过（`BangumiOutputDirectoryResolver.CleanTitle`，路径分隔符转 `_`）的字面量。所以它们不是 `FormatSavePath` 的新变量，对 `-F` 和 `-M` 都生效，普通下载不受影响（只有 `-S` 流程调用替换）。

系列目录定位：`SampleSavePath` 用第一季 + 第一分P 生成一条样例保存路径，`LocateSeriesDirectory` 从样例文件名逐级向上找目录名等于 `seriesTitle` 的那一级。

**模板没写 `<seriesTitle>`**：这里必须区分"默认模板"与"用户显式模板"（`MyOption.HasCustomFilePattern` / `HasCustomMultiFilePattern`，判定收在 `SeriesBatchDownload.ShouldPrepareSeriesDirectory`）。

不给 `-F`/`-M` 时（默认模板 `<videoTitle>/[P<pageNumber>]<pageTitle>`），程序负责系列层，`RunAsync` 按三级处理：

1. `SeriesOutputPlan.FindExistingSeriesDirectory` 在工作目录（`Environment.CurrentDirectory`）的直接子目录里找本系列的容器目录，两级判定：
   - 目录的 `bbdownt.json` 是 `kind: "series"`，且 `seriesId` 相等（`seriesId` 缺失时退回 `seriesTitle` 相等）。目录被用户改过名也能找到，前缀用真实目录名。
   - 目录名等于清洗后的系列名，且它自己的 `bbdownt.json` 不是普通季清单，同时至少有一个子目录带 `bbdownt.json`——即"已经是按季分层的容器"。这一级是为了接管旧结构（系列 json 是后来才有的功能），但又不会把直接放着视频/季 json 的扁平目录误升级：那种目录一旦写进系列清单，季自己的来源信息就被顶掉了。
2. 命中后 `MyOption.WithTemplatePrefix` 把目录名并进 `-F`/`-M` 前缀（模板为空时以 `Program` 的默认模板为底再拼），子任务照常走原有链路；`seriesDir` 也指向该目录，`SeriesMetadata.Initialize` 接着写清单，已有季条目与未知键保留。绝对路径模板不加前缀。
3. 没命中则 `SeriesOutputPlan.EnsureSeriesDirectory` 在工作目录下新建 `<seriesTitle>/`（同名目录被别的季/别的系列占用时换成 `<seriesTitle>_series`，空目录直接复用），同样 `WithTemplatePrefix`，于是默认模板也产出 `系列/季/` 两层并写出系列 json。新建后还会把此前平铺在工作目录里的同系列季目录挪进去：只认本次选中季的 `seasonId`、只挪同一卷（跨卷 `Directory.Move` 会退化成几十 GB 的复制），挪不动就保留原地并告警、该季会重下。不搬的话 `-S` 会按新前缀把整季重下一遍，同一系列还会长期分两处。

显式给了 `-F` 或 `-M` 却没写 `<seriesTitle>`：视为用户自定义结构，完全按模板平铺，不找容器、不建系列目录、不写系列 json，只告警提示"要由程序管理系列目录请不要给 -F/-M，或在模板里写 `<seriesTitle>`"。

模板写了 `<seriesTitle>` 但拼不出样例路径（模板畸形）时同样只告警、不写系列级 json。

`--only-show-info` 在目录准备之前就返回，不会创建目录或搬移文件。

子任务构造（`BuildChild`）：`parent.ForBatchVideo($"ss{seasonId}", workDir)`，写 `SelectPage = DescribePages(...)`、`SelectPageSpecified = true`。后者是必须的——不显式给 `-p` 时 `ss` 入口会被解析成"第一集"并只下一集。

**`-S` 与 `-p` 互斥**：`SeriesBatchDownload.ValidateOptions` 在 `Program.ExecuteWorkAsync` 的入口校验（与 `SpaceBatchDownload.ValidateOptions` 同层），`SelectSeriesSpecified && SelectPageSpecified` 直接报错并提示把选集写进 `-S`。因此 `DescribePages` 里保留的全局 `-p` 回退只服务于 `ud -ns`——那条路径不设 `SelectSeries`，仍按 ud 的语义用 `-p`。UGC 分支原有的"忽略 -p"告警保留为兜底，正常走不到。

**选轨与交互**：`-S` 下 `--interactive`、`--select-video`/`--select-audio`/`--select-subtitle` 都可用。`ForBatchVideo` 出于通用批量（UP 投稿逐个下载）的安全会清空三张选轨表，`BuildChild`/`BuildUgcChild` 再把它们按浅拷贝带回去；P 号按每个子任务自己的分P计——PGC 子任务是一季，P 号即这一季的集号，同一份选择套到本次选中的每一季；UGC 子任务是单个视频，P 号是它自己的分P。`--interactive` 本身随 `MemberwiseClone` 保留，`Program.DownloadPageAsync` 只在某P没有显式轨道时才提问。

## 系列目录的 bbdownt.json

与季目录那份完全分开，`kind` 为 `"series"`：

| 键 | 值 |
|---|---|
| `version` | `2` |
| `kind` | `"series"` |
| `seriesId` / `seriesTitle` / `sourceUrl` | 系列身份，`sourceUrl` 是用户本次输入的链接 |
| `updatedAt` | 最后写入时间（ISO8601 带时区） |
| `seasons[]` | 全部季，不只本次要下的 |
| `seasons[].seasonId` / `menuTitle` | 菜单条目；`title` 只对本次查过的季写，其余留空，不为此额外发请求 |
| `seasons[].dir` | 实际落盘目录名，季跑完后由 `FindSeasonDirectory` 读季 json 的 `seasonId` 反查（同名分流会把目录改成 `原名1`），查不到退回样例目录名 |
| `seasons[].state` | `skipped` / `done` / `failed` |

`Initialize` 先整批写一遍（新季默认 `skipped`，已存在的季保留原状态），每季结束 `UpdateSeason` 按 seasonId 合并。读-改-写保留不认识的键，原子写复用 `MediaOutput.Write`，并发用独立的 `WriteLock`。写系列 json 失败只告警，不影响媒体下载。

## 失败、中断与干跑

逐季串行，季间间隔 `--delay-per-video`。每季 `try/catch`：失败记日志、状态改 `failed`、继续下一季，最后抛 `InvalidOperationException` 汇总（"其中 n/m 季失败"），退出码非零。`OperationCanceledException` 直接向上抛，先打印"完成 n/m 季，重跑同一条命令即从断点继续"。

`--only-show-info` 只列出选中的季与选集，不建目录、不写 json。

## ud 集成

`BbdowntMetadataReader` 读 `kind`，`kind == "series"` 的文件允许没有 `url`（系列 json 不记季链接）。`UpdateDownloaded.ResolveTargets`：

- 目标是系列目录 → `ExecDir` 为系列目录，`MetadataDirs` 展开成它的季子目录（`EnumerateSeasonDirs`，只收含 `bbdownt.json` 且 `kind != series` 的直接子目录）；
- 目标是仓库根 → 系列目录被穿透展开，与普通目录并列；
- 目标是季目录 → 行为不变，`ExecDir` 仍取父目录。

`Scan` 跳过 `kind == series` 的目录，系列目录本身不参与"分P数大于 1"那套筛选。

### 追更已有系列的新季（`ud -ns/--new-seasons`）

系列 json 记着 `sourceUrl`（当初 `-S` 的链接）与 `seasons[]`（接口当时给出的全部季，含 `seasonId`/`menuTitle`/`title`/`dir`/`state`）。`-S` 建清单时会把整份菜单写进去，没选中的季记成 `state:"skipped"` 且没有 `dir`——所以"待补季"既包括菜单里新冒出来、清单里完全没有的季，也包括这些登记过但一次都没下过的季。一整季几十集，不适合像 UGC 单视频那样默认自动补，因此做成显式开关（短名 `-ns`）：

```
BBDownT ud "明日方舟" -ns
BBDownT ud . --new-seasons
```

发现链路（`SeriesNewSeasons`）：

1. `FindSeriesDirs` 决定本次看哪些系列：传系列目录就只有它自己，传仓库根取其直接子目录里的系列，传某一季的目录返回空（不替用户扩大范围）。返回绝对路径——下载会把 `CurrentDirectory` 切到季目录，相对路径之后找不回系列 json。
2. `FetchMenuAsync` 把 `sourceUrl` 交给 `GetAvIdAsync` 归一成 `ep:xxx`，再走 `BangumiInfoFetcher`。这条路径与 `-S` 用的是同一个解析器，`seasons[]` 的定义不会漂。
3. `Discover` 纯逻辑按 `seasonId` 比对：菜单里有而 `seasons[]` 里没有的，或登记为 `skipped` 且 `dir` 为空的（`-S` 建清单时没选中的季），都算待补季，保持菜单顺序、去重、跳过 `seasonId <= 0`；有 `dir` 的季哪怕状态还停在 `skipped` 也不碰，避免整季重下。
4. 新季目录名取 `SeriesOutputPlan.Clean(detail.Title)`（完整 title，与 `-S` 一致）；`FetchDetailAsync` 失败时退回菜单短名，不让一季因为查不到标题就下到系列根目录。

下载与登记复用 `-S` 的实现：`SeriesBatchDownload.BuildChild(parent, target, seriesDir, seriesTitle)` 以系列目录为 `WorkDir`，未写 `-M` 时默认模板第一层 `<videoTitle>` 正好是季标题，成品落到 `系列目录/<季标题>/`；下载成功后 `SeriesMetadata.UpdateSeason` 写 `state:"done"`、`dir`（先用 `FindSeasonDirectory` 反查真实目录名，同名分流的 `原名1` 也能记对）、`title`，失败则记 `state:"failed"` 并计入汇总。

新季在 `found` 循环之前跑，`total` 把新季与已下载目录合并计数。上一轮下到一半中断（季目录已在、清单没登记）时，`Scan` 会把它当普通目录收进来，这里按 `(系列目录, seasonId)` 摘掉，避免同一季跑两遍。

安全阀：

- `seasons[]` 为空（旧版 `-S` 写的 json）不发现——无从区分"新季"与"全都没下过"，照菜单下一遍就是整系列重下；`sourceUrl` 缺失同理，只告警。
- `source == "ugc"` 的系列目录跳过，UGC 的"季"是分区，追更走视频级发现。
- 接口 `series_id` 与 json 的 `seriesId` 不一致时跳过并告警，防止来源链接被改指到别的系列。
- 与 `--json-only`/`--danmaku-only`/`--metadata-only`/`--export-metadata`/`--export-metadata-local`/`--apply-metadata` 互斥；根命令出现 `-ns`/`--new-seasons` 直接报错；选项登记进 `IsUpdateDownloadedOnly`，只在 `ud --help` 列出。

## UGC 合集（普通投稿）

2026-12-05 追加：`-S` 也支持带分区的普通投稿合集（`ugc_season`）。输入必须是合集内某个视频的**单视频链接**（`/video/BV...`）；合集页链接（`/collection/...`、`/medialist/...`）仍走原来的整列表平铺下载，不进入本流程。

### 数据来源与判据

`https://api.bilibili.com/x/web-interface/view?bvid={bv}` 的 `data.ugc_season` 一次给出全部分区与视频，匿名可请求：`sections[].id/title/episodes[]`，episode 带 `aid/bvid/title/pages[]`。`NormalInfoFetcher.ReadUgcSeason` 解析进 `VInfo.UgcSeasonId / UgcSeasonTitle / UgcSections`（`UgcSectionRef`、`UgcEpisodeRef`）。

判据必须是 `!IsBangumi && UgcSections.Count > 0 && UgcSeasonId > 0`：课程接口会把 `IsBangumi` 与 `IsCheese` 同时置真，不能用 `IsCheese` 区分。`SeriesBatchDownload.RunAsync` 在 `!IsBangumi` 时先试 UGC，再报"不属于任何 PGC 系列"。

### 语法与序号

分区名沿用 PGC 季名的写法（`OrdinalIgnoreCase`、两端 `Trim`、重名/未命中报错列候选）：

```
-S ALL
-S "函数"
-S "函数=1-3"
```

`分区名=选集` 的序号是**分区内**序号（`UgcSeriesPlan.SelectLocalIndexes`，支持 `ALL`/`LAST`/`1,3-5`，越界报错）。视频内部的分P全下，不再二次筛选。`ALL` 不跳过任何条目，包括 198P 的"分P大合集版本"。

接口只返回一个默认分区（标题为空或“正片”）时，页面上就是"没有分区"。`Match` 把它当作平铺清单：`DirectoryName=""`，`Section.Title` 统一写“正片”，选集用 `-S "正片=1-3"`，也支持纯序号语法糖 `-S 1-3`、`-S 1,3,5`、`-S LAST`。纯序号只在无分区合集里解释；合集标题不再当分区名，避免标题恰好是数字时与序号冲突。

`UgcSeriesSelection.Match` 先按分区顺序 + 分区内顺序给全合集编号，得到每个视频的 `GlobalIndex`（1 起）与 `LocalIndex`（1 起）；无分区合集两者相同。有分区时目录名用 `UgcSeriesPlan.SectionDirectory` 清洗，撞名时追加 `_{sectionId}`。

### 输出与命名

UGC 模式程序固定命名，`-M`/`-F` 忽略并告警（`RunUgcAsync` 开头判断）；全局 `-p` 已由入口的 `-S`/`-p` 互斥检查拒绝，`RunUgcAsync` 里的忽略告警仅作兜底。有分区时分区目录下平铺视频文件，不建视频目录：

```
高中数学大合集/
  函数/
    [P17]1 高中为何用f(x)表示函数？一个视频讲懂！.mp4
    [P18]2 函数学着太抽象？先看这个理解f（x）逻辑核心！.mp4
```

无分区时直接平铺在合集根目录，不造 `正片/`：

```
神在人间/
  [P1]1 月老剪线【AI全民制作人】.mp4
  [P2]2 财神查账-比干无心【AI全民制作人】.mp4
```

- 单P：`[P{全集序号}]{分区内序号} <videoTitle>`（`UgcSeriesPlan.SinglePagePattern`）
- 多P：同上再追加 `_P<pageNumber>_<pageTitle>`（`MultiPagePattern`）

`BuildUgcChild` 把 `WorkDir` 与 `BbdowntJsonDir` 都指向分区目录（无分区时就是合集根目录），`SelectPage="ALL"`、`SelectPageSpecified=true`，并带上 `PartitionContext`（分区身份 + 全局/分区序号）。

### 分区目录的 bbdownt.json

`kind` 为 `"partition"`，`PartitionMetadata.Update` 按 bvid 合并 `sources[]`，保留未知键，原子写 + 独立 `WriteLock`：

| 键 | 值 |
|---|---|
| `version` | `2` |
| `kind` | `"partition"` |
| `title` / `sectionId` / `seriesId` / `seriesTitle` | 分区名（无分区写“正片”）与合集身份 |
| `sourceUrl` | 本次输入的链接；空值时保留原值（`ud` 重跑不覆盖） |
| `sources[]` | 分区内已下载的每个视频一条，按 `bvid` 合并 |
| `sources[].bvid` / `url` / `title` / `aid` / `selectPage` / `ownerName` / `pubTime` | 视频身份与来源 |
| `sources[].globalIndex` / `localIndex` | 重建 `[Px]y` 前缀的依据 |
| `sources[].pages[]` | 与普通目录同构：`page`/`file`/`xml`/`ass`/`proto`/`title`/`cid`/`dur`/`res`/流信息 |

顶层 `url` 兼容旧读取写第一个来源（`BbdowntMetadataReader` 在 partition 无顶层 `url` 时回退到 `sources[0].url`）。

### 批量调度

`RunUgcAsync`：告警忽略 `-F/-M/-p` → 合集目录定位 → 干跑列分区与视频 → 有分区时 `SeriesMetadata.Initialize(..., source: "ugc")` → 逐分区逐视频 `BuildUgcChild` + `ExecuteWorkAsync(batchEntry: true)`。单个视频失败只记日志并继续，分区结束 `UpdateSeason(state, dir, null, videoCount)`，最后汇总"共 n 个分区 / m 个视频，失败 k 个"。

无分区时目录定位走 `FindExistingUgcPartitionDirectory`（工作目录直接子目录里的 `kind:"partition"`，按 `seriesId` 找回，改名也能认），找不到才用 `workDir/Clean(合集标题)`。如果目标目录下已经有旧版的 `正片/` 分区清单，就沿用旧结构（`flat=false`），避免升级后整份重下；全新合集才平铺。无分区不写 `kind:"series"`，也不调 `Initialize`/`UpdateSeason`，根目录的 `kind:"partition"` 由第一个视频的 `PartitionContext` 写出。

`FindExistingSeriesDirectory` 的 `source` 过滤把 PGC 与 UGC 的系列目录分开：UGC 只认 `source == "ugc"` 的目录，PGC（`source` 为 null）跳过 UGC 目录。

### ud 支持

`ResolveTargets` 把 `kind == "partition"` 的目录当作"成品就在本目录"的单元，`ExecDir` 返回自身。`Scan` 把它展开成每个 source 一条 `BbdowntMetadata`（`Url`/`Pages` 来自 source，`SelectPage="ALL"`，带 `GlobalIndex`/`LocalIndex`）。`BuildChild` 对 partition 重新设置 `WorkDir`/`BbdowntJsonDir`，按 `globalIndex`/`localIndex` 重建 `SinglePagePattern`/`MultiPagePattern`，并把 `pages[].file` 放进 `UpdateRecordedFiles`——这样 `ud` 按当初的名字找到成片并跳过，序号或标题漂移也不会重下。

**自动发现合集新增视频**：分区清单只记已下载过的来源，`Scan` 只能重放它们。`RunAsync` 在 `Scan` 之后调用 `DiscoverUgcAdditionsAsync`：对每个 partition 目录，用 `sources[0].bvid` 重新请求 `view`，`UgcAdditions.Discover` 按 `sectionId` 找到本分区，把 `sources[]` 里没有的 episode 补成待追更条目（`Pages=[]`、`SelectPage="ALL"`、当前 `globalIndex`/`localIndex`）。无分区合集的 `sectionId` 可能是 0，此时按“唯一的默认分区”认。新增条目排在已有来源之后，下载链路与普通分区来源完全一致。

- 新视频按当前接口顺序编号；已有来源的序号不重排，避免改掉磁盘上已按老前缀命名的文件。
- 中间插入导致新旧前缀重复时只影响排序展示，文件名仍靠标题区分，各自按自己的 `localIndex` 定位。
- `--danmaku-only`/`--metadata-only`/`--export-metadata` 不触发发现（`IsArtifactOnlyUpdate`），避免"只刷产物"顺手下载新视频。
- 接口失败只告警，已记录的来源照常追更。

## 已知边界

- 支持 PGC 系列（番剧/电影/国创）与 UGC 合集（普通投稿），包含单个默认分区（“正片”/空标题）的平铺合集。课程接口也会把 `IsBangumi` 和 `IsCheese` 同时置真，所以 PGC 判据是 `IsBangumi && Seasons.Count > 0 && SeriesTitle 非空`，不能用 `IsCheese` 排除。
- 系列 json 里未选中季的 `title` 为空，这是"不额外发请求"的代价。
- 电影与动画同名时沿用既有的 `BangumiOutputDirectoryResolver` 分流（电影落 `罗小黑战记1`），`-S` 不新增改名逻辑，`dir` 记分流后的真实目录名。
- 已存在系列目录只扫工作目录的直接子目录，不递归；系列目录在别处时仍需模板写明 `<seriesTitle>`。
- UGC 只认单视频链接；合集页链接不进入 `-S`。无分区合集平铺到合集根目录，旧版 `合集名/正片/` 会被识别沿用。
- UGC 模式不吃 `-M`/`-F`，也不支持按视频级筛选（有分区按分区选，无分区按“正片”序号选），分区内多P无法只取某几个分P；`-p` 与 `-S` 互斥，在入口就被拒绝。
- `ud -ns/--new-seasons` 依赖新版 `-S` 写下的 `sourceUrl` 与 `seasons[]`；只有 `kind:"series"` 与 `seriesTitle` 的旧 json 会被告警跳过，需重新用一次 `-S` 补写。

## 验证

- 单测：`SeriesSelectionTests`（语法、短名/完整名、多义、未命中）、`SeriesOutputPlanTests`（替换、定位、缺变量、默认模板兜底建目录、平铺季搬迁、非本季不动、同名换名）、`SeriesMetadataTests`（初始化、合并、保留未知键）、`SeriesBatchDownloadTests`（子任务、选集回退、`-S`/`-p` 互斥、选轨与 `-ia` 透传、目录反查）、`UpdateDownloadedSeriesTests`（系列展开与季目录回落）、`BangumiInfoFetcherTests`（series/seasons 解析去重）、`CommandLineInvokerTests`（`-S` 绑定、与 `-sd` 共存、默认未指定、`-ns`/`--new-seasons` 绑定）、`SeriesNewSeasonsTests`（菜单新增识别、菜单顺序、无新增、旧版无 seasons 拒绝、重复/非法 seasonId、按 seasonId 而非名称比对）。UGC：`UgcSeriesPlanTests`（前缀/单多P模板/分区内选集/目录名）、`UgcSeriesSelectionTests`（全局与分区序号、ALL、未命中、重名、无分区平铺、纯序号、越界）、`PartitionMetadataTests`（分区头、按 bvid 合并、多P分P合并、未知键、sourceUrl 保留）、`UpdateDownloadedUgcTests`（分区目录识别、Scan 展开、系列根穿透、BuildChild 命名与 json 目录）、`UgcAdditionsTests`（新增识别、中间插入、跨分区全局序号、空来源、sectionId 0 平铺）、`NormalInfoFetcherUgcTests`（ugc_season 解析、缺字段兜底）。全量 `dotnet test BBDownT.sln`：1324 通过，5 跳过，0 失败。
- 干跑：`ep789546`（明日方舟，12 季）与 `ep32374`（罗小黑战记，3 季）的 `-S ALL` 列表正确；`-S "罗小黑战记"` 报多义并列出 1733/28198；`-S "不存在的季"` 列出全部候选；`--only-show-info` 不创建目录、不写 json。
- 已有系列目录：临时目录预置 `我的明日方舟/bbdownt.json`（`seriesId 6231`，目录已改名）与 `明日方舟/<季>/bbdownt.json`（无系列 json 的旧容器）两种结构，`-S "小刻的画图写话 中配版=1" -M "<seasonTitle>/[P<pageNumber>]<pageTitle>"` 都写进已有目录并更新系列清单；同名扁平季目录不会被当成系列容器，另建 `<系列名>_series`。
- UGC 干跑：`BV1NGxxzhEka`（一数「高中数学大合集」，`ugc_season 1533671`，10 分区 190 集）的 `-S ALL` 列出 10 分区 190 视频；`-S "函数=1-3" -M "x/<videoTitle>"` 告警忽略模板，列出 `[P17]1`、`[P18]2`、`[P19]3`；同一命令再给 `-p 2` 会被入口校验直接拒绝。
- 无分区干跑：6 个样本（`BV1ew19z6Evg` 21 集、`BV1RukxznE3s` 514 集、`BV1vkkyz6EN4` 626 集、`BV19ckyzBEhv` 179 集、`BV1hMkWzVEXW` 5 集、`BV1e7k8zhEpQ` 3 集）接口都只有一个“正片”分区；`-S 1-2 --only-show-info` 都报“无分区合集”，只列 `[P1]1`、`[P2]2`，不建目录。`-S "正片=2"`、`-S 1-3`、`-S LAST` 均按合集序号选；`-S "合集标题=2"` 不再特殊处理，走统一的“-S/--select-series 里没有叫 … 的分区”报错，并列出可选“正片”。
- 无分区真实落盘：`BV1e7k8zhEpQ -S 1 -tv` 写出 `2026无畏契约源能国际邀请赛/[P1]1 ....mp4` 与同目录 `bbdownt.json`（`kind:"partition"`、`title:"正片"`、`sectionId:10672877`、`sources[0].globalIndex/localIndex=1`），没有 `正片/` 子目录，也没有 `kind:"series"` 清单；同命令重跑提示“已存在, 跳过下载”。把该目录改成旧版 `合集名/正片/` 结构后重跑，日志报“检测到旧版分区目录 … 本次沿用旧结构”，文件跳过、根目录补写系列清单。
- `ud` 追更无分区合集：只下了 1/3 的目录执行 `ud 合集目录 --only-show-info`，报“分区 正片 发现 2 个新视频”，展开 3 个来源（1 个已有 + 2 个新增），新增项按当前 `globalIndex`/`localIndex` 编号。
- UGC 真实落盘：`-S "函数=1-3" --json-only` 写出 `高中数学大合集/bbdownt.json`（`kind:"series"`、`source:"ugc"`、`videoCount:3`）与 `函数/bbdownt.json`（3 条 `sources[]`，带 `globalIndex`/`localIndex`）；`-S "函数=1-2" -q 360P` 真实下载成 `函数/[P17]1 ....mp4`、`函数/[P18]2 ....mp4`；`ud 高中数学大合集` 展开 2 个来源并全部"已存在, 跳过下载"。
- UGC 自动发现：分区清单只记 1 个来源时 `ud 高中数学大合集 --json-only` 报"分区 函数 发现 23 个新视频"，从 `[P18]2` 起按当前序号逐个登记进 `sources[]`；`--danmaku-only` 等独占刷新不触发发现。
- 父目录：把 PGC 系列目录、UGC 合集目录与普通番剧目录放在同一父目录，`ud .` 展开成 3 个目标（季/分区/普通目录）全部成功。
- 新季：`ep789546` 用 `-S "小刻的画图写话 中配版=1" -q 360P -M "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>"` 写出含 12 季的系列 json；手工删掉 `seasonId 95562`（U探泰拉）后 `ud 明日方舟 -ns` 报"发现 1 个新季"，8 集全部下到 `明日方舟/U探泰拉/`，系列 json 写回 `state:"done"`、`dir:"U探泰拉"`、`title:"U探泰拉"`；同一目录重跑全部"已存在, 跳过下载"。
- 新季边界：`ud . -ns` 在父目录报"系列 明日方舟 没有新季"；`source:"ugc"` 的系列 json 不发菜单请求；无 `seasons[]` 的旧 json 报"无法区分新季与全部季"；`--json-only` 与根命令使用 `-ns/--new-seasons` 均被拒绝。
- 默认模板（不给 `-M`）：`%TEMP%\def1` 预置平铺的 `小刻的画图写话 中配版/bbdownt.json`（`seasonId 46628`），`-S "小刻的画图写话 中配版=1" -q 360P ep785614` 自动建 `明日方舟/`、把平铺季目录并入、写出含 12 季的系列 json，产物落 `明日方舟/小刻的画图写话 中配版/[P1]1 被遗弃的磐蟹.mp4`；随后删掉 `seasonId 46627` 再跑 `ud . -ns --only-show-info`，从父目录报"发现 1 个新季: 小刻的画图写话(season 46627)"并只展示、不落盘。
- 显式模板：`-S "小刻的画图写话 中配版=1" -M "<seasonTitle>/[P<pageNumber>]<pageTitle>"`（或只给 `-F`）不再自动插系列层，报"显式指定的 -F/-M 里没有 <seriesTitle> 目录层"，产物直接平铺到工作目录、不写系列 json；默认模板同一命令仍落 `明日方舟/`。
- 互斥与选轨：`-S "小刻的画图写话 中配版=1" -p 2 --only-show-info ep785614` 报"-S/--select-series 与 -p/--select-page 不能同时使用"；去掉 `-p`、加 `--select-video "1:5"` 后实际选中第 6 条流（`360P AVC`，索引 5），证明选择已带进季子任务；`-ia --select-video "1:5"` 不再弹轨道提问，直接用显式选择。
- 未做：198P 级多P条目的真实下载验收（多P命名由单测覆盖）；PGC 回归未重跑真实下载（单测全量通过）；`ud -ns` 与 `-p` 的既有行为未重跑真实目录验收（单测覆盖 `DescribePages` 回退）。
