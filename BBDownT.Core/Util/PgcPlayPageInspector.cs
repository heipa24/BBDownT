using System.Text.RegularExpressions;

namespace BBDownT.Core.Util;

/// <summary>
/// 番剧/电影播放页里的地区限制信号。
/// pgc/view/web/season 对地区限制和内容不存在都返回 -404，
/// 页面 playurlSSRData 里的 AreaLimitPanel 才是能区分两者的明确信息。
/// </summary>
public static partial class PgcPlayPageInspector
{
    /// <summary>
    /// 三态判定，因为页面存在第三种形态（空壳页），不能只看有无 AreaLimitPanel。
    /// true: 命中 AreaLimitPanel(is_block=true)，确认地区限制。
    /// false: 服务端已渲染播放数据，或明确是“出错啦”错误页，确认不是地区限制。
    /// null: 空壳页（playurlSSRData = undefined，video-page-v2 灰度）或空响应，无法判断。
    /// </summary>
    public static bool? DetectAreaLimit(string html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return null;
        }

        if (AreaLimitPanelRegex().IsMatch(html))
        {
            return true;
        }

        // 服务端渲染了真实播放数据，说明页面正常出内容，没有地区拦截。
        if (PlayUrlDataRegex().IsMatch(html))
        {
            return false;
        }

        // 实测不存在的 ss/ep 返回 200 的“出错啦”错误页，无 SSR 数据。
        if (ErrorPageRegex().IsMatch(html))
        {
            return false;
        }

        return null;
    }

    // 实际结构: "plugins":[{"name":"AreaLimitPanel","config":{"is_block":true}}]
    // 容忍字段顺序和少量空白，但要求 is_block 为 true。
    [GeneratedRegex("\"name\"\\s*:\\s*\"AreaLimitPanel\"[\\s\\S]{0,200}?\"is_block\"\\s*:\\s*true", RegexOptions.IgnoreCase)]
    private static partial Regex AreaLimitPanelRegex();

    // 实测: 正常页是 playurlSSRData = {"status":200,...}；空壳页是 playurlSSRData = undefined。
    [GeneratedRegex("playurlSSRData\\s*=\\s*\\{")]
    private static partial Regex PlayUrlDataRegex();

    [GeneratedRegex("<title>\\s*出错啦")]
    private static partial Regex ErrorPageRegex();
}
