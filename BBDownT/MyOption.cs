using System.Collections.Generic;
using System.IO;

namespace BBDownT;

internal class MyOption
{
    public string Url { get; set; } = default!;
    public bool UseTvApi { get; set; }
    public bool UseAppApi { get; set; }
    public bool UseIntlApi { get; set; }
    public bool UseMP4box { get; set; }
    public string? EncodingPriority { get; set; }
    public string? DfnPriority { get; set; }
    internal bool EncodingPriorityFirst { get; set; }
    public bool OnlyShowInfo { get; set; }
    public bool ShowAll { get; set; }
    public bool UseAria2c { get; set; }
    public bool NoAria2c { get; set; }
    public bool Interactive { get; set; }
    public bool HideStreams { get; set; }
    public bool MultiThread { get; set; } = true;
    public bool SimplyMux {  get; set; } = false;
    public bool VideoOnly { get; set; }
    public bool AudioOnly { get; set; }
    public bool DanmakuOnly { get; set; }
    public bool CoverOnly { get; set; }
    public bool SubOnly { get; set; }
    public bool Debug { get; set; }
    public bool SkipMux { get; set; }
    /// <summary>重新封装时不把 moov 前置, 省掉一整轮全文件重写。与 SimplyMux 一样属于写布局偏好, 不是元数据内容。</summary>
    public bool NoFaststart { get; set; }
    public bool SkipSubtitle { get; set; }
    public bool SkipCover { get; set; }
    public bool MetadataOnly { get; set; }
    /// <summary>
    /// 只把元数据导出到视频外部的 sidecar, 不重写视频、不调播放接口。
    /// internal: 目录级重封装不该成为 HTTP 任务可设置的字段(ServeRequestOptions 继承 MyOption), 同 BbdowntJsonDir。
    /// </summary>
    internal bool MetadataExport { get; set; }
    /// <summary>
    /// 与 MetadataExport 产出同样的 sidecar, 但数据源只有本地文件本身(ffprobe 读标签/章节, ffmpeg 抽封面与字幕),
    /// 不调任何接口也不登录。按目录树扫描, 因此同样 internal: 不该成为 HTTP 任务可设置的字段。
    /// </summary>
    internal bool MetadataExportLocal { get; set; }
    /// <summary>
    /// 把 --export-metadata 导出的 sidecar 并发写回视频, 不走网络也不探测原文件。只用于 update-downloaded。
    /// </summary>
    internal bool MetadataApply { get; set; }
    internal int ConcurrentMux { get; set; } = 4;
    /// <summary>
    /// 元数据写回时整集暂存文件所在的目录, 仅当它与目标文件不同卷才生效。
    /// internal: 同 MetadataApply/ConcurrentMux, 不该让 HTTP 任务在本地任意路径建目录写大文件。
    /// </summary>
    internal string ScratchDir { get; set; } = "";
    /// <summary>
    /// 只更新 bbdownt.json 元数据, 不调 playurl、不写任何媒体文件; 与 update-downloaded 配合可迁移旧目录。
    /// </summary>
    public bool JsonOnly { get; set; }
    /// <summary>
    /// ud 专用: 重新读系列菜单, 把清单里还没有的季按 -S 的方式下载并登记。
    /// 只对 kind="series" 的 PGC 系列目录生效; 与仅刷新产物的选项互斥。
    /// </summary>
    public bool NewSeasons { get; set; }
    /// <summary>
    /// json-only 模式的写出目录: ud 场景由 BuildChild 直通 bbdownt.json 所在目录, 免疫文件名模板漂移。
    /// 不来自命令行, 故 internal 不进 API JSON。
    /// </summary>
    internal string? BbdowntJsonDir { get; set; }
    /// <summary>
    /// UGC 合集分区子任务的元数据上下文: 非空时元数据合并进分区目录的 sources[],
    /// 而不是写普通 bbdownt.json。internal: 同 BbdowntJsonDir, 不该成为 HTTP 任务可设置的字段。
    /// </summary>
    internal PartitionContext? Partition { get; set; }
    public bool ForceHttp { get; set; } = true;
    public bool DownloadDanmaku { get; set; } = false;
    public string? DownloadDanmakuFormats { get; set; }
    public bool SkipAi { get; set; } = true;
    public string? SubtitleLanguage { get; set; }
    public string? AiSubtitlePolicy { get; set; }
    public bool VideoAscending { get; set; } = false;
    public bool AudioAscending { get; set; } = false;
    public bool AllowPcdn { get; set; } = false;
    public bool ForceReplaceHost { get; set; } = true;
    public bool SaveArchivesToFile { get; set; } = false;
    public string FilePattern { get; set; } = "";
    public string MultiFilePattern { get; set; } = "";
    public string SelectPage { get; set; } = "";
    internal bool SelectPageSpecified { get; set; }
    /// <summary>
    /// 系列模式要下载的季: "季名[=选集],..." 或 ALL。季名可用系列菜单短名或完整作品名。
    /// internal: 同 BbdowntJsonDir, 不该让 HTTP 任务在服务端触发整系列下载。
    /// </summary>
    internal string? SelectSeries { get; set; }
    internal bool SelectSeriesSpecified { get; set; }
    /// <summary>
    /// 图形参数助手按分P指定的视频/音频轨道序号: 页号 -> 排序后轨道列表的下标。
    /// 给了就不再进 <see cref="Program"/> 的 -ia 提问, 缺失的一项按 0 处理。
    /// internal: 同 SelectSeries, 不该成为 HTTP 任务可设置的字段。
    /// </summary>
    internal Dictionary<int, int> SelectVideoByPage { get; set; } = new();

    internal Dictionary<int, int> SelectAudioByPage { get; set; } = new();

    /// <summary>
    /// 按分P指定要下载的字幕 id(与 -ia 多选的结果同源)。空集合表示"这一P不要字幕"。
    /// </summary>
    internal Dictionary<int, HashSet<string>> SelectSubtitleByPage { get; set; } = new();

    /// <summary>
    /// 追更独占模式下只处理 bbdownt.json 已记载的这些分P；不来自命令行，故 internal 不进 API JSON。
    /// </summary>
    internal List<int>? UpdateRecordedPages { get; set; }
    /// <summary>
    /// --export-metadata 用: 页号 -> bbdownt.json 里 pages[].file 记的成品文件名(相对 BbdowntJsonDir)。
    /// 当前 -F/-M 模板拼出的名字可能与当初下载时不同, 直接按记录名定位才找得到已存在的成片。
    /// </summary>
    internal IReadOnlyDictionary<int, string>? UpdateRecordedFiles { get; set; }
    /// <summary>
    /// 即使弹幕文件已存在也重新下载覆盖。只由 update-downloaded 的 BuildChild 置真:
    /// ud 的语义就是刷新弹幕, 常规下载遇到齐全的弹幕文件应当跳过。
    /// internal 且刻意不进 ForBatchVideo 的重置表: ServeRequestOptions 继承 MyOption,
    /// 该标记不能有 HTTP 任务入口(同 BbdowntJsonDir/UpdateRecordedPages)。
    /// </summary>
    internal bool RefreshExistingDanmaku { get; set; }
    /// <summary>
    /// ud 追更子任务: 产物已钉回 bbdownt.json 记录所在目录, 同名目录分流(BangumiOutputDirectoryResolver)
    /// 不再改道——记录目录的身份就是本次追更目标, 分流(尤其是旧版 json 无 seasonId 时按文件探测)
    /// 会把产物送进"原名1"之类的嵌套新目录, 让"已存在则跳过"失效。
    /// 只由 UpdateDownloaded.BuildChild/PinOutputToMetadataDir 置真; internal 且不进 HTTP 任务 JSON。
    /// </summary>
    internal bool SkipOutputDirectorySplit { get; set; }
    public string Language { get; set; } = "";
    public string? AudioLanguage { get; set; }
    public string UserAgent { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string Aria2cArgs { get; set; } = "";
    public string WorkDir { get; set; } = "";
    public string FFmpegPath { get; set; } = "";
    public string Mp4boxPath { get; set; } = "";
    public string Aria2cPath { get; set; } = "";
    public string UposHost { get; set; } = "";
    public string DelayPerPage { get; set; } = "0";
    public bool DownloadAll { get; set; }
    public int DelayPerVideo { get; set; } = 10;
    public string Host { get; set; } = "api.bilibili.com";
    public string EpHost { get; set; } = "api.bilibili.com";
    public string TvHost { get; set; } = "api.snm0516.aisee.tv";
    public string Area { get; set; } = "";
    public string? ConfigFile { get; set; }
    //以下仅为兼容旧版本命令行，不建议使用
    public string Aria2cProxy { get; set; } = "";
    public bool OnlyHevc { get; set; }
    public bool OnlyAvc { get; set; }
    public bool OnlyAv1 { get; set; }
    public bool AddDfnSubfix { get; set; }
    public bool NoPaddingPageNum { get; set; }
    public bool BandwithAscending { get; set; }

    /// <summary>
    /// 系列模式专用: 模板没写 &lt;seriesTitle&gt; 但工作目录下已有系列目录时, 把目录名并进模板前缀,
    /// 让本次下载落进那个目录。绝对路径模板不动(加前缀会拼出无效路径)。
    /// </summary>
    /// <summary>
    /// 用户是否显式给了单P/多P文件名模板(命令行或配置文件)。-S 只对默认模板自动准备系列目录,
    /// 显式模板由用户负责结构, 程序不再替他插层级。
    /// </summary>
    internal bool HasCustomFilePattern => !string.IsNullOrWhiteSpace(FilePattern);

    internal bool HasCustomMultiFilePattern => !string.IsNullOrWhiteSpace(MultiFilePattern);

    internal MyOption WithTemplatePrefix(string prefix)
    {
        var copy = (MyOption)MemberwiseClone();
        // 模板为空时子任务会回落到 Program 的默认模板, 因此这里把默认模板也显式带上前缀
        copy.FilePattern = PrefixTemplate(
            string.IsNullOrEmpty(FilePattern) ? Program.SinglePageDefaultSavePath : FilePattern, prefix);
        copy.MultiFilePattern = PrefixTemplate(
            string.IsNullOrEmpty(MultiFilePattern) ? Program.MultiPageDefaultSavePath : MultiFilePattern, prefix);
        return copy;
    }

    private static string PrefixTemplate(string format, string prefix)
    {
        if (string.IsNullOrEmpty(format)) return format;
        if (SeriesOutputPlan.UsesSeriesTitle(format)) return format;
        if (Path.IsPathRooted(format)) return format;
        return prefix + "/" + format;
    }

    internal MyOption ForBatchVideo(string url, string workDir)
    {
        // All options are value types or immutable strings. Preserve explicit
        // selection/order flags while isolating mutations made for one video.
        var copy = (MyOption)MemberwiseClone();
        copy.Url = url;
        copy.DownloadAll = false;
        copy.WorkDir = workDir;
        // 追更的单次限制不随批量复制扩散
        copy.UpdateRecordedPages = null;
        copy.UpdateRecordedFiles = null;
        copy.BbdowntJsonDir = null;
        copy.Partition = null;
        // 新季发现只属于本次 ud 调度, 子任务自己就是一个季, 不能再递归发现
        copy.NewSeasons = false;
        // 系列选择不随批量复制扩散: 子任务自己就是一季, 再带 -S 会递归展开
        copy.SelectSeries = null;
        copy.SelectSeriesSpecified = false;
        // 选轨按分P号索引, 套到同系列的另一部视频上只会静默选错轨道
        copy.SelectVideoByPage = new();
        copy.SelectAudioByPage = new();
        copy.SelectSubtitleByPage = new();
        // SetUpWork has already normalized these legacy switches on the parent.
        // Replaying them would append filename suffixes or proxy arguments again.
        copy.AddDfnSubfix = false;
        copy.NoPaddingPageNum = false;
        copy.Aria2cProxy = "";
        copy.OnlyHevc = copy.OnlyAvc = copy.OnlyAv1 = false;
        copy.BandwithAscending = false;
        return copy;
    }
}
