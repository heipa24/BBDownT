using System;
using System.Collections.Generic;
using System.Linq;
using BBDownT.Core.Entity;

namespace BBDownT;

/// <summary>
/// 本次要下载的一个视频。GlobalIndex 是它在整个合集里的序号(1 起), LocalIndex 是分区内序号(1 起)。
/// </summary>
internal sealed record UgcVideoTarget(UgcEpisodeRef Episode, int GlobalIndex, int LocalIndex);

/// <summary>
/// 本次要下载的一个分区: 分区身份 + 落盘目录名 + 选中的视频。
/// </summary>
internal sealed record UgcSectionTarget(UgcSectionRef Section, string DirectoryName, IReadOnlyList<UgcVideoTarget> Videos);

/// <summary>
/// 把 -S 的名称解析成具体的合集分区。匹配沿用 PGC 的规则: 先分区标题精确匹配,
/// 重名与未命中都报错列候选, 不静默挑选。
/// </summary>
internal static class UgcSeriesSelection
{
    internal static IReadOnlyList<UgcSectionTarget> Match(VInfo info, bool all, IReadOnlyList<SeriesPick> picks)
    {
        var sections = info.UgcSections;
        if (sections.Count == 0)
            throw new InvalidOperationException("该视频不属于任何 UGC 合集(接口没有返回 ugc_season), 无法使用 -S/--select-series");
        if (sections.Count == 1 && string.IsNullOrWhiteSpace(sections[0].Title))
            throw new InvalidOperationException("该合集没有分区, -S 只能按分区选择; 请改用合集页链接下载");

        // 先把整个合集的序号排好: 分区顺序 + 分区内顺序, 与页面上的顺序一致。
        var videos = new Dictionary<long, List<UgcVideoTarget>>();
        var global = 0;
        foreach (var section in sections)
        {
            var list = new List<UgcVideoTarget>(section.Episodes.Count);
            for (var i = 0; i < section.Episodes.Count; i++)
            {
                global++;
                list.Add(new UgcVideoTarget(section.Episodes[i], global, i + 1));
            }
            videos[section.SectionId] = list;
        }

        var chosen = new List<(UgcSectionRef Section, List<UgcVideoTarget> Videos)>();
        if (all)
        {
            foreach (var section in sections)
                chosen.Add((section, videos[section.SectionId]));
        }
        else
        {
            var seen = new HashSet<long>();
            foreach (var pick in picks)
            {
                var matches = sections.Where(section => Same(section.Title, pick.Name)).ToList();
                if (matches.Count == 0) throw Unknown(pick.Name, sections);
                if (matches.Count > 1) throw Ambiguous(pick.Name, matches);
                if (!seen.Add(matches[0].SectionId))
                    throw new ArgumentException($"-S/--select-series 重复指定了同一分区: {pick.Name}");

                var pool = videos[matches[0].SectionId];
                var indexes = UgcSeriesPlan.SelectLocalIndexes(pick.Pages, pool.Count);
                chosen.Add((matches[0], indexes.Select(index => pool[index - 1]).ToList()));
            }
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<UgcSectionTarget>(chosen.Count);
        foreach (var (section, list) in chosen)
        {
            var directory = UgcSeriesPlan.SectionDirectory(section.Title, section.SectionId);
            if (!used.Add(directory))
            {
                directory = $"{directory}_{section.SectionId}";
                used.Add(directory);
            }
            result.Add(new UgcSectionTarget(section, directory, list));
        }
        return result;
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static ArgumentException Ambiguous(string name, IReadOnlyList<UgcSectionRef> matches) =>
        new($"-S/--select-series 的 “{name}” 命中多个分区: " +
            string.Join(" / ", matches.Select(section => $"{section.SectionId}({section.Title})")) +
            "; 请改用更精确的分区名");

    private static ArgumentException Unknown(string name, IReadOnlyList<UgcSectionRef> sections) =>
        new($"-S/--select-series 里没有叫 “{name}” 的分区。该合集可选: " +
            string.Join(" / ", sections.Select(section => $"{section.SectionId}({section.Title})")) +
            "; 也可以用 -S ALL");
}
