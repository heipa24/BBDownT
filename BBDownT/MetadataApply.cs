using System;
using System.Collections.Generic;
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
/// 该路径不 chdir、不走网络、不读 bbdown.json、不探测原文件标签——所有入参来自 sidecar 自己，
/// 所有路径都是绝对路径，因此并发是安全的（正常下载链路里 Environment.CurrentDirectory 是进程全局的，
/// 一旦扇出到多个文件就会互相踩）。真正改写视频仍由 ffmpeg 以 -c copy 完成，无法省掉整文件读写，
/// 省掉的是接口等待、原文件二次探测与逐目录串行等待。
/// </summary>
internal static class MetadataApply
{
    /// <summary>并发 worker 的日志成块输出，避免多个文件的记录逐行交错。</summary>
    private static readonly object LogGate = new();

    private readonly record struct Report(bool Applied, IReadOnlyList<string> Lines, string? Error);

    internal static async Task RunAsync(MyOption parent, string dir,
        Func<IEnumerable<string>, int>? runFfmpeg = null, Func<string[], string?>? readProbe = null,
        Func<string, string?>? findBinary = null)
    {
        var root = Path.GetFullPath(dir);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"目录不存在: {root}");

        findBinary ??= BBDownTUtil.FindExecutable;
        Config.DEBUG_LOG = parent.Debug;
        ResolveBinaries(parent, findBinary);

        var jobs = Math.Clamp(parent.ConcurrentMux, 1, 16);
        if (parent.Debug && jobs > 1)
        {
            Log("--debug 与并发写回同用时改为串行执行, 以免各文件的调试日志交错");
            jobs = 1;
        }

        var items = Collect(root, out var skipped);
        Log($"写回扫描 {root}: 待写回 {items.Count} 个, 跳过 {skipped} 个 (写回不调接口, 因此不使用 --delay-per-video)");
        if (items.Count == 0) return;

        if (parent.OnlyShowInfo)
        {
            foreach (var item in items) Log($"[干跑] 将写回 {item.VideoPath}");
            return;
        }

        Emit(new[] { $"并发写回: {items.Count} 个文件, 同时运行 {jobs} 个 ffmpeg" }, null);

        var applied = 0;
        var failed = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = jobs };
        await Parallel.ForEachAsync(items, options, async (item, _) =>
        {
            Emit(new[] { $"开始写回 {item.VideoPath}..." }, null);
            var report = await Task.Run(() => ApplyOne(item, readProbe, runFfmpeg));
            if (report.Applied) Interlocked.Increment(ref applied);
            else Interlocked.Increment(ref failed);
            Emit(report.Lines, report.Error);
        });

        Log($"写回完成：成功 {applied}，失败 {failed}，跳过 {skipped}");
        if (failed > 0)
            throw new InvalidOperationException($"写回完成，其中 {failed}/{items.Count} 个文件失败；详情见前面的失败记录");
    }

    /// <summary>
    /// 按 sidecar 找出要处理的视频：坏文件、指向已消失的视频、导出后视频又被换掉、以及多个 sidecar
    /// 指向同一个视频(ffmpeg 会锁住输入文件)都只记录并跳过，不让整批失败。
    /// </summary>
    private static List<MetadataSidecar> Collect(string root, out int skipped)
    {
        var picked = new List<MetadataSidecar>();
        var seenVideos = new HashSet<string>(StringComparer.Ordinal);
        var skippedCount = 0;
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

            picked.Add(sidecar);
        }

        skipped = skippedCount;
        return picked;
    }

    private static Report ApplyOne(MetadataSidecar sidecar, Func<string[], string?>? readProbe,
        Func<IEnumerable<string>, int>? runFfmpeg)
    {
        var lines = new List<string>();
        try
        {
            if (Program.ApplyMetadataFromSidecar(sidecar, readProbe, runFfmpeg))
            {
                lines.Add($"已写回元数据: {sidecar.VideoPath}");
                DeleteArtifacts(sidecar, lines);
                return new Report(true, lines, null);
            }

            return new Report(false, lines,
                $"{sidecar.VideoPath} 元数据写回失败, 原文件未改动, 外挂元数据已保留可直接重试\n"
                + "常见原因: ffmpeg 不在 PATH 或版本过旧、原文件损坏/不完整; 加 --debug 可查看完整 ffmpeg 命令");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Report(false, lines, $"{sidecar.VideoPath} 元数据写回异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 写回成功后清理 sidecar 与附属目录(字幕此刻已封进容器)。删除范围严格限定为由视频名推导出的
    /// 那两个路径, 且附属目录必须以 .meta 结尾, 绝不对视频所在目录整体操作。
    /// </summary>
    private static void DeleteArtifacts(MetadataSidecar sidecar, List<string> lines)
    {
        try
        {
            if (File.Exists(sidecar.SidecarPath)) File.Delete(sidecar.SidecarPath);
        }
        catch (Exception ex)
        {
            lines.Add($"已写回但未能删除 {Path.GetFileName(sidecar.SidecarPath)}: {ex.Message}");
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
            lines.Add($"已写回但未能删除附属目录 {sidecar.AssetDir}: {ex.Message}");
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
    /// </summary>
    private static void ResolveBinaries(MyOption parent, Func<string, string?> findBinary)
    {
        if (!string.IsNullOrEmpty(parent.FFmpegPath) && File.Exists(parent.FFmpegPath))
            BBDownTMuxer.FFMPEG = parent.FFmpegPath;
        if (string.IsNullOrEmpty(BBDownTMuxer.FFMPEG) || !File.Exists(BBDownTMuxer.FFMPEG))
        {
            var binPath = findBinary("ffmpeg");
            if (string.IsNullOrEmpty(binPath)) throw new Exception("找不到可执行的ffmpeg文件, --apply-metadata 需要 ffmpeg");
            BBDownTMuxer.FFMPEG = binPath;
        }

        if (string.IsNullOrEmpty(MediaProbe.FFPROBE) || !File.Exists(MediaProbe.FFPROBE))
            MediaProbe.FFPROBE = findBinary("ffprobe") ?? "ffprobe";
    }
}
