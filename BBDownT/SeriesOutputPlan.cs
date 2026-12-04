using System;
using System.IO;
using System.Linq;
using BBDownT.Core.Entity;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT;

/// <summary>
/// 系列模式的路径拼装。
///
/// 系列/季两层不做隐式前缀: 模板完全由用户控制, 程序只提供 &lt;seriesTitle&gt; 与
/// &lt;seasonTitle&gt; 两个变量, 并在子任务开始前把变量替换成实际值。这样
/// FormatSavePath 与所有既有调用点都不用改, 也不会给普通下载多出层级。
/// </summary>
internal static class SeriesOutputPlan
{
    internal const string SeriesTitleVariable = "<seriesTitle>";
    internal const string SeasonTitleVariable = "<seasonTitle>";

    /// <summary>
    /// 把模板里的系列/季变量替换成清洗后的实际值。变量缺失时原样返回,
    /// 由 LocateSeriesDirectory 判定"模板没写 seriesTitle"并告警。
    /// </summary>
    internal static string ApplyTemplateVariables(string format, string seriesTitle, string seasonTitle)
    {
        var result = format;
        if (!string.IsNullOrWhiteSpace(seriesTitle))
            result = result.Replace(SeriesTitleVariable, Clean(seriesTitle));
        if (!string.IsNullOrWhiteSpace(seasonTitle))
            result = result.Replace(SeasonTitleVariable, Clean(seasonTitle));
        return result;
    }

    internal static bool UsesSeriesTitle(string format) =>
        format.Contains(SeriesTitleVariable, StringComparison.Ordinal);

    /// <summary>
    /// 用第一页生成一条样例路径, 再从它向上找名为系列名的目录段。
    /// 找不到说明模板没把 &lt;seriesTitle&gt; 放在目录层, 系列 json 无处可写。
    /// </summary>
    internal static string? LocateSeriesDirectory(string sampleSavePath, string seriesTitle)
    {
        var target = Clean(seriesTitle);
        if (target.Length == 0) return null;

        var directory = Path.GetDirectoryName(Path.GetFullPath(sampleSavePath));
        while (!string.IsNullOrEmpty(directory))
        {
            if (string.Equals(Path.GetFileName(directory), target, StringComparison.Ordinal))
                return directory;

            var parent = Path.GetDirectoryName(directory);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, StringComparison.Ordinal))
                return null;
            directory = parent;
        }
        return null;
    }

    /// <summary>
    /// 生成样例路径。轨道与流级变量传 null, 只关心目录层; FormatSavePath 会补 .mp4, 不影响目录。
    /// </summary>
    internal static string SampleSavePath(string format, string seasonTitle, Page firstPage,
        int pagesCount, string apiType, long pubTime) =>
        Program.FormatSavePath(format, seasonTitle, null, null, firstPage, pagesCount, apiType, pubTime);

    internal static string Clean(string value) =>
        BangumiOutputDirectoryResolver.CleanTitle(value);

    /// <summary>
    /// 模板没写 &lt;seriesTitle&gt; 时, 在工作目录下找"已经存在的本系列目录", 让本次下载并入它而不是平铺。
    ///
    /// 两级判定: 先认 kind="series" 且 seriesId 对得上的清单(目录被改名也找得到); 再退而按目录名
    /// 匹配系列名, 但只接管"已经是容器"的目录(子目录里有 bbdownt.json), 免得把以前平铺下载的
    /// 单季目录误升级成系列目录——那会把该季自己的 json 变成系列清单, 丢掉来源信息。
    /// </summary>
    internal static string? FindExistingSeriesDirectory(string workDir, long seriesId, string seriesTitle, string? source = null)
    {
        if (!Directory.Exists(workDir)) return null;

        foreach (var dir in Directory.EnumerateDirectories(workDir))
        {
            var metadata = BbdowntMetadataReader.TryRead(dir);
            if (metadata is null || !IsSeriesMetadata(metadata)) continue;
            // UGC 只认 source="ugc"; PGC 不认 UGC 目录, 避免两套 id 撞号时进错目录
            if (source is not null && !string.Equals(metadata.Source, source, StringComparison.OrdinalIgnoreCase))
                continue;
            if (source is null && string.Equals(metadata.Source, "ugc", StringComparison.OrdinalIgnoreCase))
                continue;
            if (seriesId > 0 && metadata.SeriesId == seriesId) return dir;
            if (metadata.SeriesId == 0 && seriesId > 0
                && string.Equals(metadata.SeriesTitle?.Trim(), seriesTitle.Trim(), StringComparison.OrdinalIgnoreCase))
                return dir;
        }

        var target = Clean(seriesTitle);
        if (target.Length == 0) return null;
        foreach (var dir in Directory.EnumerateDirectories(workDir))
        {
            if (!string.Equals(Path.GetFileName(dir), target, StringComparison.OrdinalIgnoreCase)) continue;
            // 目录自己有 json 说明它是季目录, 不是系列容器
            if (BbdowntMetadataReader.TryRead(dir) is not null) continue;
            if (Directory.EnumerateDirectories(dir)
                .Any(sub => BbdowntMetadataReader.TryRead(sub) is not null))
                return dir;
        }
        return null;
    }

    internal static bool IsSeriesMetadata(BbdowntMetadata metadata) =>
        string.Equals(metadata.Kind, SeriesMetadata.KindValue, StringComparison.OrdinalIgnoreCase);
}
