using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// 从已存在的视频文件里把封面与内嵌字幕抽成文件, 供 --export-metadata-local 使用。
/// 与 MediaProbe(只读文件头) 相对, 这里会落盘, 但输入文件始终只被打开读, 从不改写。
/// 每条流单独判定、单独失败: 一个封面抽不出来不该让整集的外挂元数据泡汤。
/// </summary>
internal static class MediaExtract
{
    /// <summary>附属临时目录的命名后缀: &lt;视频名&gt;.meta.tmp-&lt;guid&gt;, 见 <see cref="AssetStagingFor"/>。</summary>
    internal const string AssetStagingSuffix = ".tmp-";

    /// <summary>位图字幕转 srt 需要 OCR, 不在导出范围内; 其余字幕编码都当作可转的文本轨试一次。</summary>
    private static readonly HashSet<string> bitmapSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle", "dvb_teletext", "xsub", "arib_caption"
    };

    /// <summary>能按原编码直接搬运的封面编码, 其余一律解码成 jpg(不猜扩展名)。</summary>
    private static readonly Dictionary<string, string> coverExtensionByCodec = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mjpeg"] = ".jpg",
        ["png"] = ".png",
        ["bmp"] = ".bmp",
        ["gif"] = ".gif",
        ["webp"] = ".webp"
    };

    internal static bool IsBitmapSubtitle(string codecName) => bitmapSubtitleCodecs.Contains(codecName);

    /// <summary>
    /// 只有"恰好两条视频流、且封面排在最后一条"才认这个封面。
    /// 原因在封装侧: 有封面时 BBDownTMuxer.UpdateMetadata 用 -map 0:v:0? 只留主流再加新封面,
    /// 若 attached_pic 落在 v:0 而正片在 v:1, 写回会把正片当旧封面丢掉; 视频流多于两条时同理会少一条。
    /// 判不过就返回 null, sidecar 因此不含封面, 写回退到 -map 0:v? 把两条视频流原样搬回去——宁可少一个
    /// 可编辑的封面文件, 不可丢正片。
    /// </summary>
    internal static MediaProbe.StreamTag? FindCoverStream(MediaProbe.FileTags tags)
    {
        var videos = tags.StreamsOf("video").OrderBy(stream => stream.IndexInType).ToList();
        if (videos.Count != 2) return null;
        var cover = videos[1];
        return cover.AttachedPic ? cover : null;
    }

    internal static List<MediaProbe.StreamTag> SubtitleStreams(MediaProbe.FileTags tags) =>
        tags.StreamsOf("subtitle").OrderBy(stream => stream.IndexInType).ToList();

    /// <summary>封面按原编码搬运时的落地扩展名; 编码不认识就返回空串, 调用方改走解码。</summary>
    internal static string CoverExtension(string codecName) =>
        coverExtensionByCodec.TryGetValue(codecName, out var extension) ? extension : "";

    /// <summary>干跑预告的封面文件名: 能按原编码搬运就是那个扩展名, 否则就是解码出来的 jpg。</summary>
    internal static string CoverFileName(MediaProbe.StreamTag stream) =>
        "cover" + (CoverExtension(stream.CodecName) is { Length: > 0 } extension ? extension : ".jpg");

    /// <summary>
    /// 抽封面。先按原编码搬运(不重编码, 与容器里那张图逐字一致), 搬不动或编码不认识就解码成一帧 jpg。
    /// 返回的 FileName 相对于 targetDirectory, 空串表示没抽到(原因写在 Warning 里)。
    /// </summary>
    internal static (string FileName, string Warning) ExtractCover(string videoPath, MediaProbe.StreamTag stream,
        string targetDirectory, Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg = null,
        CancellationToken cancel = default)
    {
        var copyExtension = CoverExtension(stream.CodecName);
        if (copyExtension.Length > 0)
        {
            var copied = Run(targetDirectory, "cover" + copyExtension,
                ["-map", $"0:v:{stream.IndexInType}", "-frames:v", "1", "-c:v", "copy"], videoPath, runFfmpeg, cancel);
            if (copied is not null) return (Path.GetFileName(copied), "");
            // copy 失败通常是无 adobe 头/多帧 gif 这类容器层问题, 退回解码不是异常, 只 debug 一句
            LogDebug($"封面按原编码({stream.CodecName})搬运失败, 改为解码一帧");
        }
        var decoded = Run(targetDirectory, "cover.jpg",
            ["-map", $"0:v:{stream.IndexInType}", "-frames:v", "1", "-q:v", "2"], videoPath, runFfmpeg, cancel);
        if (decoded is not null) return (Path.GetFileName(decoded), "");
        return ("", $"{videoPath} 的封面流 v:{stream.IndexInType} 抽取失败, 本次 sidecar 不含封面(写回仍会原样保住它)");
    }

    /// <summary>
    /// 抽一条内嵌字幕为 srt。mov_text 不能 -c copy 进 srt(muxer 会拒收), 所以一律解码重写成 subrip。
    /// </summary>
    internal static (string FileName, string Warning) ExtractSubtitle(string videoPath, MediaProbe.StreamTag stream,
        int ordinal, string targetDirectory, Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg = null,
        CancellationToken cancel = default)
    {
        var fileName = $"sub-{ordinal}.srt";
        var written = Run(targetDirectory, fileName,
            ["-map", $"0:s:{stream.IndexInType}", "-c:s", "subrip"], videoPath, runFfmpeg, cancel);
        if (written is not null) return (fileName, "");
        var codec = stream.CodecName.Length > 0 ? stream.CodecName : "未知编码";
        return ("", $"{videoPath} 的字幕轨 s:{stream.IndexInType}({codec})转 srt 失败");
    }

    /// <summary>附属临时目录: 抽流先写进这里, 全部成功后整目录改名替换, 避免中途崩掉把旧 sidecar 指空。</summary>
    internal static string AssetStagingFor(string assetDir) =>
        assetDir + AssetStagingSuffix + Guid.NewGuid().ToString("N");

    /// <summary>
    /// 清掉上次被硬杀留下的附属临时目录。只删严格匹配 &lt;名&gt;.meta.tmp-&lt;32 位十六进制&gt; 且一分钟
    /// 没动过的, 正在被另一个 worker 使用的绝不出手; 删不掉就留着, 清扫是附加价值。
    /// </summary>
    internal static int SweepStaleAssetDirs(string root)
    {
        var removed = 0;
        try
        {
            foreach (var candidate in Directory.EnumerateDirectories(root,
                         "*" + MetadataSidecarIO.AssetDirSuffix + AssetStagingSuffix + "*",
                         SearchOption.AllDirectories))
            {
                try
                {
                    if (!IsStagedAssetShape(Path.GetFileName(candidate))) continue;
                    if (DateTimeOffset.Now - Directory.GetLastWriteTimeUtc(candidate).ToUniversalTime()
                        < TimeSpan.FromMinutes(1)) continue;
                    Directory.Delete(candidate, true);
                    removed++;
                }
                catch (Exception)
                {
                    // 占用/权限删不掉就留着, 与 MediaOutput 的清扫纪律一致
                }
            }
        }
        catch (Exception)
        {
            // 根目录不可枚举(权限)不是故障: 本次不清扫而已
        }
        return removed;
    }

    /// <summary>暂存的附属目录名形状: &lt;任意主干&gt;.meta.tmp-&lt;32 位十六进制&gt;。</summary>
    internal static bool IsStagedAssetShape(string directoryName)
    {
        var marker = MetadataSidecarIO.AssetDirSuffix + AssetStagingSuffix;
        var at = directoryName.LastIndexOf(marker, StringComparison.Ordinal);
        if (at <= 0) return false;
        var guid = directoryName[(at + marker.Length)..];
        return guid.Length == 32 && guid.All(Uri.IsHexDigit);
    }

    /// <summary>
    /// 跑一条抽取命令并确认产物非空; 没写成返回 null。返回绝对路径, 调用方不必自己拼目录。
    /// </summary>
    private static string? Run(string targetDirectory, string fileName, string[] selectors, string videoPath,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg, CancellationToken cancel)
    {
        var target = Path.Combine(targetDirectory, fileName);
        List<string> args = [.. BBDownTMuxer.FfmpegLogArgs(), "-y", "-i", videoPath];
        args.AddRange(selectors);
        args.AddRange(["--", target]);
        LogDebug("ffmpeg命令: {0}", BBDownTMuxer.FormatCommandForLog(args));
        try
        {
            var code = runFfmpeg is null
                ? BBDownTMuxer.RunExe(BBDownTMuxer.FFMPEG, args, false, cancel)
                : runFfmpeg(args, cancel);
            if (code != 0 || !File.Exists(target) || new FileInfo(target).Length == 0)
            {
                if (File.Exists(target))
                {
                    try { File.Delete(target); } catch (Exception) { /* 半截文件留着也由清扫兜底 */ }
                }
                return null;
            }
            return target;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // ffmpeg 自身起不来(不在 PATH/权限)与抽取失败同等处理: 这一项不导出, 别的一照常
            LogDebug($"抽取 {fileName} 时 ffmpeg 异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>把 ffprobe 报的时间戳(可能带偏移, 也可能不带)解析成 UTC 秒。</summary>
    internal static long? ParseCreationTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return null;
        return parsed.ToUnixTimeSeconds();
    }
}
