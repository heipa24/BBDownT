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
/// update-downloaded（追更）：按各目录 bbdownt.json 记载的来源链接重跑下载，
/// 由既有"输出文件已存在则跳过"的逻辑保证只补新集、只刷已下载条目的产物。
/// </summary>
internal static class UpdateDownloaded
{
    /// <summary>
    /// ExecDir 恒为"含 bbdownt.json 的目录的父目录"：默认多P模板把成品写在 videoTitle 子目录下，
    /// 只有在这个父目录里执行，已下完的集才会命中缓存被跳过，而不是另存一份。
    /// </summary>
    internal readonly record struct Targets(string ExecDir, IReadOnlyList<string> MetadataDirs);

    /// <summary>
    /// 目录之间等待的默认秒数，由命令行 binder 在用户没写 --delay-per-video 时补上
    /// （只有 binder 分得清"没给"和"给了 10"，直接调 RunAsync 的测试与调用方仍看到 MyOption 的默认值）。
    /// 追更多在刷已有产物，根命令那 10 秒白等在这里纯属浪费。
    /// </summary>
    internal const int DefaultDirectoryDelaySeconds = 3;

    internal static string? Validate(MyOption option)
    {
        if (option.SubOnly) return "--sub-only 不能与 update-downloaded 同时使用, 追更只支持 --danmaku-only、--metadata-only、--export-metadata/--export-metadata-local/--apply-metadata 与 --json-only";
        if (option.CoverOnly) return "--cover-only 不能与 update-downloaded 同时使用, 追更只支持 --danmaku-only、--metadata-only、--export-metadata/--export-metadata-local/--apply-metadata 与 --json-only";
        if (option.VideoOnly || option.AudioOnly) return "--video-only/--audio-only 不能与 update-downloaded 同时使用: 已存在的成品文件会被直接跳过, 没有可更新的内容";
        if (option.DownloadAll) return "--download-all 与 update-downloaded 不能同时使用";
        if (option.Interactive) return "update-downloaded 逐目录自动执行, 不支持 --interactive";
        if (option.SelectSeriesSpecified)
            return "-S/--select-series 只用于根命令下载; update-downloaded 按各目录 bbdownt.json 清单追更, 发现新季请用 -ns/--new-seasons";
        if (option.SelectVideoByPage.Count > 0 || option.SelectAudioByPage.Count > 0 || option.SelectSubtitleByPage.Count > 0)
            return "选轨参数(--select-video/--select-audio/--select-subtitle)只能用于单次下载: update-downloaded 逐目录自动执行, 不支持逐P选轨";
        if (option.DanmakuOnly && option.MetadataOnly) return "--danmaku-only 与 --metadata-only 不能同时使用";
        if (option.JsonOnly && (option.DanmakuOnly || option.MetadataOnly))
            return "--json-only 只更新 bbdownt.json, 不能与 --danmaku-only/--metadata-only 同时使用";
        // 三个 sidecar 开关是同一个流程的三步, 两两列规则会长成 3×N 条, 收成一次计数
        var sidecarSteps = (option.MetadataExport ? 1 : 0)
            + (option.MetadataExportLocal ? 1 : 0)
            + (option.MetadataApply ? 1 : 0);
        if (sidecarSteps > 1)
            return "--export-metadata/--export-metadata-local/--apply-metadata 是同一个流程的三步, 请分开执行: 每次只给一个";
        if (sidecarSteps > 0 && option.MetadataOnly)
            return "--metadata-only 与 --export-metadata/--export-metadata-local/--apply-metadata 不能同时使用: 后三者是它的分步替代";
        if (option.JsonOnly && sidecarSteps > 0)
            return "--json-only 只更新 bbdownt.json, 不能与三个 sidecar 开关同时使用";
        if (option.MetadataApply && option.SkipMux)
            return "--apply-metadata 的作用就是重新封装写回, 不能与 --skip-mux 同时使用";
        if (option.NewSeasons)
        {
            if (option.JsonOnly)
                return "-ns/--new-seasons 要下载并登记新季, 不能与 --json-only 同时使用";
            if (option.DanmakuOnly || option.MetadataOnly || option.MetadataExport
                || option.MetadataExportLocal || option.MetadataApply)
                return "-ns/--new-seasons 要下载并登记新季, 不能与只刷新已下载产物的 "
                    + "--danmaku-only/--metadata-only/--export-metadata/--export-metadata-local/--apply-metadata 同时使用";
        }
        if (option.ConcurrentMux is < 1 or > 16)
            return $"--concurrent-mux 取值范围为 1-16, 当前为 {option.ConcurrentMux}";
        return null;
    }

    /// <summary>
    /// 追更的独占产物刷新模式：只对已下载过的分P动手，不去取新集。
    /// --apply-metadata 与 --export-metadata-local 不在其中：它们在 RunAsync 里就按目录树分派掉了，
    /// 既不读 bbdownt.json 也不走下载链路，算进来只会让 IsEligibleDirectory 凭空多一道"没有记录就跳过"的门。
    /// </summary>
    internal static bool IsArtifactOnlyUpdate(MyOption option) => option.DanmakuOnly || option.MetadataOnly || option.MetadataExport;

    /// <summary>
    /// 传入的目录既可以是仓库根，也可以是番剧目录本身（其下有 bbdownt.json），两种形态互斥。
    /// </summary>
    internal static Targets ResolveTargets(string dir)
    {
        var target = new DirectoryInfo(Path.GetFullPath(dir));
        if (!target.Exists) throw new DirectoryNotFoundException($"目录不存在: {target.FullName}");

        if (File.Exists(Path.Combine(target.FullName, BbdowntMetadataReader.FileName)))
        {
            // 分区清单: 一个目录里多个视频平铺, 成品就在本目录, 按来源逐个追更
            if (IsPartitionDirectory(target.FullName))
                return new Targets(target.FullName, new[] { target.FullName });

            // 系列清单也叫 bbdownt.json, 但记的是一个系列而不是一部番剧:
            // 对它执行 ud 应当逐季追更, 因此按"仓库根"枚举其下的季目录。
            if (IsSeriesDirectory(target.FullName))
                return new Targets(target.FullName, EnumerateSeasonDirs(target.FullName));

            if (target.Parent is null)
                throw new ArgumentException($"无法确定 {target.FullName} 的上级目录, 请改为传入其上级目录", nameof(dir));
            return new Targets(target.Parent.FullName, new[] { target.FullName });
        }

        // 盘根/文件系统根没有上级目录, 也不该被当成仓库根去枚举整盘
        if (target.Parent is null)
            throw new ArgumentException($"请把目录指向番剧所在的目录而不是根目录: {target.FullName}", nameof(dir));

        return new Targets(target.FullName, EnumerateSeasonDirs(target.FullName));
    }

    /// <summary>
    /// 枚举直接子目录; 遇到系列目录就展开成它的季目录, 这样 ud 仓库根不会漏掉整个系列。
    /// 系列目录自己的清单不参与追更 —— 它没有单一来源链接。
    /// </summary>
    internal static IReadOnlyList<string> EnumerateSeasonDirs(string root) =>
        Directory.EnumerateDirectories(root)
            .SelectMany(path => IsSeriesDirectory(path) ? Directory.EnumerateDirectories(path) : [path])
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static bool IsSeriesDirectory(string dir) =>
        BbdowntMetadataReader.TryRead(dir) is { } metadata
        && string.Equals(metadata.Kind, SeriesMetadata.KindValue, StringComparison.OrdinalIgnoreCase);

    internal static bool IsPartitionDirectory(string dir) =>
        BbdowntMetadataReader.TryRead(dir) is { } metadata
        && string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 目录入选条件。刷新/迁移模式的作用范围本来就是 bbdownt.json 记过的内容, 单分P目录一样要处理;
    /// 只有补新集的常规追更需要"当初按全集下载"的证据(旧版文件没有 selectPage, 分P数大于1 就是全集证据)。
    /// </summary>
    internal static bool IsEligibleDirectory(BbdowntMetadata metadata, MyOption parent)
    {
        // json-only 按接口给出的分P重写 bbdownt.json, 记录里有没有集数都无所谓
        if (parent.JsonOnly) return true;
        // 独占刷新只处理记过的分P: 一条记录也没有就没有产物可刷。显式 -p ALL 也不能凭空造出刷新范围,
        // 空范围会退回 GetSelectedPages, 于是"只刷元数据"变成"下载整季"。
        if (IsArtifactOnlyUpdate(parent)) return metadata.Pages.Count > 0;
        // 显式 -p ALL / -dd 都是"这些目录我要处理"的明确要求, 全集证据筛选作废。
        // 单P目录重放出的分P集合由 url 自己决定: ep / ss / ?p=N 都被接口锁定到那一集,
        // 只有裸 BV、av 与 md 链接才会展开成全集追更。
        // 记录里写着更窄的 -p 时不作废: 那等于当初刻意只下了某几集, 补弹幕请用 --danmaku-only。
        if (parent.SelectPageSpecified && IsAllPages(parent.SelectPage)) return true;
        if (parent.DownloadDanmaku && metadata.Pages.Count > 0
            && (string.IsNullOrWhiteSpace(metadata.SelectPage) || IsAllPages(metadata.SelectPage))) return true;
        return metadata.Pages.Count > 1 || IsAllPages(metadata.SelectPage);
    }

    internal static bool IsAllPages(string? selectPage) =>
        string.Equals(selectPage?.Trim(), "ALL", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 当初下过弹幕（新标记），或每个分P都记载了 xml/ass（旧版推断），就顺带刷新弹幕。
    /// </summary>
    internal static bool ShouldRefreshDanmaku(BbdowntMetadata metadata, bool explicitDanmaku) =>
        explicitDanmaku
        || !string.IsNullOrWhiteSpace(metadata.DanmakuFormats)
        || (metadata.Pages.Count > 0 && metadata.Pages.All(page => page.HasDanmakuArtifact));

    /// <summary>
    /// 本次是否会真的刷弹幕。--danmaku-only 无条件会刷(下载侧 downloadDanmaku = -dd || --danmaku-only),
    /// 否则看目录当初的弹幕记录。
    /// </summary>
    internal static bool WillRefreshDanmaku(MyOption parent, BbdowntMetadata metadata) =>
        parent.DanmakuOnly || ShouldRefreshDanmaku(metadata, parent.DownloadDanmaku);

    internal static IReadOnlyList<BbdowntMetadata> Scan(Targets targets, MyOption parent)
    {
        var found = new List<BbdowntMetadata>();
        foreach (var dir in targets.MetadataDirs)
        {
            var metadata = BbdowntMetadataReader.TryRead(dir);
            if (metadata is null)
            {
                // 传仓库根时兄弟目录里混着 logs/、h264/ 这类非剧集目录, 没有 bbdownt.json 属正常, 只记调试;
                // 但"有文件却读不出来源"必须说出来, 否则那个目录就像凭空蒸发一样(整目录一个产物都不产生)。
                if (File.Exists(Path.Combine(dir, BbdowntMetadataReader.FileName)))
                    LogWarn($"跳过 {dir}: 有 bbdownt.json 但读不出来源(既无 url 又无 sourceId, 或 JSON 损坏), 本次不处理");
                else
                    LogDebug($"跳过 {dir}: 没有 {BbdowntMetadataReader.FileName}");
                continue;
            }
            if (string.Equals(metadata.Kind, SeriesMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
            {
                Log($"跳过 {dir}: 系列清单本身没有单一来源, 已按其下的季目录展开");
                continue;
            }
            if (string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
            {
                if (metadata.Sources is not { Count: > 0 })
                {
                    LogWarn($"跳过 {dir}: 分区清单里没有任何视频来源");
                    continue;
                }
                foreach (var source in metadata.Sources)
                {
                    var url = !string.IsNullOrWhiteSpace(source.Url)
                        ? source.Url
                        : $"https://www.bilibili.com/video/{source.Bvid}/";
                    if (string.IsNullOrWhiteSpace(source.Url) && string.IsNullOrWhiteSpace(source.Bvid)) continue;
                    var item = metadata with
                    {
                        Url = url,
                        Pages = source.Pages,
                        SelectPage = "ALL",
                        GlobalIndex = source.GlobalIndex,
                        LocalIndex = source.LocalIndex,
                        Sources = null
                    };
                    if (!IsEligibleDirectory(item, parent)) continue;
                    found.Add(item);
                }
                continue;
            }
            if (!IsEligibleDirectory(metadata, parent))
            {
                if (IsArtifactOnlyUpdate(parent))
                    Log($"跳过 {dir}: bbdownt.json 没有记载任何分P, 没有可刷新的产物");
                else
                    Log($"跳过 {dir}: 只有 {metadata.Pages.Count} 个分P 且未按全集下载"
                        + (parent.DownloadDanmaku
                            ? " (加 -p ALL 可强制追更)"
                            : " (加 -p ALL 或 -dd 可强制追更; 只刷产物请改用 --danmaku-only/--metadata-only/--export-metadata/--json-only)"));
                continue;
            }
            found.Add(metadata);
        }
        return found;
    }

    /// <summary>
    /// UGC 分区追更: 重新读一次合集, 把清单里还没有的视频补进本次任务。
    /// 独占刷新(--danmaku-only/--metadata-only/--export-metadata)不发现新视频, 它们只处理已记载的产物。
    /// 接口失败只告警, 已记录的来源照常追更。
    /// </summary>
    private static async Task DiscoverUgcAdditionsAsync(Targets targets, MyOption parent, List<BbdowntMetadata> found)
    {
        if (IsArtifactOnlyUpdate(parent)) return;

        // 同一合集下的多个分区目录共用一次请求
        var cache = new Dictionary<long, IReadOnlyList<UgcSectionRef>>();
        foreach (var dir in targets.MetadataDirs)
        {
            var metadata = BbdowntMetadataReader.TryRead(dir);
            if (metadata is null
                || !string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
                continue;
            var seed = metadata.Sources?
                .FirstOrDefault(source => !string.IsNullOrWhiteSpace(source.Bvid))?.Bvid;
            if (seed is null) continue;

            IReadOnlyList<UgcSectionRef> sections;
            if (metadata.SeriesId > 0 && cache.TryGetValue(metadata.SeriesId, out var cached))
            {
                sections = cached;
            }
            else
            {
                try
                {
                    sections = await UgcAdditions.FetchSectionsAsync(seed);
                }
                catch (Exception ex)
                {
                    LogWarn($"发现合集新增失败 {dir}: {ex.Message}");
                    continue;
                }
                if (metadata.SeriesId > 0) cache[metadata.SeriesId] = sections;
            }

            var added = UgcAdditions.Discover(metadata, sections);
            if (added.Count == 0) continue;

            var preview = string.Join(", ", added.Take(5)
                .Select(source => $"[P{source.GlobalIndex}]{source.LocalIndex} {source.Title}"));
            Log($"分区 {metadata.Title ?? dir} 发现 {added.Count} 个新视频" +
                (added.Count > 5 ? $": {preview} ..." : $": {preview}"));

            foreach (var source in added)
            {
                found.Add(metadata with
                {
                    Url = source.Url,
                    Pages = [],
                    SelectPage = "ALL",
                    GlobalIndex = source.GlobalIndex,
                    LocalIndex = source.LocalIndex,
                    Sources = null
                });
            }
        }
    }

    /// <summary>
    /// 按目录记载的用法复原当初的命令行：记录里是全集就重放 -p ALL，记载过弹幕就重放 -dd，
    /// 用户显式给出的同名参数优先。
    /// </summary>
    internal static MyOption BuildChild(MyOption parent, BbdowntMetadata metadata, string execDir)
    {
        var child = parent.ForBatchVideo(metadata.Url, execDir);

        // 分区清单的一个来源: 文件名前缀与 json 都在分区目录里, 不能套普通目录的模板/父目录逻辑
        if (string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
        {
            child.SelectPage = "ALL";
            child.SelectPageSpecified = true;
            child.WorkDir = metadata.Dir;
            child.BbdowntJsonDir = metadata.Dir;
            if (metadata.GlobalIndex > 0 && metadata.LocalIndex > 0)
            {
                child.FilePattern = UgcSeriesPlan.SinglePagePattern(metadata.GlobalIndex, metadata.LocalIndex);
                child.MultiFilePattern = UgcSeriesPlan.MultiPagePattern(metadata.GlobalIndex, metadata.LocalIndex);
            }
            child.Partition = new PartitionContext(metadata.Dir, metadata.SectionId, metadata.Title ?? "",
                metadata.SeriesId, metadata.SeriesTitle ?? "", "", metadata.GlobalIndex, metadata.LocalIndex);
            // 按记录里的成品名定位已存在的文件: 序号或标题漂移时也不会重复下载
            var files = new Dictionary<int, string>();
            foreach (var page in metadata.Pages)
            {
                if (!string.IsNullOrWhiteSpace(page.File)) files[page.Page] = page.File!;
            }
            if (files.Count > 0) child.UpdateRecordedFiles = files;
            // 分区子任务同样按记录重放弹幕: 记载过弹幕产物(或显式 --danmaku-only)就下载并覆盖已有文件。
            // 缺了这两行, ud 对 UGC 合集目录既不补弹幕也不刷新弹幕, 与普通目录的追更语义不一致。
            child.DownloadDanmaku = WillRefreshDanmaku(parent, metadata);
            child.RefreshExistingDanmaku = true;
            // 产物已钉在分区目录本身, 同名分流同样不应改道
            child.SkipOutputDirectorySplit = true;
            return child;
        }

        if (!parent.SelectPageSpecified && (IsAllPages(metadata.SelectPage) || metadata.Pages.Count > 1))
        {
            // md 来源且没有记录过显式 -p: 当初是"默认全集(排除PV)"下载, 交给下载侧的 md 默认逻辑
            // 以保持排除PV; 其余(旧版无标记的多P / 记录过显式 -p)维持 ALL 重放。
            if (!(string.IsNullOrWhiteSpace(metadata.SelectPage) && Program.IsBangumiMdSource(metadata.Url)))
            {
                child.SelectPage = "ALL";
                child.SelectPageSpecified = true;
            }
        }
        child.DownloadDanmaku = WillRefreshDanmaku(parent, metadata);
        // ud 的语义就是刷新弹幕: 已存在的弹幕文件也要重新下载覆盖, 与 DownloadDanmaku 是否开启无关
        // (--danmaku-only 的 child 同样置真, 保证 ud --danmaku-only 每次都拿新弹幕)
        child.RefreshExistingDanmaku = true;
        if (IsArtifactOnlyUpdate(parent))
            child.UpdateRecordedPages = metadata.Pages.Select(page => page.Page).ToList();
        // json-only 是迁移语义: 更新全部分P(含新集), 写回当初发现 bbdownt.json 的目录
        if (parent.JsonOnly)
            child.BbdowntJsonDir = metadata.Dir;
        // 导出要按记录里的成品文件名定位已存在的成片: 当前 -F/-M 拼出的名字与当初不同也能找到
        if (parent.MetadataExport)
        {
            child.BbdowntJsonDir = metadata.Dir;
            var files = new Dictionary<int, string>();
            foreach (var page in metadata.Pages)
            {
                if (!string.IsNullOrWhiteSpace(page.File)) files[page.Page] = page.File!;
            }
            child.UpdateRecordedFiles = files;
        }
        return child;
    }

    /// <summary>
    /// 追更必须写回记录所在的目录本身。默认模板会在 WorkDir 下再拼一层 &lt;videoTitle&gt;:
    /// 季目录嵌在系列里(番剧/季)或目录名与标题不一致(同名电影顺延出的 "xxx1"、手工改过名的目录)时,
    /// 都会在别处拼出一个新目录, 把整季重新下一遍。这里把成品根直接钉在 metadata 目录:
    /// 用户没写 -F/-M 的那一侧换成以记录目录为根的绝对模板; 显式写了的保持原样(约定与当初下载一致),
    /// WorkDir 挪到记录目录的父目录后相对模板仍会落回记录目录。
    /// 同时置 <see cref="MyOption.SkipOutputDirectorySplit"/>: 记录目录的身份就是本次追更目标,
    /// 同名目录分流(尤其是旧版 json 无 seasonId 时按文件探测)会把产物改道到 "原名1" 等嵌套目录。
    /// 分区清单的产物本来就在自己的目录里(WorkDir/FilePattern 已由 BuildChild 指定), 不动。
    /// </summary>
    internal static MyOption PinOutputToMetadataDir(MyOption child, BbdowntMetadata metadata)
    {
        if (string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
            return child;
        var dir = Path.GetFullPath(metadata.Dir);
        child.WorkDir = Path.GetDirectoryName(dir) ?? child.WorkDir;
        if (string.IsNullOrWhiteSpace(child.FilePattern))
            child.FilePattern = Path.Combine(dir, "<videoTitle>");
        if (string.IsNullOrWhiteSpace(child.MultiFilePattern))
            child.MultiFilePattern = Path.Combine(dir, "[P<pageNumber>]<pageTitle>");
        child.SkipOutputDirectorySplit = true;
        return child;
    }

    /// <summary>
    /// 追更扫描根的回落顺序：位置参数 -> --work-dir -> 当前目录。
    /// 必须在任何一次 chdir 之前定住，见 <see cref="RunAsync"/>。
    /// </summary>
    internal static string ResolveScanDir(MyOption parent, string dir) => !string.IsNullOrWhiteSpace(dir)
        ? dir
        : string.IsNullOrWhiteSpace(parent.WorkDir)
            ? Environment.CurrentDirectory
            : Environment.ExpandEnvironmentVariables(parent.WorkDir);

    internal static async Task RunAsync(MyOption parent, string dir, Func<MyOption, Task> run, Func<int, Task>? delay = null)
    {
        if (Validate(parent) is { } error) throw new ArgumentException(error);

        // 废弃开关的副作用是往静态文件名模板上追加内容, 留给每个子目录各重放一遍会越叠越长, 先在父选项上归一一次
        Program.HandleDeprecatedOptions(parent);
        Program.HandleConflictingOptions(parent);

        // 必须在任何一次 chdir 之前定住扫描根: 每个子任务都会把 CurrentDirectory 切到 ExecDir
        var scanDir = ResolveScanDir(parent, dir);

        // --apply-metadata 与 --export-metadata-local 按目录扫描整棵目录树: 不读 bbdownt.json、不走网络、
        // 不进混流以外的下载链路, 因此不参与 ResolveTargets/Scan/BuildChild, 也不等待 --delay-per-video
        // (没有接口要限速)。
        if (parent.MetadataApply)
        {
            Log($"写回扫描根目录: {Path.GetFullPath(scanDir)}");
            await MetadataApply.RunAsync(parent, scanDir);
            return;
        }
        if (parent.MetadataExportLocal)
        {
            Log($"本地导出扫描根目录: {Path.GetFullPath(scanDir)}");
            await MetadataExportLocal.RunAsync(parent, scanDir);
            return;
        }

        var targets = ResolveTargets(scanDir);

        Log($"追更扫描根目录: {targets.ExecDir}");
        var found = Scan(targets, parent).ToList();
        await DiscoverUgcAdditionsAsync(targets, parent, found);
        // 新季发现只对系列清单: 菜单里有而 seasons[] 里没有的季。放在 found 之前下载:
        // 新季是整季, 先跑完主体再补旧产物, 中断时已下完的季都已登记。
        var newSeasons = parent.NewSeasons
            ? await SeriesNewSeasons.DiscoverAsync(scanDir)
            : [];
        if (found.Count == 0 && newSeasons.Count == 0)
        {
            Log(parent.JsonOnly
                ? "未找到可迁移的目录: 目录下存在 bbdownt.json 就会被处理, 迁移不受\"当初按全集下载\"的限制。"
                : IsArtifactOnlyUpdate(parent)
                    ? "未找到可刷新的目录: 需要存在 bbdownt.json 且其中记载了至少一个分P。"
                    : parent.NewSeasons
                        ? "未找到可追更的目录, 也没有发现新季: 需要存在 bbdownt.json, 且当初是分P数大于1 或 -p ALL 下载; "
                          + "新季发现还要求系列清单里有 sourceUrl 与 seasons[]。"
                        : "未找到可追更的目录: 需要存在 bbdownt.json, 且当初是分P数大于1 或 -p ALL 下载; 加 -p ALL 或 -dd 可放宽筛选。");
            return;
        }

        // 季目录已经躺在盘上、清单却还没登记(上一轮下到一半中断): Scan 已经把它当普通目录收进来了,
        // 这里把它摘掉, 免得同一季在新季循环和追更循环里各跑一遍。
        if (newSeasons.Count > 0)
        {
            var justDownloaded = newSeasons
                .Select(job => (Dir: Path.GetFullPath(job.SeriesDir), job.Target.Season.SeasonId))
                .ToHashSet();
            found.RemoveAll(metadata => metadata.SeasonId > 0
                && Path.GetDirectoryName(Path.GetFullPath(metadata.Dir)) is { } seriesDir
                && justDownloaded.Contains((seriesDir, metadata.SeasonId)));
        }

        var total = found.Count + newSeasons.Count;
        var wait = delay ?? (milliseconds => Task.Delay(milliseconds, CallCancel.Token));
        var failed = 0;
        var done = 0;
        var cancel = CallCancel.Token;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            for (var index = 0; index < newSeasons.Count; index++)
            {
                cancel.ThrowIfCancellationRequested();
                if (done > 0 && parent.DelayPerVideo > 0) await wait(checked(parent.DelayPerVideo * 1000));

                var job = newSeasons[index];
                var seasonId = job.Target.Season.SeasonId;
                var title = job.Target.Detail.Title;
                Log($"新季 {index + 1}/{newSeasons.Count}: {job.SeriesTitle} / {title} (season {seasonId}), "
                    + $"选集 {SeriesBatchDownload.DescribePages(job.Target.Pages, parent)}");
                try
                {
                    await run(SeriesBatchDownload.BuildChild(parent, job.Target, job.SeriesDir, job.SeriesTitle));
                    SeriesMetadata.UpdateSeason(job.SeriesDir, seasonId, SeriesMetadata.StateDone,
                        SeriesBatchDownload.FindSeasonDirectory(job.SeriesDir, seasonId)
                        ?? SeriesOutputPlan.Clean(title), title);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception failure)
                {
                    failed++;
                    LogError($"新季下载失败 {job.SeriesTitle} / {title} (season {seasonId}): "
                        + (Config.DEBUG_LOG ? failure.ToString() : failure.Message));
                    // 失败也登记, 免得下次被当成"还没发现的季"再猜一遍目录名
                    try
                    {
                        SeriesMetadata.UpdateSeason(job.SeriesDir, seasonId, SeriesMetadata.StateFailed,
                            SeriesOutputPlan.Clean(title), title);
                    }
                    catch (Exception ex)
                    {
                        LogWarn($"更新系列 bbdownt.json 失败: {ex.Message}");
                    }
                }
                done++;
            }

            for (var index = 0; index < found.Count; index++)
            {
                cancel.ThrowIfCancellationRequested();
                if (done > 0 && parent.DelayPerVideo > 0) await wait(checked(parent.DelayPerVideo * 1000));

                var metadata = found[index];
                var scope = parent.JsonOnly
                    ? "仅更新 bbdownt.json"
                    : IsArtifactOnlyUpdate(parent)
                        ? $"已记载分P {string.Join(',', metadata.Pages.Select(p => p.Page))}"
                        : "全集";
                var danmaku = parent.JsonOnly ? "不涉及" : WillRefreshDanmaku(parent, metadata) ? "刷新" : "跳过";
                Log($"追更 {newSeasons.Count + index + 1}/{total}: {metadata.Dir} <- {metadata.Url} (弹幕: {danmaku}, 范围: {scope})");
                try
                {
                    await run(PinOutputToMetadataDir(BuildChild(parent, metadata, targets.ExecDir), metadata));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception failure)
                {
                    failed++;
                    LogError($"追更失败 {metadata.Dir}: {(Config.DEBUG_LOG ? failure.ToString() : failure.Message)}");
                    // 独占模式失败的后果与"下载失败"完全不同: 一个产物都不会产生, 不说清楚会被当成"跳过了"
                    if (parent.MetadataExport)
                        LogError($"该目录本次未产出任何 sidecar: 后面的 --apply-metadata 也就无它可写回; 修好上面的原因后重跑 --export-metadata");
                    else if (parent.DanmakuOnly || parent.MetadataOnly)
                        LogError($"该目录本次未刷新任何产物, 重跑同一命令即可继续");
                }
                done++;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 中断不是失败: 已追更的目录都已落盘, 剩下的一个都没被碰过
            Log($"已中断：追更完成 {done}/{total} 项，剩余 {total - done} 个未处理"
                + "，重跑同一条 ud 即从断点继续"
                + $"，耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
            throw;
        }

        Log($"追更完成：共 {total} 项(新季 {newSeasons.Count}, 已下载目录 {found.Count})，"
            + $"成功 {total - failed}，失败 {failed}"
            + $"，耗时 {BBDownTUtil.FormatTime((int)stopwatch.Elapsed.TotalSeconds)}");
        if (failed > 0)
            throw new InvalidOperationException($"追更完成，其中 {failed}/{total} 项失败；详情见前面的失败记录");
    }
}
