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

        // 单个默认分区("正片" 或空标题)在页面上就是"没有分区": 平铺到合集根目录, 不造分区层。
        if (sections.Count == 1 && IsDefaultSection(sections[0]))
            return [MatchDefaultSection(sections[0], all, picks)];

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

    /// <summary>
    /// 只有一个名为"正片"或标题为空的分区时, 页面上的合集就是一份平铺清单。它不是用户建的
    /// 分区, 所以 -S 统一用"正片"称呼它; 合集名不再参与匹配, 避免标题恰好是数字时和序号混淆。
    /// </summary>
    internal static bool IsDefaultSection(UgcSectionRef section) =>
        string.IsNullOrWhiteSpace(section.Title)
        || string.Equals(section.Title.Trim(), "正片", StringComparison.Ordinal);

    private static UgcSectionTarget MatchDefaultSection(UgcSectionRef section, bool all,
        IReadOnlyList<SeriesPick> picks)
    {
        var episodes = section.Episodes;

        var wanted = new SortedSet<int>();
        if (all)
        {
            for (var index = 1; index <= episodes.Count; index++) wanted.Add(index);
        }
        else
        {
            foreach (var pick in picks)
            {
                if (Same(pick.Name, "正片"))
                {
                    foreach (var index in pick.Pages is null
                                 ? Enumerable.Range(1, episodes.Count)
                                 : UgcSeriesPlan.SelectLocalIndexes(pick.Pages, episodes.Count))
                        wanted.Add(index);
                }
                else if (pick.Pages is null && IsIndexSelection(pick.Name))
                {
                    foreach (var index in UgcSeriesPlan.SelectLocalIndexes(pick.Name, episodes.Count))
                        wanted.Add(index);
                }
                else
                {
                    throw new ArgumentException(
                        $"该合集没有分区, “{pick.Name}” 既不是“正片”也不是序号。"
                        + "可用 -S ALL、-S \"正片=1-3\", 或直接 -S 1-3");
                }
            }
        }

        return new UgcSectionTarget(
            new UgcSectionRef(section.SectionId, "正片", episodes),
            "",
            wanted.Select(index => new UgcVideoTarget(episodes[index - 1], index, index)).ToList());
    }

    /// <summary>纯序号写法: 1 / 1-3 / 1,3,5 / LAST。名字先按"正片"匹配, 匹配不上才走这里。</summary>
    private static bool IsIndexSelection(string raw)
    {
        var text = raw.Trim();
        if (text.Equals("LAST", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Length == 0 || !text.Any(char.IsAsciiDigit)) return false;
        return text.All(c => char.IsAsciiDigit(c) || c is ',' or '-');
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
