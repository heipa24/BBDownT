using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBDownT.Core.Entity;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// 系列模式的路径拼装。
///
/// 模板写了 &lt;seriesTitle&gt; 时, 系列/季两层完全由用户控制: 程序只提供两个变量并在子任务
/// 开始前替换成实际值, FormatSavePath 与所有既有调用点都不用改。模板没写时, 默认模板
/// (&lt;videoTitle&gt;/...) 在找不到已有系列目录的情况下会自动建 &lt;seriesTitle&gt;/,
/// 保证 -S 始终产出"系列/季"两层并写得出系列清单。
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

    internal static bool IsPartitionMetadata(BbdowntMetadata metadata) =>
        string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 找已经平铺下载过的无分区 UGC 合集目录。只认工作目录的直接子目录 + kind="partition":
    /// 合集根目录自己就是分区目录, 不可能是 series 容器。系列 id 优先, 旧清单没有 id 时退回合集名。
    /// </summary>
    internal static string? FindExistingUgcPartitionDirectory(string workDir, long seriesId, string seriesTitle,
        long sectionId)
    {
        if (!Directory.Exists(workDir)) return null;

        foreach (var dir in Directory.EnumerateDirectories(workDir))
        {
            var metadata = BbdowntMetadataReader.TryRead(dir);
            if (metadata is null || !IsPartitionMetadata(metadata)) continue;
            if (sectionId > 0 && metadata.SectionId > 0 && metadata.SectionId != sectionId) continue;
            if (seriesId > 0 && metadata.SeriesId == seriesId) return dir;
            if (seriesId > 0 && metadata.SeriesId == 0
                && string.Equals(metadata.SeriesTitle?.Trim(), seriesTitle.Trim(), StringComparison.OrdinalIgnoreCase))
                return dir;
        }
        return null;
    }

    /// <summary>
    /// 找旧版 合集名/正片/ 这种被当成普通分区下过的目录。只在合集根目录不是分区目录时调用,
    /// 用于升级后沿用旧结构, 避免把已经下过的正片重下一遍。
    /// </summary>
    internal static string? FindChildUgcPartitionDirectory(string parent, long seriesId, long sectionId)
    {
        if (!Directory.Exists(parent)) return null;

        foreach (var dir in Directory.EnumerateDirectories(parent))
        {
            var metadata = BbdowntMetadataReader.TryRead(dir);
            if (metadata is null || !IsPartitionMetadata(metadata)) continue;
            if (seriesId > 0 && metadata.SeriesId > 0 && metadata.SeriesId != seriesId) continue;
            if (sectionId > 0 && metadata.SectionId > 0 && metadata.SectionId != sectionId) continue;
            return dir;
        }
        return null;
    }

    /// <summary>
    /// 模板没写 &lt;seriesTitle&gt; 时的系列容器兜底: 工作目录下还没有这个系列的目录, 就新建
    /// &lt;seriesTitle&gt;/, 并把此前平铺在这一层的同系列季目录挪进去。
    ///
    /// 不挪的话, -S 会按新前缀把整季重下一遍(旧文件在新路径下不存在), 同一系列还会长期分两处。
    /// 只挪同一卷内的目录: 跨卷 Directory.Move 会退化成逐文件复制 + 删除, 几十 GB 的库不适合在
    /// 下载开始前偷偷做。挪不动就保留原地并告警, 该季会重下。
    /// </summary>
    internal static string EnsureSeriesDirectory(string workDir, long seriesId, string seriesTitle,
        IReadOnlyList<PgcSeasonDetail> seasons)
    {
        Directory.CreateDirectory(workDir);
        var baseName = Clean(seriesTitle);
        if (baseName.Length == 0) baseName = $"series_{seriesId}";

        var dir = Path.Combine(workDir, baseName);
        for (var attempt = 1; Directory.Exists(dir); attempt++)
        {
            if (IsUsableSeriesDirectory(dir, seriesId)) return dir;
            // 同名目录已经是别的季/别的系列: 换名, 绝不往别人目录里写系列 json
            dir = Path.Combine(workDir, attempt == 1 ? $"{baseName}_series" : $"{baseName}_series{attempt}");
        }
        Directory.CreateDirectory(dir);
        MoveFlatSeasons(workDir, dir, seasons);
        return dir;
    }

    private static bool IsUsableSeriesDirectory(string dir, long seriesId)
    {
        var metadata = BbdowntMetadataReader.TryRead(dir);
        if (metadata is not null)
            return IsSeriesMetadata(metadata) && (seriesId <= 0 || metadata.SeriesId == seriesId);
        // 空目录可以直接用; 有内容的非系列目录(例如手工建的占位目录)不碰
        return !Directory.EnumerateFileSystemEntries(dir).Any();
    }

    private static void MoveFlatSeasons(string workDir, string seriesDir, IReadOnlyList<PgcSeasonDetail> seasons)
    {
        var wanted = seasons
            .Where(season => season.SeasonId > 0)
            .Select(season => season.SeasonId)
            .ToHashSet();
        if (wanted.Count == 0) return;

        var targetRoot = Path.GetFullPath(seriesDir);
        foreach (var flatDir in Directory.EnumerateDirectories(workDir).ToArray())
        {
            var metadata = BbdowntMetadataReader.TryRead(flatDir);
            if (metadata is null || IsSeriesMetadata(metadata)) continue;
            if (metadata.SeasonId <= 0 || !wanted.Contains(metadata.SeasonId)) continue;

            var target = Path.Combine(targetRoot, Path.GetFileName(flatDir));
            if (Directory.Exists(target))
            {
                LogWarn($"平铺季目录在系列目录里已有同名目标, 保留原地: {flatDir}");
                continue;
            }
            if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(flatDir)), Path.GetPathRoot(targetRoot),
                    StringComparison.OrdinalIgnoreCase))
            {
                LogWarn($"平铺季目录位于另一个卷, 不自动搬迁(避免几十 GB 的复制): {flatDir}");
                continue;
            }
            try
            {
                Directory.Move(flatDir, target);
                Log($"已把平铺季目录并入系列目录: {Path.GetFileName(flatDir)}");
            }
            catch (Exception ex)
            {
                LogWarn($"平铺季目录搬迁失败, 保留原地(该季会重下): {flatDir}: {ex.Message}");
            }
        }
    }
}
