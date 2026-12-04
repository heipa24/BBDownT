using System;
using System.Collections.Generic;
using System.Linq;

namespace BBDownT;

/// <summary>
/// UGC 合集模式的分区目录名、视频文件名与分区内选集。
///
/// 文件名固定为 "[P全集序号]分区内序号 视频标题", 多P 再追加 _P{分P号}_{分P名};
/// 这套命名不经过 -M/-F 模板, 用户模板在 UGC 模式下被忽略。
/// </summary>
internal static class UgcSeriesPlan
{
    internal static string SectionDirectory(string title, long sectionId)
    {
        var clean = SeriesOutputPlan.Clean(title ?? "").Trim().TrimEnd('.');
        return clean.Length == 0 ? $"section_{sectionId}" : clean;
    }

    internal static string FilePrefix(int globalIndex, int localIndex) => $"[P{globalIndex}]{localIndex} ";

    /// <summary>
    /// 单P 模板。标题冲突时用 suffix(_bvid) 接在 &lt;videoTitle&gt; 后面。
    /// </summary>
    internal static string SinglePagePattern(int globalIndex, int localIndex, string? suffix = null) =>
        FilePrefix(globalIndex, localIndex) + "<videoTitle>" + suffix;

    /// <summary>
    /// 多P 模板: 同一个视频的每个分P 用 _P{分P号}_{分P名} 区分。
    /// </summary>
    internal static string MultiPagePattern(int globalIndex, int localIndex, string? suffix = null) =>
        FilePrefix(globalIndex, localIndex) + "<videoTitle>" + suffix + "_P<pageNumber>_<pageTitle>";

    /// <summary>干跑/日志里显示的文件名(不含扩展名与分P后缀)。</summary>
    internal static string DisplayName(int globalIndex, int localIndex, string title, string? suffix = null) =>
        FilePrefix(globalIndex, localIndex) + SeriesOutputPlan.Clean(title).Trim().TrimEnd('.') + suffix;

    /// <summary>
    /// 分区内选集: null/ALL 全选, LAST 最后一个, 其余 "1,3-5"。序号是分区内的原始序号(1 起)。
    /// </summary>
    internal static IReadOnlyList<int> SelectLocalIndexes(string? pages, int count)
    {
        if (string.IsNullOrWhiteSpace(pages) || pages.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase))
            return Enumerable.Range(1, count).ToArray();
        if (pages.Trim().Equals("LAST", StringComparison.OrdinalIgnoreCase))
            return count == 0 ? [] : [count];

        var wanted = new SortedSet<int>();
        foreach (var raw in pages.Split(',', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0)
                throw new ArgumentException("-S/--select-series 的分区选集里有空项: 检查是否多写了逗号");

            var dash = raw.IndexOf('-');
            if (dash > 0)
            {
                if (!int.TryParse(raw[..dash], out var from) || !int.TryParse(raw[(dash + 1)..], out var to))
                    throw new ArgumentException($"-S/--select-series 的选集 \"{raw}\" 不是有效范围");
                if (from < 1 || to < from)
                    throw new ArgumentException($"-S/--select-series 的选集 \"{raw}\" 范围无效");
                for (var i = from; i <= to; i++) wanted.Add(Check(i, count, raw));
            }
            else
            {
                if (!int.TryParse(raw, out var value))
                    throw new ArgumentException($"-S/--select-series 的选集 \"{raw}\" 不是数字");
                wanted.Add(Check(value, count, raw));
            }
        }
        return wanted.ToArray();
    }

    private static int Check(int index, int count, string raw)
    {
        if (index < 1 || index > count)
            throw new ArgumentException($"-S/--select-series 的选集 \"{raw}\" 超出该分区视频数({count})");
        return index;
    }
}
