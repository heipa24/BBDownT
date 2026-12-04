using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Util;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// --export-metadata-local：与 --export-metadata 产出同样的外挂元数据(&lt;视频名&gt;.meta.json 加 .meta/ 附属目录)，
/// 但数据源只有本地文件本身——ffprobe 读容器/流标签与章节，ffmpeg 抽封面与内嵌字幕，全程不调任何接口、不登录。
///
/// 因此它和 --apply-metadata 一样按目录树扫描：不读 bbdownt.json 决定范围(任何来源的视频都能处理)、
/// 不走下载链路、不 chdir，所有路径都是绝对路径，扇出安全。
///
/// 字段映射是 <see cref="BBDownMuxMetadata.BuildContainerWrites"/> 的逆运算，所以对一个本来就带着这些标签的文件，
/// 导出的 sidecar 紧接着交给 --apply-metadata 会被 <see cref="MetadataFingerprint"/> 判成"已是最新"：
/// 一次 ffmpeg 都不起。它的用处由此落在三件事上——离线把元数据取出来看一眼、手工编辑 sidecar 再写回、
/// 以及把第三方文件的标签规范化补齐到 mp4 的那几个键位上。
/// 想补 UP 主、简介、分P标题这类"文件里本来就没有的信息"，用的是 --export-metadata，不是这个。
/// </summary>
internal static class MetadataExportLocal
{
    /// <summary>并发 worker 的日志成块输出，避免多个文件的记录逐行交错。</summary>
    private static readonly object LogGate = new();

    /// <summary>
    /// 只有 mp4 家族容器能被 --apply-metadata 原样写回(封装侧固定 -f mp4)，其余一律不入选：
    /// 给 .mkv 导出的 sidecar 一旦被消费，容器会被原地换成 mp4，那不是"刷新元数据"而是转格式。
    /// </summary>
    internal static readonly IReadOnlyList<string> SupportedExtensions = [".mp4", ".m4a", ".m4v"];

    /// <summary>认得的其余容器/音频扩展名，用来把"这是个媒体文件但不该碰"和"这是张字幕或封面图"分开。</summary>
    internal static readonly IReadOnlyList<string> ForeignExtensions =
        [".mkv", ".webm", ".mov", ".avi", ".flv", ".ts", ".m2ts", ".wmv", ".mpg", ".mpeg", ".vob", ".mp3", ".mka", ".ogg", ".opus"];

    private enum Outcome { Exported, Interrupted, Failed }

    private readonly record struct Report(Outcome Outcome, IReadOnlyList<string> Lines, string? Error);

    /// <param name="SourceUrl">同目录 bbdownt.json 恰好记着这个文件名时带上来源，只为方便人读，写回不消费它。</param>
    /// <param name="Page">同上，是分P号；没有记录就是 0，写回同样不消费。</param>
    internal readonly record struct Candidate(string VideoPath, string? SourceUrl, int Page);

    internal static async Task RunAsync(MyOption parent, string dir,
        Func<string[], string?>? readProbe = null,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg = null,
        Func<string, string?>? findBinary = null)
    {
        var root = Path.GetFullPath(dir);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"目录不存在: {root}");

        findBinary ??= BBDownTUtil.FindExecutable;
        Config.DEBUG_LOG = parent.Debug;
        // 干跑只做 ffprobe 的只读探测, 纯 ffprobe 的机器也该能预览, 所以那道门只在真要抽流时才设
        MetadataApply.ResolveBinaries(parent, findBinary,
            "找不到可执行的ffmpeg文件, --export-metadata-local 需要 ffmpeg(抽封面与内嵌字幕)",
            requireFfmpeg: !parent.OnlyShowInfo);

        var jobs = Math.Clamp(parent.ConcurrentMux, 1, 16);
        if (parent.Debug && jobs > 1)
        {
            Log("--debug 与并发导出同用时改为串行执行, 以免各文件的调试日志交错");
            jobs = 1;
        }

        var stopwatch = Stopwatch.StartNew();
        var cancel = InterruptGate.Begin();
        try
        {
            var items = Collect(root, out var skipped, out var swept);
            Log($"本地导出扫描 {root}: 待处理 {items.Count} 个, 跳过 {skipped} 个"
                + (swept > 0 ? $", 清理上次中断残留的附属目录 {swept} 个" : "")
                + " (导出不调接口, 因此不使用 --delay-per-video, 也从不改动视频文件)");
            if (items.Count == 0) return;

            if (parent.OnlyShowInfo)
            {
                ReportDryRun(items, parent, readProbe);
                return;
            }

            await FanOutAsync(items, parent, jobs, cancel, readProbe, runFfmpeg, skipped, stopwatch);
        }
        finally
        {
            InterruptGate.End();
        }
    }

    /// <summary>
    /// 递归找出该导出的视频。方向与 --apply-metadata 相反：那里是"有 sidecar 才去找视频"，这里是"有视频就产 sidecar"，
    /// 所以不复用那边的 Collect。判定只靠文件名形状与 stat，不起进程；探测留到并发阶段。
    /// </summary>
    internal static List<Candidate> Collect(string root, out int skipped, out int swept)
    {
        swept = MediaExtract.SweepStaleAssetDirs(root);
        var picked = new List<Candidate>();
        var skippedCount = 0;
        var recordsFor = "";
        BbdowntMetadata? records = null;

        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var extension = Path.GetExtension(path);
            var supported = SupportedExtensions.Any(known => string.Equals(known, extension, StringComparison.OrdinalIgnoreCase));
            var foreign = ForeignExtensions.Any(known => string.Equals(known, extension, StringComparison.OrdinalIgnoreCase));
            // 既不是支持的也不是认得的容器(字幕/弹幕/json/封面)就静默略过, 否则整个库会被刷屏
            if (!supported && !foreign) continue;

            if (InsideAssetDirectory(path) || MediaOutput.IsStagedShape(Path.GetFileName(path)))
            {
                // 附属目录里的文件和上次被硬杀留下的半截暂存文件都不是成品
                continue;
            }
            if (!supported)
            {
                skippedCount++;
                LogWarn($"跳过 {path}: 不是 mp4 家族容器, --apply-metadata 只会把它的容器原地换成 mp4(那是转格式不是刷元数据);"
                    + " 需要先自行转封装, 或改用 --export-metadata 从接口导出");
                continue;
            }
            if (!Program.IsUsableArtifact(path))
            {
                skippedCount++;
                LogWarn($"跳过 {path}: 空文件");
                continue;
            }

            var sidecarPath = MetadataSidecarIO.SidecarPathFor(path);
            if (IsFreshSidecar(MetadataSidecarIO.Read(sidecarPath), path))
            {
                skippedCount++;
                Log($"跳过 {path}: {Path.GetFileName(sidecarPath)} 还没过期, 重导没有意义");
                continue;
            }

            var directory = Path.GetDirectoryName(path) ?? "";
            if (!string.Equals(recordsFor, directory, StringComparison.Ordinal))
            {
                recordsFor = directory;
                records = BbdowntMetadataReader.TryRead(directory);
            }
            var page = records?.Pages.FirstOrDefault(record =>
                string.Equals(record.File, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
            picked.Add(new Candidate(path, records?.Url, page?.Page ?? 0));
        }

        skipped = skippedCount;
        return picked;
    }

    /// <summary>路径里任何一段是以 .meta 或 .meta.tmp- 结尾的目录，就说明这个文件是附属产物而非成品。</summary>
    private static bool InsideAssetDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(directory))
        {
            var name = Path.GetFileName(directory);
            if (name.EndsWith(MetadataSidecarIO.AssetDirSuffix, StringComparison.Ordinal)
                || MediaExtract.IsStagedAssetShape(name)) return true;
            var parent = Path.GetDirectoryName(directory);
            if (string.Equals(parent, directory, StringComparison.Ordinal)) break;
            directory = parent;
        }
        return false;
    }

    /// <summary>
    /// 上次导出的 sidecar 是否还能用：视频没被换过、没在导出后被改写、它声称有的附属文件都还在。
    /// 这里敢用 mtime，而 --apply-metadata 那边刻意不用：那里判的是"导出后视频是否被换过"(拷贝会白刷 mtime，
    /// 误报率高)；这里判的是"自上次导出后有没有再被写过"，updatedAt 取的是导出那一刻，早于它就必然没被写过。
    /// 方向上偏保守——只会多跑一次，不会误当成已导出现。
    /// </summary>
    internal static bool IsFreshSidecar(MetadataSidecar? existing, string videoPath)
    {
        if (existing is null) return false;
        if (existing.VideoSizeBytes > 0 && new FileInfo(videoPath).Length != existing.VideoSizeBytes) return false;
        if (File.GetLastWriteTimeUtc(videoPath) > existing.UpdatedAt.ToUniversalTime()) return false;
        if (existing.CoverFileName.Length > 0 && !File.Exists(existing.CoverPath)) return false;
        return existing.Subtitles.All(subtitle => File.Exists(Path.Combine(existing.AssetDir, subtitle.FileName)));
    }

    /// <summary>
    /// 干跑也做一次只读探测：整库导出是贵操作(每文件一次 ffprobe 加一到 N 次 ffmpeg)，
    /// 先让用户看清会动哪些文件、每个文件到底有没有封面和字幕可抽。
    /// </summary>
    private static void ReportDryRun(IReadOnlyList<Candidate> items, MyOption parent, Func<string[], string?>? readProbe)
    {
        var blocked = 0;
        foreach (var item in items)
        {
            var tags = MediaProbe.ReadTags(item.VideoPath, readProbe);
            if (tags is null)
            {
                blocked++;
                Log($"[干跑] {item.VideoPath} 读不出文件头(缺少 ffprobe 或文件不可读), 实跑会跳过");
                continue;
            }
            var title = ResolveTitles(tags, Path.GetFileNameWithoutExtension(item.VideoPath)).Title;
            var cover = FindCover(item, tags, parent, out var coverNote);
            var subtitles = ChooseSubtitles(item, tags, parent, out var subtitleNote);
            var whyNoSubtitles = subtitles.Count == 0
                ? (subtitleNote.Length > 0 ? subtitleNote : "没有内嵌字幕")
                : "";
            var whyNoCover = cover is null && coverNote.Length > 0 ? $"(封面: {coverNote})" : "";
            Log($"[干跑] 将从 {item.VideoPath} 导出 标题「{title}」"
                + (cover is null ? "" : $", 封面 {MediaExtract.CoverFileName(cover)}")
                + (subtitles.Count > 0 ? $", 字幕 {subtitles.Count} 条" : $"(字幕: {whyNoSubtitles})")
                + whyNoCover
                + $", 章节 {tags.Chapters.Count} 个"
                + $" -> {Path.GetFileName(MetadataSidecarIO.SidecarPathFor(item.VideoPath))} (不改动视频)");
        }
        Log($"[干跑] 共 {items.Count} 个: 可导出 {items.Count - blocked}, 读不出文件头 {blocked} (不跑 ffmpeg, 不写任何文件)");
    }

    private static async Task FanOutAsync(IReadOnlyList<Candidate> items, MyOption parent, int jobs,
        CancellationToken cancel, Func<string[], string?>? readProbe,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg, int skippedAtScan, Stopwatch stopwatch)
    {
        Emit([$"并发本地导出: {items.Count} 个文件, 同时运行 {jobs} 个 ffmpeg (Ctrl+C 可安全中断, 重跑即续)"], null);

        var exported = 0;
        var interrupted = 0;
        var failed = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = cancel };
        try
        {
            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                // 取消后不再为新文件起 ffmpeg; 已在跑的由 RunExe 杀掉, 半截的附属目录由 ExportOne 的 finally 丢弃
                if (token.IsCancellationRequested)
                {
                    Emit([$"已取消, 跳过 {item.VideoPath}"], null);
                    return;
                }
                Emit([$"开始本地导出 {item.VideoPath}..."], null);
                var report = await Task.Run(() => ExportOne(item, parent, token, readProbe, runFfmpeg), token);
                switch (report.Outcome)
                {
                    case Outcome.Exported: Interlocked.Increment(ref exported); break;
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
            // 未处理的与在跑被掐断的都算剩余: 每个都还没有 sidecar, 重跑会再做一遍
            var pending = items.Count - exported - failed;
            Log($"已中断：已写出 {exported} 个 sidecar，剩余 {pending}（其中在跑被掐断 {interrupted}），扫描阶段跳过 {skippedAtScan}{elapsed}");
            Log("导出从不改动视频, 已写出的 sidecar 全部有效, 重跑同一条 --export-metadata-local 即从断点继续");
            throw new OperationCanceledException($"本地导出已中断: 完成 {exported}, 剩余 {pending}");
        }

        Log($"本地导出完成：共 {items.Count + skippedAtScan} 个文件，写出 {exported} 个 sidecar，"
            + $"跳过 {skippedAtScan}，失败 {failed}{elapsed} (未改动任何视频文件)");
        // 导出失败不翻成红色异常: 一个 sidecar 没写出不该让整个 ud 批次算失败, 逐文件原因已经打在上面的日志里
        if (exported == 0) LogWarn("一个 sidecar 都没写出: 逐文件的原因见上面的记录");
    }

    private static Report ExportOne(Candidate item, MyOption parent, CancellationToken cancel,
        Func<string[], string?>? readProbe, Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg)
    {
        var videoPath = item.VideoPath;
        var lines = new List<string>();
        var assetDir = MetadataSidecarIO.AssetDirFor(videoPath);
        var staging = MediaExtract.AssetStagingFor(assetDir);
        try
        {
            var tags = MediaProbe.ReadTags(videoPath, readProbe);
            if (tags is null)
                return new Report(Outcome.Failed, lines,
                    $"{videoPath} 读不出文件头(缺少 ffprobe 或文件不可读), 本次不导出");

            Directory.CreateDirectory(staging);
            var cover = FindCover(item, tags, parent, out var coverNote);
            (string FileName, string Warning) coverResult = ("", "");
            if (cover is not null) coverResult = MediaExtract.ExtractCover(videoPath, cover, staging, runFfmpeg, cancel);
            var coverFileName = coverResult.FileName;
            // 判不过门(没打算抽)与抽失败(想抽没抽成)是两回事, 后者的原因在 ExtractCover 的 Warning 里;
            // 压根没有封面的文件不该为此打一行, 更不该打一行空的
            var coverSkip = coverNote.Length > 0 ? coverNote : coverResult.Warning;
            if (coverFileName.Length == 0 && coverSkip.Length > 0) lines.Add(coverSkip);

            var (subtitles, subtitleNote) = ExtractSubtitles(item, tags, parent, videoPath, staging, runFfmpeg, cancel);
            if (subtitles.Count == 0 && subtitleNote.Length > 0) lines.Add(subtitleNote);

            // 附属目录整体替换: 先写临时目录再一次改名, 中途崩掉时旧 sidecar 指的文件仍在。
            // 反过来(先删旧的再抽)会让 BuildMuxPlan 把"封面不存在"静默当成"本次没有封面", 一次写回就把封面洗掉了。
            if (!SwapAssetDir(staging, assetDir, lines)) return new Report(Outcome.Failed, lines, null);

            var sidecar = BuildSidecar(item, tags, new FileInfo(videoPath).Length, coverFileName, subtitles, parent);
            MetadataSidecarIO.Write(sidecar);
            lines.Add($"已导出 {Path.GetFileName(sidecar.SidecarPath)}"
                + (coverFileName.Length > 0 ? " (含封面)" : "")
                + $" 字幕 {subtitles.Count} 条, 章节 {tags.Chapters.Count} 个 —— 全部取自文件本身");
            return new Report(Outcome.Exported, lines, null);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new Report(Outcome.Interrupted, lines, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Report(Outcome.Failed, lines, $"{videoPath} 本地导出异常: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception) { /* 删不掉的残留由下次的清扫收掉 */ }
        }
    }

    /// <summary>
    /// 把临时附属目录换成正式的。没有素材可换时只清掉旧的, 不留下一个空目录。
    /// 被占用时保住旧的一份并说明, 这一份 sidecar 不写——否则它会指向已经对不上的素材。
    /// </summary>
    private static bool SwapAssetDir(string temporary, string target, List<string> lines)
    {
        try
        {
            var hasAssets = Directory.EnumerateFiles(temporary).Any();
            if (Directory.Exists(target)) Directory.Delete(target, true);
            if (hasAssets) Directory.Move(temporary, target);
            return true;
        }
        catch (Exception ex)
        {
            lines.Add($"附属目录 {target} 被占用或不可写({ex.Message}), 本次未改动它, sidecar 也没重写");
            return false;
        }
    }

    /// <summary>
    /// 要不要导封面。判不过 <see cref="MediaExtract.FindCoverStream"/> 就返回 null，于是写回退到 -map 0:v?
    /// 把所有视频流原样搬回去——宁可少一个可编辑的封面文件，不可丢正片或多留一条视频流。
    /// </summary>
    internal static MediaProbe.StreamTag? FindCover(Candidate item, MediaProbe.FileTags tags, MyOption parent, out string note)
    {
        note = "";
        if (parent.SkipCover) return null;
        var stream = MediaExtract.FindCoverStream(tags);
        if (stream is null && tags.StreamsOf("video").Any(video => video.AttachedPic))
            note = $"{item.VideoPath} 的封面流不是「恰好两条视频流、封面排在最后一条」那种形态"
                + "(纯音频文件的封面图、或封面排在正片之前都算), 抽它会让写回丢掉正片或多留一条视频流, 本次不导封面;"
                + " 写回仍会把原有的视频流逐条保留";
        return stream;
    }

    /// <summary>
    /// 这次能导哪几条字幕，按流顺序给出对应的 lan 键；一条都不导时理由在 note 里。
    /// 全有或全无是有原因的：封装侧只要收到新字幕就不再 -map 0:s?，旧字幕流整体丢弃。
    /// 于是"能抽几条抽几条"会让一条抽不出来的位图字幕在写回后从视频里消失，
    /// 而"一条都不导"会让写回把原字幕流连同标签逐字搬回去——两条分支都无损，中间那条不是。
    /// </summary>
    internal static List<(MediaProbe.StreamTag Stream, string Lan)> ChooseSubtitles(Candidate item,
        MediaProbe.FileTags tags, MyOption parent, out string note)
    {
        note = "";
        var streams = MediaExtract.SubtitleStreams(tags);
        if (streams.Count == 0) return [];
        if (parent.SkipSubtitle)
        {
            note = "--skip-subtitle, 不导出字幕(写回会把原字幕流逐字保留)";
            return [];
        }

        var chosen = new List<(MediaProbe.StreamTag, string)>();
        foreach (var stream in streams)
        {
            if (MediaExtract.IsBitmapSubtitle(stream.CodecName))
            {
                note = $"字幕轨 s:{stream.IndexInType} 是位图字幕({stream.CodecName}), 转 srt 需要 OCR; "
                    + $"整批 {streams.Count} 条本次都不导, 写回会把它们原样留在视频里";
                return [];
            }
            var lan = ResolveSubtitleLan(stream);
            if (lan is null)
            {
                var name = stream.TagValue("name") ?? stream.TagValue("title") ?? "";
                note = $"字幕轨 s:{stream.IndexInType} 的标签(语言 {stream.TagValue("language") ?? "无"}, 名称「{name}」)"
                    + "还原不出本程序认得的字幕语言键, 说明这条轨不是本程序写进去的; "
                    + $"整批 {streams.Count} 条本次都不导, 写回会把它们连同原名原样保留";
                return [];
            }
            chosen.Add((stream, lan));
        }
        return chosen;
    }

    private static (List<SidecarSubtitle> Saved, string Note) ExtractSubtitles(Candidate item,
        MediaProbe.FileTags tags, MyOption parent, string videoPath, string staging,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg, CancellationToken cancel)
    {
        var chosen = ChooseSubtitles(item, tags, parent, out var note);
        var saved = new List<SidecarSubtitle>();
        var ordinal = 0;
        foreach (var (stream, lan) in chosen)
        {
            var result = MediaExtract.ExtractSubtitle(videoPath, stream, ++ordinal, staging, runFfmpeg, cancel);
            if (result.FileName.Length == 0)
            {
                // 已经抽成的几条一起删掉: 半途而废的清单比整批不导更容易让写回删轨,
                // 而没被 sidecar 记上的文件留在附属目录里只会让人以为它属于这份元数据
                foreach (var written in saved)
                {
                    try { File.Delete(Path.Combine(staging, written.FileName)); }
                    catch (Exception) { /* 随临时目录一起删掉也一样 */ }
                }
                return ([], $"{result.Warning}; 整批字幕本次都不导出, 写回会把原字幕流原样保留");
            }
            saved.Add(new SidecarSubtitle(result.FileName, lan));
        }
        return (saved, note);
    }

    /// <summary>字幕语言键的反查：只认 (ISO 码, 显示名) 这一整对，认不出宁可整批不导。</summary>
    internal static string? ResolveSubtitleLan(MediaProbe.StreamTag stream)
    {
        var language = stream.TagValue("language");
        if (string.IsNullOrWhiteSpace(language)) return null;
        var name = stream.TagValue("name") ?? stream.TagValue("title") ?? "";
        return SubUtil.FindSubtitleLan(language, name);
    }

    /// <summary>
    /// 组装 sidecar。全部字段都来自这一次探测(封面/字幕文件由调用方在此之前抽好)，不碰网络也不碰别的文件。
    /// </summary>
    internal static MetadataSidecar BuildSidecar(Candidate item, MediaProbe.FileTags tags, long videoSizeBytes,
        string coverFileName, IReadOnlyList<SidecarSubtitle> subtitles, MyOption parent)
    {
        var videoPath = item.VideoPath;
        var (title, episodeTitle) = ResolveTitles(tags, Path.GetFileNameWithoutExtension(videoPath));
        return new MetadataSidecar
        {
            SidecarPath = MetadataSidecarIO.SidecarPathFor(videoPath),
            VideoPath = videoPath,
            AssetDir = MetadataSidecarIO.AssetDirFor(videoPath),
            VideoFileName = Path.GetFileName(videoPath),
            VideoSizeBytes = videoSizeBytes,
            UpdatedAt = DateTimeOffset.Now,
            SourceUrl = item.SourceUrl ?? "",
            Page = item.Page,
            DurationSeconds = tags.DurationSeconds,
            Title = title,
            EpisodeTitle = episodeTitle,
            Artist = tags.FormatTag("artist") ?? "",
            Description = ResolveDescription(tags),
            Language = ResolveAudioLanguage(tags),
            PubTime = MediaExtract.ParseCreationTime(tags.FormatTag("creation_time")) ?? 0,
            SimplyMux = parent.SimplyMux,
            CoverFileName = coverFileName,
            // 本地没有来源链接: 写回只用 cover.file, 这个键留空即可
            CoverUrl = "",
            Subtitles = subtitles,
            Chapters = tags.Chapters,
            FormatTags = tags.FormatTags,
            Streams = tags.Streams
        };
    }

    /// <summary>
    /// BuildContainerWrites 的反向分支：episodeId 非空时容器里的 title 写的是分P标题、album 写的才是系列名，
    /// 所以看到 album 就要把两个值对调回来；没有 album 就说明当初 episodeId 是空的。
    /// 容器里连 title 都没有(第三方 rip 常见)时退回文件名，至少 sidecar 可读。
    /// </summary>
    internal static (string Title, string EpisodeTitle) ResolveTitles(MediaProbe.FileTags tags, string fallback)
    {
        var title = tags.FormatTag("title") ?? "";
        var album = tags.FormatTag("album") ?? "";
        if (album.Length > 0) return (title.Length > 0 ? album : fallback, title);
        return (title.Length > 0 ? title : fallback, "");
    }

    /// <summary>comment 与 description 是写回时同值的一对，优先读 comment；synopsis 是第三方文件常见的那个键。</summary>
    internal static string ResolveDescription(MediaProbe.FileTags tags) =>
        tags.FormatTag("comment") ?? tags.FormatTag("description") ?? tags.FormatTag("synopsis") ?? "";

    /// <summary>音频语言写在 a:0 的流标签上，容器里没有对应的键；und 是 mp4 的"没有语言"，不算用户数据。</summary>
    internal static string ResolveAudioLanguage(MediaProbe.FileTags tags)
    {
        var audio = tags.StreamsOf("audio").OrderBy(stream => stream.IndexInType).FirstOrDefault();
        var language = audio?.TagValue("language");
        if (string.IsNullOrWhiteSpace(language) || language.Equals("und", StringComparison.OrdinalIgnoreCase)) return "";
        return language;
    }

    private static void Emit(IReadOnlyList<string> lines, string? error)
    {
        lock (LogGate)
        {
            foreach (var line in lines) Log(line);
            if (!string.IsNullOrEmpty(error)) LogError(error);
        }
    }
}
