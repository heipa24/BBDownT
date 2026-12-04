# 随时 Ctrl+C：协作中断的设计

实现日期：2026-10-13。把原本只服务 `--apply-metadata` 的"让路"闸门推广到全部长任务：下载、`ud` 追更、个人空间批量、`serve`、`login`。目标是**按一次 Ctrl+C 立刻掐断在跑的活儿并汇报如何续跑，再按一次仍旧硬退，可续传的现场一律保留**。

## 三条不变量

1. **第一次按键归任务，第二次归进程。** `InterruptGate.DeferToOwner` 只在第一次置 `e.Cancel = true` 并取消 token，第二次返回 false，于是 `Console_CancelKeyPress` 原来的 `Force Exit + Environment.Exit(0)` 继续当逃生舱——收尾卡死时用户永远能退出。
2. **取消优先于重试。** Ctrl+C 掐断的 `HttpClient` 请求抛的是 `TaskCanceledException`，与两分钟的 `AppHttpClient.Timeout` 在类型上无法区分，所以判定"这是不是人按的"只看闸门状态，不看异常类型。
3. **中断不留垃圾，也不毁掉断点。** 半截的混流暂存文件当场删除；分片、`.resume` 校验器、`.tmp`、`.aria2` 控制文件、sidecar 一律原地保留。

## 闸门：进程级 + 引用计数

`InterruptGate` 现在是一层栈：`Begin()` 在深度 0→1 时新建 CTS 并清零 `WasRequested/firstHandled`，嵌套调用只 `depth++` 并复用同一个 token；`End()` 减到 0 才真正关掉。嵌套是真实存在的——`ud` 顶层开了闸门，里面 `MetadataApply.RunAsync` 又开一层；若像早期版本那样每次 `Begin()` 都换掉 CTS，外层正在跑的活儿就失去了取消源。

取消后 token 在整个进程生命周期保持取消态："Ctrl+C 就是收工"，不存在中途重新武装。

闸门同时是 Core 层唯一的接线点。依赖方向是 `BBDownT → BBDownT.Core`，Core 看不见 `InterruptGate`，于是 `BBDownT.Core\Util\CallCancel.cs` 暴露一个可注入的 `Provider`：`Begin()` 首次开闸时把它指向 `() => InterruptGate.Current`，`End()` 关闸时复位成 `() => default`。放在闸门而不是 `Program` 的静态构造里，测试只要开闸就能让环境式 token 生效，不必模拟启动顺序。

## token 怎么抵达深层调用点

两种方式并存，按代价选：

- **环境式（`CallCancel.Token`）**：所有网络发送点与所有默认退避。发送点是 9 处 `SendAsync`（Core 的 `HTTPUtil.SendTransport` 与 `HTTPUtil:371`、`SubUtil` 两处；exe 的 `BBDownTCookieRefreshUtil` 四处、`BBDownTLoginUtil.GetLoginStatusAsync`）外加 `BBDownTLoginUtil` 里 TV 登录的两处 `PostAsync`；退避是 `HTTPUtil.SendRetryDelay`、`Parser.riskControlDelay`、`BBDownTDownloadUtil.DefaultRetryDelay`、`PageDownloadRunner` 的 `delayMilliseconds`、`UpdateDownloaded`/`SpaceBatchDownload` 的 `wait`。这些调用点距入口有六七层，逐个改签名收益不大；而"退避睡眠"和"正在飞的请求"恰好是最需要立刻停手的地方。exe 层的调用点本可以直接读 `InterruptGate.Current`，统一读 `CallCancel.Token` 是为了让 Core 与 exe 走同一扇门。混流侧同理：`BBDownTMuxer` 的三处 `RunExe`、`MediaProbe.RunFfprobe`、`BBDownTUtil.CombineMultipleFilesIntoSingleFile` 直接读环境 token。
- **显式参数（`CancellationToken cancel = default`）**：真正阻塞且需要被测试控制的少数方法——`RangeDownloadToTmpAsync`、`DownloadFileAsync`/`DownloadFileCoreAsync`/`MultiThreadDownloadFileAsync`/`GetFileSizeAsync`、`NetworkRetry.RunWith*`、`BBDownTAria2c` 全链、`PageDownloadRunner.RunAsync`。约定是方法首行 `if (!cancel.CanBeCanceled) cancel = CallCancel.Token;`：调用方给了就用给的，没给就接闸门。`RunExe` 早已按 `CanBeCanceled` 分流（无 token 走原来的阻塞 `WaitForExit()`），所以这条约定让它保持向后兼容。

`TaskCanceledException` 的判定分布：

| 位置 | 为什么这么判 |
|---|---|
| `NetworkRetry.RunAsync` 循环顶部 `ThrowIfCancellationRequested` + 重试过滤器 `&& !cancel.IsCancellationRequested` | `IsNetworkError` 把 `TaskCanceledException` 划成可重试（`NetworkRetryTests` 已钉死），不能改映射，只能短路 |
| `Program.DownloadPageAsync` 页面级重试的 catch 过滤器 | 原本 `when (ex is not AudioLanguageUnavailableException)` 会吞掉取消，然后 `goto downloadPage` 再等最长一轮退避重下整集 |
| `IsRemoteClipUnchanged` | 取消造成的"探活没结果"不等于"远端实体变了"；误判会 `SetLength(0)` 清空已下完的分片 |
| `TryDownloadWithAria2cAsync` | 被强杀的 aria2c 退出码必然非 0，若按失败处理就会删掉 `.aria2` 断点并降级成内置下载器重下一遍 |
| `DownloadFileCoreAsync` 的包装 catch | 包成"已重试N次仍失败"会让顶层认不出取消，把中断报成故障（退 1 而不是 130） |
| `MultiThreadDownloadFileAsync` 的 `clipFailures` catch-all | 取消塞进分片失败字典会被汇报成"分片下载失败" |

判定统一写成 `catch (OperationCanceledException) when (cancel.IsCancellationRequested)`，绝不用异常类型本身。

## 子进程

- **ffmpeg/mp4box**：`RunExe` 收到可取消 token 时 `WaitForExit(100)` 轮询并 `Kill(entireProcessTree: true)`。Windows 上子进程共享控制台，第一次 Ctrl+C 时 ffmpeg 通常自己就收到 `CTRL_C_EVENT` 退了，显式 kill 是非控制台场景的兜底。两种情况下 ffmpeg 都只写过暂存文件，`MediaOutput` 的 `finally` 丢弃它，原文件字节级不变。
- **aria2c**：`RunCommandCodeAsync` 现在持有 `Process`，`WaitForExitAsync(cancel)` 被掐断后杀掉整棵树。已知代价：强杀让 aria2 来不及落盘 64 MB 内存缓存，重跑时可能对那一个文件重新校验甚至重下（`--continue=true --allow-overwrite=true`），最坏多下一遍，不会产出静默截断的成品。
- **ffprobe**：原来的 `WaitForExit(10_000)` 换成 200 ms 轮询，取消时杀进程并抛 `OperationCanceledException`；那个"任何失败都返回 null"的 catch 加了 `when (!CallCancel.Token.IsCancellationRequested)` 过滤器，免得把中断降级成一次探测失败。

## 现场保留规则

协作收尾时删的只有 `.<文件名>.<GUID>.partial.<扩展名>`：由 `MediaOutput.Write` 的 `finally` 当场删。用了 `--scratch-dir` 时同一个名字有两个家（暂存卷上的工作文件 + 目标卷上的发布位），`finally` 两处都删——发布位先删，工作文件包一层 try/catch（被占用不该把一次成功的写回翻成异常）。清扫有三处：`SweepStaleStaged` 在 `MediaOutput.Write` 开头按目标文件定向清（于是每条写盘路径——首次混流、刷新、写回、bbdownt.json、sidecar——都会先收掉上次硬杀留下的同目标孤儿，不必各调用点自己记得）、`MetadataApply.Collect` 对每个入选视频再清一次、`SweepStaleScratch` 在 `MediaScratch.Resolve` 里对整个暂存目录每次运行清一次（那里只有文件名可比，按文件调会把真实 `%TEMP%` 扫成 O(n²)）。判定条件仍是"严格匹配命名 + 一分钟内没被改过"；同一目标文件在进程内只有一个写者，因此匹配到的旧文件必然是孤儿。

拷贝回目标卷这一步同样在闸门之内：`MediaScratch.Deliver` 是 1MB 分块循环，每块读一次 `CallCancel.Token`，所以 Ctrl+C 能落在一个 1.36GB 文件的拷贝中间（`CombineMultipleFilesIntoSingleFile` 那种"只在文件之间检查"的范式在这里不够用）。被打断时它抛 `OperationCanceledException`，此刻改名还没发生、原文件一个字节没动，`MediaOutput.Write` 的 `finally` 删掉两处半截文件，`MetadataApply.ApplyOne` 按"已中断"计数而不是"失败"。

保留清单：`.vclip/.aclip` + `.resume`、`<名>.tmp` + `.tmp.resume`、`.aria2` 与其半成品、`.meta.json`/`.meta/`、已混流完成的文件、`bbdownt.json`、下载归档。续跑能力来自既有机制：归档跳过已完成的 P、`ShouldUseMuxedOutputCache` 跳过已混流的文件、分片靠 `.resume` 探活后续传。

## 各路径的收尾与退出码

`RunWithFailureReportingAsync` 是根命令、`ud`、space 三条链路的共用入口，闸门就在它里面开——一处覆盖三条链路。它原有的 `catch (OperationCanceledException) when (InterruptGate.WasRequested)` 打提示后 `Environment.Exit(130)`；`Exit` 跳过所有 `finally`，所以摘要必须在它之前打完，控制台状态由新抽出的 `ConsoleState.Restore()` 恢复（原来只有硬退路径内联这几行）。

摘要由各自循环打印，不引全局计数器：`PageDownloadRunner` 报 `完成 n/m 个分P`、`UpdateDownloaded` 报目录数、`SpaceBatchDownload` 报投稿数、`MultiThreadDownloadFileAsync` 报分片数、导出侧报 sidecar 数；措辞沿用写回那条 `已中断：…，重跑同一条命令即从断点继续`。

两个入口不在 `RunWithFailureReportingAsync` 上，自己收尾：

- **serve**：`app.Run(url)` 阻塞，所以 `cancel.Register(() => app.Lifetime.StopApplication())` 把它解除阻塞；worker 循环 `while (!cancel.IsCancellationRequested)` + `WaitAsync(cancel)`，在跑任务抛出的异常按 `InterruptGate.WasRequested` 记成"已按 Ctrl+C 中断"而不是红色失败；最后报"完成/正在下载/队列未启动"三类计数并退 130。
- **login / logintv**：轮询循环自己开闸，取消时不写任何 Cookie，`finally` 删掉临时二维码图片之后再退 130（顺序很重要，`Exit` 会跳过删除）。

`--update`/`--set-update-worker` 与 `--update-worker` 子进程继续不开闸；交互式选择（`-p`、选字幕、`--interactive`）阻塞在 `Console.ReadLine()` 上，无法协作唤醒，仍旧硬退——这两条是有意保留的边界，README 已注明。

## 测试

- `InterruptGateTests`：嵌套 `Begin` 复用外层 token、嵌套 `End` 不关闸、没人开闸时 `Current` 为 None、`WasRequested` 不被内层抹掉。
- `NetworkRetryTests`：取消只跑一次 attempt 就逃出、退避睡眠被掐断。
- `CompletedClipReuseTests`：探活被取消时不清空已下完的分片。
- `Aria2cFallbackTests`：取消后半成品与 `.aria2` 都还在，且没有偷偷改用内置下载器。
- `MultiThreadDownloadTests`：扇出中途取消抛的是取消异常而不是"分片下载失败"，分片与校验器原地保留。
- `PageDownloadRunnerTests`：中途取消后已完成分P照常归档，并打出剩余数。
- 既有的 `MetadataApplyTests` 中断用例继续通过——它靠的正是同一个闸门。
