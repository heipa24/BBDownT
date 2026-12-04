using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT;

/// <summary>
/// 分区清单的写入上下文: 分区目录、分区身份、合集身份与本次输入的来源链接。
/// 与分区内的视频无关 —— 视频身份来自每个 Page 自己的 bvid/aid。
/// </summary>
internal sealed record PartitionContext(
    string Directory,
    long SectionId,
    string SectionTitle,
    long SeriesId,
    string SeriesTitle,
    string SourceUrl,
    int GlobalIndex = 0,
    int LocalIndex = 0);

/// <summary>
/// UGC 合集分区目录的 bbdownt.json。与普通目录那份分开:
/// 这里用 kind="partition" + sources[] 记录分区内每个视频的来源与分P,
/// 一个视频一条, 按 bvid 合并, 不认识的键原样保留。
/// </summary>
internal static class PartitionMetadata
{
    internal const string KindValue = "partition";

    private static readonly object WriteLock = new();

    internal static void Update(PartitionContext context, Page page, string videoTitle,
        IReadOnlyList<Program.BbdowntPageUpdate> updates, Program.BbdowntMarkers markers, Program.BbdowntPageDetails? details)
    {
        if (string.IsNullOrWhiteSpace(context.Directory)) return;
        lock (WriteLock)
        {
            try
            {
                Directory.CreateDirectory(context.Directory);
                var path = Path.Combine(context.Directory, BbdowntMetadataReader.FileName);
                var root = ReadRoot(path);

                root["version"] = 2;
                root["kind"] = KindValue;
                root["title"] = context.SectionTitle;
                root["sectionId"] = context.SectionId;
                if (context.SeriesId > 0) root["seriesId"] = context.SeriesId;
                root["seriesTitle"] = context.SeriesTitle;
                if (!string.IsNullOrWhiteSpace(context.SourceUrl)) root["sourceUrl"] = context.SourceUrl;
                root["updatedAt"] = Now();
                if (!string.IsNullOrWhiteSpace(markers.DanmakuFormats)) root["danmakuFormats"] = markers.DanmakuFormats;

                var sources = root["sources"] as JsonArray;
                if (sources is null)
                {
                    sources = new JsonArray();
                    root["sources"] = sources;
                }

                var bvid = page.bvid ?? "";
                JsonObject? source = null;
                foreach (var node in sources.OfType<JsonObject>())
                {
                    if (node["bvid"] is JsonValue value && value.TryGetValue<string>(out var existing)
                        && string.Equals(existing, bvid, StringComparison.OrdinalIgnoreCase))
                    {
                        source = node;
                        break;
                    }
                }
                if (source is null)
                {
                    source = new JsonObject { ["bvid"] = bvid };
                    sources.Add(source);
                }

                source["bvid"] = bvid;
                source["url"] = $"https://www.bilibili.com/video/{bvid}/";
                source["title"] = videoTitle;
                if (context.GlobalIndex > 0) source["globalIndex"] = context.GlobalIndex;
                if (context.LocalIndex > 0) source["localIndex"] = context.LocalIndex;
                if (!string.IsNullOrWhiteSpace(page.aid)) source["aid"] = page.aid;
                source["selectPage"] = string.IsNullOrWhiteSpace(markers.SelectPage) ? "ALL" : markers.SelectPage;
                if (!string.IsNullOrWhiteSpace(page.ownerName)) source["ownerName"] = page.ownerName;
                if (page.pubTime > 0) source["pubTime"] = page.pubTime;

                var pages = source["pages"] as JsonArray;
                if (pages is null)
                {
                    pages = new JsonArray();
                    source["pages"] = pages;
                }
                foreach (var update in updates)
                {
                    var replaced = -1;
                    for (var i = 0; i < pages.Count; i++)
                    {
                        if (pages[i] is JsonObject item && item["page"] is JsonValue pv && pv.TryGetValue<int>(out var cur)
                            && cur == update.Page)
                        {
                            replaced = i;
                            break;
                        }
                    }
                    var entry = replaced >= 0 && pages[replaced] is JsonObject old
                        ? (JsonObject)old.DeepClone()
                        : new JsonObject();
                    entry["page"] = update.Page;
                    SetIfHasText(entry, "file", update.File);
                    SetIfHasText(entry, "xml", update.Xml);
                    SetIfHasText(entry, "ass", update.Ass);
                    SetIfHasText(entry, "proto", update.Proto);
                    SetIfHasText(entry, "title", update.Title);
                    SetIfHasText(entry, "cid", update.Cid);
                    SetIfHasText(entry, "res", update.Res);
                    if (update.Dur is > 0) entry["dur"] = (JsonNode)JsonValue.Create(update.Dur.Value);
                    if (details?.Stream is { } stream)
                    {
                        SetIfHasText(entry, "quality", stream.Quality);
                        SetIfHasText(entry, "fps", stream.Fps);
                        SetIfHasText(entry, "codecs", stream.VideoCodecs);
                        SetIfHasText(entry, "audioCodecs", stream.AudioCodecs);
                    }
                    if (replaced >= 0) pages[replaced] = (JsonNode)entry; else pages.Add((JsonNode)entry);
                }
                var sorted = pages.OfType<JsonObject>()
                    .OrderBy(node => node["page"] is JsonValue pv2 && pv2.TryGetValue<int>(out var pn) ? pn : int.MaxValue)
                    .ToList();
                var newPages = new JsonArray();
                foreach (var item in sorted) newPages.Add((JsonNode)item.DeepClone());
                source["pages"] = newPages;

                Write(path, root);
            }
            catch
            {
                // 元数据写入失败不影响下载
            }
        }
    }

    private static JsonObject ReadRoot(string path)
    {
        if (!File.Exists(path)) return new JsonObject();
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        }
        catch (Exception)
        {
            return new JsonObject();
        }
    }

    private static void Write(string path, JsonObject root)
    {
        var json = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        MediaOutput.Write(path, staged =>
        {
            File.WriteAllText(staged, json);
            return 0;
        });
    }

    private static void SetIfHasText(JsonObject obj, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) obj[key] = value;
    }

    private static string Now() => DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
}
