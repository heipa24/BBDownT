using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.BBDownTUtil;
using static BBDownT.Core.Logger;
using System.Linq;
using System.Text.RegularExpressions;
using BBDownT.Core;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using static BBDownT.BBDownTDownloadUtil;

namespace BBDownT;

internal partial class Program
{
    /// <summary>
    /// 保护 bbdownt.json 的读-改-写, 避免多P(或并发任务)交叉覆盖同一份元数据
    /// </summary>
    private static readonly object BbdowntMetadataLock = new();

    /// <summary>
    /// 本次下载的方式标记, 供 update-downloaded 追更时复原当初的参数。
    /// 两者都为 null 表示本次没有可记录的用法, 不覆盖已写入的历史标记。
    /// Partition 非空表示本次是 UGC 合集的分区子任务, 元数据要合并进分区清单而不是普通 bbdownt.json。
    /// </summary>
    internal readonly record struct BbdowntMarkers(string? SelectPage, string? DanmakuFormats, PartitionContext? Partition = null);

    /// <summary>
    /// 组装本次下载的用法标记：只有显式给了 -p、且真的下了弹幕时才记录，缺省保留目录里已有的值。
    /// </summary>
    internal static BbdowntMarkers BuildBbdowntMarkers(MyOption myOption, bool downloadDanmaku, BBDownTDanmakuFormat[] formats) => new(
        myOption.SelectPageSpecified ? myOption.SelectPage : null,
        downloadDanmaku ? string.Join(',', formats.Select(f => f.ToString().ToLower())) : null,
        myOption.Partition);

    /// <summary>
    /// bbdownt.json 顶层 media 对象的来源：全部取自 view/season 接口的 Page 数据，不经过 playurl，
    /// 因此不依赖会员权限, 试看响应也能正常写出。
    /// </summary>
    internal sealed record BbdowntMediaInfo(string? Aid, string? Bvid, string? Epid, string? OwnerName, long? PubTime);

    /// <summary>
    /// 分P的流级信息, 全部来自 playurl 选中的轨道。试看响应里的这些值不代表当初下载时的流,
    /// 所以 includeStream=false 时整体缺席(已记录的旧值由合并逻辑保留)。
    /// </summary>
    internal sealed record BbdowntStreamInfo(string? Quality, string? Fps, string? VideoCodecs, string? AudioCodecs);

    /// <summary>
    /// bbdownt.json 顶层 download 对象: 可重放的下载参数快照, 供未来追更/脚本复原当初的下载方式。
    /// 默认值(空串/false)不落盘, 缺省即默认。
    /// </summary>
    internal sealed record BbdowntDownloadOptions(
        string? FilePattern, string? MultiFilePattern, string? EncodingPriority, string? DfnPriority,
        string? AudioLanguage, string? SubtitleLanguage, bool UseAria2c)
    {
        internal static BbdowntDownloadOptions From(MyOption o) => new(
            o.FilePattern, o.MultiFilePattern, o.EncodingPriority, o.DfnPriority,
            o.AudioLanguage, o.SubtitleLanguage, o.UseAria2c);
    }

    /// <summary>
    /// 写 bbdownt.json 所需的分P级上下文: media/download 快照 + 本分P的流级信息(可为 null)。
    /// </summary>
    internal sealed record BbdowntPageDetails(BbdowntMediaInfo? Media, BbdowntStreamInfo? Stream, BbdowntDownloadOptions? Download)
    {
        /// <summary>
        /// includeStream=false 表示本次没有可信的流信息(试看响应或未走 playurl), 流级键一律不写。
        /// </summary>
        internal static BbdowntPageDetails From(Page p, Video? video, Audio? audio, bool includeStream, MyOption? option) => new(
            new BbdowntMediaInfo(p.aid, p.bvid, p.epid, p.ownerName, p.pubTime),
            includeStream && video is not null
                ? new BbdowntStreamInfo(video.dfn, video.fps, video.codecs, audio?.codecs)
                : null,
            option is null ? null : BbdowntDownloadOptions.From(option));
    }

    /// <summary>
    /// pages[] 里一个分P条目的本次写值: file/xml/ass 为产物映射(缺省保留旧值),
    /// title/cid/dur/res 为 view 级分P数据(始终可写)。
    /// </summary>
    internal readonly record struct BbdowntPageUpdate(
        int Page, string? Title, string? Cid, int? Dur, string? Res, string? File, string? Xml, string? Ass, string? Proto);

    /// <summary>
    /// selectPage 的 ALL 是"这套内容当初按全集下载"的追更凭证，一旦被记下就不该因为某次 -p 3 的单集重跑而降级；
    /// 反过来，把窄范围记成 ALL 才是需要修正的方向。
    /// </summary>
    internal static bool ShouldRecordSelectPage(string? recorded, string? incoming) =>
        !string.IsNullOrWhiteSpace(incoming)
        && (UpdateDownloaded.IsAllPages(incoming) || !UpdateDownloaded.IsAllPages(recorded));

    /// <summary>
    /// 写出/合并 bbdownt.json 元数据(来源链接 + 分P文件映射 + 下载用法标记 + v2 媒体/下载参数快照)
    /// 到输出文件所在目录, 供后续更新脚本定位来源。
    /// 尽力而为: 任何异常静默吞掉, 绝不影响下载主流程。
    /// </summary>
    internal static void WriteBbdowntMetadata(string savePath, string sourceId, string title, Page p, BbdowntMarkers markers, BbdowntPageDetails? details,
        long seasonId = 0, int showSeasonType = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(savePath)) return;
            var dir = Path.GetDirectoryName(Path.GetFullPath(savePath));
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var baseName = Path.GetFileNameWithoutExtension(savePath);
            var xmlPath = Path.ChangeExtension(savePath, ".xml");
            var assPath = Path.ChangeExtension(savePath, ".ass");
            var protoPath = Path.ChangeExtension(savePath, ".proto");

            var update = new BbdowntPageUpdate(
                p.index, p.title, p.cid, p.dur, p.res,
                Path.GetFileName(savePath),
                File.Exists(xmlPath) ? baseName + ".xml" : null,
                File.Exists(assPath) ? baseName + ".ass" : null,
                File.Exists(protoPath) ? baseName + ".proto" : null);

            // UGC 合集的分区子任务: 一个分区多个视频共用一份 bbdownt.json, 按 bvid 合并
            if (markers.Partition is { } partition)
            {
                PartitionMetadata.Update(partition, p, title, [update], markers, details);
                return;
            }

            UpdateBbdowntMetadata(dir, sourceId, title, markers, details, [update], seasonId, showSeasonType);
        }
        catch
        {
            // 元数据写入失败不影响下载
        }
    }

    /// <summary>
    /// 读-改-写 bbdownt.json 的核心: 合并来源、用法标记、v2 媒体/下载参数快照与分P条目。
    /// pageUpdates 里本次没给出的键一律保留旧值(如 json-only 不写 file、试看响应不写流级键);
    /// 双方都不认识的键(顶层与分P条目两级)原样保留, 保证外部脚本写入的扩展数据不被洗掉。
    /// </summary>
    internal static void UpdateBbdowntMetadata(string dir, string? sourceId, string? title,
        BbdowntMarkers markers, BbdowntPageDetails? details, IReadOnlyList<BbdowntPageUpdate> pageUpdates,
        long seasonId = 0, int showSeasonType = 0)
    {
        lock (BbdowntMetadataLock)
        {
            var metaPath = Path.Combine(dir, BbdowntMetadataReader.FileName);
            JsonObject root;
            if (File.Exists(metaPath))
            {
                try { root = JsonNode.Parse(File.ReadAllText(metaPath))!.AsObject(); }
                catch { root = new JsonObject(); }
            }
            else
            {
                root = new JsonObject();
            }

            root["version"] = 2;
            root["sourceId"] = sourceId ?? "";
            if (!string.IsNullOrWhiteSpace(sourceId))
            {
                var sid = sourceId.Trim();
                if (sid.StartsWith("http", StringComparison.OrdinalIgnoreCase)) root["url"] = sid;
                else if (sid.StartsWith("ss", StringComparison.OrdinalIgnoreCase) || sid.StartsWith("ep", StringComparison.OrdinalIgnoreCase)) root["url"] = $"https://www.bilibili.com/bangumi/play/{sid}";
                else if (sid.StartsWith("BV", StringComparison.OrdinalIgnoreCase)) root["url"] = $"https://www.bilibili.com/video/{sid}/";
                else if (sid.StartsWith("av", StringComparison.OrdinalIgnoreCase)) root["url"] = $"https://www.bilibili.com/video/{sid}";
            }
            if (!string.IsNullOrWhiteSpace(title)) root["title"] = title;
            // 同名作品分流要用季节身份: 只写本次真正拿到的值, 取不到时保留旧记录, 旧版本读到缺键也照旧反查
            if (seasonId > 0) root["seasonId"] = seasonId;
            if (showSeasonType > 0) root["showSeasonType"] = showSeasonType;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
            // 只在本次确实用了 -p / -dd 时记录, 缺省保留旧值: 一次不带 -dd 的重跑不该把弹幕标记洗掉
            if (!string.IsNullOrWhiteSpace(markers.DanmakuFormats)) root["danmakuFormats"] = markers.DanmakuFormats;
            // 单独补下某一集(-p 5)不该把"这套是按全集下载的"抹掉, 否则该目录下次不会自动追更
            var recordedPage = root["selectPage"] is JsonValue pageNode && pageNode.TryGetValue<string>(out var pageText) ? pageText : null;
            if (ShouldRecordSelectPage(recordedPage, markers.SelectPage)) root["selectPage"] = markers.SelectPage;

            // media: view 级元数据, 合并进既有子对象, 未知键保留
            var media = root["media"] as JsonObject ?? new JsonObject();
            if (details?.Media is { } m)
            {
                SetIfHasText(media, "aid", m.Aid);
                SetIfHasText(media, "bvid", m.Bvid);
                SetIfHasText(media, "epid", m.Epid);
                SetIfHasText(media, "ownerName", m.OwnerName);
                if (m.PubTime is > 0) media["pubTime"] = (JsonNode)JsonValue.Create(m.PubTime.Value);
            }
            if (media.Count > 0) root["media"] = media;

            // download: 可重放参数快照, "最新非默认值覆盖"; 默认值(空串/false)不落盘
            var download = root["download"] as JsonObject ?? new JsonObject();
            if (details?.Download is { } d)
            {
                SetIfHasText(download, "filePattern", d.FilePattern);
                SetIfHasText(download, "multiFilePattern", d.MultiFilePattern);
                SetIfHasText(download, "encodingPriority", d.EncodingPriority);
                SetIfHasText(download, "dfnPriority", d.DfnPriority);
                SetIfHasText(download, "audioLanguage", d.AudioLanguage);
                SetIfHasText(download, "subtitleLanguage", d.SubtitleLanguage);
                if (d.UseAria2c) download["aria2c"] = true;
            }
            if (download.Count > 0) root["download"] = download;

            var pages = root["pages"] as JsonArray ?? new JsonArray();
            foreach (var update in pageUpdates)
            {
                var replacedIdx = -1;
                for (int i = 0; i < pages.Count; i++)
                {
                    if (pages[i] is JsonObject o && o["page"] is JsonValue pv1 && pv1.TryGetValue<int>(out var curPage) && curPage == update.Page)
                    {
                        replacedIdx = i;
                        break;
                    }
                }
                // 替换条目时克隆旧对象再覆盖: 本次没写的键(如 file/xml/ass、旧流级信息)与未知键都随克隆保留
                var entry = replacedIdx >= 0 && pages[replacedIdx] is JsonObject old
                    ? (JsonObject)old.DeepClone()
                    : new JsonObject();
                entry["page"] = update.Page;
                SetIfHasText(entry, "file", update.File);
                SetIfHasText(entry, "xml", update.Xml);
                SetIfHasText(entry, "ass", update.Ass);
                SetIfHasText(entry, "proto", update.Proto);
                SetIfHasText(entry, "title", update.Title);
                SetIfHasText(entry, "cid", update.Cid);
                SetIfHasText(entry, "res", update.Res);
                if (update.Dur is > 0) entry["dur"] = (JsonNode)JsonValue.Create(update.Dur.Value);
                if (details?.Stream is { } s)
                {
                    SetIfHasText(entry, "quality", s.Quality);
                    SetIfHasText(entry, "fps", s.Fps);
                    SetIfHasText(entry, "codecs", s.VideoCodecs);
                    SetIfHasText(entry, "audioCodecs", s.AudioCodecs);
                }
                // 显式转成 JsonNode, 走非泛型 Add, 避免 AOT/裁剪分析告警
                if (replacedIdx >= 0) pages[replacedIdx] = (JsonNode)entry; else pages.Add((JsonNode)entry);
            }
            var sorted = pages.OfType<JsonObject>().OrderBy(o => o["page"] is JsonValue pv2 && pv2.TryGetValue<int>(out var pn) ? pn : int.MaxValue).ToList();
            var newPages = new JsonArray();
            foreach (var o in sorted) newPages.Add((JsonNode)o.DeepClone());
            root["pages"] = newPages;

            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            MediaOutput.Write(metaPath, staged =>
            {
                File.WriteAllText(staged, json);
                return 0;
            });
        }
    }

    private static void SetIfHasText(JsonObject obj, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) obj[key] = value;
    }

    /// <summary>
    /// --json-only 模式: 只把 bbdownt.json 更新/补全到最新结构, 不调 playurl、不写任何媒体文件。
    /// 数据全部来自 view/season 接口(Page), 因此大会员过期后依然可以完成旧目录迁移;
    /// 产物映射(file/xml/ass)与流级信息本次缺席, 由合并逻辑保留旧值。
    /// </summary>
    internal static void UpdateBbdowntJsonOnly(MyOption myOption, VInfo vInfo, IReadOnlyList<Page> pages,
        string savePathFormat, string input, string apiType)
    {
        try
        {
            if (pages.Count == 0) return;
            var first = pages[0];

            // UGC 分区子任务: 只登记本视频, 合并进分区清单
            if (myOption.Partition is { } partition)
            {
                var partitionUpdates = pages
                    .Select(pg => new BbdowntPageUpdate(pg.index, pg.title, pg.cid, pg.dur, pg.res, null, null, null, null))
                    .ToList();
                var partitionPath = Path.Combine(partition.Directory, BbdowntMetadataReader.FileName);
                if (myOption.OnlyShowInfo)
                {
                    Log($"[干跑] 将更新 {partitionPath}: {pages.Count} 个分P (不下载媒体)");
                    return;
                }
                var partitionDetails = BbdowntPageDetails.From(first, null, null, includeStream: false, myOption);
                PartitionMetadata.Update(partition, first, ResolvePageTitle(vInfo, first), partitionUpdates,
                    new BbdowntMarkers("ALL", null, partition), partitionDetails);
                Log($"已更新 {partitionPath}: {partitionUpdates.Count} 个分P (不下载媒体)");
                return;
            }

            string dir;
            if (!string.IsNullOrWhiteSpace(myOption.BbdowntJsonDir))
            {
                // ud 场景: 直接写回当初发现 bbdownt.json 的目录, 免疫文件名模板漂移
                dir = myOption.BbdowntJsonDir;
            }
            else
            {
                var title = ResolvePageTitle(vInfo, first);
                if (title.EndsWith('.')) title += "_fix";
                if (title.StartsWith('.')) title = "_" + title;
                var savePath = FormatSavePath(savePathFormat, title, null, null, first, vInfo.PagesInfo.Count, apiType, vInfo.PubTime);
                dir = Path.GetDirectoryName(Path.GetFullPath(savePath)) ?? "";
            }
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            if (myOption.OnlyShowInfo)
            {
                Log($"[干跑] 将更新 {Path.Combine(dir, BbdowntMetadataReader.FileName)}: {pages.Count} 个分P (不下载媒体)");
                return;
            }

            var details = BbdowntPageDetails.From(first, null, null, includeStream: false, myOption);
            var updates = pages.Select(pg => new BbdowntPageUpdate(pg.index, pg.title, pg.cid, pg.dur, pg.res, null, null, null, null)).ToList();
            // 迁移不改写用法标记: selectPage/danmakuFormats 保留目录里的历史值
            UpdateBbdowntMetadata(dir, input, ResolvePageTitle(vInfo, first), default, details, updates,
                vInfo.SeasonId, vInfo.ShowSeasonType);
            Log($"已更新 {Path.Combine(dir, BbdowntMetadataReader.FileName)}: {updates.Count} 个分P (不下载媒体)");
        }
        catch (Exception ex)
        {
            LogWarn($"更新 bbdownt.json 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// --export-metadata: 把已存在成片的元数据写到视频外部(&lt;视频名&gt;.meta.json 与 &lt;视频名&gt;.meta/ 附属目录),
    /// 不下载媒体、不重写视频。写出内容与 --metadata-only 一次刷新所用的入参一一对应,
    /// 因此 --apply-metadata 只读这些文件即可, 不必再为取标签读一遍原文件。
    /// 尽力而为: 单个分P失败只记日志, 绝不让整批导出中断。
    /// </summary>
    /// <param name="aidOri">原始输入串(如 <c>ep:259654</c>): 播放接口要靠它认出番剧, 不能换成 <c>p.aid</c>。</param>
    internal static async Task ExportMetadataSidecars(MyOption myOption, VInfo vInfo, IReadOnlyList<Page> pages,
        string savePathFormat, string input, string apiType, string lang, string aidOri, string? firstEncoding,
        Func<string, string, Task>? downloadCover = null, Func<string[], string?>? readProbe = null,
        Func<string, string, Task<List<ViewPoint>>>? fetchPoints = null,
        Func<Page, string, Task<List<SidecarSubtitle>>>? saveSubtitles = null,
        Func<Page, Task<List<ViewPoint>>>? fetchClipPoints = null)
    {
        downloadCover ??= (url, path) => DownloadFileAsync(url, path, new DownloadConfig());
        fetchPoints ??= FetchPointsAsync;
        saveSubtitles ??= (page, assets) => ExportSidecarSubtitlesAsync(myOption, page, assets);
        // 番剧的 Main/Intro/Outro 与"铺满整集"只存在于播放响应的 clip_info(见 devdocs/bangumi-chapters.md),
        // 与混流路径的 FetchTracks 同一入口; 这里只需要分段, 因此 qn 用默认、不指定配音语言。
        fetchClipPoints ??= async page => (await Parser.ExtractTracksAsync(aidOri, page.aid, page.cid, page.epid,
            myOption.UseTvApi, myOption.UseIntlApi, myOption.UseAppApi, firstEncoding ?? string.Empty, "0",
            null)).ExtraPoints;
        var pagesCount = vInfo.PagesInfo.Count;
        var written = 0;
        var skipped = 0;
        var cancel = CallCancel.Token;
        try
        {
            foreach (var p in pages)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    if (await ExportOnePageSidecar(myOption, vInfo, p, pagesCount, savePathFormat, input, apiType,
                            lang, downloadCover, readProbe, fetchPoints, saveSubtitles, fetchClipPoints))
                        written++;
                    else
                        skipped++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    skipped++;
                    LogWarn($"导出 P{p.index} 的外挂元数据失败: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 每个 sidecar 都是单独一次原子写: 已写出的都在盘上, 未写的重跑即可
            Log($"已中断：已写出 {written} 个 sidecar，剩余 {pages.Count - written - skipped} 个未导出"
                + "，重跑同一条 --export-metadata 即从断点继续");
            throw;
        }
        Log($"外挂元数据导出完成：写出 {written} 个 sidecar, 跳过 {skipped} 个, 共 {pages.Count} 页 (未改动任何视频文件)");
        if (written == 0)
        {
            LogWarn(pages.Count == 0
                ? "本目录一页都没处理: 接口返回的分P与 bbdownt.json 记载的页号没有交集(撤集、ss 重新映射到别的季都会这样), 请核对 bbdownt.json 的 pages 与来源链接"
                : "本目录没写出任何 sidecar: 逐页跳过原因见上面的每页日志");
        }
    }

    private static async Task<bool> ExportOnePageSidecar(MyOption myOption, VInfo vInfo, Page p, int pagesCount,
        string savePathFormat, string input, string apiType, string lang,
        Func<string, string, Task> downloadCover, Func<string[], string?>? readProbe,
        Func<string, string, Task<List<ViewPoint>>> fetchPoints,
        Func<Page, string, Task<List<SidecarSubtitle>>> saveSubtitles,
        Func<Page, Task<List<ViewPoint>>> fetchClipPoints)
    {
        var target = ResolveSidecarTargetPath(myOption, vInfo, p, pagesCount, savePathFormat, apiType);
        if (target.Path is null)
        {
            Log($"跳过 P{p.index}: 找不到已存在的输出文件, 试过 {target.Attempts}");
            return false;
        }

        var videoPath = target.Path;
        var sidecarPath = MetadataSidecarIO.SidecarPathFor(videoPath);
        if (myOption.OnlyShowInfo)
        {
            Log($"[干跑] 将写出 {sidecarPath} (不下载、不改动视频)");
            return true;
        }

        // 原文件的容器/流级标签要在导出时就读回来: 刷新写 -map_metadata -1 关闭继承,
        // 音频语言、字幕标题这类接口拿不到的标签只能靠它透传, 否则写回阶段无法保住。
        var original = MediaProbe.ReadTags(videoPath, readProbe);
        if (original is null)
            LogWarn($"{videoPath} 未能用 ffprobe 读回原有标签(缺少 ffprobe 或文件不可读), sidecar 只含接口信息");
        if (IsDurationShorterThanEpisode(original?.DurationSeconds, p.dur))
        {
            LogWarn($"跳过 P{p.index}: {videoPath} 时长不足整集 {FormatTime(p.dur)}, 更像旧版本留下的试看片段; 请先去掉 --export-metadata 重新下载");
            return false;
        }

        var assetDir = MetadataSidecarIO.AssetDirFor(videoPath);
        // 附属目录整体重建: 上游已撤掉的字幕不该残留在下一次写回里
        if (Directory.Exists(assetDir)) Directory.Delete(assetDir, true);
        Directory.CreateDirectory(assetDir);

        var title = NormalizePageTitle(ResolvePageTitle(vInfo, p));
        var episodeId = (pagesCount > 1 || (vInfo.IsBangumi && !vInfo.IsBangumiEnd)) ? p.title : "";
        var description = string.IsNullOrEmpty(p.desc) ? vInfo.Desc : p.desc;

        // 三层来源, 顺序与混流路径逐字一致(Program.cs:727 然后 :805-808, 最后 UpdateMetadata:320):
        // 1) player 接口的 view_points(普通视频才有); 2) 播放响应的 clip_info(番剧的 Main/Intro/Outro
        // 与"铺满整集"只在这里, 见 devdocs/bangumi-chapters.md); 3) 文件里已有的章节。
        // 少了第 2 层, 番剧就会一路退到第 3 层, 把改名之前留下的"正片"/空标题原样抄进 sidecar。
        var chapters = await fetchPoints(p.cid, p.aid);
        if (chapters.Count == 0)
        {
            try
            {
                chapters = await fetchClipPoints(p);
            }
            catch (Exception ex)
            {
                LogWarn($"P{p.index} 取播放接口分段失败, 章节沿用原有值: {ex.Message}");
            }
        }
        if (chapters.Count == 0) chapters = original?.Chapters ?? [];

        var subtitles = await saveSubtitles(p, assetDir);
        var coverFileName = await ExportSidecarCoverAsync(myOption, vInfo, p, assetDir, downloadCover);

        MetadataSidecarIO.Write(new MetadataSidecar
        {
            SidecarPath = sidecarPath,
            VideoPath = videoPath,
            AssetDir = assetDir,
            VideoFileName = Path.GetFileName(videoPath),
            VideoSizeBytes = new FileInfo(videoPath).Length,
            UpdatedAt = DateTimeOffset.Now,
            SourceUrl = input,
            Page = p.index,
            DurationSeconds = original?.DurationSeconds ?? 0,
            Title = title,
            EpisodeTitle = episodeId,
            Artist = p.ownerName ?? "",
            Description = description,
            Language = lang,
            // 与 --metadata-only 一致用分P发布时间(首次混流用的是 vInfo.PubTime), 保证两条路径写出同一个 creation_time
            PubTime = p.pubTime,
            SimplyMux = myOption.SimplyMux,
            CoverFileName = coverFileName,
            CoverUrl = string.IsNullOrEmpty(vInfo.Pic) ? p.cover ?? "" : vInfo.Pic,
            Subtitles = subtitles,
            Chapters = chapters,
            FormatTags = original?.FormatTags ?? [],
            Streams = original?.Streams ?? []
        });
        Log($"已导出 P{p.index} 的外挂元数据: {Path.GetFileName(sidecarPath)}"
            + (coverFileName.Length > 0 ? " (含封面)" : "")
            + $" 字幕 {subtitles.Count} 条, 章节 {chapters.Count} 个");
        return true;
    }

    /// <summary>
    /// sidecar 的目标成片文件名优先取 bbdownt.json 里 pages[].file 记下的原名(免疫 -F/-M 模板漂移),
    /// 没有记录或记录已失效时退回与 --metadata-only 相同的拼名算法(按当前模板, 不带轨道占位符)。
    /// 两个候选的完整路径都要带回去: 集数没下过、模板与当初不一致、bbdownt.json 记的是旧名字这三种情况
    /// 在日志里长得一模一样, 没有路径就没法定位。
    /// </summary>
    internal readonly record struct SidecarTarget(string? Path, string Attempts);

    internal static SidecarTarget ResolveSidecarTargetPath(MyOption myOption, VInfo vInfo, Page p, int pagesCount,
        string savePathFormat, string apiType)
    {
        var attempts = new List<string>();
        if (myOption.UpdateRecordedFiles != null
            && myOption.UpdateRecordedFiles.TryGetValue(p.index, out var recorded)
            && !string.IsNullOrWhiteSpace(recorded))
        {
            var dir = string.IsNullOrWhiteSpace(myOption.BbdowntJsonDir)
                ? Environment.CurrentDirectory
                : myOption.BbdowntJsonDir;
            var recordedPath = Path.GetFullPath(Path.Combine(dir, recorded));
            if (IsUsableArtifact(recordedPath)) return new SidecarTarget(recordedPath, $"bbdownt.json 记录的 {recordedPath}");
            attempts.Add($"bbdownt.json 记录的 {recordedPath}");
        }

        var savePath = BuildMetadataRefreshPath(myOption, new ParsedResult(), savePathFormat,
            NormalizePageTitle(ResolvePageTitle(vInfo, p)), p, pagesCount, apiType, vInfo.PubTime, null, vInfo);
        var candidate = Path.GetFullPath(savePath);
        if (IsUsableArtifact(candidate)) return new SidecarTarget(candidate, $"按模板拼出的 {candidate}");
        attempts.Add($"按模板拼出的 {candidate}");
        return new SidecarTarget(null, string.Join(" 与 ", attempts));
    }

    private static string NormalizePageTitle(string title)
    {
        // 与 DownloadPageAsync 里的目录名异常处理保持一致, 否则拼出的路径与实际落盘的名字不同
        if (title.EndsWith('.')) title += "_fix";
        if (title.StartsWith('.')) title = "_" + title;
        return title;
    }

    private static async Task<List<SidecarSubtitle>> ExportSidecarSubtitlesAsync(MyOption myOption, Page p, string assetDir)
    {
        var saved = new List<SidecarSubtitle>();
        if (myOption.SkipSubtitle) return saved;
        try
        {
            var available = await SubUtil.GetSubtitlesAsync(p.aid, p.cid, p.epid, p.index, myOption.UseIntlApi);
            var chosen = SubtitleSelection.Choose(available, myOption, Console.In, Console.Out);
            var ordinal = 0;
            foreach (var subtitle in chosen)
            {
                var extension = Path.GetExtension(subtitle.path);
                if (extension is not (".srt" or ".ass")) extension = ".srt";
                // 附属文件按序号命名: lan 里可能带 '/', 大小写也不稳, 序号让写读两侧的顺序天然一致
                var fileName = $"sub-{++ordinal}{extension}";
                await SubUtil.SaveSubtitleAsync(subtitle.url, Path.Combine(assetDir, fileName));
                saved.Add(new SidecarSubtitle(fileName, subtitle.lan));
            }
        }
        catch (Exception ex)
        {
            LogWarn($"P{p.index} 字幕导出失败, sidecar 不含字幕: {ex.Message}");
        }
        return saved;
    }

    private static async Task<string> ExportSidecarCoverAsync(MyOption myOption, VInfo vInfo, Page p,
        string assetDir, Func<string, string, Task> downloadCover)
    {
        if (myOption.SkipCover) return "";
        var coverUrl = string.IsNullOrEmpty(vInfo.Pic) ? p.cover : vInfo.Pic;
        if (string.IsNullOrWhiteSpace(coverUrl)) return "";
        try
        {
            var extension = Path.GetExtension(coverUrl);
            if (string.IsNullOrEmpty(extension)) extension = ".jpg";
            var fileName = $"cover{extension}";
            await downloadCover(coverUrl, Path.Combine(assetDir, fileName));
            return fileName;
        }
        catch (Exception ex)
        {
            LogWarn($"P{p.index} 封面导出失败, sidecar 不含封面: {ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// 兼容旧版本命令行参数并给出警告
    /// </summary>
    /// <param name="myOption"></param>
    internal static void HandleDeprecatedOptions(MyOption myOption)
    {
        if (myOption.AddDfnSubfix)
        {
            LogWarn("--add-dfn-subfix 已被弃用, 建议使用 --file-pattern/-F 或 --multi-file-pattern/-M 来自定义输出文件名格式");
            if (string.IsNullOrEmpty(myOption.FilePattern) && string.IsNullOrEmpty(myOption.MultiFilePattern))
            {
                SinglePageDefaultSavePath += "[<dfn>]";
                MultiPageDefaultSavePath += "[<dfn>]";
                LogWarn($"已切换至 -F \"{SinglePageDefaultSavePath}\" -M \"{MultiPageDefaultSavePath}\"");
            }
        }
        if (myOption.Aria2cProxy != "")
        {
            LogWarn("--aria2c-proxy 已被弃用, 请使用 --aria2c-args 来设置aria2c代理, 本次执行已添加该代理");
            myOption.Aria2cArgs += $" --all-proxy=\"{myOption.Aria2cProxy}\"";
        }
        if (myOption.OnlyHevc)
        {
            LogWarn("--only-hevc/-hevc 已被弃用, 请使用 --encoding-priority 来设置编码优先级, 本次执行已将hevc设置为最高优先级");
            myOption.EncodingPriority = "hevc";
        }
        if (myOption.OnlyAvc)
        {
            LogWarn("--only-avc/-avc 已被弃用, 请使用 --encoding-priority 来设置编码优先级, 本次执行已将avc设置为最高优先级");
            myOption.EncodingPriority = "avc";
        }
        if (myOption.OnlyAv1)
        {
            LogWarn("--only-av1/-av1 已被弃用, 请使用 --encoding-priority 来设置编码优先级, 本次执行已将av1设置为最高优先级");
            myOption.EncodingPriority = "av1";
        }
        if (myOption.NoPaddingPageNum)
        {
            LogWarn("--no-padding-page-num 已被弃用且不再起作用: 默认模板本就不补零, 需要补零请用 -M 指定 <pageNumberWithZero>");
        }
        if (myOption.BandwithAscending)
        {
            LogWarn("--bandwith-ascending 已被弃用, 建议使用 --video-ascending 与 --audio-ascending 来指定视频或音频是否升序, 本次执行已将视频与音频均设为升序");
            myOption.VideoAscending = true;
            myOption.AudioAscending = true;
        }
    }

    /// <summary>
    /// 解析用户指定的编码优先级
    /// </summary>
    /// <param name="myOption"></param>
    /// <returns></returns>
    internal static Dictionary<string, byte> ParseEncodingPriority(MyOption myOption, out string firstEncoding)
    {
        var encodingPriority = new Dictionary<string, byte>();
        firstEncoding = "";
        if (myOption.EncodingPriority != null)
        {
            var encodingPriorityTemp = myOption.EncodingPriority
                .ToUpper()
                .Replace('，', ',')
                .Replace("-", string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => !string.IsNullOrEmpty(s)).ToList();
            byte index = 0;
            firstEncoding = encodingPriorityTemp.First();
            foreach (string encoding in encodingPriorityTemp)
            {
                if (encodingPriority.ContainsKey(encoding))
                    continue;
                encodingPriority[encoding] = index;
                index++;
            }
        }
        return encodingPriority;
    }

    private static BBDownTDanmakuFormat[] ParseDownloadDanmakuFormats(MyOption myOption)
    {
        if (string.IsNullOrEmpty(myOption.DownloadDanmakuFormats)) return BBDownTDanmakuFormatInfo.DefaultFormats;

        var formats = myOption.DownloadDanmakuFormats.Replace("，", ",").ToLower().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (formats.Any(format => !BBDownTDanmakuFormatInfo.AllFormatNames.Contains(format)))
        {
            LogError($"包含不支持的下载弹幕格式：{myOption.DownloadDanmakuFormats}");
            return BBDownTDanmakuFormatInfo.DefaultFormats;
        }
        
        return formats.Select(BBDownTDanmakuFormatInfo.FromFormatName).ToArray();
    }

    /// <summary>
    /// 解析用户输入的清晰度规格优先级
    /// </summary>
    /// <param name="myOption"></param>
    /// <returns></returns>
    internal static Dictionary<string, int> ParseDfnPriority(MyOption myOption)
    {
        var dfnPriority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (myOption.DfnPriority != null)
        {
            var dfnPriorityTemp = myOption.DfnPriority.Replace("，", ",").Split(',').Select(s => s.ToUpper().Trim()).Where(s => !string.IsNullOrEmpty(s));
            int index = 0;
            foreach (string dfn in dfnPriorityTemp)
            {
                if (dfnPriority.ContainsKey(dfn)) { continue; }
                dfnPriority[dfn] = index;
                index++;
            }
        }
        return dfnPriority;
    }

    /// <summary>
    /// 寻找并设置所需的二进制文件
    /// </summary>
    /// <param name="myOption"></param>
    /// <exception cref="Exception"></exception>
    private static void FindBinaries(MyOption myOption)
    {
        if (SpaceBatchDownload.IsExportOnly(myOption)) return;
        if (!string.IsNullOrEmpty(myOption.FFmpegPath) && File.Exists(myOption.FFmpegPath))
        {
            BBDownTMuxer.FFMPEG = myOption.FFmpegPath;
        }

        if (!string.IsNullOrEmpty(myOption.Mp4boxPath) && File.Exists(myOption.Mp4boxPath))
        {
            BBDownTMuxer.MP4BOX = myOption.Mp4boxPath;
        }

        if (!string.IsNullOrEmpty(myOption.Aria2cPath) && File.Exists(myOption.Aria2cPath))
        {
            BBDownTAria2c.ARIA2C = myOption.Aria2cPath;
        }
        //寻找ffmpeg或mp4box
        if (NeedsMuxer(myOption))
        {
            if (myOption.UseMP4box)
            {
                if (string.IsNullOrEmpty(BBDownTMuxer.MP4BOX) || !File.Exists(BBDownTMuxer.MP4BOX))
                {
                    var binPath = FindExecutable("mp4box") ?? FindExecutable("MP4box");
                    if (string.IsNullOrEmpty(binPath))
                        throw new Exception("找不到可执行的mp4box文件");
                    BBDownTMuxer.MP4BOX = binPath;
                }
            }
            else if (string.IsNullOrEmpty(BBDownTMuxer.FFMPEG) || !File.Exists(BBDownTMuxer.FFMPEG))
            {
                var binPath = FindExecutable("ffmpeg");
                if (string.IsNullOrEmpty(binPath))
                    throw new Exception("找不到可执行的ffmpeg文件");
                BBDownTMuxer.FFMPEG = binPath;
            }
        }
        // --metadata-only 固定用 ffmpeg 刷新元数据(mp4box 无法改写已有文件),
        // 因此即便启用了 --use-mp4box 也要保证 ffmpeg 可用。
        // --skip-mux 下不会触发刷新, 不强制要求 ffmpeg。
        if (myOption.MetadataOnly && !myOption.SkipMux
            && (string.IsNullOrEmpty(BBDownTMuxer.FFMPEG) || !File.Exists(BBDownTMuxer.FFMPEG)))
        {
            var binPath = FindExecutable("ffmpeg");
            if (string.IsNullOrEmpty(binPath))
                throw new Exception("找不到可执行的ffmpeg文件, --metadata-only 需要 ffmpeg");
            BBDownTMuxer.FFMPEG = binPath;
        }
        // 刷新要把原文件的标签/章节读回来, 试看响应下还靠它校验完整性。缺 ffprobe 不在这里报错:
        // 普通刷新只降级成警告, 试看刷新则在 CheckPreviewMetadataRefresh 里明确拒绝。
        // --export-metadata 同样要读原文件标签(写进 sidecar), 但它不写视频, 所以不需要 ffmpeg。
        if ((myOption.MetadataOnly || myOption.MetadataExport) && !myOption.SkipMux
            && (string.IsNullOrEmpty(MediaProbe.FFPROBE) || !File.Exists(MediaProbe.FFPROBE)))
        {
            MediaProbe.FFPROBE = FindExecutable("ffprobe") ?? "ffprobe";
        }

        //寻找aria2c: 默认使用内置下载器, 只有显式传入 --use-aria2c/-aria2 时才启用 aria2
        if (!ShouldUseAria2c(myOption))
        {
            // 指定了 aria2c 路径却没有启用 aria2 时给出提示, 避免"参数被静默忽略"
            if (!string.IsNullOrEmpty(myOption.Aria2cPath))
                LogWarn("已指定 --aria2c-path 但未启用 aria2, 本次将使用内置下载器 (需同时传入 --use-aria2c)");
            myOption.UseAria2c = false;
            BBDownTAria2c.ARIA2C = string.Empty;
        }
        else
        {
            var aria2cPath = (!string.IsNullOrEmpty(BBDownTAria2c.ARIA2C) && File.Exists(BBDownTAria2c.ARIA2C))
                ? BBDownTAria2c.ARIA2C
                : FindExecutable("aria2c");

            if (string.IsNullOrEmpty(aria2cPath))
            {
                throw new Exception("找不到可执行的aria2c文件");
            }

            BBDownTAria2c.ARIA2C = aria2cPath;
        }
    }

    /// <summary>
    /// 是否启用 aria2c。默认使用内置下载器, 只有显式传入 --use-aria2c/-aria2 时才启用。
    /// 不再根据 PATH 中是否存在 aria2c 自动启用: comment.bilibili.com 返回的是不带 zlib 头的
    /// raw deflate, aria2 按标准 zlib 头 inflate 必然失败, 内置下载器已能覆盖绝大多数场景。
    /// </summary>
    internal static bool ShouldUseAria2c(MyOption myOption)
    {
        return myOption.UseAria2c && !myOption.NoAria2c;
    }

    internal static bool NeedsMuxer(MyOption myOption)
    {
        return !(myOption.SkipMux
            || SpaceBatchDownload.IsExportOnly(myOption)
            || myOption.OnlyShowInfo
            || myOption.CoverOnly
            || myOption.SubOnly
            || myOption.DanmakuOnly
            // 导出只写 sidecar, 一行封装都不做, 因此不该因为 PATH 里没有 ffmpeg 就失败
            || myOption.MetadataExport);
    }

    /// <summary>
    /// 处理有冲突的选项
    /// </summary>
    /// <param name="myOption"></param>
    internal static void HandleConflictingOptions(MyOption myOption)
    {
        //手动选择时不能隐藏流
        if (myOption.Interactive)
        {
            myOption.HideStreams = false;
        }
        // 同时指定时保留两类流并跳过混流，等价于下载原始音视频流。
        if (myOption.AudioOnly && myOption.VideoOnly)
        {
            myOption.SkipMux = true;
        }
        if (myOption.SkipSubtitle)
        {
            myOption.SubOnly = false;
        }
        // 已存在文件的元数据刷新只在正常混流路径上触发
        if (myOption.MetadataOnly && myOption.SkipMux)
        {
            LogWarn("--metadata-only 与 --skip-mux 同时使用时不会生效, 已存在的文件不会被刷新");
        }
        if (myOption.MetadataOnly && myOption.UseMP4box)
        {
            LogDebug("--metadata-only 始终使用 ffmpeg 更新元数据, 不受 --use-mp4box 影响");
        }
        if (myOption.MetadataExport)
        {
            LogDebug("--export-metadata 只把元数据写到视频外部的 sidecar, 不改动任何视频文件, 也不调 playurl");
        }
        if (myOption.MetadataExportLocal)
        {
            LogDebug("--export-metadata-local 一个字都不从接口取: 元数据全部从视频文件本身读(ffprobe 标签/章节, ffmpeg 抽封面与字幕), 不改动任何视频文件");
        }
        if (myOption.MetadataApply && myOption.UseMP4box)
        {
            LogDebug("--apply-metadata 始终使用 ffmpeg 写回元数据, 不受 --use-mp4box 影响");
        }
        if (myOption.MetadataExportLocal && myOption.UseMP4box)
        {
            LogDebug("--export-metadata-local 抽封面/字幕始终使用 ffmpeg, 不受 --use-mp4box 影响");
        }
        if (!string.IsNullOrWhiteSpace(myOption.ScratchDir) && myOption.SkipMux)
        {
            LogDebug("--scratch-dir 只影响元数据写回时的整集暂存位置, 与 --skip-mux 同时使用时没有封装可做, 用不到");
        }
        if (!string.IsNullOrWhiteSpace(myOption.ScratchDir) && (myOption.MetadataExport || myOption.MetadataExportLocal))
        {
            LogDebug("--export-metadata/--export-metadata-local 只写小 JSON 与封面/字幕, 刻意不走 --scratch-dir, 免得为几百字节拷一遍盘");
        }
        // json-only 只更新 bbdownt.json, 其余独占模式都没有执行机会, 显式忽略避免误解
        if (myOption.JsonOnly && (myOption.DanmakuOnly || myOption.MetadataOnly || myOption.SubOnly
            || myOption.CoverOnly || myOption.VideoOnly || myOption.AudioOnly || myOption.MetadataExport))
        {
            LogWarn("--json-only 只更新 bbdownt.json, 已忽略同时给定的 --danmaku-only/--metadata-only/--export-metadata/--sub-only/--cover-only/--video-only/--audio-only");
            myOption.DanmakuOnly = false;
            myOption.MetadataOnly = false;
            myOption.MetadataExport = false;
            myOption.SubOnly = false;
            myOption.CoverOnly = false;
            myOption.VideoOnly = false;
            myOption.AudioOnly = false;
        }
    }

    /// <summary>
    /// 设置用户输入的自定义工作目录
    /// </summary>
    /// <param name="myOption"></param>
    private static void ChangeWorkingDir(MyOption myOption)
    {
        if (!string.IsNullOrEmpty(myOption.WorkDir))
        {
            //解释环境变量
            myOption.WorkDir = Environment.ExpandEnvironmentVariables(myOption.WorkDir);
            var dir = Path.GetFullPath(myOption.WorkDir);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            //设置工作目录
            Environment.CurrentDirectory = dir;
            LogDebug("切换工作目录至：{0}", dir);
        }
    }

    /// <summary>
    /// 加载用户的认证信息（cookie或token）
    /// </summary>
    /// <param name="myOption"></param>
    private static string? LoadCredentials(MyOption myOption)
    {
        string? webCookieFilePath = null;
        if (string.IsNullOrEmpty(Config.COOKIE) && File.Exists(Path.Combine(APP_DIR, "BBDownT.data")))
        {
            Log("加载本地cookie...");
            webCookieFilePath = Path.Combine(APP_DIR, "BBDownT.data");
            LogDebug("文件路径：{0}", webCookieFilePath);
            Config.COOKIE = File.ReadAllText(webCookieFilePath);
            // 步骤边界: 加载完成后丢弃本步骤的调试信息, 失败补打只看得到正在进行的步骤
            ClearRecentDebugLines();
        }
        if (string.IsNullOrEmpty(Config.TOKEN) && File.Exists(Path.Combine(APP_DIR, "BBDownTTV.data")) && myOption.UseTvApi)
        {
            Log("加载本地token...");
            LogDebug("文件路径：{0}", Path.Combine(APP_DIR, "BBDownTTV.data"));
            Config.TOKEN = File.ReadAllText(Path.Combine(APP_DIR, "BBDownTTV.data"));
            Config.TOKEN = Config.TOKEN.Replace("access_token=", "");
            ClearRecentDebugLines();
        }
        if (string.IsNullOrEmpty(Config.TOKEN) && File.Exists(Path.Combine(APP_DIR, "BBDownTApp.data")) && myOption.UseAppApi)
        {
            Log("加载本地token...");
            LogDebug("文件路径：{0}", Path.Combine(APP_DIR, "BBDownTApp.data"));
            Config.TOKEN = File.ReadAllText(Path.Combine(APP_DIR, "BBDownTApp.data"));
            Config.TOKEN = Config.TOKEN.Replace("access_token=", "");
            ClearRecentDebugLines();
        }

        if (!string.IsNullOrEmpty(Config.COOKIE))
        {
            AuthenticatedWebProfileStore.Configure(APP_DIR);
        }

        return webCookieFilePath;
    }

    private static object fileLock = new object();
    public static void SaveAidToFile(string archiveKey)
    {
        lock (fileLock)
        {
            string filePath = Path.Combine(APP_DIR, "BBDownT.archives");
            LogDebug("文件路径：{0}", filePath);
            File.AppendAllText(filePath, $"{archiveKey}|");
        }
    }

    public static bool CheckAidFromFile(string archiveKey)
    {
        lock (fileLock)
        {
            string filePath = Path.Combine(APP_DIR, "BBDownT.archives");
            if (!File.Exists(filePath)) return false;
            LogDebug("文件路径：{0}", filePath);
            var text = File.ReadAllText(filePath);
            return text.Split('|').Any(item => item == archiveKey);
        }
    }

    /// <summary>
    /// 获取选中的分P列表。显式 -p 优先; 没写 -p 时按输入形态取默认选集(见 <see cref="ResolveDefaultPages"/>)。
    /// </summary>
    internal static List<string>? GetSelectedPages(MyOption myOption, VInfo vInfo, string input)
    {
        string selectPage = myOption.SelectPage;
        if (myOption.SelectPageSpecified || !string.IsNullOrWhiteSpace(selectPage))
            return PageSelectionParser.Parse(selectPage, vInfo.PagesInfo.Count);

        var (pages, reason) = ResolveDefaultPages(vInfo, input);
        if (reason is not null) Log(reason);
        return pages;
    }

    /// <summary>
    /// 未指定 -p 时的默认选集。命令行与 GUI 共用这一份: 同一条地址在预览里勾中的P, 必须就是真跑时下载的P。
    /// 默认值随输入形态变化(md 整季不含 PV、ep 只下该集、其余全集), 所以调用方要把结果写成显式 -p,
    /// 不能把"省略 -p"当成一种稳定的表达。Pages 为 null 表示全部。
    /// </summary>
    internal static (List<string>? Pages, string? Reason) ResolveDefaultPages(VInfo vInfo, string input)
    {
        var pagesInfo = vInfo.PagesInfo;
        // md 链接是整季入口: 默认全集但排除 PV, 需要包含PV请显式 -p ALL
        if (IsBangumiMdSource(input))
        {
            var nonPvPages = pagesInfo.Where(p => !p.pvSection).Select(p => p.index.ToString()).ToList();
            if (nonPvPages.Count > 0 && nonPvPages.Count < pagesInfo.Count)
            {
                return (nonPvPages,
                    "检测到番剧 media/md 链接, 未指定分P, 默认下载全部剧集(不含PV); 如需包含PV请使用 -p ALL");
            }
            return (null,
                "检测到番剧 media/md 链接, 未指定分P, 默认下载全部剧集; 如需指定可用 -p (如 -p 1-3)");
        }
        //如果用户没有选择分P, 根据epid或query param来确定某一集
        if (!string.IsNullOrEmpty(vInfo.Index))
        {
            return ([vInfo.Index],
                "程序已自动选择你输入的集数, 如果要下载其他集数请自行指定分P(如可使用-p ALL代表全部)");
        }
        var queryPage = GetQueryString("p", input);
        if (!string.IsNullOrEmpty(queryPage))
        {
            return ([queryPage],
                "程序已自动选择你输入的集数, 如果要下载其他集数请自行指定分P(如可使用-p ALL代表全部)");
        }
        return (null, null);
    }

    /// <summary>
    /// 输入是否为番剧媒体链接(bangumi/media/mdXXXX 或裸 mdXXXX)。这类输入指向整季,
    /// 未显式指定 -p 时按全集处理。
    /// </summary>
    internal static bool IsBangumiMdSource(string input)
    {
        var trimmed = input?.Trim() ?? "";
        if (trimmed.Length > 2 && trimmed.StartsWith("md") && trimmed[2..].All(char.IsDigit))
            return true;
        return trimmed.Contains("bangumi/media/md", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 分P的主标题: md 整季下载时番外 section 分集用 标题[section名], 其余分集用 VInfo.Title
    /// </summary>
    internal static string ResolvePageTitle(VInfo vInfo, Page p) =>
        string.IsNullOrEmpty(p.sectionTitle) ? vInfo.Title : p.sectionTitle;

    /// <summary>
    /// 追更的独占刷新模式只处理 bbdownt.json 记载过的分P。记载的集号可能已经不存在
    /// (撤集、SS 重新映射到别的季、目录改名)，因此与当前分P取交集、越界项只告警丢弃，
    /// 不能交给 PageSelectionParser —— 它对越界集号直接抛异常。
    /// </summary>
    internal static List<string> RetainRecordedPages(VInfo vInfo, IReadOnlyList<int> recorded)
    {
        var available = vInfo.PagesInfo.Select(page => page.index).ToHashSet();
        var dropped = recorded.Where(index => !available.Contains(index)).ToArray();
        if (dropped.Length > 0) LogWarn($"追更跳过接口已不存在的分P: {string.Join(',', dropped)}");
        return recorded.Where(index => available.Contains(index)).Select(index => index.ToString()).Distinct().ToList();
    }

    /// <summary>
    /// 处理CDN域名
    /// </summary>
    /// <param name="myOption"></param>
    /// <param name="video"></param>
    /// <param name="audio"></param>
    private static void HandlePcdn(MyOption myOption, Video? selectedVideo, Audio? selectedAudio)
    {
        if (myOption.UposHost == "")
        {
            //处理PCDN
            if (!myOption.AllowPcdn)
            {
                var pcdnReg = PcdnRegex();
                if (selectedVideo != null && pcdnReg.IsMatch(selectedVideo.baseUrl))
                {
                    LogWarn($"检测到视频流为PCDN, 尝试强制替换为{BACKUP_HOST}……");
                    selectedVideo.baseUrl = pcdnReg.Replace(selectedVideo.baseUrl, $"://{BACKUP_HOST}/");
                }
                if (selectedAudio != null && pcdnReg.IsMatch(selectedAudio.baseUrl))
                {
                    LogWarn($"检测到音频流为PCDN, 尝试强制替换为{BACKUP_HOST}……");
                    selectedAudio.baseUrl = pcdnReg.Replace(selectedAudio.baseUrl, $"://{BACKUP_HOST}/");
                }
            }

            var akamReg = AkamRegex();
            if (selectedVideo != null && Config.AREA != "" && selectedVideo.baseUrl.Contains("akamaized.net"))
            {
                LogWarn($"检测到视频流为外国源, 尝试强制替换为{BACKUP_HOST}……");
                selectedVideo.baseUrl = akamReg.Replace(selectedVideo.baseUrl, $"://{BACKUP_HOST}/");
            }
            if (selectedAudio != null && Config.AREA != "" && selectedAudio.baseUrl.Contains("akamaized.net"))
            {
                LogWarn($"检测到音频流为外国源, 尝试强制替换为{BACKUP_HOST}……");
                selectedAudio.baseUrl = akamReg.Replace(selectedAudio.baseUrl, $"://{BACKUP_HOST}/");
            }
        }
        else
        {
            if (selectedVideo != null)
            {
                LogWarn($"尝试将视频流强制替换为{myOption.UposHost}……");
                selectedVideo.baseUrl = UposRegex().Replace(selectedVideo.baseUrl, $"://{myOption.UposHost}/");
            }
            if (selectedAudio != null)
            {
                LogWarn($"尝试将音频流强制替换为{myOption.UposHost}……");
                selectedAudio.baseUrl = UposRegex().Replace(selectedAudio.baseUrl, $"://{myOption.UposHost}/");
            }
        }
    }

    /// <summary>
    /// 打印解析到的各个轨道信息
    /// </summary>
    /// <param name="parsedResult"></param>
    /// <param name="pageDur"></param>
    private static void PrintAllTracksInfo(ParsedResult parsedResult, int pageDur, bool onlyShowInfo)
    {
        if (parsedResult.BackgroundAudioTracks.Any() && parsedResult.RoleAudioList.Any())
        {
            Log($"共计{parsedResult.BackgroundAudioTracks.Count}条背景音频流.");
            int index = 0;
            foreach (var a in parsedResult.BackgroundAudioTracks)
            {
                int pDur = pageDur == 0 ? a.dur : pageDur;
                LogColor($"{index++}. [{a.codecs}] [{a.bandwith} kbps] [~{FormatFileSize(pDur * a.bandwith * 1024 / 8)}]", false);
            }
            Log($"共计{parsedResult.RoleAudioList.Count}条配音, 每条包含{parsedResult.RoleAudioList[0].audio.Count}条配音流.");
            index = 0;
            foreach (var a in parsedResult.RoleAudioList[0].audio)
            {
                int pDur = pageDur == 0 ? a.dur : pageDur;
                LogColor($"{index++}. [{a.codecs}] [{a.bandwith} kbps] [~{FormatFileSize(pDur * a.bandwith * 1024 / 8)}]", false);
            }
        }
        //展示所有的音视频流信息
        if (parsedResult.VideoTracks.Any())
        {
            Log($"共计{parsedResult.VideoTracks.Count}条视频流.");
            int index = 0;
            foreach (var v in parsedResult.VideoTracks)
            {
                int pDur = pageDur == 0 ? v.dur : pageDur;
                var size = v.size > 0 ? v.size : pDur * v.bandwith * 1024 / 8;
                LogColor($"{index++}. [{v.dfn}] [{v.res}] [{v.codecs}] [{v.fps}] [{v.bandwith} kbps] [~{FormatFileSize(size)}]".Replace("[] ", ""), false);
                if (onlyShowInfo) Console.WriteLine(v.baseUrl);
            }
        }
        if (parsedResult.AudioTracks.Any())
        {
            Log($"共计{parsedResult.AudioTracks.Count}条音频流.");
            int index = 0;
            foreach (var a in parsedResult.AudioTracks)
            {
                int pDur = pageDur == 0 ? a.dur : pageDur;
                LogColor($"{index++}. [{a.codecs}] [{a.bandwith} kbps] [~{FormatFileSize(pDur * a.bandwith * 1024 / 8)}]", false);
                if (onlyShowInfo) Console.WriteLine(a.baseUrl);
            }
        }
    }

    private static void PrintSelectedTrackInfo(Video? selectedVideo, Audio? selectedAudio, int pageDur)
    {
        if (selectedVideo != null)
        {
            int pDur = pageDur == 0 ? selectedVideo.dur : pageDur;
            var size = selectedVideo.size > 0 ? selectedVideo.size : pDur * selectedVideo.bandwith * 1024 / 8;
            LogColor($"[视频] [{selectedVideo.dfn}] [{selectedVideo.res}] [{selectedVideo.codecs}] [{selectedVideo.fps}] [{selectedVideo.bandwith} kbps] [~{FormatFileSize(size)}]".Replace("[] ", ""), false);
        }
        if (selectedAudio != null)
        {
            int pDur = pageDur == 0 ? selectedAudio.dur : pageDur;
            LogColor($"[音频] [{selectedAudio.codecs}] [{selectedAudio.bandwith} kbps] [~{FormatFileSize(pDur * selectedAudio.bandwith * 1024 / 8)}]", false);
        }
    }

    /// <summary>
    /// 引导用户进行手动选择轨道
    /// </summary>
    /// <param name="parsedResult"></param>
    /// <param name="vIndex"></param>
    /// <param name="aIndex"></param>
    private static void SelectTrackManually(ParsedResult parsedResult, ref int vIndex, ref int aIndex)
    {
        if (parsedResult.VideoTracks.Any())
        {
            Log("请选择一条视频流(输入序号): ", false);
            Console.ForegroundColor = ConsoleColor.Cyan;
            vIndex = ParseSelectionIndex(Console.ReadLine(), parsedResult.VideoTracks.Count);
            Console.ResetColor();
        }
        if (parsedResult.AudioTracks.Any())
        {
            Log("请选择一条音频流(输入序号): ", false);
            Console.ForegroundColor = ConsoleColor.Cyan;
            aIndex = ParseSelectionIndex(Console.ReadLine(), parsedResult.AudioTracks.Count);
            Console.ResetColor();
        }
    }

    internal static int ParseSelectionIndex(string? input, int itemCount)
    {
        return int.TryParse(input, out var index) && index >= 0 && index < itemCount
            ? index
            : 0;
    }

    /// <summary>
    /// 顶层消息之外补一句根因。包装层常常只是重复外层文案, 因此根因与消息相同(或已被包含)时不补充。
    /// </summary>
    internal static string WithRootCause(string message, Exception error, string separator)
    {
        if (ReferenceEquals(NetworkRetry.RootCause(error), error)) return message;
        var rootCause = NetworkRetry.DescribeRootCause(error);
        return message.Contains(rootCause, StringComparison.Ordinal) ? message : $"{message}{separator}{rootCause}";
    }

    internal const int PageOrdinaryMaxRetries = 2;
    internal const int PageTransientMaxRetries = 6;
    private const int PageOrdinaryRetryDelayMilliseconds = 3000;
    private const int PageTransientBaseDelayMilliseconds = 5000;
    private const int PageTransientMaxDelayMilliseconds = 60000;

    internal readonly record struct PageRetryDecision(bool ShouldRetry, int Attempt, int DelayMilliseconds);

    /// <summary>
    /// 页面级重试预算: 网络类错误(断网/DNS 抖动)给长退避等链路自己恢复, 其余错误维持 2 次 3 秒快速重试。
    /// 两类预算各自计数, 一次长中断不会把普通错误的额度吃光。
    /// </summary>
    internal static PageRetryDecision DecidePageRetry(Exception error, int ordinaryRetries, int transientRetries)
    {
        // 404 等客户端错误请求本身无效, 重试无意义, 直接放弃重传
        if (NetworkRetry.IsNonRetryableClientError(error))
            return new PageRetryDecision(false, 0, 0);

        if (NetworkRetry.IsTransientNetworkError(error))
        {
            var attempt = transientRetries + 1;
            return attempt > PageTransientMaxRetries
                ? new PageRetryDecision(false, attempt, 0)
                : new(true, attempt, NetworkRetry.GetBackoffMilliseconds(
                    attempt, PageTransientBaseDelayMilliseconds, PageTransientMaxDelayMilliseconds));
        }

        var ordinaryAttempt = ordinaryRetries + 1;
        return ordinaryAttempt > PageOrdinaryMaxRetries
            ? new PageRetryDecision(false, ordinaryAttempt, 0)
            : new(true, ordinaryAttempt, PageOrdinaryRetryDelayMilliseconds);
    }

    /// <summary>
    /// 下载轨道
    /// </summary>
    /// <returns></returns>
    private static async Task DownloadTrackAsync(string url, string destPath, DownloadConfig downloadConfig, bool video)
    {
        if (downloadConfig.MultiThread && !url.Contains("-cmcc-"))
        {
            var downloadedClips = await MultiThreadDownloadFileAsync(url, destPath, downloadConfig);
            if (downloadedClips.Length > 0)
            {
                Log($"合并{(video ? "视频" : "音频")}分片...");
                MergeTrackClips(downloadedClips, destPath);
            }
        }
        else
        {
            if (downloadConfig.MultiThread && url.Contains("-cmcc-"))
            {
                LogWarn("检测到cmcc域名cdn, 已经禁用多线程");
                downloadConfig.ForceHttp = false;
            }
            await DownloadFileAsync(url, destPath, downloadConfig);
        }
    }

    internal static void DeleteEmptyDownloadDirectory(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    [GeneratedRegex("://.*:\\d+/")]
    private static partial Regex PcdnRegex();
    [GeneratedRegex("://.*akamaized\\.net/")]
    private static partial Regex AkamRegex();
    [GeneratedRegex("://[^/]+/")]
    private static partial Regex UposRegex();
}
