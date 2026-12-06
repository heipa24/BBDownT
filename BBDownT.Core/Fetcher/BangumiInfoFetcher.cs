using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using System.Text.Json;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.Core.Util.HTTPUtil;

namespace BBDownT.Core.Fetcher;

public class BangumiInfoFetcher : IFetcher
{
    public Task<VInfo> FetchAsync(string id) => FetchAsync(id, url => GetWebSourceAsync(url));

    public Task<VInfo> FetchSeasonAsync(string id) => FetchSeasonAsync(id, url => GetWebSourceAsync(url));

    internal static Task<VInfo> FetchAsync(string id, Func<string, Task<string>> fetch)
        => FetchCore(id, fetch, seasonMode: false);

    internal static Task<VInfo> FetchSeasonAsync(string id, Func<string, Task<string>> fetch)
        => FetchCore(id, fetch, seasonMode: true);

    private static async Task<VInfo> FetchCore(string id, Func<string, Task<string>> fetch, bool seasonMode)
    {
        id = id[3..];
        string api = $"https://{Config.EPHOST}/pgc/view/web/season?ep_id={id}";
        string json = await fetch(api);
        using var infoJson = JsonDocument.Parse(json);
        var root = infoJson.RootElement;
        BilibiliApiException.ThrowIfError(root, "番剧信息获取失败", api);
        if (!root.TryGetProperty("result", out var result) || result.ValueKind == JsonValueKind.Null)
        {
            throw new BilibiliApiException("番剧信息获取失败", 0, "响应缺少 result", api);
        }
        string cover = result.GetProperty("cover").ToString();
        string title = result.GetProperty("title").ToString();
        string desc = result.GetProperty("evaluate").ToString();
        string pubTimeStr = result.GetProperty("publish").GetProperty("pub_time").ToString();
        long pubTime = string.IsNullOrEmpty(pubTimeStr) ? 0 : DateTimeOffset.ParseExact(pubTimeStr, "yyyy-MM-dd HH:mm:ss", null).ToUnixTimeSeconds();

        // 输出目录分流要用到类型: 页面展示类型(剧场版单片会被覆盖成电影)优先, 缺失才回退后台归属类型。
        int seasonType = TryGetInt(result, "season_type");
        int showSeasonType = TryGetInt(result, "show_season_type");
        if (showSeasonType == 0) showSeasonType = seasonType;
        long seriesId = 0;
        string? seriesTitle = null;
        if (result.TryGetProperty("series", out JsonElement seriesElement)
            && seriesElement.ValueKind == JsonValueKind.Object)
        {
            if (seriesElement.TryGetProperty("series_id", out JsonElement seriesIdElement)
                && seriesIdElement.ValueKind == JsonValueKind.Number
                && seriesIdElement.TryGetInt64(out long parsedSeriesId))
            {
                seriesId = parsedSeriesId;
            }
            seriesTitle = TryGetText(seriesElement, "series_title");
        }
        long seasonId = TryGetLong(result, "season_id");

        // 系列菜单的数据源: 只有菜单短名, 没有完整 title。系列模式按 season_id 再查 title。
        var seasons = new List<PgcSeasonRef>();
        var seenSeasonIds = new HashSet<long>();
        if (result.TryGetProperty("seasons", out JsonElement seasonsElement)
            && seasonsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var seasonItem in seasonsElement.EnumerateArray())
            {
                if (seasonItem.ValueKind != JsonValueKind.Object) continue;
                var itemSeasonId = TryGetLong(seasonItem, "season_id");
                if (itemSeasonId <= 0 || !seenSeasonIds.Add(itemSeasonId)) continue;
                var menuTitle = TryGetText(seasonItem, "season_title");
                seasons.Add(new PgcSeasonRef(
                    itemSeasonId,
                    menuTitle ?? itemSeasonId.ToString(),
                    TryGetInt(seasonItem, "season_type")));
            }
        }

        List<Page> pagesInfo;
        string index;
        if (seasonMode)
        {
            // 整季模式(md 链接): 正片 + 全部番外 section 一起解析, 各 section 分集的主标题
            // 带 [section名] 后缀, 下载时会落到独立的 标题[section名] 目录; 正片保持原标题。
            pagesInfo = [];
            index = "";
            if (result.TryGetProperty("episodes", out JsonElement mainEpisodes)
                && mainEpisodes.ValueKind == JsonValueKind.Array)
            {
                var (pages, selectedIndex) = BangumiPageMapper.Map(
                    mainEpisodes.EnumerateArray(), id, allowMissingPublicationTime: false,
                    startIndex: pagesInfo.Count + 1);
                pagesInfo.AddRange(pages);
                if (selectedIndex != "") index = selectedIndex;
            }
            if (result.TryGetProperty("section", out JsonElement sections))
            {
                foreach (var section in sections.EnumerateArray())
                {
                    if (!section.TryGetProperty("episodes", out JsonElement sectionEpisodes)
                        || sectionEpisodes.ValueKind != JsonValueKind.Array) continue;
                    string sectionName = section.GetProperty("title").ToString();
                    var (pages, selectedIndex) = BangumiPageMapper.Map(
                        sectionEpisodes.EnumerateArray(), id, allowMissingPublicationTime: false,
                        startIndex: pagesInfo.Count + 1,
                        sectionTitle: (title + "[" + sectionName + "]").Trim(),
                        pvSection: sectionName.Contains("PV", StringComparison.OrdinalIgnoreCase));
                    pagesInfo.AddRange(pages);
                    if (selectedIndex != "") index = selectedIndex;
                }
            }
        }
        else
        {
            var pages = result.GetProperty("episodes").EnumerateArray();

            //episodes为空; 或者未包含对应epid，番外/花絮什么的
            if (!(pages.Any() && result.GetProperty("episodes").ToString().Contains($"/ep{id}")))
            {
                if (result.TryGetProperty("section", out JsonElement sections))
                {
                    foreach (var section in sections.EnumerateArray())
                    {
                        if (section.ToString().Contains($"/ep{id}"))
                        {
                            title += "[" + section.GetProperty("title").ToString() + "]";
                            pages = section.GetProperty("episodes").EnumerateArray();
                            break;
                        }
                    }
                }
            }

            (pagesInfo, index) = BangumiPageMapper.Map(pages, id, allowMissingPublicationTime: false);
        }

        var info = new VInfo
        {
            Title = title.Trim(),
            Desc = desc.Trim(),
            Pic = cover,
            PubTime = pubTime,
            PagesInfo = pagesInfo,
            IsBangumi = true,
            IsCheese = true,
            Index = index,
            SeasonType = seasonType,
            ShowSeasonType = showSeasonType,
            SeriesId = seriesId,
            SeriesTitle = seriesTitle,
            Seasons = seasons,
            SeasonId = seasonId
        };

        return info;
    }

    // 接口里这几个字段偶尔是字符串, 先看类型再取, 免得 TryGetInt32 自己抛
    private static int TryGetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int parsed) ? parsed : 0;

    private static long TryGetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long parsed) ? parsed : 0;

    private static string? TryGetText(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()!.Trim() : null;
}
