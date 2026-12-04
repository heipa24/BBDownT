using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace BBDownT;

/// <summary>
/// bbdownt.json 里单个分P的记载。
/// </summary>
internal sealed record BbdowntPage(int Page, string? File, bool HasDanmakuArtifact);

/// <summary>
/// bbdownt.json 里的一个来源。分区清单(kind="partition")用 sources[] 记录分区内的每个视频,
/// 每个来源有自己的 url/标题/分P。
/// </summary>
internal sealed record BbdowntSource(string Bvid, string Url, string Title, IReadOnlyList<BbdowntPage> Pages,
    int GlobalIndex = 0, int LocalIndex = 0);

/// <summary>
/// 系列清单(kind="series")里的一个季。dir/title 可能缺失(未下载过的季只有菜单短名)。
/// </summary>
internal sealed record BbdowntSeason(long SeasonId, string? MenuTitle, string? Title, string? Dir, string? State);

/// <summary>
/// 一个输出目录的 bbdownt.json 快照。
/// SeasonId/ShowSeasonType 是后续版本才写入的: 旧文件没有这两个键时都是 0, 调用方应回退到反查接口。
/// </summary>
internal sealed record BbdowntMetadata(
    string Dir,
    string Url,
    string? SelectPage,
    string? DanmakuFormats,
    IReadOnlyList<BbdowntPage> Pages,
    long SeasonId = 0,
    int ShowSeasonType = 0,
    string? Kind = null,
    long SeriesId = 0,
    string? SeriesTitle = null,
    string? Source = null,
    long SectionId = 0,
    string? Title = null,
    IReadOnlyList<BbdowntSource>? Sources = null,
    int GlobalIndex = 0,
    int LocalIndex = 0,
    string? SourceUrl = null,
    IReadOnlyList<BbdowntSeason>? Seasons = null);

/// <summary>
/// 读取 bbdownt.json。与写出端(Program.WriteBbdowntMetadata)一样走 JsonNode DOM, 不引入序列化上下文。
/// 任何读取失败都只当作"这个目录没有元数据"处理, 绝不让扫描中断。
/// </summary>
internal static class BbdowntMetadataReader
{
    internal const string FileName = "bbdownt.json";

    internal static BbdowntMetadata? TryRead(string dir)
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
            IReadOnlyList<BbdowntSource>? sources = null;
            if (isPartition)
            {
                sources = ReadSources(root["sources"] as JsonArray);
                if (url is null && sources.Count > 0) url = sources[0].Url;
            }
            if (url is null && !isSeries && !isPartition)
                return null;

            return new BbdowntMetadata(dir, url ?? "", ReadString(root, "selectPage"), ReadString(root, "danmakuFormats"), pages,
                ReadLong(root, "seasonId"), ReadInt(root, "showSeasonType"), kind,
                ReadLong(root, "seriesId"), ReadString(root, "seriesTitle"),
                ReadString(root, "source"), ReadLong(root, "sectionId"), ReadString(root, "title"), sources,
                0, 0, ReadString(root, "sourceUrl"), ReadSeasons(root["seasons"] as JsonArray));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<BbdowntPage> ReadPages(JsonArray? array)
    {
        var pages = new List<BbdowntPage>();
        if (array is null) return pages;
        var seen = new HashSet<int>();
        foreach (var node in array)
        {
            if (node is not JsonObject pageObj) continue;
            if (pageObj["page"] is not JsonValue pageValue || !pageValue.TryGetValue<int>(out var page)) continue;
            if (!seen.Add(page)) continue;
            pages.Add(new BbdowntPage(
                page,
                ReadString(pageObj, "file"),
                ReadString(pageObj, "xml") is not null || ReadString(pageObj, "ass") is not null
                || ReadString(pageObj, "proto") is not null));
        }
        return pages;
    }

    private static IReadOnlyList<BbdowntSource> ReadSources(JsonArray? array)
    {
        var sources = new List<BbdowntSource>();
        if (array is null) return sources;
        foreach (var node in array)
        {
            if (node is not JsonObject source) continue;
            var bvid = ReadString(source, "bvid") ?? "";
            var url = ReadString(source, "url") ?? "";
            if (bvid.Length == 0 && url.Length == 0) continue;
            sources.Add(new BbdowntSource(bvid, url, ReadString(source, "title") ?? "", ReadPages(source["pages"] as JsonArray),
                ReadInt(source, "globalIndex"), ReadInt(source, "localIndex")));
        }
        return sources;
    }

    private static IReadOnlyList<BbdowntSeason> ReadSeasons(JsonArray? array)
    {
        var seasons = new List<BbdowntSeason>();
        if (array is null) return seasons;
        foreach (var node in array)
        {
            if (node is not JsonObject season) continue;
            var seasonId = ReadLong(season, "seasonId");
            if (seasonId <= 0) continue;
            seasons.Add(new BbdowntSeason(seasonId, ReadString(season, "menuTitle"), ReadString(season, "title"),
                ReadString(season, "dir"), ReadString(season, "state")));
        }
        return seasons;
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
