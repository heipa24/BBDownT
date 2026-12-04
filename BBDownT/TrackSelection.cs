using System;
using System.Collections.Generic;
using System.Linq;

namespace BBDownT;

/// <summary>
/// 按分P指定轨道的命令行表示: <c>P号:序号</c> / <c>P号:字幕id[,字幕id]</c>。
///
/// 存在的理由是图形参数助手: 网页里选好的轨道没法回填进 -ia 的 Console.ReadLine 提问,
/// 只能变成普通参数交给子进程。命令行用户也可以直接用它跳过提问。
/// 语法校验放在 Option 的 Validator 里, 这里只负责"已经合法"之后的转换。
/// </summary>
internal static class TrackSelection
{
    internal const string VideoFormat = "P号:序号, 例如 3:1";
    internal const string AudioFormat = "P号:序号, 例如 3:0";
    internal const string SubtitleFormat = "P号:字幕id[,字幕id], 例如 3:zh-Hans,en；P号: 表示这一P不要字幕";

    internal static string VideoEntry(int page, int index) => $"{page}:{index}";

    internal static string AudioEntry(int page, int index) => $"{page}:{index}";

    internal static string SubtitleEntry(int page, IEnumerable<string> ids) => $"{page}:{string.Join(',', ids)}";

    /// <summary>
    /// 同一种选择一次传完, 条目之间用分号: 视频/音频条目里已经有冒号, 字幕条目里还有逗号,
    /// 只有分号不会和它们打架。System.CommandLine 的数组选项不允许同一选项重复出现, 所以不用多值。
    /// </summary>
    internal static string[] SplitEntries(string? token) =>
        string.IsNullOrWhiteSpace(token)
            ? []
            : token.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>校验一条 --select-video/--select-audio 的取值(可含多条), 返回 null 表示合法。</summary>
    internal static string? ValidateIndex(string? token, string optionName)
    {
        var entries = SplitEntries(token);
        if (entries.Length == 0) return $"{optionName} 需要 {VideoFormat}";
        foreach (var entry in entries)
        {
            var parts = entry.Split(':');
            if (parts.Length != 2
                || !int.TryParse(parts[0], out var page) || page < 1
                || !int.TryParse(parts[1], out var index) || index < 0)
            {
                return $"{optionName} 的取值 \"{entry}\" 无效, 需要 {VideoFormat}";
            }
        }
        return null;
    }

    /// <summary>校验一条 --select-subtitle 的取值(可含多条), 返回 null 表示合法。</summary>
    internal static string? ValidateSubtitle(string? token, string optionName)
    {
        var entries = SplitEntries(token);
        if (entries.Length == 0) return $"{optionName} 需要 {SubtitleFormat}";
        foreach (var entry in entries)
        {
            var separator = entry.IndexOf(':');
            if (separator <= 0
                || !int.TryParse(entry[..separator], out var page) || page < 1)
            {
                return $"{optionName} 的取值 \"{entry}\" 无效, 需要 {SubtitleFormat}";
            }
            var ids = entry[(separator + 1)..];
            if (ids.Length == 0) continue; // 这一P明确不要字幕
            if (ids.Split(',').Any(id => id.Length == 0))
                return $"{optionName} 的取值 \"{entry}\" 里有空项: 检查是否多写了逗号";
        }
        return null;
    }

    internal static Dictionary<int, int> ParseIndexMap(IEnumerable<string>? tokens)
    {
        var map = new Dictionary<int, int>();
        foreach (var entry in (tokens ?? []).SelectMany(SplitEntries))
        {
            if (ValidateIndex(entry, "--select-track") is not null) continue;
            var parts = entry.Split(':');
            map[int.Parse(parts[0])] = int.Parse(parts[1]);
        }
        return map;
    }

    internal static Dictionary<int, HashSet<string>> ParseSubtitleMap(IEnumerable<string>? tokens)
    {
        var map = new Dictionary<int, HashSet<string>>();
        foreach (var entry in (tokens ?? []).SelectMany(SplitEntries))
        {
            if (ValidateSubtitle(entry, "--select-subtitle") is not null) continue;
            var separator = entry.IndexOf(':');
            var page = int.Parse(entry[..separator]);
            var ids = entry[(separator + 1)..];
            map[page] = ids.Length == 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : ids.Split(',').ToHashSet(StringComparer.Ordinal);
        }
        return map;
    }
}
