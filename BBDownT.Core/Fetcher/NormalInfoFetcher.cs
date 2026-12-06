using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.Core.Util.HTTPUtil;

namespace BBDownT.Core.Fetcher;

public partial class NormalInfoFetcher : IFetcher
{
    public Task<VInfo> FetchAsync(string id) => FetchAsync(id, url => GetWebSourceAsync(url));

    internal static async Task<VInfo> FetchAsync(string id, Func<string, Task<string>> fetch)
    {
        string api = $"https://api.bilibili.com/x/web-interface/view?aid={id}";
        string json = await fetch(api);
        using var infoJson = JsonDocument.Parse(json);
        var root = infoJson.RootElement;
        BilibiliApiException.ThrowIfError(root, "稿件信息获取失败", api);
        if (!root.TryGetProperty("data", out var data) || data.ValueKind == JsonValueKind.Null)
        {
            throw new BilibiliApiException("稿件信息获取失败", 0, "响应缺少 data", api);
        }
        string title = data.GetProperty("title").ToString();
        string desc = data.GetProperty("desc").ToString();
        string pic = data.GetProperty("pic").ToString();
        var owner = data.GetProperty("owner");
        string ownerMid = owner.GetProperty("mid").ToString();
        string ownerName = owner.GetProperty("name").ToString();
        long pubTime = data.GetProperty("pubdate").GetInt64();
        bool bangumi = false;
        var bvid = data.GetProperty("bvid").ToString();
        var cid = data.GetProperty("cid").GetInt64();

        // 互动视频 1:是 0:否
        var isSteinGate = data.GetProperty("rights").GetProperty("is_stein_gate").GetInt16();

        // 分p信息
        List<Page> pagesInfo = new();
        var pages = data.GetProperty("pages").EnumerateArray().ToList();
        foreach (var page in pages)
        {
            Page p = new(page.GetProperty("page").GetInt32(),
                id,
                page.GetProperty("cid").ToString(),
                "", //epid
                page.GetProperty("part").ToString().Trim(),
                page.GetProperty("duration").GetInt32(),
                page.GetProperty("dimension").GetProperty("width").ToString() + "x" + page.GetProperty("dimension").GetProperty("height").ToString(),
                pubTime, //分p视频没有发布时间
                "",
                "",
                ownerName,
                ownerMid
            );
            pagesInfo.Add(p);
        }

        if (isSteinGate == 1) // 互动视频获取分P信息
        {
            var playerSoApi = $"https://api.bilibili.com/x/player.so?bvid={bvid}&id=cid:{cid}";
            var playerSoText = await GetWebSourceAsync(playerSoApi);
            var playerSoXml = new XmlDocument();
            playerSoXml.LoadXml($"<root>{playerSoText}</root>");
                
            var interactionNode = playerSoXml.SelectSingleNode("//interaction");

            if (interactionNode is { InnerText.Length: > 0 })
            {
                using var interactionJson = JsonDocument.Parse(interactionNode.InnerText);
                var graphVersion = interactionJson.RootElement
                    .GetProperty("graph_version").GetInt64();
                var edgeInfoApi = $"https://api.bilibili.com/x/stein/edgeinfo_v2?graph_version={graphVersion}&bvid={bvid}";
                var edgeInfoJson = await GetWebSourceAsync(edgeInfoApi);
                using var edgeDocument = JsonDocument.Parse(edgeInfoJson);
                var edgeInfoData = edgeDocument.RootElement.GetProperty("data");
                var questions = edgeInfoData.GetProperty("edges").GetProperty("questions").EnumerateArray()
                    .ToList();
                var index = 2; // 互动视频分P索引从2开始
                foreach (var question in questions)
                {
                    var choices = question.GetProperty("choices").EnumerateArray().ToList();
                    foreach (var page in choices)
                    {
                        Page p = new(index++,
                            id,
                            page.GetProperty("cid").ToString(),
                            "", //epid
                            page.GetProperty("option").ToString().Trim(),
                            0,
                            "",
                            pubTime, //分p视频没有发布时间
                            "",
                            "",
                            ownerName,
                            ownerMid
                        );
                        pagesInfo.Add(p);
                    }
                }
            }
            else
            {
                throw new Exception("互动视频获取分P信息失败");
            }
        }

        try
        {
            if (data.GetProperty("redirect_url").ToString().Contains("bangumi"))
            {
                bangumi = true;
                string epId = EpIdRegex().Match(data.GetProperty("redirect_url").ToString()).Groups[1].Value;
                //番剧内容通常不会有分P，如果有分P则不需要epId参数
                if (pages.Count == 1)
                {
                    pagesInfo.ForEach(p => p.epid = epId);
                }
            }
        }
        catch { }

        var (ugcSeasonId, ugcSeasonTitle, ugcSections) = ReadUgcSeason(data);

        var info = new VInfo
        {
            Title = title.Trim(),
            Desc = desc.Trim(),
            Pic = pic,
            PubTime = pubTime,
            PagesInfo = pagesInfo,
            IsBangumi = bangumi,
            IsSteinGate = isSteinGate == 1,
            UgcSeasonId = ugcSeasonId,
            UgcSeasonTitle = ugcSeasonTitle,
            UgcSections = ugcSections
        };

        return info;
    }

    /// <summary>
    /// 读普通投稿所属的 UGC 合集。view 接口的 ugc_season.sections 会一次给出全部分区与视频,
    /// 足够替代额外的合集列表请求; 字段缺失时按"不属于合集"处理。
    /// </summary>
    internal static (long Id, string? Title, IReadOnlyList<UgcSectionRef> Sections) ReadUgcSeason(JsonElement data)
    {
        if (!data.TryGetProperty("ugc_season", out var season) || season.ValueKind != JsonValueKind.Object)
            return (0, null, []);

        var id = season.TryGetProperty("id", out var idNode) && idNode.ValueKind == JsonValueKind.Number
            && idNode.TryGetInt64(out var parsedId) ? parsedId : 0;
        var title = season.TryGetProperty("title", out var titleNode) && titleNode.ValueKind == JsonValueKind.String
            ? titleNode.GetString()?.Trim() : null;

        var sections = new List<UgcSectionRef>();
        if (season.TryGetProperty("sections", out var sectionArray) && sectionArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var section in sectionArray.EnumerateArray())
            {
                if (section.ValueKind != JsonValueKind.Object) continue;
                var sectionId = section.TryGetProperty("id", out var sid) && sid.ValueKind == JsonValueKind.Number
                    && sid.TryGetInt64(out var parsedSid) ? parsedSid : 0;
                var sectionTitle = section.TryGetProperty("title", out var st) && st.ValueKind == JsonValueKind.String
                    ? st.GetString()?.Trim() ?? "" : "";

                var episodes = new List<UgcEpisodeRef>();
                if (section.TryGetProperty("episodes", out var episodeArray) && episodeArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var episode in episodeArray.EnumerateArray())
                    {
                        if (episode.ValueKind != JsonValueKind.Object) continue;
                        var bvid = episode.TryGetProperty("bvid", out var bv) && bv.ValueKind == JsonValueKind.String
                            ? bv.GetString()?.Trim() ?? "" : "";
                        if (bvid.Length == 0) continue;
                        var aid = episode.TryGetProperty("aid", out var aidNode) && aidNode.ValueKind == JsonValueKind.Number
                            && aidNode.TryGetInt64(out var parsedAid) ? parsedAid : 0;
                        var episodeTitle = episode.TryGetProperty("title", out var et) && et.ValueKind == JsonValueKind.String
                            ? et.GetString()?.Trim() ?? "" : "";
                        var pageCount = episode.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array
                            ? pages.GetArrayLength() : 1;
                        episodes.Add(new UgcEpisodeRef(bvid, aid, episodeTitle.Length == 0 ? bvid : episodeTitle, Math.Max(1, pageCount)));
                    }
                }

                sections.Add(new UgcSectionRef(sectionId, sectionTitle, episodes));
            }
        }

        return (id, title, sections);
    }

    [GeneratedRegex("ep(\\d+)")]
    private static partial Regex EpIdRegex();
}
