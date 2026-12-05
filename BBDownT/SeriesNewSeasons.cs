using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BBDownT.Core.Entity;
using BBDownT.Core.Fetcher;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// ud --new-seasons: 系列目录的 bbdownt.json 记着 sourceUrl(当初 -S 的链接) 与 seasons[](接口当时给出的全部季)。
/// 重读一次菜单, 菜单里有而清单里没下过的季就是"待补季": 按 -S 的方式逐季下载并登记。
/// "没下过"包含两种: 清单里完全没有这个 seasonId, 以及清单里记着 state=skipped 且没有 dir
/// ( -S 建清单时会把整份菜单写进来, 没选中的季就是这种形态 )。
///
/// 只处理 kind="series" 的 PGC 系列目录。UGC 合集的"季"是分区, 追更走视频级发现(UgcAdditions),
/// 不在这里重复处理。
/// </summary>
internal static class SeriesNewSeasons
{
    /// <summary>一季新季的下载任务: 落到哪个系列目录、系列叫什么、下哪一季。</summary>
    internal sealed record Job(string SeriesDir, string SeriesTitle, SeriesTarget Target);

    /// <summary>
    /// 纯逻辑: 菜单里还没下载过的季。json 里 seasons[] 为空时一律不发现 —— 那是旧版清单,
    /// 无从区分"新季"与"全都没下过", 照菜单全下一遍就是整系列重下。
    /// </summary>
    internal static IReadOnlyList<PgcSeasonRef> Discover(BbdowntMetadata series, IReadOnlyList<PgcSeasonRef> menu)
    {
        if (series.Seasons is not { Count: > 0 }) return [];
        var recorded = series.Seasons
            .GroupBy(season => season.SeasonId)
            .ToDictionary(group => group.Key, group => group.First());
        var seen = new HashSet<long>();
        return menu
            .Where(season => season.SeasonId > 0 && seen.Add(season.SeasonId))
            .Where(season => !recorded.TryGetValue(season.SeasonId, out var entry) || IsNeverDownloaded(entry))
            .ToList();
    }

    /// <summary>
    /// 清单里登记过但从来没下过。目录非空说明已经落过盘(哪怕状态还停在 skipped), 不能再当新季重下。
    /// </summary>
    private static bool IsNeverDownloaded(BbdowntSeason season) =>
        string.IsNullOrWhiteSpace(season.Dir)
        && string.Equals(season.State, SeriesMetadata.StateSkipped, StringComparison.Ordinal);

    /// <summary>
    /// 从清单里的 sourceUrl 重读系列菜单。sourceUrl 可能是 ep / ss / md 链接, 统一交给 GetAvIdAsync
    /// 归一成 ep:xxx, 系列菜单的解析则完全复用番剧信息接口, 保证与 -S 看到的是同一份 seasons[]。
    /// </summary>
    internal static async Task<VInfo> FetchMenuAsync(string sourceUrl)
    {
        var aid = await BBDownTUtil.GetAvIdAsync(sourceUrl);
        if (!aid.StartsWith("ep:", StringComparison.Ordinal)
            && !aid.StartsWith("cheese:", StringComparison.Ordinal))
            throw new InvalidOperationException($"系列清单里的 sourceUrl 不是番剧单集/整季链接: {sourceUrl}");
        return await new BangumiInfoFetcher().FetchAsync(aid);
    }

    /// <summary>
    /// 本次扫描根里有哪些系列目录: 传的就是系列目录则只有它自己, 传仓库根则取其直接子目录里的系列。
    /// 传的是某一季的目录时返回空 —— 用户只指了一季, 不该顺带把别的季也拉进来。
    /// 返回绝对路径: 下载会把 CurrentDirectory 切到季目录, 之后按相对路径找回系列 json 就找不到了。
    /// </summary>
    internal static IReadOnlyList<string> FindSeriesDirs(string scanDir)
    {
        var root = Path.GetFullPath(scanDir);
        return IsSeriesDirectory(root)
            ? [root]
            : Directory.EnumerateDirectories(root)
                .Where(IsSeriesDirectory)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
    }

    /// <summary>
    /// 发现并预检本次要下哪些新季。任何单个系列失败都只告警, 已记载的来源照常追更。
    /// </summary>
    internal static async Task<IReadOnlyList<Job>> DiscoverAsync(string scanDir)
    {
        var jobs = new List<Job>();
        foreach (var seriesDir in FindSeriesDirs(scanDir))
        {
            var series = BbdowntMetadataReader.TryRead(seriesDir);
            if (series is null) continue;
            var name = string.IsNullOrWhiteSpace(series.SeriesTitle) ? seriesDir : series.SeriesTitle;

            if (string.Equals(series.Source, "ugc", StringComparison.OrdinalIgnoreCase))
            {
                LogDebug($"跳过 {seriesDir}: UGC 合集的追更走视频级发现, 没有季的概念");
                continue;
            }
            if (series.Seasons is not { Count: > 0 })
            {
                LogWarn($"跳过 {name}: 系列清单没有 seasons[](旧版 -S 写的 json), 无法区分新季与全部季, 本次不发现新季");
                continue;
            }
            if (string.IsNullOrWhiteSpace(series.SourceUrl))
            {
                LogWarn($"跳过 {name}: 系列清单没有 sourceUrl(旧版 -S 写的 json), 无法重读菜单; 重新用 -S 下载一次即可补上");
                continue;
            }

            VInfo menu;
            try
            {
                menu = await FetchMenuAsync(series.SourceUrl!);
            }
            catch (Exception ex)
            {
                LogWarn($"读取系列菜单失败 {name}: {ex.Message}");
                continue;
            }

            if (series.SeriesId > 0 && menu.SeriesId > 0 && menu.SeriesId != series.SeriesId)
            {
                LogWarn($"跳过 {name}: 来源链接现在指向 series {menu.SeriesId}, 与清单里的 {series.SeriesId} 不一致");
                continue;
            }

            var added = Discover(series, menu.Seasons);
            if (added.Count == 0)
            {
                Log($"系列 {name} 没有待补的季");
                continue;
            }

            Log($"系列 {name} 发现 {added.Count} 个待补季: "
                + string.Join(" / ", added.Select(season => $"{season.MenuTitle}(season {season.SeasonId})")));

            foreach (var season in added)
            {
                var detail = await SeriesSelection.FetchDetailAsync(season.SeasonId);
                if (detail is null)
                {
                    // 目录名的首选是完整 title, 查不到就退回菜单短名: 有名字总比下到系列根目录强
                    LogWarn($"  season {season.SeasonId}({season.MenuTitle}) 的标题读取失败, 按菜单名建目录");
                    detail = new PgcSeasonDetail(season.SeasonId, season.MenuTitle, season.MenuTitle, 0);
                }
                jobs.Add(new Job(seriesDir, name, new SeriesTarget(season, detail, null)));
            }
        }
        return jobs;
    }

    private static bool IsSeriesDirectory(string dir) =>
        BbdowntMetadataReader.TryRead(dir) is { } metadata
        && string.Equals(metadata.Kind, SeriesMetadata.KindValue, StringComparison.OrdinalIgnoreCase);
}
