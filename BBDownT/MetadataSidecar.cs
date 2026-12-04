using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT;

/// <summary>
/// sidecar 里一条字幕的附属文件名与语言代码(文件名按序号命名, lan 单独存, 顺序即 ffmpeg 字幕流顺序)。
/// </summary>
internal sealed record SidecarSubtitle(string FileName, string Lan);

/// <summary>
/// 一个视频的外挂元数据(sidecar)。写回所需的全部入参都在这里, 因此 --apply-metadata 不调任何接口,
/// 也不必像 --metadata-only 那样先读回原文件标签——那些标签在导出时就已落盘。
/// 写回阶段仍会对目标做一次只读头部的 ffprobe: 那是 <see cref="MetadataFingerprint"/> 在用,
/// 为的是"已经是对的就不必重写", 省下的远多于花掉的。
/// 路径一律绝对, 由 sidecar 所在目录推出, 所以写回阶段与进程工作目录无关, 可以并发。
/// </summary>
internal sealed record MetadataSidecar
{
    internal string SidecarPath { get; init; } = "";
    internal string VideoPath { get; init; } = "";
    internal string AssetDir { get; init; } = "";
    internal string VideoFileName { get; init; } = "";
    /// <summary>导出时成片的大小, 写回前用它判断文件是否在导出后被换过。</summary>
    internal long VideoSizeBytes { get; init; }
    internal DateTimeOffset UpdatedAt { get; init; }
    internal string SourceUrl { get; init; } = "";
    internal int Page { get; init; }
    internal double DurationSeconds { get; init; }
    internal string Title { get; init; } = "";
    internal string EpisodeTitle { get; init; } = "";
    internal string Artist { get; init; } = "";
    internal string Description { get; init; } = "";
    internal string Language { get; init; } = "";
    internal long PubTime { get; init; }
    internal bool SimplyMux { get; init; }
    internal string CoverFileName { get; init; } = "";
    internal string CoverUrl { get; init; } = "";
    internal IReadOnlyList<SidecarSubtitle> Subtitles { get; init; } = [];
    internal IReadOnlyList<ViewPoint> Chapters { get; init; } = [];
    internal IReadOnlyList<MediaProbe.Tag> FormatTags { get; init; } = [];
    internal IReadOnlyList<MediaProbe.StreamTag> Streams { get; init; } = [];

    /// <summary>
    /// 原文件没有视频流时按纯音频写回, 对应混流侧 audioOnly 决定 -map/-disposition 的那些分支。
    /// </summary>
    internal bool HasVideoStream => Streams.Any(stream =>
        string.Equals(stream.CodecType, "video", StringComparison.OrdinalIgnoreCase));

    internal string CoverPath => string.IsNullOrEmpty(CoverFileName) ? "" : Path.Combine(AssetDir, CoverFileName);

    /// <summary>
    /// 字幕实体的 url 在写回阶段没有用处, BBDownTMuxer.UpdateMetadata 只读 path 与 lan。
    /// </summary>
    internal List<Subtitle> BuildSubtitles() => Subtitles
        .Select(subtitle => new Subtitle
        {
            lan = subtitle.Lan,
            url = "",
            path = Path.Combine(AssetDir, subtitle.FileName)
        })
        .ToList();

    /// <summary>
    /// 重建成刷新需要的"原文件标签"。章节一律为空: 导出时已把接口章节与文件里既有章节算成最终值存进 Chapters。
    /// </summary>
    internal MediaProbe.FileTags BuildPreserved() => new(
        DurationSeconds, FormatTags.ToList(), Streams.ToList(), []);

    /// <summary>
    /// 写回一次封装所需的全部入参。<see cref="Program.ApplyMetadataFromSidecar"/> 与实际封装、
    /// <see cref="MetadataFingerprint"/> 的期望值都从这份计划来, 因此"以为已一致"和"真正写什么"不可能脱钩。
    /// 封面/字幕是否可用在此刻按磁盘现状判定, 和 BBDownTMuxer.UpdateMetadata 看到的是同一份文件状态。
    /// </summary>
    internal MuxPlan BuildMuxPlan()
    {
        var coverPath = CoverPath;
        var hasCover = coverPath.Length > 0 && File.Exists(coverPath);
        return new MuxPlan(
            Description, Title, Artist, EpisodeTitle, Language, PubTime, SimplyMux,
            // 文件里没有视频流时按纯音频处理: -map 0:v 与 attached_pic 的编号分支才不同
            !HasVideoStream, hasCover, hasCover ? coverPath : "",
            BBDownMuxMetadata.UsableSubtitles(BuildSubtitles()), Chapters, BuildPreserved());
    }
}

/// <summary>
/// sidecar 的落盘位置与读写。与 BbdowntMetadataReader 一样走 JsonNode DOM, 不引入序列化上下文;
/// 任何读取失败都只当作"这个文件没有可用的外挂元数据", 绝不让并发写回的一路 worker 崩掉整个批次。
/// </summary>
internal static class MetadataSidecarIO
{
    internal const string SidecarSuffix = ".meta.json";
    internal const string AssetDirSuffix = ".meta";
    internal const string SearchPattern = "*" + SidecarSuffix;
    internal const int Version = 1;
    private const string KindValue = "bbdownt-metadata";
    private const string JsonSuffix = ".json";

    /// <summary>&lt;视频名&gt;.mp4 -> &lt;视频名&gt;.meta.json</summary>
    internal static string SidecarPathFor(string videoPath) => Path.ChangeExtension(videoPath, SidecarSuffix);

    /// <summary>&lt;视频名&gt;.mp4 -> &lt;视频名&gt;.meta (附属目录, 放封面/字幕)</summary>
    internal static string AssetDirFor(string videoPath) => Path.ChangeExtension(videoPath, AssetDirSuffix);

    /// <summary>
    /// 递归列出目录下全部 sidecar。MediaOutput 的暂存名形如 .&lt;名&gt;.&lt;guid&gt;.partial.json, 不匹配该模式。
    /// </summary>
    internal static IReadOnlyList<string> Enumerate(string rootDir) => Directory
        .EnumerateFiles(rootDir, SearchPattern, SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToList();

    internal static MetadataSidecar? Read(string sidecarPath)
    {
        try
        {
            var path = Path.GetFullPath(sidecarPath);
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return null;
            if (ReadInt(root, "version") != Version) return null;
            if (root["media"] is not JsonObject media) return null;
            var videoFileName = ReadString(media, "file");
            if (string.IsNullOrEmpty(videoFileName)) return null;

            var directory = Path.GetDirectoryName(path)!;
            // 附属目录名由 sidecar 名去掉 .json 即得(<视频名>.meta), 不依赖 media.file 是否可信
            var assetDir = path[..^JsonSuffix.Length];
            var tags = root["tags"] as JsonObject;
            var cover = root["cover"] as JsonObject;

            var subtitles = new List<SidecarSubtitle>();
            if (root["subtitles"] is JsonArray subtitleArray)
            {
                foreach (var node in subtitleArray)
                {
                    if (node is not JsonObject item) continue;
                    var file = ReadString(item, "file");
                    if (string.IsNullOrEmpty(file)) continue;
                    subtitles.Add(new SidecarSubtitle(file, ReadString(item, "lan") ?? ""));
                }
            }

            var chapters = new List<ViewPoint>();
            if (root["chapters"] is JsonArray chapterArray)
            {
                foreach (var node in chapterArray)
                {
                    if (node is not JsonObject item) continue;
                    chapters.Add(new ViewPoint
                    {
                        title = ReadString(item, "title") ?? "",
                        start = ReadInt(item, "start") ?? 0,
                        end = ReadInt(item, "end") ?? 0
                    });
                }
            }

            var formatTags = ReadTags(root["original"] as JsonObject, "formatTags");
            var streams = new List<MediaProbe.StreamTag>();
            if (root["original"]?["streams"] is JsonArray streamArray)
            {
                foreach (var node in streamArray)
                {
                    if (node is not JsonObject item) continue;
                    streams.Add(new MediaProbe.StreamTag(
                        ReadString(item, "codecType") ?? "",
                        ReadInt(item, "indexInType") ?? 0,
                        ReadTags(item, "tags")));
                }
            }

            return new MetadataSidecar
            {
                SidecarPath = path,
                VideoPath = Path.GetFullPath(Path.Combine(directory, videoFileName)),
                AssetDir = assetDir,
                VideoFileName = videoFileName,
                VideoSizeBytes = ReadLong(media, "sizeBytes") ?? 0,
                UpdatedAt = ReadTimestamp(root, "updatedAt"),
                SourceUrl = ReadString(root, "sourceUrl") ?? "",
                Page = ReadInt(root, "page") ?? 0,
                DurationSeconds = ReadDouble(media, "durationSeconds") ?? 0,
                Title = ReadString(tags, "title") ?? "",
                EpisodeTitle = ReadString(tags, "episodeTitle") ?? "",
                Artist = ReadString(tags, "artist") ?? "",
                Description = ReadString(tags, "description") ?? "",
                Language = ReadString(tags, "language") ?? "",
                PubTime = ReadLong(tags, "creationTime") ?? 0,
                SimplyMux = tags?["simplyMux"] is JsonValue flag && flag.TryGetValue<bool>(out var simplyMux) && simplyMux,
                CoverFileName = ReadString(cover, "file") ?? "",
                CoverUrl = ReadString(cover, "url") ?? "",
                Subtitles = subtitles,
                Chapters = chapters,
                FormatTags = formatTags,
                Streams = streams
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 原子写出 sidecar。附属目录由导出侧先清空重建, 这里只负责 JSON 本身。
    /// </summary>
    internal static void Write(MetadataSidecar sidecar)
    {
        var root = new JsonObject
        {
            ["version"] = Version,
            ["kind"] = KindValue,
            ["updatedAt"] = sidecar.UpdatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrEmpty(sidecar.SourceUrl)) root["sourceUrl"] = sidecar.SourceUrl;
        if (sidecar.Page != 0) root["page"] = sidecar.Page;

        root["media"] = new JsonObject
        {
            ["file"] = sidecar.VideoFileName,
            ["sizeBytes"] = sidecar.VideoSizeBytes,
            ["durationSeconds"] = sidecar.DurationSeconds
        };

        root["tags"] = new JsonObject
        {
            ["title"] = sidecar.Title,
            ["episodeTitle"] = sidecar.EpisodeTitle,
            ["artist"] = sidecar.Artist,
            ["comment"] = sidecar.Description,
            ["description"] = sidecar.Description,
            ["language"] = sidecar.Language,
            ["simplyMux"] = sidecar.SimplyMux
        };
        if (sidecar.PubTime != 0) root["tags"]!["creationTime"] = sidecar.PubTime;

        if (!string.IsNullOrEmpty(sidecar.CoverFileName))
        {
            root["cover"] = new JsonObject { ["file"] = sidecar.CoverFileName };
            if (!string.IsNullOrEmpty(sidecar.CoverUrl)) root["cover"]!["url"] = sidecar.CoverUrl;
        }

        if (sidecar.Subtitles.Count > 0)
        {
            var array = new JsonArray();
            foreach (var subtitle in sidecar.Subtitles)
            {
                array.Add((JsonNode)new JsonObject { ["file"] = subtitle.FileName, ["lan"] = subtitle.Lan });
            }
            root["subtitles"] = array;
        }

        if (sidecar.Chapters.Count > 0)
        {
            var array = new JsonArray();
            foreach (var chapter in sidecar.Chapters)
            {
                array.Add((JsonNode)new JsonObject
                {
                    ["title"] = chapter.title, ["start"] = chapter.start, ["end"] = chapter.end
                });
            }
            root["chapters"] = array;
        }

        root["original"] = new JsonObject
        {
            ["formatTags"] = TagsToArray(sidecar.FormatTags),
            ["streams"] = StreamArray(sidecar.Streams)
        };

        var json = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        MediaOutput.Write(sidecar.SidecarPath, staged =>
        {
            File.WriteAllText(staged, json);
            return 0;
        });
    }

    private static JsonArray TagsToArray(IReadOnlyList<MediaProbe.Tag> tags)
    {
        var array = new JsonArray();
        foreach (var tag in tags)
        {
            array.Add((JsonNode)new JsonObject { ["key"] = tag.Key, ["value"] = tag.Value });
        }
        return array;
    }

    private static JsonArray StreamArray(IReadOnlyList<MediaProbe.StreamTag> streams)
    {
        var array = new JsonArray();
        foreach (var stream in streams)
        {
            array.Add((JsonNode)new JsonObject
            {
                ["codecType"] = stream.CodecType,
                ["indexInType"] = stream.IndexInType,
                ["tags"] = TagsToArray(stream.Tags)
            });
        }
        return array;
    }

    private static List<MediaProbe.Tag> ReadTags(JsonObject? owner, string key)
    {
        var tags = new List<MediaProbe.Tag>();
        if (owner?[key] is not JsonArray array) return tags;
        foreach (var node in array)
        {
            if (node is not JsonObject item) continue;
            var name = ReadString(item, "key");
            if (string.IsNullOrEmpty(name)) continue;
            tags.Add(new MediaProbe.Tag(name, ReadString(item, "value") ?? ""));
        }
        return tags;
    }

    private static string? ReadString(JsonObject? obj, string key) =>
        obj is not null && obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static int? ReadInt(JsonObject? obj, string key) =>
        obj is not null && obj[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static long? ReadLong(JsonObject? obj, string key) =>
        obj is not null && obj[key] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static double? ReadDouble(JsonObject? obj, string key) =>
        obj is not null && obj[key] is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;

    private static DateTimeOffset ReadTimestamp(JsonObject? obj, string key)
    {
        var text = ReadString(obj, key);
        if (text is not null
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            return parsed;
        }
        return DateTimeOffset.MinValue;
    }
}
