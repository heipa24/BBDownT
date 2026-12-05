# 内置图形参数助手（GUI）

实现日期：2026-12-05。给命令行加一层本地网页，用来选参数、拼命令、看选轨列表、扫码登录；真正的下载仍然由子进程按同一条命令行执行。

## 目标与非目标

目标：

- 不用背参数也能拼出完整命令；页面显示的命令 = 实际执行的命令。
- 覆盖除 `serve` 以外的全部命令（`download` / `ud` / `--update` / `--migrate` / `login` / `logintv`），对 `-p` 与 `-S` 做“先联网取列表再勾选”的优化。
- 登录全程在网页完成，不再需要回终端看二维码。
- 不引入前端构建链：一个内嵌 HTML，原生 JS。

非目标：

- 不做任务队列、历史记录、远程访问、鉴权体系（这是本机小工具，不是第二个 `serve`）。
- 不改变命令行语义：GUI 只负责把表单拼成 argv，不自己下载、不自己解析轨道。
- 不做“关闭网页即取消下载”：生命周期归终端。

## 入口与生命周期

入口有两条：

1. 裸跑 `bbdownt`：仅当 `args.Length == 0 && gui != null && !Console.IsOutputRedirected` 时进 GUI。重定向（脚本、管道、CI、测试）时不进，仍走原来的“缺少视频地址”提示，`MissingUrl_WithoutArguments_PrintsUsageSummary` 因此不受影响。
2. `bbdownt gui`：注册成子命令，`gui --help` 可见；处理函数需要拿 `RootCommand` 本体。

`InvokeCommandLineAsync` 因此多了一个可选参数 `Func<RootCommand, Task<int>>? gui`。必须传 `RootCommand` 而不是让 GUI 自己再造一份命令树：System.CommandLine 2.0.0-beta4 不允许同一个 `Option` 实例挂到两个命令上，而 GUI 的校验必须与真正的解析共用同一批 `Option` 实例。

生命周期：

1. `InterruptGate.Begin()`，起 Kestrel（`CreateSlimBuilder` + `UseUrls("http://127.0.0.1:0")`），实际地址写进日志，`DesktopImageOpener` 同款方式打开浏览器（`BBDOWN_GUI_NO_BROWSER=1` 可跳过）。从这一步起 `Console.Out/Error` 被 `GuiConsole.Capture` 接到 `GuiLog`，终端不再显示参数阶段的解析/校验输出。
2. 等待页面提交（`TaskCompletionSource<GuiLaunch>`，超时即取消）。
3. 收到提交：先写响应，再延时约 300ms 停服（让浏览器把响应读完）。
4. `GuiConsole.Restore` 恢复真实控制台，回显命令，`GuiChildProcess.Run` 拉起子进程：`UseShellExecute = false`、**不重定向**任何流（子进程直接继承当前终端的 stdin/stdout/stderr）、`WorkingDirectory` 取当前目录。之后的下载进度仍显示在终端，页面同时继续轮询日志。
5. `WaitForExit` 后把子进程退出码原样返回，父进程随之退出。

只有自动打开浏览器失败时，`TryOpenBrowser` 才用 `GuiConsole.WriteOriginalError` 把地址写回真实终端；这是参数阶段唯一的终端输出。

`dotnet tool` 形态下 `Environment.ProcessPath` 是 dotnet 宿主，因此 argv 要在前面补 `Assembly.Location`；单文件发布时直接用 `ProcessPath`。

Ctrl+C：`InterruptGate` 已把第一次 Ctrl+C 交给任务、第二次硬退；终端会把 Ctrl+C 发给同一控制台的所有进程，所以子进程自己会收到并收尾，父进程只是在等它退出。没有“关闭页面即取消”的 beacon，也没有空闲超时——用户明确选了“只能 Ctrl+C 结束”。

## 终端静默与日志

`GuiLog` 是一个容量 2000 行的环形缓冲，每行带自增序号；`GuiLogWriter : TextWriter` 接管 `Console.Out` 与 `Console.Error`：

- 去掉 ANSI 颜色序列；
- 处理 Windows 的 `\r\n`：`\r` 暂存、见到 `\n` 才结束一行，否则 `\r\n` 会被误判成进度条回绘而清空整行（第一次实现就是栽在这里，日志一直是空的）；
- 单独出现的 `\r` 才按进度条处理，丢掉旧帧只保留最后一帧；行内 `\r` 也把旧内容清掉。

`GuiConsole.Capture` / `Restore` 负责换出换入；子进程继承的是 OS 句柄，不受 `Console.SetOut` 影响，所以下载进度仍然在终端。`/api/logs?since=N` 返回序号大于 N 的行与最新序号，页面每秒轮询一次追加到“追更 / ud”页目录浏览下方的日志卡片；顶栏“日志”按钮只负责切到该页并滚过去，不再是浮层。顶栏按钮不会在解析时强行切页，避免把正在看的下载表单顶掉。

依赖检测走 `/api/status.tools`：`ffmpeg`、`ffprobe`、`mp4box`/`MP4box`、`aria2c`，查找顺序复用 `BBDownTUtil.FindExecutable`（当前目录 → 程序目录 → `PATH`）。页面顶部逐项显示 ✓/✗：缺 `ffmpeg` 红字警告（默认混流必需）；缺 `mp4box`/`aria2c` 时直接隐藏 `--use-mp4box`、`--use-aria2c`/`--aria2c-args`，但保留 `--*-path` 让用户自己补路径。`--no-aria2` 是兼容旧命令的空开关，GUI 始终不显示。

## 表单到命令行

`GuiCommandLine.Build` 是唯一知道字段怎么变参数的地方，`/api/validate` 与 `/api/run` 共用它，所以预览与执行不会漂移。

- 布尔：与默认值相同则**不写**；不同则写 `--name`（开）或 `--name=false`（关）。
- 字符串/数字：空值不写；否则 `--name value`；`select-page`/`select-series` 固定写成 `-p`/`-S`，预览与执行一致。
- 只允许 `ud` 的参数在 `download` 下直接报错；`interactive`/`video-only`/`audio-only`/`sub-only`/`cover-only`/`download-all` 在 `ud` 下直接报错（与 `UpdateDownloaded.Validate` 一致，但提前在页面拦住）。
- `--update`/`--migrate` 必须单独使用，任何参数或选轨都拒绝。
- 校验：`rootCommand.Parse(argv)`，把 `Errors` 原样回给页面。连字符写法、枚举、互斥规则全由命令树负责，页面不复制一套规则。

回显：`BBDownT` + 每个参数按需加双引号（含空白或 shell 元字符时），内部 `"` 翻倍。cmd 与 PowerShell 都能把 `"a ""b"" c"` 读回同一个参数。

### `-p` / `-S` 的映射

`-S` 与 `-p` 在入口就是互斥的（`SeriesBatchDownload.ValidateOptions`）；GUI 额外把 `-S` 的值只写在 `select-series` 里，避免表单同时提交两者。页面检测到 `-S`（勾了任何季/分区，或手填了 `-S`）后**绝不写 `-p`**，同时禁用分P勾选框、`-p` 手填框与分P按钮，并自动折叠分P卡片；使用 `-p`（手填或动过分P勾选）时反过来折叠系列卡片。刚解析完、两侧都没动时两张卡片保持展开，不把地址自带的默认选集误判成用户选择。取消所有 `-S` 后自动恢复。

`-S` 的每一项始终写成 `季名=选集`：没有逐集勾选时直接写 `=ALL`，不用裸季名——裸名在 `download` 下是 ALL、在 `ud -ns` 下又受全局 `-p` 影响，属随命令变化的默认，不能让它决定下多少集。

`-S` 下每P的“选轨”并进了系列/分区的“选集明细”：每集一行复选框 + “选轨”，展开才请求该集的播放接口；`updatePageLock` 只禁用分P卡片自己的勾选框和手填，不影响选集明细里的轨道控件。轨道按各子任务自己的 P 号带进去，与 CLI 的 `--select-video/--select-audio/--select-subtitle` 语义一致。**选轨请求会带上 `kind/id`**：PGC 季重新按 `ss{seasonId}` 解析，UGC 分区按该条目的 bvid 解析，避免拿根地址的分P或另一季的轨道来凑数；UGC 分区的一集本身是一个独立投稿，轨道按该投稿的 P1 计。**轨道面板展开时，选集明细会解除 220px 的滚动上限并切成单列**，否则十几条视频流会被裁在滚动框里，看起来像“只列出了一部分”。`ud` 的 `-ns` 按记录里的系列清单发现新季，页面不展示 `-S`，追更分P范围仍由 `-p` 控制。

每季/每个分区条目有“选集明细”：展开时请求 `/api/series/episodes`，PGC 季用 `ss{seasonId}` 走 `Program.GetVideoInfoAsync`，取到的 `PagesInfo` 就是子进程 `ss` 下载时的同一份分集映射；UGC 分区直接用 `vInfo.UgcSections[].Episodes`。逐集勾选会压缩回该条目的 spec 输入（全选清空、否则 `1-3,5`），再拼成 `季名=选集`。一集都不勾会删除该季条目，而不是留下空 spec 被误读成“整季”。逐集“选轨”复用同一份 `ss`/bvid 解析缓存，不会因为根地址是另一季而列出错的轨道。

分P侧的默认勾选不再是“全选”：`/api/parse` 同时返回 `defaultPages`——它由 `Program.ResolveDefaultPages` 算出，与命令行“没写 `-p` 时下哪些P”是同一份逻辑（`ep`/`ss`/`?p=N` 只下接口锁定的那一集、`media/md` 整季排除 PV、其余全集）。页面把这份默认落成勾选并**始终写成显式 `-p`**：勾满全部页写 `ALL`，部分写 `1-3,5`，一集都不勾显示“没有勾选任何分P”并阻止提交。这样预览里的勾选与真跑的选集不会因为“这算整季入口还是单集”而分叉。`state.pagesTouched` 只用来区分“还没动过（显示按地址默认）”和“动过”，不再参与选集计算；“重置（默认）”恢复地址自带的默认集合，而不是清空。卡片标题旁显示“已选 n/N”，避免列表滚动时只看到前几P误判为只选了这些。

解析/取轨的参数来源与“开始”相同：页面把当前表单的 `options` 一并 POST 给 `/api/parse`、`/api/tracks` 与 `/api/series/episodes`，服务端用 `GuiCommandLine.Build` 生成同一串 argv 再 Bind（只剔除 `select-page`/`select-series`，选集仍由地址默认决定）。因此 `-e`、`--audio-language`、`-tv`/`-app`/`-intl`、`--cookie`、`--config-file` 等会同时作用于预览数据与真跑；`Program.ApplyRequestConfig` 把表单里的网络/凭据字段同步到全局 `Config`，否则页面会拿上一次解析或本地文件的凭据去取数。`--delay-per-video` 在根命令默认 10 秒、`ud` 的 binder 默认 3 秒，`GuiOptionSchema` 因此分别给出 `default` / `udDefault`，追更页不会显示错的默认值。

## 选轨：`--select-video` / `--select-audio` / `--select-subtitle`

这三个是隐藏参数（不进 `--help`、不进页面普通字段、`UpdateDownloaded.Validate` 拒绝），只服务于 GUI 和高级用户。

- 语法：`P号:序号`（视频/音频）、`P号:字幕id[,id]`（字幕，`P号:` 表示这P明确不要字幕）。
- 同一种选择一次传完，条目之间用**分号**：`--select-video "1:2;3:1"`。原因：System.CommandLine 2.0.0-beta4 下 `Option<string[]>` 既不允许同一选项重复出现（`expects a single argument but 2 were provided`），也不能把单个 token 转成数组；分号是唯一不和 `:`/`,` 打架的分隔符。
- 绑定：`TrackSelection.ParseIndexMap` / `ParseSubtitleMap` 填进 `MyOption.SelectVideoByPage` 等字典；`ForBatchVideo` 会清空它们，避免套用到同系列的其它视频。
- 下载侧：`DownloadPageAsync` 先看显式参数，命中就不再走 `-ia` 的逐项提问；越界回落第 0 条并告警。字幕先取显式集合再走原有语言过滤，未匹配到同样告警。
- 页面：每个分P一块折叠面板，展开才请求 `/api/tracks`（`ExtractTracksAsync` + `SubUtil.GetSubtitlesAsync`），避免一开页就打一堆接口。
- **下标对齐**：`/api/tracks` 走的是与 `DownloadPageAsync` 相同的取数与排序（`Program.OrderTracksForSelection`：先按 `--video-only/--audio-only` 裁剪，再按 `-q`/`-e` 排序；编码过滤用 `-e` 的第一个，配音语言照传）。取流请求用最高 qn，APP 接口不会像 WEB 那样自动补一次 max qn，用 `qn=0` 会只剩低清轨。因此页面里的“第 N 条”就是下载时的下标。改了 `-e`、`-q`、`--audio-language`、`-tv`/`-app`/`-intl`、`--video-ascending` 等会影响轨道集合或顺序的参数时，页面会清空已选轨道并强制重取，避免旧下标指错轨道。

## HTTP 接口

服务只监听 `127.0.0.1` 的随机端口，并有 `Host` 头白名单中间件（只接受 `127.0.0.1` / `localhost` 带当前端口的请求），防 DNS rebinding。没有 Token。

| 路径 | 作用 |
| --- | --- |
| `GET /` | 内嵌单页 |
| `GET /api/schema` | 参数清单（来自 `CommandLineInvoker.OptionInstances` 反射，排除隐藏项与数组项） |
| `GET /api/status` | 版本、`APP_DIR`、配置文件路径、是否已有 Web Cookie、`tools` 依赖检测 |
| `GET /api/logs?since=N` | 取序号大于 N 的日志行与最新序号 |
| `POST /api/validate` | 表单 -> argv -> 同一命令树解析，返回回显与错误 |
| `POST /api/run` | 同上；通过则记录 `GuiLaunch`、停服、起子进程 |
| `POST /api/parse` | 地址 -> 标题/分P/季/分区（复用 `Program.GetVideoInfoAsync`） |
| `POST /api/series/episodes` | 季/分区 id -> 逐集标题与页数 |
| `POST /api/tracks` | 地址 + 页号 -> 该P的视频/音频/字幕清单 |
| `POST /api/login/start` | 生成 WEB/TV 二维码（`GuiLoginSession`），返回 `qr.png` 地址 |
| `GET /api/login/qr.png` | 二维码 PNG |
| `GET /api/login/status` | 轮询一次，返回 `waiting/scanned/success/expired/failed` |
| `POST /api/dirs` | 本机目录浏览，供 `ud` 选目录 |

`/api/parse` 与 `/api/tracks` 都要联网；失败时页面退回手填，不阻塞提交。

## 登录

`BBDownTLoginUtil` 被改成 `GuiLoginSession` 的薄包装：命令行仍按原文案打印二维码/`-img`/`-qs`/Ctrl+C 提示，网页则拿同一份会话的 `QrPng` 和 `PollAsync`。成功后写 `BBDownT.data` 或 `BBDownTTV.data`，网页留在原地可继续操作（不退出进程）。轮询的状态判定抽成 `InterpretWebPoll` / `InterpretTvPoll` 两个纯函数，单测不联网。

## 文件

- `BBDownT/TrackSelection.cs`：选轨语法、校验、解析。
- `BBDownT/Gui/GuiOptionSchema.cs`：从真实 `Option` 反射出页面字段（名称/别名/类型/控件/说明/仅 ud/ud 禁用/分组/默认值）。
- `BBDownT/Gui/GuiCommandLine.cs`：表单 -> argv、回显、校验。
- `BBDownT/Gui/GuiChildProcess.cs`：起子进程、等退出、透传退出码。
- `BBDownT/Gui/GuiSession.cs`：`GuiLaunch` 的 `TaskCompletionSource` + 解析缓存 + 季选集缓存 + 登录会话槽。
- `BBDownT/Gui/GuiLog.cs`：日志环形缓冲、`GuiLogWriter` 控制台接管、`GuiConsole.Capture/Restore`。
- `BBDownT/Gui/GuiParseService.cs`：绑定 `MyOption`、解析视频、取轨道、取季/分区选集。
- `BBDownT/Gui/GuiLoginSession.cs`：二维码生成、轮询、落盘。
- `BBDownT/Gui/BBDownTGuiServer.cs`：Kestrel、路由、Host 白名单、停服与子进程编排。
- `BBDownT/Gui/GuiPage.html`：单页（内嵌资源，`csproj` 里 `Content Remove` + `EmbeddedResource Include`）。

## 测试

- `GuiCommandLineTests`：布尔默认值省略、`--x=false`、选轨聚合、ud 互斥、update/migrate 独立、回显引号。
- `GuiOptionSchemaTests`：隐藏项/数组项不出现、名称唯一、控件与默认值、仅 ud/ud 禁用标记、`ToPascal` 与 `MyOption` 属性对齐。
- `GuiLoginStateTests`：WEB 86101/86090/86038/成功、TV 86039/86038/成功/失败。
- `GuiLogTests`：`\r\n` 换行、进度条只留最后一帧、ANSI 清理、`since` 游标、2000 行环。`/api/series/episodes` 要联网，未做单测，靠真实番剧冒烟。
- `CommandLineEntryTests`：`gui` 子命令走委托、重定向下裸跑仍报缺地址、选轨参数绑定与非法值、`ud` 拒绝选轨。

## 已知取舍与风险

- **系列名里的逗号/等号**：`-S` 本身用逗号分隔，`季名=选集` 用等号，名称含这两个字符时无法表达；页面会把该条勾选框禁用并写明原因，不生成错误命令。
- **回显含敏感值**：Cookie/Token 会出现在终端回显里（页面输入框是 password）。这是“回显完整命令”这一决定的代价。
- **`APP_DIR` 在 dotnet 宿主形态下**指向 dotnet 安装目录（`C:\Program Files\dotnet`），登录文件也写在那里；用 dotnet tool 安装后才会指向 store 目录。属既有行为，GUI 只如实展示。
- **`--update`/`--migrate` 未做端到端实跑**：`--update` 会重装工具，属危险动作，只验证了表单与路由。
- **无鉴权**：随机端口 + Host 白名单 + 只绑回环。若未来要放开远程，必须先加 Token（`serve` 已有 `--api-token` 可参考）。
