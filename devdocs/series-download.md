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

系列/季两层目录不靠程序插入，由 `-M`（或 `-F`）里的 `<seriesTitle>` / `<seasonTitle>` 拼出：

```
-M "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>"
```

`SeriesOutputPlan.ApplyTemplateVariables` 是预替换：在模板交给 `Program.FormatSavePath` 之前，就把两个变量换成清洗过（`BangumiOutputDirectoryResolver.CleanTitle`，路径分隔符转 `_`）的字面量。所以它们不是 `FormatSavePath` 的新变量，对 `-F` 和 `-M` 都生效，普通下载不受影响（只有 `-S` 流程调用替换）。

系列目录定位：`SampleSavePath` 用第一季 + 第一分P 生成一条样例保存路径，`LocateSeriesDirectory` 从样例文件名逐级向上找目录名等于 `seriesTitle` 的那一级。模板里没有 `<seriesTitle>` 时没有系列层：整批平铺在当前目录，告警"本次不写系列级 bbdown.json"。

**模板没写 `<seriesTitle>` 但目录已存在**：`SeriesOutputPlan.FindExistingSeriesDirectory` 在工作目录（`Environment.CurrentDirectory`）的直接子目录里找本系列的容器目录，两级判定：

1. 目录的 `bbdown.json` 是 `kind: "series"`，且 `seriesId` 相等（`seriesId` 缺失时退回 `seriesTitle` 相等）。目录被用户改过名也能找到，前缀用真实目录名。
2. 目录名等于清洗后的系列名，且它自己的 `bbdown.json` 不是普通季清单，同时至少有一个子目录带 `bbdown.json`——即"已经是按季分层的容器"。这一级是为了接管旧结构（系列 json 是后来才有的功能），但又不会把直接放着视频/季 json 的扁平目录误升级：那种目录一旦写进系列清单，季自己的来源信息就被顶掉了。

命中后 `MyOption.WithTemplatePrefix` 把目录名并进 `-F`/`-M` 前缀（模板为空时以 `Program` 的默认模板为底再拼），子任务照常走原有链路；`seriesDir` 也指向该目录，`SeriesMetadata.Initialize` 接着写清单，已有季条目与未知键保留。没命中才退回平铺并告警。绝对路径模板不加前缀。

子任务构造（`BuildChild`）：`parent.ForBatchVideo($"ss{seasonId}", workDir)`，写 `SelectPage = DescribePages(...)`、`SelectPageSpecified = true`。后者是必须的——不显式给 `-p` 时 `ss` 入口会被解析成"第一集"并只下一集。

## 系列目录的 bbdown.json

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

`BbdownMetadataReader` 读 `kind`，`kind == "series"` 的文件允许没有 `url`（系列 json 不记季链接）。`UpdateDownloaded.ResolveTargets`：

- 目标是系列目录 → `ExecDir` 为系列目录，`MetadataDirs` 展开成它的季子目录（`EnumerateSeasonDirs`，只收含 `bbdown.json` 且 `kind != series` 的直接子目录）；
- 目标是仓库根 → 系列目录被穿透展开，与普通目录并列；
- 目标是季目录 → 行为不变，`ExecDir` 仍取父目录。

`Scan` 跳过 `kind == series` 的目录，系列目录本身不参与"分P数大于 1"那套筛选。

## 已知边界

- 只支持 PGC 系列（番剧/电影/国创）。课程接口也会把 `IsBangumi` 和 `IsCheese` 同时置真，所以判据是 `IsBangumi && Seasons.Count > 0 && SeriesTitle 非空`，不能用 `IsCheese` 排除。
- 系列 json 里未选中季的 `title` 为空，这是"不额外发请求"的代价。
- 电影与动画同名时沿用既有的 `BangumiOutputDirectoryResolver` 分流（电影落 `罗小黑战记1`），`-S` 不新增改名逻辑，`dir` 记分流后的真实目录名。
- 已存在系列目录只扫工作目录的直接子目录，不递归；系列目录在别处时仍需模板写明 `<seriesTitle>`。

## 验证

- 单测：`SeriesSelectionTests`（语法、短名/完整名、多义、未命中）、`SeriesOutputPlanTests`（替换、定位、缺变量）、`SeriesMetadataTests`（初始化、合并、保留未知键）、`SeriesBatchDownloadTests`（子任务、选集回退、目录反查）、`UpdateDownloadedSeriesTests`（系列展开与季目录回落）、`BangumiInfoFetcherTests`（series/seasons 解析去重）、`CommandLineInvokerTests`（`-S` 绑定、与 `-sd` 共存、默认未指定）。全量 `dotnet test BBDownT.sln`：1186 通过，5 跳过，0 失败。
- 干跑：`ep789546`（明日方舟，12 季）与 `ep32374`（罗小黑战记，3 季）的 `-S ALL` 列表正确；`-S "罗小黑战记"` 报多义并列出 1733/28198；`-S "不存在的季"` 列出全部候选；无 `<seriesTitle>` 模板正确告警。
- 已有系列目录：临时目录预置 `我的明日方舟/bbdown.json`（`seriesId 6231`，目录已改名）与 `明日方舟/<季>/bbdown.json`（无系列 json 的旧容器）两种结构，`-S "小刻的画图写话 中配版=1" --json-only -M "<seasonTitle>/[P<pageNumber>]<pageTitle>"` 都写进已有目录并更新系列清单；同名扁平季目录不接管，仍平铺到当前目录并告警。
- 未做真实媒体下载验收（三层目录实际落盘、系列 json 状态流转、`ud` 穿透）。
