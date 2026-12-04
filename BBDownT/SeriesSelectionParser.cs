using System;
using System.Collections.Generic;

namespace BBDownT;

/// <summary>
/// -S 里的一项: 季名 + 该项自己的选集。Pages 为 null 表示"没写 =选集",
/// 由调用方补默认: -S 根命令用 ALL(与 -p 互斥), ud -ns 仍按 全局 -p > ALL。
/// </summary>
internal sealed record SeriesPick(string Name, string? Pages);

/// <summary>
/// -S/--select-series 的取值语法: "季名[=选集],..." 或 ALL。
/// 用 = 而不是 : 分栏, 因为 B 站标题里几乎不出现半角等号, 全角冒号却常见。
/// </summary>
internal static class SeriesSelectionParser
{
    internal const string AllToken = "ALL";

    internal static (bool All, IReadOnlyList<SeriesPick> Picks) Parse(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0)
            throw new ArgumentException("-S/--select-series 需要一个季名、季名列表或 ALL");

        if (string.Equals(text, AllToken, StringComparison.OrdinalIgnoreCase))
            return (true, []);

        var picks = new List<SeriesPick>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (raw.Length == 0)
                throw new ArgumentException("-S/--select-series 里有空项: 检查是否多写了逗号");

            var separator = raw.IndexOf('=');
            var name = (separator >= 0 ? raw[..separator] : raw).Trim();
            var pages = separator >= 0 ? raw[(separator + 1)..].Trim() : null;

            if (name.Length == 0)
                throw new ArgumentException($"-S/--select-series 的项 \"{raw}\" 缺少季名");
            if (separator >= 0 && pages!.Length == 0)
                throw new ArgumentException($"-S/--select-series 的项 \"{raw}\" 在 = 后缺少选集");
            if (!seenNames.Add(name))
                throw new ArgumentException($"-S/--select-series 重复指定了同一季: {name}");

            picks.Add(new SeriesPick(name, pages));
        }

        return (false, picks);
    }
}
