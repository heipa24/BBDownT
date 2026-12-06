using System.Text.RegularExpressions;

namespace BBDownT.Core.Util;

/// <summary>
/// 番剧/电影播放页里的地区限制信号。
/// pgc/view/web/season 对地区限制和内容不存在都返回 -404，
/// 页面 playurlSSRData 里的 AreaLimitPanel 才是能区分两者的明确信息。
/// </summary>
public static partial class PgcPlayPageInspector
{
    public static bool IsAreaLimited(string html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return false;
        }

        return AreaLimitPanelRegex().IsMatch(html);
    }

    // 实际结构: "plugins":[{"name":"AreaLimitPanel","config":{"is_block":true}}]
    // 容忍字段顺序和少量空白，但要求 is_block 为 true。
    [GeneratedRegex("\"name\"\\s*:\\s*\"AreaLimitPanel\"[\\s\\S]{0,200}?\"is_block\"\\s*:\\s*true", RegexOptions.IgnoreCase)]
    private static partial Regex AreaLimitPanelRegex();
}
