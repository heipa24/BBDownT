using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBDownT.Core;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// --apply-metadata：把 --export-metadata 写出的 sidecar 并发写回视频。
///
/// 该路径不 chdir、不走网络、不读 bbdownt.json——所有入参来自 sidecar 自己，所有路径都是绝对路径，
/// 因此并发是安全的（正常下载链路里 Environment.CurrentDirectory 是进程全局的，扇出就会互相踩）。
/// 原文件的标签不再为写回而读回，只在 <see cref="MetadataFingerprint"/> 判定"是否已经一致"时
/// 读一次文件头。
///
/// 写盘代价由三处压下来：元数据本来就一致的文件直接跳过，--no-faststart 免掉 moov 前置
/// 那一整轮重写，--scratch-dir 把整集暂存分到另一块盘（读流与写流不再踩同一个磁头）。
/// 剩下的 -c copy 搬运是重封装的固有成本。
///
/// Ctrl+C 由 <see cref="InterruptGate"/> 接管：不再起新的 ffmpeg、杀掉在跑的、丢弃半截暂存文件；
/// 原文件从未被动过，sidecar 全部保留，重跑同一条命令即从断点继续。再按一次 Ctrl+C 仍然硬退。
/// </summary>
internal static class MetadataApply
{
    /// <summary>并发 worker 的日志成块输出，避免多个文件的记录逐行交错。</summary>
    private static readonly object LogGate = new();

    private enum Outcome { Applied, Unchanged, Interrupted, Failed }

    private readonly record struct Report(Outcome Outcome, IReadOnlyList<string> Lines, string? Error);

    internal static async Task RunAsync(MyOption parent, string dir,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg = null,
        Func<string[], string?>? readProbe = null, Func<string, string?>? findBinary = null,
        MediaScratch? scratch = null)
    {
        var root = Path.GetFullPath(dir);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"目录不存在: {root}");

        findBinary ??= BBDownTUtil.FindExecutable;
        Config.DEBUG_LOG = parent.Debug;
        ResolveBinaries(parent, findBinary);

        // 注入位优先: 单元测试要在同一个临时卷上验证跨目录暂存这套机制本身, 真实跨卷另有门控用例
        scratch ??= MediaScratch.Resolve(parent.ScratchDir, root);

        var jobs = Math.Clamp(parent.ConcurrentMux, 1, 16);
        if (parent.Debug && jobs > 1)
        {
            Log("--debug 与并发写回同用时改为串行执行, 以免各文件的调试日志交错");
            jobs = 1;
        }

        var stopwatch = Stopwatch.StartNew();
        // 闸门必须成对复位: 之后别的命令的 Ctrl+C 仍要走原来的硬退
        var cancel = InterruptGate.Begin();
        try
        {
            var items = Collect(root, out var skipped, out var swept);
            Log($"写回扫描 {root}: 待处理 {items.Count} 个, 跳过 {skipped} 个"
                + (swept > 0 ? $", 清理上次中断残留的暂存文件 {swept} 个" : "")
                + ScratchNote(scratch)
                + " (写回不调接口, 因此不使用 --delay-per-video)");
            if (items.Count == 0) return;

            if (parent.OnlyShowInfo)
            {
                ReportDryRun(items, readProbe);
                return;
            }

            PreflightScratch(scratch, items, jobs);

            await FanOutAsync(items, parent, jobs, cancel, readProbe, runFfmpeg, skipped, scratch, stopwatch);
        }
        finally
        {
            InterruptGate.End();
        }
    }

    /// <summary>
    /// 暂存盘的说明并入扫描那行, 别为一句状态话多刷一行。没启用 --scratch-dir 时返回空串,
    /// 于是未启用路径的日志与今天逐字相同。
    /// </summary>
    private static string ScratchNote(MediaScratch? scratch)
    {
        if (scratch is null) return "";
        var free = scratch.AvailableFreeBytes is null
            ? "余量未知"
            : $"可用 {BBDownTUtil.FormatFileSize(scratch.AvailableFreeBytes.Value)}";
        return $", 整集暂存写到 {scratch.Directory} (与目标文件不同卷, {free}"
            + (scratch.SweptStaleFiles > 0 ? $", 清理残留暂存 {scratch.SweptStaleFiles} 个" : "") + ")";
    }

    /// <summary>
    /// 整批预检：暂存盘连最大一集都放不下就直接失败，别在写满的盘上跑出一串红色；
    /// 够单集却不够并发则照旧启用暂存，只提示该把 -cm 降到几。量不出余量就不设限。
    /// </summary>
    private static void PreflightScratch(MediaScratch? scratch, IReadOnlyList<MetadataSidecar> items, int jobs)
    {
        if (scratch is null) return;
        var free = scratch.AvailableFreeBytes;
        if (free is null)
        {
            Log($"暂存盘 {scratch.Directory} 的余量测不出来(网络盘?), 跳过空间预检");
            return;
        }

        var largest = items.Max(item => item.VideoSizeBytes);
        var required = MediaScratch.RequiredSpaceFor(largest);
        if (required > free.Value)
            throw new InvalidOperationException($"暂存盘 {scratch.Directory} 剩余 {BBDownTUtil.FormatFileSize(free.Value)}, "
                + $"放不下最大一集 {BBDownTUtil.FormatFileSize(largest)}(含余量共需 {BBDownTUtil.FormatFileSize(required)}); "
                + "请换一个目录、去掉 --scratch-dir 改在视频旁边暂存, 或先清理该盘");

        var fits = Math.Max(1, (int)(free.Value / required));
        if (jobs > fits)
            LogWarn($"暂存盘 {scratch.Directory} 的余量约够 {fits} 集同时写回, 当前 --concurrent-mux {jobs} 有写满风险, 建议降到 {fits}");
    }

    /// <summary>
    /// 干跑也做一次指纹比对: 整目录写回是贵操作, 先让用户看清"其实只有两集需要重写"。
    /// </summary>
    private static void ReportDryRun(IReadOnlyList<MetadataSidecar> items, Func<string[], string?>? readProbe)
    {
        var unchanged = 0;
        foreach (var item in items)
        {
            var verdict = MetadataFingerprint.Compare(item, MediaProbe.ReadTags(item.VideoPath, readProbe));
            if (!verdict.Matched)
            {
                Log($"[干跑] 将写回 {item.VideoPath} ({verdict.Reason})");
                continue;
            }
            unchanged++;
            Log($"[干跑] 已是最新, 将跳过 {item.VideoPath} ({verdict.Reason})");
        }
        Log($"[干跑] 共 {items.Count} 个: 需要写回 {items.Count - unchanged}, 已是最新 {unchanged} (不改动视频)");
    }

    private static async Task FanOutAsync(IReadOnlyList<MetadataSidecar> items, MyOption parent, int jobs,
        CancellationToken cancel, Func<string[], string?>? readProbe,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg, int skippedAtScan,
        MediaScratch? scratch, Stopwatch stopwatch)
    {
        Emit(new[] { $"并发写回: {items.Count} 个文件, 同时运行 {jobs} 个 ffmpeg (Ctrl+C 可安全中断, 重跑即续)" }, null);

        var applied = 0;
        var unchanged = 0;
        var interrupted = 0;
        var failed = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = cancel };
        try
        {
            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                // 取消后不再为新文件起 ffmpeg; 已在跑的由 RunExe 杀掉, 半截暂存文件由 MediaOutput 丢弃
                if (token.IsCancellationRequested)
                {
                    Emit(new[] { $"已取消, 跳过 {item.VideoPath}" }, null);
                    return;
                }
                Emit(new[] { $"开始写回 {item.VideoPath}..." }, null);
                var report = await Task.Run(() => ApplyOne(item, parent, readProbe, runFfmpeg, token, scratch), token);
                switch (report.Outcome)
                {
                    case Outcome.Applied: Interlocked.Increment(ref applied); break;
                    case Outcome.Unchanged: Interlocked.Increment(ref unchanged); break;
                    case Outcome.Interrupted: Interlocked.Increment(ref interrupted); break;
                    default: Interlocked.Increment(ref failed); break;
                }
                Emit(report.Lines, report.Error);
            });
        }
        catch (OperationCanceledException)
        {
            // 刚取消时扇出自身也会抛到这里, 统一交给下面的中断汇总处理
        }

        var elapsed = $"，耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}";
        if (cancel.IsCancellationRequested)
        {
            // 未处理的与在跑被掐断的都算剩余: 每个都还有 sidecar, 重跑会再做一遍
            var pending = items.Count - applied - unchanged - failed;
            Log($"已中断：写回 {applied}，已是最新 {unchanged}，剩余 {pending}（其中在跑被掐断 {interrupted}），扫描阶段跳过 {skippedAtScan}{elapsed}");
            Log("外挂元数据都还在, 重跑同一条 --apply-metadata 即从断点继续(已完成的文件不会重复重写)");
            throw new OperationCanceledException($"写回已中断: 完成 {applied + unchanged}, 剩余 {pending}");
        }

        Log($"写回完成：共 {items.Count} 个，成功 {applied}，已是最新 {unchanged}，失败 {failed}，跳过 {skippedAtScan}{elapsed}");
        if (failed > 0)
            throw new InvalidOperationException($"写回完成，其中 {failed}/{items.Count} 个文件失败；详情见前面的失败记录");
    }

    /// <summary>
    /// 按 sidecar 找出要处理的视频：坏文件、指向已消失的视频、导出后视频又被换掉、以及多个 sidecar
    /// 指向同一个视频(ffmpeg 会锁住输入文件)都只记录并跳过，不让整批失败。
    /// 顺带清掉上次被硬杀留下的半截暂存文件（只删严格匹配该视频命名模式的）。
    /// </summary>
    private static List<MetadataSidecar> Collect(string root, out int skipped, out int swept)
    {
        var picked = new List<MetadataSidecar>();
        var seenVideos = new HashSet<string>(StringComparer.Ordinal);
        var skippedCount = 0;
        var sweptCount = 0;
        foreach (var path in MetadataSidecarIO.Enumerate(root))
        {
            var sidecar = MetadataSidecarIO.Read(path);
            if (sidecar is null)
            {
                skippedCount++;
                LogWarn($"跳过 {path}: 不是可识别的外挂元数据(JSON 损坏、版本不符或没有 media.file)");
                continue;
            }

            if (!Program.IsUsableArtifact(sidecar.VideoPath))
            {
                skippedCount++;
                LogWarn($"跳过 {sidecar.VideoPath}: sidecar 指向的视频不存在或为空文件");
                continue;
            }

            if (sidecar.VideoSizeBytes > 0 && new FileInfo(sidecar.VideoPath).Length != sidecar.VideoSizeBytes)
            {
                skippedCount++;
                LogWarn($"跳过 {sidecar.VideoPath}: 视频在 {sidecar.UpdatedAt:yyyy-MM-dd HH:mm} 导出后大小已改变, 请先重跑 --export-metadata");
                continue;
            }

            if (!seenVideos.Add(sidecar.VideoPath))
            {
                skippedCount++;
                Log($"跳过 {path}: 与另一个 sidecar 指向同一个视频 {sidecar.VideoPath}, 只处理一次");
                continue;
            }

            sweptCount += MediaOutput.SweepStaleStaged(sidecar.VideoPath);
            picked.Add(sidecar);
        }

        skipped = skippedCount;
        swept = sweptCount;
        return picked;
    }

    private static Report ApplyOne(MetadataSidecar sidecar, MyOption parent, Func<string[], string?>? readProbe,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg, CancellationToken cancel, MediaScratch? scratch)
    {
        var lines = new List<string>();
        try
        {
            // 一次只读文件头的探测换掉一整轮全文件读写: 追更后重跑全目录时绝大多数集在这里就结了
            var verdict = MetadataFingerprint.Compare(sidecar, MediaProbe.ReadTags(sidecar.VideoPath, readProbe));
            if (verdict.Matched)
            {
                lines.Add($"已是最新, 跳过写回: {sidecar.VideoPath} ({verdict.Reason})");
                DeleteArtifacts(sidecar, lines);
                return new Report(Outcome.Unchanged, lines, null);
            }

            // 跳过判定在前: 确认要重写整集才要求暂存盘腾地方
            if (scratch is not null && !scratch.HasRoomFor(sidecar.VideoSizeBytes))
                return new Report(Outcome.Failed, lines,
                    $"{sidecar.VideoPath} 未写回: 暂存盘 {scratch.Directory} 的余量"
                    + (scratch.AvailableFreeBytes is { } free ? $"只剩 {BBDownTUtil.FormatFileSize(free)}, " : "")
                    + $"放不下这一集(约需 {BBDownTUtil.FormatFileSize(MediaScratch.RequiredSpaceFor(sidecar.VideoSizeBytes))})\n"
                    + "原文件未改动, 外挂元数据已保留: 换一个 --scratch-dir、去掉该参数改在视频旁边暂存, 或先清理该盘");

            if (Program.ApplyMetadataFromSidecar(sidecar, !parent.NoFaststart, cancel, readProbe, runFfmpeg, scratch))
            {
                lines.Add($"已写回元数据: {sidecar.VideoPath}");
                DeleteArtifacts(sidecar, lines);
                return new Report(Outcome.Applied, lines, null);
            }

            // 中断造成的非零退出不是故障: 原文件没动, sidecar 留着, 重跑继续
            if (cancel.IsCancellationRequested)
                return new Report(Outcome.Interrupted, lines, null);

            return new Report(Outcome.Failed, lines,
                $"{sidecar.VideoPath} 元数据写回失败, 原文件未改动, 外挂元数据已保留可直接重试\n"
                + "常见原因: ffmpeg 不在 PATH 或版本过旧、原文件损坏/不完整、目标盘空间不足; 加 --debug 可查看完整 ffmpeg 命令");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 跨卷拷回被打断也算中断: 改名还没发生, 原文件一个字节都没动
            return new Report(Outcome.Interrupted, lines, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Report(Outcome.Failed, lines, $"{sidecar.VideoPath} 元数据写回异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 写回成功(或确认已一致)后清理 sidecar 与附属目录(字幕此刻已封进容器)。删除范围严格限定为由视频名
    /// 推导出的那两个路径, 且附属目录必须以 .meta 结尾, 绝不对视频所在目录整体操作。
    /// </summary>
    private static void DeleteArtifacts(MetadataSidecar sidecar, List<string> lines)
    {
        try
        {
            if (File.Exists(sidecar.SidecarPath)) File.Delete(sidecar.SidecarPath);
        }
        catch (Exception ex)
        {
            lines.Add($"已处理但未能删除 {Path.GetFileName(sidecar.SidecarPath)}: {ex.Message}");
        }

        try
        {
            if (Path.GetFileName(sidecar.AssetDir).EndsWith(MetadataSidecarIO.AssetDirSuffix, StringComparison.Ordinal)
                && Directory.Exists(sidecar.AssetDir))
            {
                Directory.Delete(sidecar.AssetDir, true);
            }
        }
        catch (Exception ex)
        {
            lines.Add($"已处理但未能删除附属目录 {sidecar.AssetDir}: {ex.Message}");
        }
    }

    private static void Emit(IReadOnlyList<string> lines, string? error)
    {
        lock (LogGate)
        {
            foreach (var line in lines) Log(line);
            if (!string.IsNullOrEmpty(error)) LogError(error);
        }
    }

    /// <summary>
    /// 写回路径绕开了 SetUpWork, 因此这里要自己把 ffmpeg/ffprobe 定好: 在扇出之前一次, worker 内只读。
    /// --export-metadata-local 共用这条定位(它同样不进 SetUpWork), 只是干跑时可以只要 ffprobe。
    /// </summary>
    internal static void ResolveBinaries(MyOption parent, Func<string, string?> findBinary,
        string ffmpegHint = "找不到可执行的ffmpeg文件, --apply-metadata 需要 ffmpeg", bool requireFfmpeg = true)
    {
        if (!string.IsNullOrEmpty(parent.FFmpegPath) && File.Exists(parent.FFmpegPath))
            BBDownTMuxer.FFMPEG = parent.FFmpegPath;
        if (requireFfmpeg && (string.IsNullOrEmpty(BBDownTMuxer.FFMPEG) || !File.Exists(BBDownTMuxer.FFMPEG)))
        {
            var binPath = findBinary("ffmpeg");
            if (string.IsNullOrEmpty(binPath)) throw new Exception(ffmpegHint);
            BBDownTMuxer.FFMPEG = binPath;
        }

        if (string.IsNullOrEmpty(MediaProbe.FFPROBE) || !File.Exists(MediaProbe.FFPROBE))
            MediaProbe.FFPROBE = findBinary("ffprobe") ?? "ffprobe";
    }
}
