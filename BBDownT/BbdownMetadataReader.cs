using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace BBDownT;

/// <summary>
/// bbdown.json 里单个分P的记载。
/// </summary>
internal sealed record BbdownPage(int Page, string? File, bool HasDanmakuArtifact);

/// <summary>
/// bbdown.json 里的一个来源。分区清单(kind="partition")用 sources[] 记录分区内的每个视频,
/// 每个来源有自己的 url/标题/分P。
/// </summary>
internal sealed record BbdownSource(string Bvid, string Url, string Title, IReadOnlyList<BbdownPage> Pages,
    int GlobalIndex = 0, int LocalIndex = 0);

/// <summary>
/// 一个输出目录的 bbdown.json 快照。
/// SeasonId/ShowSeasonType 是后续版本才写入的: 旧文件没有这两个键时都是 0, 调用方应回退到反查接口。
/// </summary>
internal sealed record BbdownMetadata(
    string Dir,
    string Url,
    string? SelectPage,
    string? DanmakuFormats,
    IReadOnlyList<BbdownPage> Pages,
    long SeasonId = 0,
    int ShowSeasonType = 0,
    string? Kind = null,
    long SeriesId = 0,
    string? SeriesTitle = null,
    string? Source = null,
    long SectionId = 0,
    string? Title = null,
    IReadOnlyList<BbdownSource>? Sources = null,
    int GlobalIndex = 0,
    int LocalIndex = 0);

/// <summary>
/// 读取 bbdown.json。与写出端(Program.WriteBbdownMetadata)一样走 JsonNode DOM, 不引入序列化上下文。
/// 任何读取失败都只当作"这个目录没有元数据"处理, 绝不让扫描中断。
/// </summary>
internal static class BbdownMetadataReader
{
    internal const string FileName = "bbdown.json";

    internal static BbdownMetadata? TryRead(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return null;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return null;

            // 旧版可能只有 sourceId，也可能只有 url，两者任取其一即可复原来源。
            // 系列清单是唯一例外: 它没有单一来源, 靠 kind="series" 表明身份。
            var kind = ReadString(root, "kind");
            var isSeries = string.Equals(kind, SeriesMetadata.KindValue, StringComparison.OrdinalIgnoreCase);
            var isPartition = string.Equals(kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase);
            var url = ReadString(root, "url") ?? ReadString(root, "sourceId");

            var pages = ReadPages(root["pages"] as JsonArray);
            IReadOnlyList<BbdownSource>? sources = null;
            if (isPartition)
            {
                sources = ReadSources(root["sources"] as JsonArray);
                if (url is null && sources.Count > 0) url = sources[0].Url;
            }
            if (url is null && !isSeries && !isPartition)
                return null;

            return new BbdownMetadata(dir, url ?? "", ReadString(root, "selectPage"), ReadString(root, "danmakuFormats"), pages,
                ReadLong(root, "seasonId"), ReadInt(root, "showSeasonType"), kind,
                ReadLong(root, "seriesId"), ReadString(root, "seriesTitle"),
                ReadString(root, "source"), ReadLong(root, "sectionId"), ReadString(root, "title"), sources);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<BbdownPage> ReadPages(JsonArray? array)
    {
        var pages = new List<BbdownPage>();
        if (array is null) return pages;
        var seen = new HashSet<int>();
        foreach (var node in array)
        {
            if (node is not JsonObject pageObj) continue;
            if (pageObj["page"] is not JsonValue pageValue || !pageValue.TryGetValue<int>(out var page)) continue;
            if (!seen.Add(page)) continue;
            pages.Add(new BbdownPage(
                page,
                ReadString(pageObj, "file"),
                ReadString(pageObj, "xml") is not null || ReadString(pageObj, "ass") is not null
                || ReadString(pageObj, "proto") is not null));
        }
        return pages;
    }

    private static IReadOnlyList<BbdownSource> ReadSources(JsonArray? array)
    {
        var sources = new List<BbdownSource>();
        if (array is null) return sources;
        foreach (var node in array)
        {
            if (node is not JsonObject source) continue;
            var bvid = ReadString(source, "bvid") ?? "";
            var url = ReadString(source, "url") ?? "";
            if (bvid.Length == 0 && url.Length == 0) continue;
            sources.Add(new BbdownSource(bvid, url, ReadString(source, "title") ?? "", ReadPages(source["pages"] as JsonArray),
                ReadInt(source, "globalIndex"), ReadInt(source, "localIndex")));
        }
        return sources;
    }

    private static string? ReadString(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static long ReadLong(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    private static int ReadInt(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
}
