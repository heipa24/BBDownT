using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BBDownT.Core.Entity;

namespace BBDownT;

/// <summary>
/// 系列目录的 bbdownt.json。
///
/// 与季目录那份完全分开: 这里写 kind="series"、系列身份和季清单, 只负责"这个系列下有哪些季、
/// 各是什么状态、实际落在了哪个目录"; 季自己的来源/分P/媒体信息仍由季目录的 bbdownt.json 记录。
/// 读-改-写按 seasonId 合并, 本次没涉及的季与未知键原样保留。
/// </summary>
internal static class SeriesMetadata
{
    internal const string KindValue = "series";
    internal const string StateSkipped = "skipped";
    internal const string StateDone = "done";
    internal const string StateFailed = "failed";

    private static readonly object WriteLock = new();

    /// <summary>
    /// 建立/刷新系列清单: 写入全部季(不只是本次要下的), 新季默认 skipped。
    /// titles 只含本次已经查过的季, 没查到的留空, 不为此额外发请求。
    /// source 为 "ugc" 时表示这是普通投稿合集的分区清单(PGC 留空)。
    /// </summary>
    internal static void Initialize(string dir, long seriesId, string seriesTitle, string sourceUrl,
        IReadOnlyList<PgcSeasonRef> seasons, IReadOnlyDictionary<long, string> titles, string? source = null)
    {
        lock (WriteLock)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, BbdowntMetadataReader.FileName);
            var root = ReadRoot(path);

            root["version"] = 2;
            root["kind"] = KindValue;
            if (!string.IsNullOrWhiteSpace(source)) root["source"] = source;
            if (seriesId > 0) root["seriesId"] = seriesId;
            root["seriesTitle"] = seriesTitle;
            root["sourceUrl"] = sourceUrl;
            root["updatedAt"] = Now();

            var array = root["seasons"] as JsonArray;
            if (array is null)
            {
                array = new JsonArray();
                root["seasons"] = array;
            }

            var byId = new Dictionary<long, JsonObject>();
            foreach (var entry in array.OfType<JsonObject>())
            {
                if (entry["seasonId"] is JsonValue value && value.TryGetValue<long>(out var id))
                    byId[id] = entry;
            }

            foreach (var season in seasons)
            {
                if (!byId.TryGetValue(season.SeasonId, out var entry))
                {
                    entry = new JsonObject
                    {
                        ["seasonId"] = season.SeasonId,
                        ["state"] = StateSkipped
                    };
                    array.Add(entry);
                    byId[season.SeasonId] = entry;
                }
                entry["menuTitle"] = season.MenuTitle;
                if (titles.TryGetValue(season.SeasonId, out var title) && !string.IsNullOrWhiteSpace(title))
                    entry["title"] = title;
            }

            Write(path, root);
        }
    }

    /// <summary>
    /// 更新单季状态。actualDir 是落盘后的真实目录名: 同名分流可能把季目录改成 "原名1"。
    /// </summary>
    internal static void UpdateSeason(string dir, long seasonId, string state, string? actualDir, string? title = null, int videoCount = 0)
    {
        lock (WriteLock)
        {
            var path = Path.Combine(dir, BbdowntMetadataReader.FileName);
            if (!File.Exists(path)) return;

            var root = ReadRoot(path);
            var array = root["seasons"] as JsonArray;
            if (array is null)
            {
                array = new JsonArray();
                root["seasons"] = array;
            }

            var entry = array.OfType<JsonObject>().FirstOrDefault(node =>
                node["seasonId"] is JsonValue value && value.TryGetValue<long>(out var id) && id == seasonId);
            if (entry is null)
            {
                entry = new JsonObject { ["seasonId"] = seasonId };
                array.Add(entry);
            }

            entry["state"] = state;
            if (!string.IsNullOrWhiteSpace(title)) entry["title"] = title;
            if (!string.IsNullOrWhiteSpace(actualDir)) entry["dir"] = actualDir;
            if (videoCount > 0) entry["videoCount"] = videoCount;
            entry["updatedAt"] = Now();
            root["updatedAt"] = Now();
            Write(path, root);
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

    private static string Now() => DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
}
