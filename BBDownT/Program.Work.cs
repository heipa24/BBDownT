using System;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Entity;

namespace BBDownT;

partial class Program
{
    // CLI and the serialized API worker share the same export/download result path.
    internal static async Task ExecuteWorkAsync(
        MyOption option, DownloadTask? relatedTask = null, bool batchEntry = false,
        Func<MyOption, Task<PreparedVideoDownload>>? prepare = null)
    {
        var validationError = SpaceBatchDownload.ValidateOptions(option);
        if (validationError is not null) throw new ArgumentException(validationError);
        if (SeriesBatchDownload.ValidateOptions(option) is { } seriesError)
            throw new ArgumentException(seriesError);
        // --apply-metadata 按目录扫描 sidecar 并发写回, --export-metadata-local 按目录扫描视频文件读元数据,
        // 两者都与"给出一个视频链接"的正常入口语义不符, 它们在 UpdateDownloaded.RunAsync 里分派,
        // 走到这里说明用户漏写了 ud。
        if (option.MetadataApply || option.MetadataExportLocal)
            throw new ArgumentException("--apply-metadata 与 --export-metadata-local 只能与 update-downloaded(ud) 配合使用: "
                + "它们按目录扫描整个目录树, 不接受视频链接");
        if (option.NewSeasons)
            throw new ArgumentException("-ns/--new-seasons 只能与 update-downloaded(ud) 配合使用: 它按系列目录重读菜单, 不接受视频链接");
        // 阶段边界: 失败补打只覆盖当前视频/任务, 不带入上一个任务的调试信息
        Logger.ClearRecentDebugLines();
        var prepared = await (prepare ?? PrepareVideoAsync)(option);
        var info = prepared.Info;
        if (relatedTask is not null && !batchEntry)
        {
            if (string.IsNullOrEmpty(relatedTask.Aid)) relatedTask.SetAid(prepared.Aid);
            relatedTask.SetMetadata(info.Title, info.Pic, info.PubTime);
        }

        if (info is SpaceVideoInfo space)
        {
            await SpaceBatchDownload.HandleExportAsync(
                space.UrlListFilePath, option,
                child => ExecuteWorkAsync(child, relatedTask, batchEntry: true, prepare: prepare), relatedTask);
            return;
        }

        if (option.DownloadAll)
            throw new InvalidOperationException("该输入未解析为UP主投稿清单，无法执行 --download-all");
        await prepared.Download(relatedTask);
    }

    private static async Task<PreparedVideoDownload> PrepareVideoAsync(MyOption option)
    {
        var (encodingPriority, dfnPriority, firstEncoding, downloadDanmaku, downloadDanmakuFormats,
            input, savePathFormat, lang, aidOri, delay) = SetUpWork(option);
        var (fetchedAid, info, apiType) = await GetVideoInfoAsync(option, aidOri, input);
        // 系列模式: 输入的链接只用来定位系列, 真正的下载按 -S 选出的季逐个子任务执行
        if (option.SelectSeriesSpecified)
        {
            return new PreparedVideoDownload(fetchedAid, info,
                task => SeriesBatchDownload.RunAsync(option, info, task));
        }
        return new PreparedVideoDownload(fetchedAid, info, task => DownloadPagesAsync(option,
            info, encodingPriority, dfnPriority, firstEncoding,
            downloadDanmaku, downloadDanmakuFormats, input, savePathFormat, lang,
            fetchedAid, delay, apiType, task));
    }
}

internal sealed record PreparedVideoDownload(string Aid, VInfo Info, Func<DownloadTask?, Task> Download);
