using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Util;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT;

// Owns serial scheduling, archive outcomes and cross-page fault tolerance only.
// Network, files, credentials, selection and per-page retries belong to the
// injected page operation. A page that ultimately fails is recorded and the
// remaining pages still run; failures are reported once at the end.
internal sealed class PageDownloadRunner(
    Func<string, bool> isArchived,
    Action<string> archive,
    Func<int, Task> delayMilliseconds,
    Action<string> log)
{
    internal async Task RunAsync(
        List<Page> pages, bool saveArchives, int delaySeconds,
        Func<Page, Task<DownloadPageOutcome>> downloadPage, IReadOnlyCollection<Page>? allPages = null,
        CancellationToken cancel = default)
    {
        // 调用方没显式给 token 时接中断闸门
        if (!cancel.CanBeCanceled) cancel = CallCancel.Token;
        // A legacy AID cannot prove completion of every page. Only the original
        // unfiltered list can confirm that an AID still represents one page.
        var legacySinglePageAids = allPages?.GroupBy(page => page.aid)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet()
            ?? new HashSet<string>();
        var failedPages = new List<string>();
        var failedDebugSections = new List<string>();
        var done = 0;
        // done 只代表"跑完并拿到了结果", 抛异常的分P不计入, 所以成功数要单列一个计数器
        var succeeded = 0;
        var skipped = 0;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            foreach (var page in pages)
            {
                cancel.ThrowIfCancellationRequested();
                // Preserve the existing wait before every selected page, including
                // the first page and pages subsequently skipped by the archive check.
                if (pages.Count > 1 && delaySeconds > 0)
                {
                    log($"停顿{delaySeconds}秒...");
                    await delayMilliseconds(delaySeconds * 1000);
                }
                log($"开始解析P{page.index}: {page.aid}... ({pages.IndexOf(page) + 1} of {pages.Count})");

                var archiveKey = $"{page.aid}:{page.cid}";
                if (saveArchives && (isArchived(archiveKey)
                    || (legacySinglePageAids.Contains(page.aid) && isArchived(page.aid))))
                {
                    log($"P{page.index}已下载过, 跳过下载...");
                    skipped++;
                    continue;
                }

                DownloadPageOutcome outcome;
                try
                {
                    outcome = await downloadPage(page);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 单个分P失败(如需会员、CDN 持续不可用)不该牵连后面的分P: 记录后继续, 失败分P不写归档。
                    log($"P{page.index} 下载失败: {ex.Message}");
                    failedPages.Add($"P{page.index}");
                    failedDebugSections.Add(FormatStageDebugLines(page.index, Logger.DrainRecentDebugLines()));
                    continue;
                }
                done++;
                if (!outcome.IsSuccessful())
                {
                    log($"P{page.index} 下载失败");
                    failedPages.Add($"P{page.index}");
                    failedDebugSections.Add(FormatStageDebugLines(page.index, Logger.DrainRecentDebugLines()));
                    continue;
                }

                if (saveArchives && outcome.ShouldArchive())
                    archive(archiveKey);
                succeeded++;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 中断不是失败: 已完成的分P已写归档, 重跑同一条命令会跳过它们, 剩下的从断点继续
            log($"已中断：完成 {done}/{pages.Count} 个分P，剩余 {pages.Count - done} 个未开始"
                + "，已下载的分片与临时文件都保留，重跑同一条命令即从断点继续"
                + $"，耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
            throw;
        }

        stopwatch.Stop();
        // 收尾必须在抛异常之前打完: 顶层用 Environment.Exit, 会跳过所有 finally。
        // 有分P失败时不写"完成", 免得整段输出看起来像全跑通了。
        log($"{(failedPages.Count > 0 ? "任务结束" : "任务完成")}：共 {pages.Count} 个分P，成功 {succeeded}"
            + $"，失败 {failedPages.Count}，跳过 {skipped}"
            + $"，耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");

        // 仍要让调用方(与退出码)知道有分P没跑完, 批量任务不会把部分失败当成功。
        if (failedPages.Count > 0)
            throw new PageFailuresException(
                $"共{failedPages.Count}个分P下载失败: {string.Join(", ", failedPages)}",
                failedDebugSections.Where(section => section.Length > 0).ToList());
    }

    private static string FormatStageDebugLines(int pageIndex, string debugLines) =>
        debugLines.Length == 0 ? "" : $"P{pageIndex} 的调试信息:{Environment.NewLine}{debugLines}";
}

/// <summary>
/// 分P汇总失败。顺带带上各失败分P出事前的调试信息, 顶层补打时才不会错打成缓冲区里最后活动的行
/// (多P场景下最后跑完的往往是成功的分P)。
/// </summary>
internal sealed class PageFailuresException(string message, IReadOnlyList<string> stageDebugSections)
    : InvalidOperationException(message)
{
    internal IReadOnlyList<string> StageDebugSections { get; } = stageDebugSections;
}
