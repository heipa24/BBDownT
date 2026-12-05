using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// 系列批量下载: 一个输入定位系列, -S 选出若干季, 逐季复用现有下载链路。
///
/// 每季都是一个独立子任务(ss{season_id}), 因此选集、编码、弹幕、aia2c、断点续传
/// 全部沿用单季的行为; 本类只负责选季、串行调度、系列级清单与失败汇总。
/// </summary>
internal static class SeriesBatchDownload
{
    /// <summary>
    /// 是否由程序为 -S 准备系列目录: 只有 -F 与 -M 都用默认值时才。用户显式给了任一个模板,
    /// 结构就归他管, 程序不再插层; 模板里写了 &lt;seriesTitle&gt; 的走 LocateSeriesDir, 不算兜底。
    /// </summary>
    internal static bool ShouldPrepareSeriesDirectory(MyOption option) =>
        !option.HasCustomFilePattern && !option.HasCustomMultiFilePattern
        && !SeriesOutputPlan.UsesSeriesTitle(option.FilePattern)
        && !SeriesOutputPlan.UsesSeriesTitle(option.MultiFilePattern);

    /// <summary>
    /// -S 的选集写在值里(季名=选集), 与全局 -p 是两套语义; 同时给会让"哪一季下几集"变得不可预测,
    /// 因此直接拒绝。ud -ns 不带 -S, 仍可沿用 ud 的 -p。
    /// </summary>
    internal static string? ValidateOptions(MyOption option) =>
        option.SelectSeriesSpecified && option.SelectPageSpecified
            ? "-S/--select-series 与 -p/--select-page 不能同时使用: 每个季的选集请写进 -S 的值, 如 -S \"季名=1-3\""
            : null;

    internal static async Task RunAsync(MyOption parent, VInfo info, DownloadTask? relatedTask = null)
    {
        // 课程也把 IsBangumi/IsCheese 同时置真, 因此不能靠 IsCheese 区分;
        // 只有 PGC 系列接口才会返回 series_title 与 seasons[]。
        if (!info.IsBangumi)
        {
            if (info.UgcSections.Count > 0 && info.UgcSeasonId > 0)
            {
                await RunUgcAsync(parent, info, relatedTask);
                return;
            }
            throw new InvalidOperationException(
                "该输入不属于任何 PGC 系列, 也不属于带分区的 UGC 合集(普通投稿), 无法使用 -S/--select-series");
        }
        if (info.Seasons.Count == 0 || string.IsNullOrWhiteSpace(info.SeriesTitle))
            throw new InvalidOperationException("该输入不属于任何 PGC 系列(番剧/电影/国创), 无法使用 -S/--select-series");

        var seriesTitle = info.SeriesTitle.Trim();

        var (all, picks) = SeriesSelectionParser.Parse(parent.SelectSeries);
        var targets = await SeriesSelection.MatchAsync(info, all, picks, SeriesSelection.FetchDetailAsync);
        if (targets.Count == 0)
        {
            Log("没有匹配到任何季, 未开始下载");
            return;
        }

        Log($"系列: {seriesTitle} (series {info.SeriesId}), 接口共 {info.Seasons.Count} 季, 本次选择 {targets.Count} 季");

        var workDir = Path.GetFullPath(Environment.CurrentDirectory);

        // 系列目录的四种来源, 关键是把"默认模板"与"用户显式模板"分开:
        // 1) 模板自己写了 <seriesTitle>: 按模板定位, 结构完全由用户控制;
        // 2) 用户显式给了 -F/-M 但没写 <seriesTitle>: 完全按模板平铺, 不自动插层、不写系列清单
        //    —— 显式模板意味着结构由用户负责, 程序再插一层只会把产物放到他没写的位置;
        // 3) 默认模板、且工作目录下已有本系列容器: 把下载并进去;
        // 4) 默认模板、且没有容器: 准备 <seriesTitle>/, 并把此前平铺的同系列季目录挪进去 ——
        //    默认模板该产出"系列/季"两层, 否则写不出系列清单, ud -ns 就无从发现新季。
        var usesSeriesLayer = SeriesOutputPlan.UsesSeriesTitle(parent.FilePattern)
            || SeriesOutputPlan.UsesSeriesTitle(parent.MultiFilePattern);
        var autoSeriesDir = ShouldPrepareSeriesDirectory(parent);
        string? seriesDir;
        var download = parent;
        if (usesSeriesLayer)
        {
            seriesDir = LocateSeriesDir(parent, info, targets, seriesTitle);
        }
        else if (!autoSeriesDir)
        {
            seriesDir = null;
        }
        else
        {
            seriesDir = SeriesOutputPlan.FindExistingSeriesDirectory(workDir, info.SeriesId, seriesTitle);
            if (seriesDir is not null)
            {
                download = parent.WithTemplatePrefix(Path.GetFileName(seriesDir));
                Log($"找到已有系列目录: {seriesDir}, 本次下载写入该目录");
            }
        }

        if (parent.OnlyShowInfo)
        {
            foreach (var target in targets)
                Log($"  season {target.Season.SeasonId}  菜单名“{target.Season.MenuTitle}”  " +
                    $"标题“{target.Detail.Title}”  选集 {DescribePages(target.Pages, parent)}");
            return;
        }

        if (seriesDir is null)
        {
            if (usesSeriesLayer)
            {
                LogWarn("模板里写了 <seriesTitle> 但拼不出样例路径, 本次不写系列级 bbdownt.json; 请检查模板");
            }
            else if (!autoSeriesDir)
            {
                LogWarn("显式指定的 -F/-M 里没有 <seriesTitle> 目录层, 本次按模板平铺, 不写系列级 bbdownt.json; "
                    + "要由程序管理系列目录请不要给 -F/-M, 或在模板里写 <seriesTitle>");
            }
            else
            {
                seriesDir = SeriesOutputPlan.EnsureSeriesDirectory(workDir, info.SeriesId, seriesTitle,
                    targets.Select(target => target.Detail).ToList());
                download = parent.WithTemplatePrefix(Path.GetFileName(seriesDir));
                Log($"模板里没有 <seriesTitle> 目录层, 已准备系列目录: {seriesDir}");
            }
        }
        if (seriesDir is not null) Log($"系列目录: {seriesDir}");

        if (seriesDir is not null)
        {
            try
            {
                var titles = targets.ToDictionary(target => target.Season.SeasonId, target => target.Detail.Title);
                SeriesMetadata.Initialize(seriesDir, info.SeriesId, seriesTitle, parent.Url, info.Seasons, titles);
            }
            catch (Exception ex)
            {
                LogWarn($"写系列 bbdownt.json 失败: {ex.Message}; 不影响媒体下载");
            }
        }

        var failed = 0;
        var done = 0;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            for (var index = 0; index < targets.Count; index++)
            {
                CallCancel.Token.ThrowIfCancellationRequested();
                if (index > 0 && parent.DelayPerVideo > 0)
                    await Task.Delay(checked(parent.DelayPerVideo * 1000), CallCancel.Token);

                var target = targets[index];
                Log($"系列 {index + 1}/{targets.Count}: {target.Detail.Title} (season {target.Season.SeasonId}), " +
                    $"选集 {DescribePages(target.Pages, parent)}");

                var child = BuildChild(download, target, workDir, seriesTitle);
                try
                {
                    await Program.ExecuteWorkAsync(child, relatedTask, batchEntry: true);
                    done++;
                    UpdateSeasonState(seriesDir, target, SeriesMetadata.StateDone, download, info, seriesTitle);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception failure)
                {
                    failed++;
                    LogError($"季下载失败 {target.Detail.Title} (season {target.Season.SeasonId}): " +
                             (Config.DEBUG_LOG ? failure.ToString() : failure.Message));
                    UpdateSeasonState(seriesDir, target, SeriesMetadata.StateFailed, download, info, seriesTitle);
                }
            }
        }
        catch (OperationCanceledException) when (CallCancel.Token.IsCancellationRequested)
        {
            Log($"已中断: 完成 {done}/{targets.Count} 季, 剩余 {targets.Count - done} 季未开始; " +
                "重跑同一条 -S 命令即从断点继续(已下载的集会跳过)");
            throw;
        }

        Log($"系列下载完成: 共 {targets.Count} 季, 成功 {targets.Count - failed}, 失败 {failed}, " +
            $"耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
        if (failed > 0)
            throw new InvalidOperationException($"系列下载完成, 其中 {failed}/{targets.Count} 季失败; 详情见前面的失败记录");
    }

    /// <summary>
    /// UGC 合集: 分区 = 季, 分区内每个视频是独立投稿。命名与目录由 UgcSeriesPlan 固定,
    /// 模板与 -p 在这里被忽略; 元数据合并进分区目录的 sources[]。
    /// </summary>
    private static async Task RunUgcAsync(MyOption parent, VInfo info, DownloadTask? relatedTask)
    {
        var seriesTitle = string.IsNullOrWhiteSpace(info.UgcSeasonTitle)
            ? $"ugc_{info.UgcSeasonId}"
            : info.UgcSeasonTitle.Trim();

        if (!string.IsNullOrEmpty(parent.FilePattern) || !string.IsNullOrEmpty(parent.MultiFilePattern))
            LogWarn("UGC 合集模式使用固定文件名([P全集序号]分区内序号 标题), 已忽略 -F/-M");
        if (parent.SelectPageSpecified)
            LogWarn("UGC 合集模式忽略 -p: 分区内选集由 -S 的 \"分区名=选集\" 指定, 每个视频内部的分P全部下载");

        var (all, picks) = SeriesSelectionParser.Parse(parent.SelectSeries);
        var sections = UgcSeriesSelection.Match(info, all, picks);
        var total = sections.Sum(section => section.Videos.Count);
        var flat = sections.Count == 1 && sections[0].DirectoryName.Length == 0;
        if (flat)
            Log($"无分区合集: {seriesTitle} (ugc {info.UgcSeasonId}), 共 {info.UgcSections[0].Episodes.Count} 个视频, " +
                $"本次选择 {total} 个");
        else
            Log($"合集: {seriesTitle} (ugc {info.UgcSeasonId}), 接口共 {info.UgcSections.Count} 个分区, " +
                $"本次选择 {sections.Count} 个分区 / {total} 个视频");

        var workDir = Path.GetFullPath(Environment.CurrentDirectory);
        string seriesDir;
        if (flat)
        {
            seriesDir = SeriesOutputPlan.FindExistingUgcPartitionDirectory(workDir, info.UgcSeasonId, seriesTitle,
                            sections[0].Section.SectionId)
                        ?? Path.Combine(workDir, SeriesOutputPlan.Clean(seriesTitle));

            // 旧版本把"正片"当普通分区, 下成了 合集名/正片/。已经下过的内容不重下: 发现旧结构就沿用,
            // 只把本次选中的视频补进去。全新的合集才平铺到合集根目录。
            var rootMetadata = BbdowntMetadataReader.TryRead(seriesDir);
            if (rootMetadata is null
                || !string.Equals(rootMetadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
            {
                var legacyDir = SeriesOutputPlan.FindChildUgcPartitionDirectory(seriesDir, info.UgcSeasonId,
                    sections[0].Section.SectionId);
                if (legacyDir is not null || (rootMetadata is not null && SeriesOutputPlan.IsSeriesMetadata(rootMetadata)))
                {
                    // 根目录已经是旧系列容器时绝不能把 partition 清单写进去覆盖它;
                    // 没有 正片/ 子目录就新建一个, 保持旧结构。
                    sections =
                    [
                        sections[0] with
                        {
                            Section = info.UgcSections[0],
                            DirectoryName = legacyDir is not null ? Path.GetFileName(legacyDir) : "正片"
                        }
                    ];
                    flat = false;
                    LogWarn(legacyDir is not null
                        ? $"检测到旧版分区目录 {legacyDir}, 本次沿用旧结构; 新合集才会平铺到合集根目录"
                        : $"检测到旧版系列清单 {seriesDir}, 本次写到 正片/ 子目录; 新合集才会平铺到合集根目录");
                }
            }
        }
        else
        {
            seriesDir = SeriesOutputPlan.FindExistingSeriesDirectory(workDir, info.UgcSeasonId, seriesTitle, "ugc")
                        ?? Path.Combine(workDir, SeriesOutputPlan.Clean(seriesTitle));
        }
        Log($"合集目录: {seriesDir}");

        if (parent.OnlyShowInfo)
        {
            foreach (var section in sections)
            {
                if (flat)
                    Log($"  无分区, {section.Videos.Count} 个视频 -> {seriesDir}");
                else
                    Log($"  分区 {section.Section.SectionId} “{section.Section.Title}” {section.Videos.Count} 个视频 -> {section.DirectoryName}");
                foreach (var video in section.Videos)
                    Log($"    [P{video.GlobalIndex}]{video.LocalIndex} {video.Episode.Title} " +
                        $"({video.Episode.Bvid}, {video.Episode.PageCount}P)");
            }
            return;
        }

        if (!flat)
        {
            try
            {
                var seasonRefs = info.UgcSections
                    .Select(section => new PgcSeasonRef(section.SectionId, section.Title, 0))
                    .ToList();
                SeriesMetadata.Initialize(seriesDir, info.UgcSeasonId, seriesTitle, parent.Url,
                    seasonRefs, new Dictionary<long, string>(), "ugc");
            }
            catch (Exception ex)
            {
                LogWarn($"写系列 bbdownt.json 失败: {ex.Message}; 不影响媒体下载");
            }
        }

        var failed = 0;
        var done = 0;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            for (var index = 0; index < sections.Count; index++)
            {
                CallCancel.Token.ThrowIfCancellationRequested();
                if (index > 0 && parent.DelayPerVideo > 0)
                    await Task.Delay(checked(parent.DelayPerVideo * 1000), CallCancel.Token);

                var section = sections[index];
                var sectionDir = flat ? seriesDir : Path.Combine(seriesDir, section.DirectoryName);
                Directory.CreateDirectory(sectionDir);
                if (flat)
                    Log($"平铺合集: {section.Videos.Count} 个视频 -> {seriesDir}");
                else
                    Log($"分区 {index + 1}/{sections.Count}: {section.Section.Title} (section {section.Section.SectionId}), " +
                        $"{section.Videos.Count} 个视频");

                var failedVideos = 0;
                foreach (var video in section.Videos)
                {
                    CallCancel.Token.ThrowIfCancellationRequested();
                    Log($"  [P{video.GlobalIndex}]{video.LocalIndex} {video.Episode.Title} ({video.Episode.Bvid})");
                    var child = BuildUgcChild(parent, video, section, sectionDir, info, seriesTitle);
                    try
                    {
                        await Program.ExecuteWorkAsync(child, relatedTask, batchEntry: true);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception failure)
                    {
                        failedVideos++;
                        failed++;
                        LogError($"视频下载失败 [P{video.GlobalIndex}]{video.LocalIndex} {video.Episode.Title}: " +
                                 (Config.DEBUG_LOG ? failure.ToString() : failure.Message));
                    }
                }

                done++;
                if (!flat)
                {
                    var state = failedVideos == 0 ? SeriesMetadata.StateDone : SeriesMetadata.StateFailed;
                    SeriesMetadata.UpdateSeason(seriesDir, section.Section.SectionId, state, section.DirectoryName,
                        null, section.Videos.Count);
                    if (failedVideos > 0)
                        LogWarn($"分区 {section.Section.Title} 有 {failedVideos}/{section.Videos.Count} 个视频失败");
                }
            }
        }
        catch (OperationCanceledException) when (CallCancel.Token.IsCancellationRequested)
        {
            Log(flat
                ? $"已中断: 完成 {done}/{sections.Count} 个合集; 重跑同一条 -S 命令即从断点继续(已下载的文件会跳过)"
                : $"已中断: 完成 {done}/{sections.Count} 个分区; 重跑同一条 -S 命令即从断点继续(已下载的文件会跳过)");
            throw;
        }

        if (flat)
            Log($"合集下载完成: 共 {total} 个视频, 失败 {failed} 个, " +
                $"耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
        else
            Log($"合集下载完成: 共 {sections.Count} 个分区 / {total} 个视频, 失败 {failed} 个, " +
                $"耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
        if (failed > 0)
            throw new InvalidOperationException($"合集下载完成, 其中 {failed}/{total} 个视频失败; 详情见前面的失败记录");
    }

    private static MyOption BuildUgcChild(MyOption parent, UgcVideoTarget video, UgcSectionTarget section,
        string sectionDir, VInfo info, string seriesTitle)
    {
        var child = parent.ForBatchVideo(video.Episode.Bvid, sectionDir);
        child.FilePattern = UgcSeriesPlan.SinglePagePattern(video.GlobalIndex, video.LocalIndex);
        child.MultiFilePattern = UgcSeriesPlan.MultiPagePattern(video.GlobalIndex, video.LocalIndex);
        child.SelectPage = "ALL";
        child.SelectPageSpecified = true;
        // 选轨表按 P 号索引; 合集里每个视频各自成一个子任务, P 号就是它自己的分P。
        // ForBatchVideo 出于通用批量的安全默认清空选轨, 系列/合集流程显式带回去。
        child.SelectVideoByPage = new Dictionary<int, int>(parent.SelectVideoByPage);
        child.SelectAudioByPage = new Dictionary<int, int>(parent.SelectAudioByPage);
        child.SelectSubtitleByPage = new Dictionary<int, HashSet<string>>(parent.SelectSubtitleByPage);
        child.SelectSeries = null;
        child.SelectSeriesSpecified = false;
        child.BbdowntJsonDir = sectionDir;
        child.Partition = new PartitionContext(sectionDir, section.Section.SectionId, section.Section.Title,
            info.UgcSeasonId, seriesTitle, parent.Url, video.GlobalIndex, video.LocalIndex);
        return child;
    }

    /// <summary>
    /// 子任务: ss 入口 + 显式选集。选集优先级 项内=选集 > 全局 -p(仅 ud -ns, -S 已与 -p 互斥) > ALL。
    /// SelectPageSpecified 必须为真, 否则 ss 会被解析成"第一集"并只下一集。
    /// </summary>
    internal static MyOption BuildChild(MyOption parent, SeriesTarget target, string workDir, string seriesTitle)
    {
        var child = parent.ForBatchVideo($"ss{target.Season.SeasonId}", workDir);
        child.SelectPage = DescribePages(target.Pages, parent);
        child.SelectPageSpecified = true;
        // 选轨表按 P 号索引: 子任务就是一季, P 号即这一季的集号, 同一份选择套到本次选中的每一季。
        // ForBatchVideo 出于通用批量的安全默认清空选轨, 系列流程显式带回去。
        child.SelectVideoByPage = new Dictionary<int, int>(parent.SelectVideoByPage);
        child.SelectAudioByPage = new Dictionary<int, int>(parent.SelectAudioByPage);
        child.SelectSubtitleByPage = new Dictionary<int, HashSet<string>>(parent.SelectSubtitleByPage);
        // ForBatchVideo 已经清空, 这里再写一次表达意图: 子任务只是一季, 不能再展开系列
        child.SelectSeries = null;
        child.SelectSeriesSpecified = false;
        child.FilePattern = ApplyTemplate(parent.FilePattern, seriesTitle, target.Detail.Title);
        child.MultiFilePattern = ApplyTemplate(parent.MultiFilePattern, seriesTitle, target.Detail.Title);
        return child;
    }

    /// <summary>
    /// 全局 -p 的回退只服务于 ud -ns(它的父选项来自 ud); -S 根命令与 -p 互斥, 由 ValidateOptions 拒绝。
    /// </summary>
    internal static string DescribePages(string? pages, MyOption parent) =>
        pages ?? (parent.SelectPageSpecified && !string.IsNullOrWhiteSpace(parent.SelectPage) ? parent.SelectPage : "ALL");

    private static string ApplyTemplate(string format, string seriesTitle, string seasonTitle) =>
        string.IsNullOrEmpty(format) ? format : SeriesOutputPlan.ApplyTemplateVariables(format, seriesTitle, seasonTitle);

    private static string? LocateSeriesDir(MyOption parent, VInfo info, IReadOnlyList<SeriesTarget> targets, string seriesTitle)
    {
        var first = targets[0];
        var template = ChooseTemplate(parent, first);
        if (string.IsNullOrEmpty(template)) return null;
        // 未开播/无正片的季 PagesInfo 为空, 没有样例分P可定位; 交给 EnsureSeriesDirectory 的目录名回退
        if (info.PagesInfo.Count == 0) return null;

        var format = SeriesOutputPlan.ApplyTemplateVariables(template, seriesTitle, first.Detail.Title);
        var sample = SeriesOutputPlan.SampleSavePath(format, first.Detail.Title, info.PagesInfo[0],
            info.PagesInfo.Count, "WEB", info.PubTime);
        return SeriesOutputPlan.LocateSeriesDirectory(sample, seriesTitle);
    }

    /// <summary>
    /// 子任务走单P还是多P模板由它自己的 PageDownloadPlan 决定, 这里只是定位系列目录,
    /// 取用户显式写过的那一个即可; 两个都写时优先多P。
    /// </summary>
    private static string ChooseTemplate(MyOption parent, SeriesTarget target) =>
        !string.IsNullOrEmpty(parent.MultiFilePattern) ? parent.MultiFilePattern
        : !string.IsNullOrEmpty(parent.FilePattern) ? parent.FilePattern
        : "";

    private static void UpdateSeasonState(string? seriesDir, SeriesTarget target, string state,
        MyOption parent, VInfo info, string seriesTitle)
    {
        if (seriesDir is null) return;
        try
        {
            var actualDir = FindSeasonDirectory(seriesDir, target.Season.SeasonId)
                            ?? GuessSeasonDirectory(parent, info, target, seriesTitle);
            SeriesMetadata.UpdateSeason(seriesDir, target.Season.SeasonId, state, actualDir, target.Detail.Title);
        }
        catch (Exception ex)
        {
            LogWarn($"更新系列 bbdownt.json 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 同名分流会把季目录改成 "原名1", 用季 json 里记的 seasonId 反查才拿得到真实目录名。
    /// </summary>
    internal static string? FindSeasonDirectory(string seriesDir, long seasonId)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(seriesDir))
            {
                var metadata = BbdowntMetadataReader.TryRead(dir);
                if (metadata is not null && metadata.SeasonId == seasonId)
                    return Path.GetFileName(dir);
            }
        }
        catch (Exception)
        {
            // 扫描失败时退回样例目录名, 不阻断下载
        }
        return null;
    }

    private static string? GuessSeasonDirectory(MyOption parent, VInfo info, SeriesTarget target, string seriesTitle)
    {
        var template = ChooseTemplate(parent, target);
        if (string.IsNullOrEmpty(template)) return null;
        // 同 LocateSeriesDir: 空分P(未开播/无正片)没有样例, 只按 seasonId 反查, 反查不到就记 null
        if (info.PagesInfo.Count == 0) return null;
        var format = SeriesOutputPlan.ApplyTemplateVariables(template, seriesTitle, target.Detail.Title);
        var sample = SeriesOutputPlan.SampleSavePath(format, target.Detail.Title, info.PagesInfo[0],
            info.PagesInfo.Count, "WEB", info.PubTime);
        return Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(sample)));
    }
}
