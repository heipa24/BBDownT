using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using System.Text.Json;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.Core.Util.HTTPUtil;

namespace BBDownT.Core.Fetcher;

public class CheeseInfoFetcher : IFetcher
{
    public Task<VInfo> FetchAsync(string id) => FetchAsync(id, url => GetWebSourceAsync(url));

    internal static async Task<VInfo> FetchAsync(string id, Func<string, Task<string>> fetch)
    {
        id = id[7..];
        string index = "";
        string api = $"https://api.bilibili.com/pugv/view/web/season?ep_id={id}";
        string json = await fetch(api);
        using var infoJson = JsonDocument.Parse(json);
        var root = infoJson.RootElement;
        BilibiliApiException.ThrowIfError(root, "课程信息获取失败", api);
        if (!root.TryGetProperty("data", out var data) || data.ValueKind == JsonValueKind.Null)
        {
            throw new BilibiliApiException("课程信息获取失败", 0, "响应缺少 data", api);
        }
        string cover = data.GetProperty("cover").ToString();
        string title = data.GetProperty("title").ToString();
        string desc = data.GetProperty("subtitle").ToString();
        string ownerName = data.GetProperty("up_info").GetProperty("uname").ToString();
        string ownerMid = data.GetProperty("up_info").GetProperty("mid").ToString();
        var pages = data.GetProperty("episodes").EnumerateArray();
        List<Page> pagesInfo = new();
        foreach (var page in pages)
        {
            Page p = new(page.GetProperty("index").GetInt32(),
                page.GetProperty("aid").ToString(),
                page.GetProperty("cid").ToString(),
                page.GetProperty("id").ToString(),
                page.GetProperty("title").ToString().Trim(),
                page.GetProperty("duration").GetInt32(),
                "",
                page.GetProperty("release_date").GetInt64(),
                "",
                "",
                ownerName,
                ownerMid);
            if (p.epid == id) index = p.index.ToString();
            pagesInfo.Add(p);
        }
        long pubTime = pagesInfo.Any() ? pagesInfo[0].pubTime : 0;

        var info = new VInfo
        {
            Title = title.Trim(),
            Desc = desc.Trim(),
            Pic = cover,
            PubTime = pubTime,
            PagesInfo = pagesInfo,
            IsBangumi = true,
            IsCheese = true,
            Index = index
        };

        return info;
    }
}