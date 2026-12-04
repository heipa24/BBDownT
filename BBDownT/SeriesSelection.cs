using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;

namespace BBDownT;

/// <summary>
/// 单季的完整信息。seasons[] 只有菜单短名, 目录名要的完整 title 只能按 season_id 另查。
/// </summary>
internal sealed record PgcSeasonDetail(long SeasonId, string Title, string MenuTitle, long MediaId);

/// <summary>
/// 本次要下载的一季: 菜单条目 + 完整信息 + 该项的选集。
/// </summary>
internal sealed record SeriesTarget(PgcSeasonRef Season, PgcSeasonDetail Detail, string? Pages);

/// <summary>
/// 把 -S 的名称解析成具体季。匹配顺序与页面菜单一致: 先菜单短名, 未命中原样按完整 title 补查。
/// 多义与未命中的处理原则: 一律报错并列出候选, 绝不静默挑一个 —— 同一个 title 可能同时属于
/// 动画和剧场版(罗小黑战记 1733/28198), 猜错就是下错一整季。
/// </summary>
internal static class SeriesSelection
{
    internal static async Task<IReadOnlyList<SeriesTarget>> MatchAsync(
        VInfo info, bool all, IReadOnlyList<SeriesPick> picks,
        Func<long, Task<PgcSeasonDetail?>> fetchDetail)
    {
        if (info.Seasons.Count == 0)
            throw new InvalidOperationException("该输入不属于任何系列(接口没有返回 seasons 列表), 无法使用 -S/--select-series");

        var details = new Dictionary<long, PgcSeasonDetail?>();
        async Task<PgcSeasonDetail?> DetailAsync(long seasonId)
        {
            if (details.TryGetValue(seasonId, out var cached)) return cached;
            var fetched = await fetchDetail(seasonId);
            details[seasonId] = fetched;
            return fetched;
        }

        var selectedIds = new List<long>();
        var pagesBySeason = new Dictionary<long, string?>();

        void Select(PgcSeasonRef season, string? pages)
        {
            if (pagesBySeason.TryGetValue(season.SeasonId, out var existing) && existing != pages)
                throw new ArgumentException(
                    $"-S/--select-series 把同一季(season {season.SeasonId})指定了两次不同的选集: " +
                    $"{existing ?? "默认"} 与 {pages ?? "默认"}");
            selectedIds.Add(season.SeasonId);
            pagesBySeason[season.SeasonId] = pages;
        }

        if (all)
        {
            foreach (var season in info.Seasons) Select(season, null);
        }
        else
        {
            foreach (var pick in picks)
            {
                var byMenu = info.Seasons.Where(season => Same(season.MenuTitle, pick.Name)).ToList();
                if (byMenu.Count == 1)
                {
                    Select(byMenu[0], pick.Pages);
                    continue;
                }
                if (byMenu.Count > 1)
                    throw Ambiguous(pick.Name, byMenu, details);

                var byTitle = new List<PgcSeasonRef>();
                foreach (var season in info.Seasons)
                {
                    var detail = await DetailAsync(season.SeasonId);
                    if (detail is not null && Same(detail.Title, pick.Name)) byTitle.Add(season);
                }
                if (byTitle.Count == 1)
                {
                    Select(byTitle[0], pick.Pages);
                    continue;
                }
                if (byTitle.Count > 1)
                    throw Ambiguous(pick.Name, byTitle, details);

                throw Unknown(pick.Name, info);
            }
        }

        var wanted = selectedIds.ToHashSet();
        var targets = new List<SeriesTarget>();
        foreach (var season in info.Seasons)
        {
            if (!wanted.Contains(season.SeasonId)) continue;
            var detail = await DetailAsync(season.SeasonId);
            if (detail is null)
                throw new InvalidOperationException(
                    $"读取 season {season.SeasonId}({season.MenuTitle}) 的信息失败, 稍后重试即可");
            targets.Add(new SeriesTarget(season, detail, pagesBySeason[season.SeasonId]));
        }

        return targets;
    }

    internal static Task<PgcSeasonDetail?> FetchDetailAsync(long seasonId) =>
        FetchDetailAsync(seasonId, url => HTTPUtil.GetWebSourceAsync(url));

    internal static async Task<PgcSeasonDetail?> FetchDetailAsync(long seasonId, Func<string, Task<string>> fetch)
    {
        try
        {
            var json = await fetch($"https://{Config.EPHOST}/pgc/view/web/season?season_id={seasonId}");
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement.TryGetProperty("result", out var result) ? result : document.RootElement;

            var title = Text(root, "title");
            if (string.IsNullOrWhiteSpace(title)) return null;
            var menu = Text(root, "season_title") ?? title!;
            return new PgcSeasonDetail(seasonId, title!.Trim(), menu.Trim(), Number(root, "media_id"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var parsed) ? parsed : 0;

    private static ArgumentException Ambiguous(string name, IReadOnlyList<PgcSeasonRef> matches,
        IReadOnlyDictionary<long, PgcSeasonDetail?> details)
    {
        var lines = matches.Select(season => details.TryGetValue(season.SeasonId, out var detail) && detail is not null
            ? $"season {season.SeasonId}(菜单名“{season.MenuTitle}”, 标题“{detail.Title}”)"
            : $"season {season.SeasonId}(菜单名“{season.MenuTitle}”)");
        return new ArgumentException(
            $"-S/--select-series 的 “{name}” 命中多季, 请改用系列菜单里的短名只选其一: " +
            string.Join(" / ", lines));
    }

    private static ArgumentException Unknown(string name, VInfo info)
    {
        var lines = info.Seasons.Select(season => $"{season.SeasonId}({season.MenuTitle})");
        return new ArgumentException(
            $"-S/--select-series 里没有叫 “{name}” 的季。该系列可选: {string.Join(" / ", lines)}; " +
            "也可以写完整作品名, 或用 -S ALL");
    }
}
