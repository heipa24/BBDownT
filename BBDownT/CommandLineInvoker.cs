using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Binding;
using System.CommandLine.Parsing;
using System.Linq;
using System.Threading.Tasks;

namespace BBDownT;

internal static class CommandLineInvoker
{
    private static readonly Argument<string> Url = new("url", description: "视频地址 或 av|bv|BV|ep|ss");
    private static readonly Option<bool> UseTvApi = new(["--use-tv-api", "-tv"], "使用TV端解析模式");
    private static readonly Option<bool> UseAppApi = new(["--use-app-api", "-app"], "使用APP端解析模式");
    private static readonly Option<bool> UseIntlApi = new(["--use-intl-api", "-intl"], "使用国际版(东南亚视频)解析模式");
    private static readonly Option<bool> UseMP4box = new(["--use-mp4box"], "使用MP4Box来混流");
    private static readonly Option<string> EncodingPriority = new(["--encoding-priority", "-e"], "视频及音频编码的选择优先级, 用逗号分割 例: \"hevc,av1,avc,flac,eac3,m4a\"；与 -q 同时使用时越靠前越优先");
    private static readonly Option<string> DfnPriority = new(["--dfn-priority", "-q"], "画质优先级,用逗号分隔 例: \"8K 超高清, 1080P 高码率, HDR 真彩, 杜比视界\"；与 -e 同时使用时越靠前越优先");
    private static readonly Option<bool> OnlyShowInfo = new(["--only-show-info", "-info"], "仅解析音视频和字幕信息，不下载；配合 --sub-only 仅列出字幕");
    private static readonly Option<bool> HideStreams = new(["--hide-streams", "-hs"], "不要显示所有可用音视频流");
    private static readonly Option<bool> Interactive = new(["--interactive", "-ia"], "交互式选择音视频和字幕；字幕支持多选");
    private static readonly Option<bool> ShowAll = new(["--show-all"], "展示所有分P标题");
    private static readonly Option<bool> UseAria2c = new(["--use-aria2c", "-aria2"], "调用aria2c进行下载(默认使用内置下载器, 需显式传入本参数才会启用aria2)");
    private static readonly Option<bool> NoAria2c = new(["--no-aria2"], "强制使用内置下载器(当前版本默认即为内置下载器, 保留该参数用于兼容旧命令)");
    private static readonly Option<string> Aria2cArgs = new(["--aria2c-args"], "调用aria2c的附加参数(默认包含\"-x16 -s16 -j16 --min-split-size=1M\"等, 使用时注意字符串转义)");
    private static readonly Option<bool> MultiThread = new(["--multi-thread", "-mt"], "使用多线程下载(默认开启)");
    private static readonly Option<string> SelectPage = new(["--select-page", "-p"], "选择指定分p或分p范围: (-p 8 或 -p 1,2 或 -p 3-5 或 -p ALL 或 -p LAST 或 -p 3,5,LATEST)");
    private static readonly Option<string> SelectSeries = new(["--select-series", "-S"], "按名称选择系列下要下载的季/电影, 或普通投稿合集(含无分区合集)里的分区; 逗号分隔, 每项可写 \"季名=选集\": -S ALL 或 -S \"黎明前奏 日配版\" 或 -S \"黎明前奏 日配版=1-3,U探泰拉=ALL\"; PGC 季名可写系列菜单短名或完整作品名, UGC 写分区名且序号按分区内计, UGC 合集使用固定命名并忽略 -F/-M; 无分区的 UGC 合集(接口只有一个默认分区)平铺到合集目录, 用 -S \"正片=1-3\" 或直接 -S 1-3/-S LAST; 纯序号只在无分区合集里解释; 未写 =选集时下载整季/整个分区; 与 -p/--select-page 互斥(选集写进 -S), 可与 --interactive、--select-video/--select-audio/--select-subtitle 同用");
    // 选轨参数只服务于图形参数助手(网页里选好的轨道要能交给子进程), 因而不进 --help。
    // 取值是 P号:序号, 同一种选择多条用分号分隔; 给了就不再进 -ia 的逐项提问。
    private static readonly Option<string> SelectVideo = new(["--select-video"], $"按分P指定视频流序号({TrackSelection.VideoFormat}), 多条用分号分隔; 图形参数助手使用")
    {
        IsHidden = true
    };
    private static readonly Option<string> SelectAudio = new(["--select-audio"], $"按分P指定音频流序号({TrackSelection.AudioFormat}), 多条用分号分隔; 图形参数助手使用")
    {
        IsHidden = true
    };
    private static readonly Option<string> SelectSubtitle = new(["--select-subtitle"], $"按分P指定字幕id({TrackSelection.SubtitleFormat}), 多条用分号分隔")
    {
        IsHidden = true
    };
    private static readonly Option<bool> SimplyMux = new(["--simply-mux"], "精简混流，不增加描述、作者等信息");
    private static readonly Option<bool> AudioOnly = new(["--audio-only"], "仅下载音频；与 --video-only 同时使用时下载两条独立主流并跳过混流，源不支持时失败");
    private static readonly Option<bool> VideoOnly = new(["--video-only"], "仅下载视频；与 --audio-only 同时使用时下载两条独立主流并跳过混流，源不支持时失败");
    private static readonly Option<bool> DanmakuOnly = new(["--danmaku-only"], "仅下载弹幕");
    private static readonly Option<bool> CoverOnly = new(["--cover-only"], "仅下载封面");
    private static readonly Option<bool> SubOnly = new(["--sub-only"], "仅下载字幕");
    private static readonly Option<bool> Debug = new(["--debug"], "输出调试日志");
    private static readonly Option<bool> SkipMux = new(["--skip-mux"], "跳过混流步骤");
    private static readonly Option<bool> NoFaststart = new(["--no-faststart"], "重新封装时不把 moov 前置(仅影响 --metadata-only 与 --apply-metadata): 省掉把整个文件重写一遍的开销, 大目录写回快近一倍; 代价是 HTTP 渐进式直连播放时首包变慢, 本地播放与 Emby/Jellyfin/Plex 读本地文件无影响");
    private static readonly Option<bool> SkipSubtitle = new(["--skip-subtitle"], "跳过字幕下载");
    private static readonly Option<bool> SkipCover = new(["--skip-cover"], "跳过封面下载");
    private static readonly Option<bool> MetadataOnly = new(["--metadata-only"], "输出文件已存在时仅更新其元数据(标题/描述/封面/章节/字幕)，不重新下载或重编码音视频流；会保留原文件已有的音频语言/字幕标题等标签，接口只返回试看片段时先校验原文件为完整正片再刷新(需要 ffprobe)");
    private static readonly Option<bool> MetadataExport = new(["--export-metadata", "-em"], "【仅 ud】已存在的成片只读文件头并把元数据(标题/描述/封面/章节/字幕/原文件流标签)写到视频外部: <文件名>.meta.json 加 <文件名>.meta/ 附属目录; 不重写视频、不下载媒体, 与 --apply-metadata 配合分两步替代 --metadata-only(需要 ffprobe; 章节与混流同源, 番剧无 view_points 时会读一次播放响应取片头片尾分段; 只与 update-downloaded 配合使用)");
    private static readonly Option<bool> MetadataExportLocal = new(["--export-metadata-local", "-eml"], "【仅 ud】与 --export-metadata 产出同样的外挂元数据, 但一个字都不从接口取: 标题/简介/UP 主/发布时间取视频容器里已有的标签, 章节取文件里已有的, 封面与内嵌字幕用 ffmpeg 从流里抽成文件; 不登录、不联网、不读 bbdownt.json, 任何来源的视频都能处理, 容器里没有的字段退回用文件名(需要 ffprobe 与 ffmpeg; 只处理 mp4 家族容器 .mp4/.m4a/.m4v, 因为只有它们能被 --apply-metadata 原样写回, 其余扩展名只告警跳过; 位图字幕(pgs/dvd/dvb)转 srt 需要 OCR, 有一条就整批字幕都不导, 写回时原字幕流会被逐字保留; 只与 update-downloaded 配合使用)");
    private static readonly Option<bool> MetadataApply = new(["--apply-metadata", "-am"], "【仅 ud】不调网络、不为写回而读回原文件标签, 把 --export-metadata 导出的外挂元数据并发写回视频(-c copy 重新封装); 元数据已经一致的文件只读一次文件头就跳过, 写回成功或跳过的文件其 .meta.json 与 .meta/ 会被删除, 失败的原文件不动、外挂元数据保留, Ctrl+C 中断后重跑即从断点继续; 只与 update-downloaded 配合使用");
    private static readonly Option<int> ConcurrentMux = new(["--concurrent-mux", "-cm"], "【仅 ud】同时运行的 ffmpeg 数量, 默认4, 取值1-16: --apply-metadata 写回与 --export-metadata-local 抽封面/字幕时都按它并发; 机械盘或NAS上并发越高越可能变慢, 建议1-2");
    private static readonly Option<string> ScratchDir = new(["--scratch-dir", "-sd"], "【仅 ud】ud 的元数据写回(--apply-metadata 与 --metadata-only)时把整集暂存文件放这里而不是视频旁边; 仅当它与目标文件不同卷时生效, 目录不可用时自动退回原地暂存并说明原因; 支持 %TEMP% 等环境变量, 目录不存在会创建; 每个并发 worker 各占约一整集的空间; 媒体库在机械盘而系统盘是固态时收益最大(实测单集 1.36GB 由 252 秒降到 37 秒)");
    private static readonly Option<bool> JsonOnly = new(["--json-only"], "【仅 ud】仅更新 bbdownt.json 元数据(来源/分P/媒体信息)，不下载任何媒体、不调播放接口；可为旧目录补全新字段(无需大会员); 只与 update-downloaded 配合使用");
    private static readonly Option<bool> NewSeasons = new(["--new-seasons", "-ns"], "【仅 ud】重新读系列菜单, 把系列目录里还没下载过的季(清单里没有, 或登记为 skipped 且没有目录)按 -S 的方式下载并登记进系列清单; 只对 kind=\"series\" 的 PGC 系列目录生效, 与 --json-only/--danmaku-only/--metadata-only 等仅刷新产物的选项互斥");
    private static readonly Option<bool> ForceHttp = new(["--force-http"], "下载音视频时强制使用HTTP协议替换HTTPS(默认开启)");
    private static readonly Option<bool> DownloadDanmaku = new(["--download-danmaku", "-dd"], "下载弹幕");
    private static readonly Option<string> DownloadDanmakuFormats = new(["--download-danmaku-formats", "-ddf"], $"指定需下载的弹幕格式, 用逗号分隔, 可选 {string.Join('/', BBDownTDanmakuFormatInfo.AllFormatNames)}, 默认: \"{string.Join(',', BBDownTDanmakuFormatInfo.AllFormatNames)}\"");
    private static readonly Option<bool> SkipAi = new(["--skip-ai"], description: "跳过AI字幕下载(默认开启)");
    private static readonly Option<string> SubtitleLanguage = new(["--subtitle-language"], "筛选字幕语言，逗号分隔；zh/en 匹配语言族，zh-Hans/ai-zh 精确匹配");
    private static readonly Option<string> AiSubtitlePolicy = new(["--ai-subtitle-policy"], "字幕AI策略: exclude/include/prefer-human/only；显式指定时优先于 --skip-ai");

    static CommandLineInvoker()
    {
        AudioLanguage.AddValidator(result => result.ErrorMessage = AudioLanguageSelection.ValidateCode(result.GetValueOrDefault<string>()));
        SubtitleLanguage.AddValidator(result => result.ErrorMessage = SubtitleSelection.ValidateLanguage(result.GetValueOrDefault<string>()));
        AiSubtitlePolicy.AddValidator(result => result.ErrorMessage = SubtitleSelection.ValidatePolicy(result.GetValueOrDefault<string>()));
        ConcurrentMux.AddValidator(result =>
        {
            var value = result.GetValueOrDefault<int>();
            if (result.Tokens.Count > 0 && value is < 1 or > 16) result.ErrorMessage = "--concurrent-mux 取值范围为 1-16";
        });
        SelectVideo.AddValidator(result => result.ErrorMessage = FirstError(result, "--select-video", TrackSelection.ValidateIndex));
        SelectAudio.AddValidator(result => result.ErrorMessage = FirstError(result, "--select-audio", TrackSelection.ValidateIndex));
        SelectSubtitle.AddValidator(result => result.ErrorMessage = FirstError(result, "--select-subtitle", TrackSelection.ValidateSubtitle));
    }

    /// <summary>校验选轨选项的分号列表, 返回第一条错误; 没给值时返回 null。</summary>
    private static string? FirstError(OptionResult result, string optionName, Func<string?, string, string?> validate)
    {
        foreach (var token in result.Tokens)
        {
            var error = validate(token.Value, optionName);
            if (error is not null) return error;
        }
        return null;
    }

    private static readonly Option<bool> VideoAscending = new(["--video-ascending"], "视频升序(最小体积优先)");
    private static readonly Option<bool> AudioAscending = new(["--audio-ascending"], "音频升序(最小体积优先)");
    private static readonly Option<bool> AllowPcdn = new(["--allow-pcdn"], "不替换PCDN域名, 仅在正常情况与--upos-host均无法下载时使用");
    private static readonly Option<string> Language = new(["--language"], "设置混流的音频语言(代码), 如chi, jpn等");
    private static readonly Option<string> AudioLanguage = new(["--audio-language"], "选择配音语言，精确匹配 -info 列出的代码；仅默认WEB/DASH模式，输出文件附加语言后缀");
    private static readonly Option<string> UserAgent = new(["--user-agent", "-ua"], "指定user-agent；登录态默认使用持久化浏览器配置，匿名默认使用随机user-agent");
    private static readonly Option<string> Cookie = new(["--cookie", "-c"], "设置字符串cookie用以下载网页接口的会员内容");
    private static readonly Option<string> AccessToken = new(["--access-token", "-token"], "设置access_token用以下载TV/APP接口的会员内容");
    private static readonly Option<string> WorkDir = new(["--work-dir"], "设置程序的工作目录");
    private static readonly Option<string> FFmpegPath = new(["--ffmpeg-path"], "设置ffmpeg的路径");
    private static readonly Option<string> Mp4boxPath = new(["--mp4box-path"], "设置mp4box的路径");
    private static readonly Option<string> Aria2cPath = new(["--aria2c-path"], "设置aria2c的路径");
    private static readonly Option<string> UposHost = new(["--upos-host"], "自定义upos服务器");
    private static readonly Option<bool> ForceReplaceHost = new(["--force-replace-host"], "强制替换下载服务器host(默认开启)");
    private static readonly Option<bool> SaveArchivesToFile = new(["--save-archives-to-file"], "将下载过的视频记录到本地文件中, 用于后续跳过下载同个视频");
    private static readonly Option<string> DelayPerPage = new(["--delay-per-page"], "设置下载合集分P之间的下载间隔时间(单位: 秒, 默认无间隔)");
    private static readonly Option<bool> DownloadAll = new(["--download-all"], "导出UP主空间TXT清单后，按清单逐条下载全部投稿");
    private static readonly Option<int> DelayPerVideo = new(["--delay-per-video"], "批量下载时视频之间的间隔秒数，默认10；update-downloaded(ud) 的目录之间默认3，0为不等待");
    private static readonly Option<string> FilePattern = new(["--file-pattern", "-F"], 
        $"使用内置变量自定义单P存储文件名:\r\n\r\n" + 
        $"<videoTitle>: 视频主标题\r\n" + 
        $"<pageNumber>: 视频分P序号\r\n" + 
        $"<pageNumberWithZero>: 视频分P序号(前缀补零)\r\n" + 
        $"<pageTitle>: 视频分P标题\r\n" + 
        $"<bvid>: 视频BV号\r\n" + 
        $"<aid>: 视频aid\r\n" + 
        $"<cid>: 视频cid\r\n" + 
        $"<dfn>: 视频清晰度\r\n" + 
        $"<res>: 视频分辨率\r\n" + 
        $"<fps>: 视频帧率\r\n" + 
        $"<videoCodecs>: 视频编码\r\n" + 
        $"<videoBandwidth>: 视频码率\r\n" + 
        $"<audioCodecs>: 音频编码\r\n" + 
        $"<audioBandwidth>: 音频码率\r\n" + 
        $"<ownerName>: 上传者名称\r\n" + 
        $"<ownerMid>: 上传者mid\r\n" + 
        $"<publishDate>: 收藏夹/番剧/合集发布时间\r\n" + 
        $"<videoDate>: 视频发布时间(分p视频发布时间与<publishDate>相同)\r\n" + 
        $"<apiType>: API类型(TV/APP/INTL/WEB)\r\n\r\n" + 
        $"默认为: {Program.SinglePageDefaultSavePath}\r\n" +
        $"当启用 -S(按系列下载)且未显式给 -F/-M 时, PGC 系列默认为: <seriesTitle>/{Program.SinglePageDefaultSavePath}\r\n" +
        "显式给 -F 或 -M 中任意一个时, 视为自定义目录结构, 不再自动插入 <seriesTitle>/; 要程序定位系列目录请在模板里写 <seriesTitle>。\r\n" +
        "UGC 合集(普通投稿)使用固定命名, 忽略 -F/-M。\r\n");
    private static readonly Option<string> MultiFilePattern = new(["--multi-file-pattern", "-M"], $"使用内置变量自定义多P存储文件名:\r\n\r\n默认为: {Program.MultiPageDefaultSavePath}\r\n当启用 -S(按系列下载)且未显式给 -F/-M 时, PGC 系列默认为: <seriesTitle>/{Program.MultiPageDefaultSavePath}\r\n显式给 -F 或 -M 中任意一个时, 视为自定义目录结构, 不再自动插入 <seriesTitle>/; 要程序定位系列目录请在模板里写 <seriesTitle>。\r\nUGC 合集(普通投稿)使用固定命名, 忽略 -F/-M。");
    private static readonly Option<string> Host = new(["--host"], "指定BiliPlus host(使用BiliPlus需要access_token, 不需要cookie, 解析服务器能够获取你账号的大部分权限!)");
    private static readonly Option<string> EpHost = new(["--ep-host"], "指定BiliPlus EP host(用于代理api.bilibili.com/pgc/view/web/season, 大部分解析服务器不支持代理该接口)");
    private static readonly Option<string> TvHost = new(["--tv-host"], "自定义tv端接口请求Host(用于代理api.snm0516.aisee.tv)");
    private static readonly Option<string> Area = new(["--area"], "(hk|tw|th) 使用BiliPlus时必选, 指定BiliPlus area");
    private static readonly Option<string> ConfigFile = new(["--config-file"], "读取指定的BBDownT本地配置文件(默认为: BBDownT.config)");//以下仅为兼容旧版本命令行, 不建议使用
    private static readonly Option<string> Aria2cProxy = new(["--aria2c-proxy"], "调用aria2c进行下载时的代理地址配置") { IsHidden = true };
    private static readonly Option<bool> OnlyHevc = new(["--only-hevc", "-hevc"], "只下载hevc编码") { IsHidden = true };
    private static readonly Option<bool> OnlyAvc = new(["--only-avc", "-avc"], "只下载avc编码") { IsHidden = true };
    private static readonly Option<bool> OnlyAv1 = new(["--only-av1", "-av1"], "只下载av1编码") { IsHidden = true };
    private static readonly Option<bool> AddDfnSubfix = new(["--add-dfn-subfix"], "为文件加入清晰度后缀, 如XXX[1080P 高码率]") { IsHidden = true };
    private static readonly Option<bool> NoPaddingPageNum = new(["--no-padding-page-num"], "不给分P序号补零") { IsHidden = true };
    private static readonly Option<bool> BandwithAscending = new(["--bandwith-ascending"], "比特率升序(最小体积优先)") { IsHidden = true };


    internal class MyOptionBinder : BinderBase<MyOption>
    {
        protected override MyOption GetBoundValue(BindingContext bindingContext) =>
            Bind(bindingContext.ParseResult, bindingContext.ParseResult.GetValueForArgument(Url));

        /// <summary>
        /// 从解析结果装配 MyOption。子命令共用同一批 global option 实例，
        /// 因此这里只依赖 ParseResult 与所属命令，位置参数由调用方给出（子命令没有 url）。
        /// </summary>
        internal static MyOption Bind(ParseResult parseResult, string url)
        {
            var option = new MyOption
            {
                Url = url,
                EncodingPriorityFirst = CommandLineOptionOrder.EncodingPrecedesQuality(
                    parseResult.Tokens.Select(token => token.Value))
            };

            if (parseResult.HasOption(UseTvApi)) option.UseTvApi = parseResult.GetValueForOption(UseTvApi)!;
            if (parseResult.HasOption(UseAppApi)) option.UseAppApi = parseResult.GetValueForOption(UseAppApi)!;
            if (parseResult.HasOption(UseIntlApi)) option.UseIntlApi = parseResult.GetValueForOption(UseIntlApi)!;
            if (parseResult.HasOption(UseMP4box)) option.UseMP4box = parseResult.GetValueForOption(UseMP4box)!;
            if (parseResult.HasOption(EncodingPriority)) option.EncodingPriority = parseResult.GetValueForOption(EncodingPriority)!;
            if (parseResult.HasOption(DfnPriority)) option.DfnPriority = parseResult.GetValueForOption(DfnPriority)!;
            if (parseResult.HasOption(OnlyShowInfo)) option.OnlyShowInfo = parseResult.GetValueForOption(OnlyShowInfo)!;
            if (parseResult.HasOption(ShowAll)) option.ShowAll = parseResult.GetValueForOption(ShowAll)!;
            if (parseResult.HasOption(UseAria2c)) option.UseAria2c = parseResult.GetValueForOption(UseAria2c)!;
            if (parseResult.HasOption(NoAria2c)) option.NoAria2c = parseResult.GetValueForOption(NoAria2c)!;
            if (parseResult.HasOption(Interactive)) option.Interactive = parseResult.GetValueForOption(Interactive)!;
            if (parseResult.HasOption(HideStreams)) option.HideStreams = parseResult.GetValueForOption(HideStreams)!;
            if (parseResult.HasOption(MultiThread)) option.MultiThread = parseResult.GetValueForOption(MultiThread)!;
            if (parseResult.HasOption(SimplyMux)) option.SimplyMux = parseResult.GetValueForOption(SimplyMux)!;
            if (parseResult.HasOption(VideoOnly)) option.VideoOnly = parseResult.GetValueForOption(VideoOnly)!;
            if (parseResult.HasOption(AudioOnly)) option.AudioOnly = parseResult.GetValueForOption(AudioOnly)!;
            if (parseResult.HasOption(DanmakuOnly)) option.DanmakuOnly = parseResult.GetValueForOption(DanmakuOnly)!;
            if (parseResult.HasOption(CoverOnly)) option.CoverOnly = parseResult.GetValueForOption(CoverOnly)!;
            if (parseResult.HasOption(SubOnly)) option.SubOnly = parseResult.GetValueForOption(SubOnly)!;
            if (parseResult.HasOption(Debug)) option.Debug = parseResult.GetValueForOption(Debug)!;
            if (parseResult.HasOption(SkipMux)) option.SkipMux = parseResult.GetValueForOption(SkipMux)!;
            if (parseResult.HasOption(NoFaststart)) option.NoFaststart = parseResult.GetValueForOption(NoFaststart)!;
            if (parseResult.HasOption(SkipSubtitle)) option.SkipSubtitle = parseResult.GetValueForOption(SkipSubtitle)!;
            if (parseResult.HasOption(SkipCover)) option.SkipCover = parseResult.GetValueForOption(SkipCover)!;
            if (parseResult.HasOption(MetadataOnly)) option.MetadataOnly = parseResult.GetValueForOption(MetadataOnly)!;
            if (parseResult.HasOption(MetadataExport)) option.MetadataExport = parseResult.GetValueForOption(MetadataExport)!;
            if (parseResult.HasOption(MetadataExportLocal)) option.MetadataExportLocal = parseResult.GetValueForOption(MetadataExportLocal)!;
            if (parseResult.HasOption(MetadataApply)) option.MetadataApply = parseResult.GetValueForOption(MetadataApply)!;
            if (parseResult.HasOption(ConcurrentMux)) option.ConcurrentMux = parseResult.GetValueForOption(ConcurrentMux)!;
            if (parseResult.HasOption(ScratchDir)) option.ScratchDir = parseResult.GetValueForOption(ScratchDir)!;
            if (parseResult.HasOption(JsonOnly)) option.JsonOnly = parseResult.GetValueForOption(JsonOnly)!;
            if (parseResult.HasOption(NewSeasons)) option.NewSeasons = parseResult.GetValueForOption(NewSeasons)!;
            if (parseResult.HasOption(ForceHttp)) option.ForceHttp = parseResult.GetValueForOption(ForceHttp)!;
            if (parseResult.HasOption(DownloadDanmaku)) option.DownloadDanmaku = parseResult.GetValueForOption(DownloadDanmaku)!;
            if (parseResult.HasOption(DownloadDanmakuFormats)) option.DownloadDanmakuFormats = parseResult.GetValueForOption(DownloadDanmakuFormats)!;
            if (parseResult.HasOption(SkipAi)) option.SkipAi = parseResult.GetValueForOption(SkipAi)!;
            if (parseResult.HasOption(SubtitleLanguage)) option.SubtitleLanguage = parseResult.GetValueForOption(SubtitleLanguage);
            if (parseResult.HasOption(AiSubtitlePolicy)) option.AiSubtitlePolicy = parseResult.GetValueForOption(AiSubtitlePolicy);
            if (parseResult.HasOption(VideoAscending)) option.VideoAscending = parseResult.GetValueForOption(VideoAscending)!;
            if (parseResult.HasOption(AudioAscending)) option.AudioAscending = parseResult.GetValueForOption(AudioAscending)!;
            if (parseResult.HasOption(AllowPcdn)) option.AllowPcdn = parseResult.GetValueForOption(AllowPcdn)!;
            if (parseResult.HasOption(FilePattern)) option.FilePattern = parseResult.GetValueForOption(FilePattern)!;
            if (parseResult.HasOption(MultiFilePattern)) option.MultiFilePattern = parseResult.GetValueForOption(MultiFilePattern)!;
            if (parseResult.HasOption(SelectPage))
            {
                option.SelectPage = parseResult.GetValueForOption(SelectPage)!;
                option.SelectPageSpecified = true;
            }
            if (parseResult.HasOption(SelectSeries))
            {
                option.SelectSeries = parseResult.GetValueForOption(SelectSeries);
                option.SelectSeriesSpecified = true;
            }
            if (parseResult.HasOption(SelectVideo))
                option.SelectVideoByPage = TrackSelection.ParseIndexMap(One(parseResult.GetValueForOption(SelectVideo)));
            if (parseResult.HasOption(SelectAudio))
                option.SelectAudioByPage = TrackSelection.ParseIndexMap(One(parseResult.GetValueForOption(SelectAudio)));
            if (parseResult.HasOption(SelectSubtitle))
                option.SelectSubtitleByPage = TrackSelection.ParseSubtitleMap(One(parseResult.GetValueForOption(SelectSubtitle)));

            static string[] One(string? value) => value is null ? [] : [value];
            if (parseResult.HasOption(Language)) option.Language = parseResult.GetValueForOption(Language)!;
            if (parseResult.HasOption(AudioLanguage)) option.AudioLanguage = parseResult.GetValueForOption(AudioLanguage);
            if (parseResult.HasOption(UserAgent)) option.UserAgent = parseResult.GetValueForOption(UserAgent)!;
            if (parseResult.HasOption(Cookie)) option.Cookie = parseResult.GetValueForOption(Cookie)!;
            if (parseResult.HasOption(AccessToken)) option.AccessToken = parseResult.GetValueForOption(AccessToken)!;
            if (parseResult.HasOption(Aria2cArgs)) option.Aria2cArgs = parseResult.GetValueForOption(Aria2cArgs)!;
            if (parseResult.HasOption(WorkDir)) option.WorkDir = parseResult.GetValueForOption(WorkDir)!;
            if (parseResult.HasOption(FFmpegPath)) option.FFmpegPath = parseResult.GetValueForOption(FFmpegPath)!;
            if (parseResult.HasOption(Mp4boxPath)) option.Mp4boxPath = parseResult.GetValueForOption(Mp4boxPath)!;
            if (parseResult.HasOption(Aria2cPath)) option.Aria2cPath = parseResult.GetValueForOption(Aria2cPath)!;
            if (parseResult.HasOption(UposHost)) option.UposHost = parseResult.GetValueForOption(UposHost)!;
            if (parseResult.HasOption(ForceReplaceHost)) option.ForceReplaceHost = parseResult.GetValueForOption(ForceReplaceHost)!;
            if (parseResult.HasOption(SaveArchivesToFile)) option.SaveArchivesToFile = parseResult.GetValueForOption(SaveArchivesToFile)!;
            if (parseResult.HasOption(DelayPerPage)) option.DelayPerPage = parseResult.GetValueForOption(DelayPerPage)!;
            if (parseResult.HasOption(DownloadAll)) option.DownloadAll = parseResult.GetValueForOption(DownloadAll);
            if (parseResult.HasOption(DelayPerVideo)) option.DelayPerVideo = parseResult.GetValueForOption(DelayPerVideo);
            if (parseResult.HasOption(Host)) option.Host = parseResult.GetValueForOption(Host)!;
            if (parseResult.HasOption(EpHost)) option.EpHost = parseResult.GetValueForOption(EpHost)!;
            if (parseResult.HasOption(TvHost)) option.TvHost = parseResult.GetValueForOption(TvHost)!;
            if (parseResult.HasOption(Area)) option.Area = parseResult.GetValueForOption(Area)!;
            if (parseResult.HasOption(ConfigFile)) option.ConfigFile = parseResult.GetValueForOption(ConfigFile)!;
            if (parseResult.HasOption(Aria2cProxy)) option.Aria2cProxy = parseResult.GetValueForOption(Aria2cProxy)!;
            if (parseResult.HasOption(OnlyHevc)) option.OnlyHevc = parseResult.GetValueForOption(OnlyHevc)!;
            if (parseResult.HasOption(OnlyAvc)) option.OnlyAvc = parseResult.GetValueForOption(OnlyAvc)!;
            if (parseResult.HasOption(OnlyAv1)) option.OnlyAv1 = parseResult.GetValueForOption(OnlyAv1)!;
            if (parseResult.HasOption(AddDfnSubfix)) option.AddDfnSubfix = parseResult.GetValueForOption(AddDfnSubfix)!;
            if (parseResult.HasOption(NoPaddingPageNum)) option.NoPaddingPageNum = parseResult.GetValueForOption(NoPaddingPageNum)!;
            if (parseResult.HasOption(BandwithAscending)) option.BandwithAscending = parseResult.GetValueForOption(BandwithAscending)!;
            return option;
        }
    }

    /// <summary>
    /// 根命令的全部选项，顺序与 --help 展示一致。注册为 global option 后子命令可复用同一批实例，
    /// 因此 MyOptionBinder.Bind 在子命令解析结果上依然逐项可用。
    /// </summary>
    private static readonly Option[] AllOptions =
    [
        UseTvApi,
        UseAppApi,
        UseIntlApi,
        UseMP4box,
        EncodingPriority,
        DfnPriority,
        OnlyShowInfo,
        ShowAll,
        UseAria2c,
        NoAria2c,
        Interactive,
        HideStreams,
        MultiThread,
        SimplyMux,
        VideoOnly,
        AudioOnly,
        DanmakuOnly,
        SubOnly,
        CoverOnly,
        Debug,
        SkipMux,
        NoFaststart,
        SkipSubtitle,
        SkipCover,
        MetadataOnly,
        MetadataExport,
        MetadataExportLocal,
        MetadataApply,
        ConcurrentMux,
        ScratchDir,
        JsonOnly,
        NewSeasons,
        ForceHttp,
        DownloadDanmaku,
        DownloadDanmakuFormats,
        SkipAi,
        SubtitleLanguage,
        AiSubtitlePolicy,
        VideoAscending,
        AudioAscending,
        AllowPcdn,
        FilePattern,
        MultiFilePattern,
        SelectPage,
        SelectSeries,
        SelectVideo,
        SelectAudio,
        SelectSubtitle,
        Language,
        AudioLanguage,
        UserAgent,
        Cookie,
        AccessToken,
        Aria2cArgs,
        WorkDir,
        FFmpegPath,
        Mp4boxPath,
        Aria2cPath,
        UposHost,
        ForceReplaceHost,
        SaveArchivesToFile,
        DelayPerPage,
        DownloadAll,
        DelayPerVideo,
        Host,
        EpHost,
        TvHost,
        Area,
        Aria2cProxy,
        OnlyHevc,
        OnlyAvc,
        OnlyAv1,
        AddDfnSubfix,
        NoPaddingPageNum,
        BandwithAscending,
        ConfigFile
    ];

    /// <summary>
    /// 全部选项的别名，供配置文件校验使用：global option 不在 rootCommand.Options 里，
    /// 直接读命令树会漏掉整批参数。
    /// </summary>
    public static IReadOnlyList<string> OptionAliases { get; } =
        AllOptions.SelectMany(option => option.Aliases).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// 图形参数助手读取的选项实例: 与实际解析用的是同一批, 别名/描述/类型不会漂移。
    /// 隐藏选项(curl 兼容项与选轨项)不出现在页面里, 由调用方按 IsHidden 过滤。
    /// </summary>
    internal static IReadOnlyList<Option> OptionInstances => AllOptions;

    /// <summary>
    /// 只允许跟在 ud 后面的参数。它们仍是 global option（子命令复用同一批实例），
    /// 但根命令与 login/logintv/serve 的 --help 不展示，只有 `BBDownT ud --help` 列出来。
    /// </summary>
    internal static bool IsUpdateDownloadedOnly(Option option) =>
        ReferenceEquals(option, MetadataExport)
        || ReferenceEquals(option, MetadataExportLocal)
        || ReferenceEquals(option, MetadataApply)
        || ReferenceEquals(option, ConcurrentMux)
        || ReferenceEquals(option, ScratchDir)
        || ReferenceEquals(option, JsonOnly)
        || ReferenceEquals(option, NewSeasons);

    /// <summary>
    /// 本次解析是否给出了仅 ud 参数。根命令缺 &lt;url&gt; 时用它决定报错措辞：
    /// 该说的是"这个参数只能配 ud"，而不是"你漏了视频地址"。
    /// </summary>
    internal static bool HasUpdateDownloadedOnlyOption(ParseResult parseResult) =>
        AllOptions.Any(option => IsUpdateDownloadedOnly(option)
            && parseResult.FindResultFor(option) is { IsImplicit: false });

    /// <summary>
    /// 解析结果是否只是"缺视频地址"。
    /// 不匹配 System.CommandLine 的消息文本，只看结构：本次只有一条错误、错误挂在根命令上，
    /// 且 <url> 一个 token 都没拿到。混进别的错误(如 `-q` 没给值)时交回通用分支完整列出。
    /// 调用方先限定在根命令，ud/login 等子命令不会走到这里。
    /// </summary>
    internal static bool IsUrlMissing(ParseResult parseResult) =>
        parseResult.Errors.Count == 1
        && ReferenceEquals(parseResult.Errors[0].SymbolResult, parseResult.RootCommandResult)
        && parseResult.FindResultFor(Url) is not { Tokens.Count: > 0 };

    /// <summary>
    /// 缺 &lt;url&gt; 时按用户实际给出的参数给出可复制的命令。
    /// 根命令与 ud 子命令接受的参数不同，照着 --help 只抄参数就会落到这里。
    /// </summary>
    internal static IReadOnlyList<string> DescribeMissingUrlUsage(ParseResult parseResult)
    {
        var lines = new List<string>();
        if (WasGiven(MetadataExport))
        {
            lines.Add("-em/--export-metadata 只能配合 ud 子命令使用(按目录扫描已下载的成片):");
            lines.Add("  BBDownT ud \"<目录>\" -em");
        }
        if (WasGiven(MetadataApply))
        {
            lines.Add("-am/--apply-metadata 只能配合 ud 子命令使用(按目录扫描, 不接受视频链接):");
            lines.Add("  BBDownT ud \"<目录>\" -am");
        }
        if (WasGiven(MetadataExportLocal))
        {
            lines.Add("-eml/--export-metadata-local 只能配合 ud 子命令使用(按目录树扫描视频文件):");
            lines.Add("  BBDownT ud \"<目录>\" -eml");
        }
        if (WasGiven(ConcurrentMux))
        {
            lines.Add("-cm/--concurrent-mux 只影响 ud 的 -am 与 -eml 并发, 请与它们一起给:");
            lines.Add("  BBDownT ud \"<目录>\" -am -cm 4");
            lines.Add("  BBDownT ud \"<目录>\" -eml -cm 4");
        }
        if (WasGiven(ScratchDir))
        {
            lines.Add("-sd/--scratch-dir 只能配合 ud 子命令使用(--apply-metadata 或 --metadata-only):");
            lines.Add("  BBDownT ud \"<目录>\" -am -sd \"<暂存目录>\"");
            lines.Add("  BBDownT ud \"<目录>\" --metadata-only -sd \"<暂存目录>\"");
        }
        if (WasGiven(JsonOnly))
        {
            lines.Add("--json-only 只能配合 ud 子命令使用(按目录迁移 bbdownt.json):");
            lines.Add("  BBDownT ud \"<目录>\" --json-only");
        }
        if (WasGiven(SelectSeries))
        {
            lines.Add("-S/--select-series 需要系列内的番剧/电影地址, 或带分区的普通投稿合集里的单视频地址:");
            lines.Add("  BBDownT \"https://www.bilibili.com/bangumi/play/ep789546\" -S ALL -M \"<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>\"");
            lines.Add("  BBDownT \"https://www.bilibili.com/video/BV1NGxxzhEka\" -S \"函数=1-3\"");
        }
        if (WasGiven(NewSeasons))
        {
            lines.Add("-ns/--new-seasons 只能配合 ud 子命令使用(按系列目录重读菜单, 不接受视频链接):");
            lines.Add("  BBDownT ud \"<系列目录或仓库根>\" -ns");
        }
        lines.Add("  下载单个视频:      BBDownT <url> [选项]");
        lines.Add("  追更/批量处理目录:  BBDownT ud <目录> [选项]");

        bool WasGiven(Option option) => parseResult.FindResultFor(option) is { IsImplicit: false };

        return lines;
    }

    public static RootCommand GetRootCommand(Func<MyOption, Task> action)
    {
        var rootCommand = new RootCommand
        {
            Url
        };

        foreach (var option in AllOptions) rootCommand.AddGlobalOption(option);
        rootCommand.SetHandler(async (myOption) => await action(myOption), new MyOptionBinder());

        return rootCommand;
    }

    private static readonly Argument<string> UpdateDownloadedDir =
        new("dir", "要追更的目录: 仓库根(扫描其直接子目录)或番剧目录本身(其下有 bbdownt.json), 默认为当前目录")
        { Arity = ArgumentArity.ZeroOrOne };

    internal sealed record UpdateDownloadedRequest(MyOption Option, string Directory);

    /// <summary>
    /// 追更子命令。参数全部复用根命令的 global option 实例，因此参数集与根命令天然一致，
    /// 不需要重复声明一遍。
    /// </summary>
    public static Command GetUpdateDownloadedCommand(Func<MyOption, string, Task> action)
    {
        var command = new Command(
            "update-downloaded",
            "按各目录 bbdownt.json 记载的来源链接追更已下载番剧; 已下完的集会跳过下载, 只补新集并刷新弹幕/元数据; --json-only 可只迁移 bbdownt.json 不下载; "
            + "--export-metadata 与 --apply-metadata 把元数据先写到视频外部再并发写回, 比 --metadata-only 逐文件整读整写快得多; "
            + "--export-metadata-local 同样导出 sidecar 但一个字都不从接口取, 它按目录树扫视频文件, 因此不要求目录里有 bbdownt.json; "
            + "-ns/--new-seasons 重读系列菜单, 把系列清单里还没下载过的季按 -S 的方式下载并登记")
        {
            UpdateDownloadedDir
        };
        command.AddAlias("ud");
        command.SetHandler(async (request) => await action(request.Option, request.Directory), new UpdateDownloadedBinder());
        return command;
    }

    internal class UpdateDownloadedBinder : BinderBase<UpdateDownloadedRequest>
    {
        protected override UpdateDownloadedRequest GetBoundValue(BindingContext bindingContext)
        {
            var option = MyOptionBinder.Bind(bindingContext.ParseResult, "");
            // 只补默认: 显式写出的值(含 0 即不等待)原样保留
            if (!bindingContext.ParseResult.HasOption(DelayPerVideo))
                option.DelayPerVideo = UpdateDownloaded.DefaultDirectoryDelaySeconds;
            return new UpdateDownloadedRequest(option,
                bindingContext.ParseResult.GetValueForArgument(UpdateDownloadedDir) ?? "");
        }
    }

    /// <summary>
    /// 扫码登录子命令。这两个参数只服务于本地终端交互，故不进 AllOptions 也不进 MyOption：
    /// 前者是配置文件的白名单，后者会被 HTTP 任务接口原样接收。
    /// beta4 不允许同一个 Option 实例挂到两个命令上，所以 login 与 logintv 各要一份，用工厂保证声明一致。
    /// </summary>
    internal static Command GetLoginCommand(string name, string description, Func<LoginQr, Task> action)
    {
        var imageOption = new Option<bool>(
            ["--qr-image", "-img"],
            "用系统默认图片查看器打开二维码，此时不再在终端打印");
        var styleOption = new Option<string>(
            ["--qr-style", "-qs"],
            $"终端二维码渲染方式: {string.Join('/', QrConsoleRender.AllStyleNames)}；compact(默认)用半角块, 宽高各减半, block 用双整块 ██, 供渲染不出半角块的终端使用；与 -img 同时使用时忽略");
        styleOption.AddValidator(result => result.ErrorMessage = QrConsoleRender.ValidateStyle(result.GetValueOrDefault<string>()));
        var command = new Command(name, description);
        command.AddOption(imageOption);
        command.AddOption(styleOption);
        command.SetHandler(context => action(new LoginQr(
            context.ParseResult.GetValueForOption(imageOption),
            context.ParseResult.GetValueForOption(styleOption))));
        return command;
    }
}
