using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Linq;
using System.Threading.Tasks;
using BBDownT.Core;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;

namespace BBDownT.Gui;

internal sealed record GuiPageInfo(int Index, string Title, string Aid, string Cid, string Epid, int Dur, string? SectionTitle);

/// <summary>选集列表里的一集。Index 与 -p / -S 的选集序号是同一个 1 起序号。</summary>
internal sealed record GuiEpisodeInfo(int Index, string Title, int PageCount = 0, string? SectionTitle = null);

internal sealed record GuiSeasonInfo(string Name, long SeasonId);

internal sealed record GuiSectionInfo(long SectionId, string Title, int EpisodeCount, IReadOnlyList<GuiEpisodeInfo> Episodes);

internal sealed record GuiParseResult(
    string Title,
    string ApiType,
    bool IsBangumi,
    IReadOnlyList<GuiPageInfo> Pages,
    IReadOnlyList<GuiSeasonInfo> Seasons,
    IReadOnlyList<GuiSectionInfo> UgcSections,
    int[]? DefaultPages,
    string? DefaultPageNote,
    bool IsSpace = false);

internal sealed record GuiTrackInfo(int Index, string Label);

internal sealed record GuiSubtitleInfo(string Id, string Language, string? Title, bool IsAi);

internal sealed record GuiTracksResult(
    IReadOnlyList<GuiTrackInfo> Video,
    IReadOnlyList<GuiTrackInfo> Audio,
    IReadOnlyList<GuiSubtitleInfo> Subtitles);

/// <summary>
/// 页面的"解析"与"选轨"取数。走的都是命令行同一条解析链(含配置文件与本地 Cookie/Token),
/// 因此页面看到的标题、分P、轨道与真跑一遍 -info 是同一批数据。
/// </summary>
internal static class GuiParseService
{
    /// <summary>
    /// 把 url 按真实命令行规则装配成 MyOption: 配置文件补默认值, 表单里已经写出的参数优先。
    /// 页面解析/取轨必须和"开始"用同一份参数, 否则 -e、--audio-language、-tv 这些改动会让
    /// 页面上的第 N 条轨道和真正执行时指向的不是同一条。
    /// </summary>
    internal static MyOption? Bind(
        RootCommand rootCommand, string url, IReadOnlyDictionary<string, string?>? options, out string? error)
    {
        error = null;
        // 解析要的是"地址本身默认下哪些P", 不能把页面上已经算好的 -p/-S 再带进来。
        var filtered = options is null
            ? new Dictionary<string, string?>(StringComparer.Ordinal)
            : new Dictionary<string, string?>(options, StringComparer.Ordinal);
        filtered.Remove("select-page");
        filtered.Remove("select-series");
        var built = GuiCommandLine.Build(new GuiRunRequest
        {
            Command = "download",
            Url = url,
            Options = filtered
        }, out error);
        if (built is null) return null;

        var args = built.Argv.ToList();
        if (!BBDownTConfigParser.HandleConfig(args, rootCommand))
        {
            error = "读取 BBDownT.config 失败, 详见终端输出";
            return null;
        }
        var parseResult = rootCommand.Parse(args.ToArray());
        var errors = parseResult.Errors.Select(item => item.Message).ToArray();
        if (errors.Length > 0)
        {
            error = string.Join(Environment.NewLine, errors);
            return null;
        }
        return CommandLineInvoker.MyOptionBinder.Bind(parseResult, url);
    }

    internal static MyOption? Bind(RootCommand rootCommand, string url, out string? error) =>
        Bind(rootCommand, url, null, out error);

    internal static async Task<(GuiParseResult Result, GuiCachedParse Cache)> ParseAsync(
        RootCommand rootCommand, string url, IReadOnlyDictionary<string, string?>? options = null)
    {
        var option = Bind(rootCommand, url, options, out var error)
            ?? throw new InvalidOperationException(error ?? "无法解析该地址");
        // 解析也要用表单里的 Cookie/Host/Area/UA, 不能只靠上一次解析留下的全局状态。
        Program.ApplyRequestConfig(option);
        var (aidOri, vInfo, apiType) = await Program.GetVideoInfoAsync(option, url, url);
        // 默认选集与命令行同一份逻辑: 页面把它展开成勾选并写成显式 -p, 不能靠"省略 -p"的隐含默认。
        var (defaultPages, _) = Program.ResolveDefaultPages(vInfo, url);
        var defaultIndexes = defaultPages?.Select(int.Parse).ToArray();
        var result = new GuiParseResult(
            vInfo.Title,
            apiType,
            vInfo.IsBangumi,
            vInfo.PagesInfo.Select(page => new GuiPageInfo(
                page.index,
                page.title,
                page.aid,
                page.cid,
                page.epid,
                page.dur,
                page.sectionTitle)).ToArray(),
            vInfo.Seasons.Select(season => new GuiSeasonInfo(season.MenuTitle, season.SeasonId)).ToArray(),
            vInfo.UgcSections.Select(section => new GuiSectionInfo(
                section.SectionId,
                section.Title,
                section.Episodes.Count,
                section.Episodes.Select((episode, index) => new GuiEpisodeInfo(index + 1, episode.Title, episode.PageCount)).ToArray())).ToArray(),
            defaultIndexes,
            DescribeDefaultPages(defaultIndexes, vInfo.PagesInfo.Count),
            vInfo is SpaceVideoInfo);
        return (result, new GuiCachedParse(url, vInfo, aidOri, apiType, option));
    }

    /// <summary>默认选集的提示文案; null 表示"全部", 不额外解释。</summary>
    internal static string? DescribeDefaultPages(int[]? pages, int total) => pages switch
    {
        null => null,
        { Length: 1 } => $"按地址默认只下第 {pages[0]} 集",
        _ => $"按地址默认下 {pages.Length}/{total} 集（不含 PV）"
    };

    /// <summary>
    /// 系列/分区的选集明细。UGC 的条目已经随解析返回; PGC 的季要按 seasonId 再查一次 ss,
    /// 这里返回的顺序与 -S "季名=选集" 交给子进程的 -p 完全一致, 页面勾第几集就下第几集。
    /// </summary>
    internal static async Task<IReadOnlyList<GuiEpisodeInfo>> SeriesEpisodesAsync(
        RootCommand rootCommand, GuiSession session, string url, string kind, long id,
        IReadOnlyDictionary<string, string?>? options = null)
    {
        var cached = session.Find(url);
        if (cached is null)
        {
            cached = (await ParseAsync(rootCommand, url, options)).Cache;
            session.Remember(cached);
        }
        else if (options is not null && Bind(rootCommand, url, options, out _) is { } rebound)
        {
            // 页面解析后可能改过 -intl/-tv 等参数, 选区明细要用当前参数重新装配的 Option。
            cached = cached with { Option = rebound };
        }

        if (string.Equals(kind, "section", StringComparison.OrdinalIgnoreCase))
        {
            var section = cached.Info.UgcSections.FirstOrDefault(item => item.SectionId == id)
                ?? throw new InvalidOperationException("这个合集里没有该分区");
            return section.Episodes.Select((episode, index) =>
                new GuiEpisodeInfo(index + 1, episode.Title, episode.PageCount)).ToArray();
        }

        if (!string.Equals(kind, "season", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("未知的选集类型");

        if (!cached.Info.Seasons.Any(item => item.SeasonId == id))
            throw new InvalidOperationException("这个系列里没有该季");
        var cachedEpisodes = session.FindSeasonEpisodes(id);
        if (cachedEpisodes is not null) return cachedEpisodes;

        // 子进程下载该季时用的就是 ss 链接; 这里走同一条解析链, 序号才对得上。
        var source = await LoadSourceAsync(session, $"season:{id}", $"ss{id}",
            $"https://www.bilibili.com/bangumi/play/ss{id}", cached.Option);
        var episodes = source.Info.PagesInfo.Select(page =>
            new GuiEpisodeInfo(page.index, page.title, 1, page.sectionTitle)).ToArray();
        session.RememberSeasonEpisodes(id, episodes);
        return episodes;
    }

    internal static async Task<GuiTracksResult> TracksAsync(
        RootCommand rootCommand, GuiSession session, string url, int pageIndex,
        string? kind = null, long id = 0, IReadOnlyDictionary<string, string?>? options = null)
    {
        var root = session.Find(url);
        if (root is null)
        {
            var parsed = await ParseAsync(rootCommand, url, options);
            root = parsed.Cache;
            session.Remember(root);
        }
        else if (options is not null && Bind(rootCommand, url, options, out _) is { } rebound)
        {
            root = root with { Option = rebound };
        }

        var source = root;
        var sourcePage = pageIndex;
        if (string.Equals(kind, "season", StringComparison.OrdinalIgnoreCase) && id > 0)
        {
            // PGC 季: 必须用 ss 的解析结果, 不能拿根地址的分P当这一季的分P。
            source = await LoadSourceAsync(session, $"season:{id}", $"ss{id}",
                $"https://www.bilibili.com/bangumi/play/ss{id}", root.Option);
        }
        else if (string.Equals(kind, "section", StringComparison.OrdinalIgnoreCase) && id > 0)
        {
            // UGC 分区的一集是一个独立投稿; 取它的 bvid 再解析, 轨道表按该视频的 P1 计。
            var section = root.Info.UgcSections.FirstOrDefault(item => item.SectionId == id)
                ?? throw new InvalidOperationException("这个合集里没有该分区");
            var episode = section.Episodes.ElementAtOrDefault(pageIndex - 1)
                ?? throw new InvalidOperationException($"这个分区没有第 {pageIndex} 个视频");
            source = await LoadSourceAsync(session, $"section:{id}:{episode.Bvid}", episode.Bvid,
                $"https://www.bilibili.com/video/{episode.Bvid}", root.Option);
            sourcePage = 1;
        }

        var page = source.Info.PagesInfo.FirstOrDefault(item => item.index == sourcePage)
            ?? throw new InvalidOperationException($"这个地址没有第 {sourcePage} 个分P");

        // 与 DownloadPageAsync 完全同一套取数与排序: 编码过滤用 -e 的第一个, 配音语言照传,
        // 否则网页显示的"第 N 条"到了下载侧会指向另一条轨道。
        Program.ApplyRequestConfig(source.Option);
        Program.LoadCredentialsForParse(source.Option);
        var encodingPriority = Program.ParseEncodingPriority(source.Option, out var firstEncoding);
        var dfnPriority = Program.ParseDfnPriority(source.Option);
        var requestedAudioLanguage = AudioLanguageSelection.Normalize(source.Option.AudioLanguage);
        // 用最高 qn 请求: APP 接口不会像 WEB 那样再补一次 max qn, 用 0 会只剩低清轨。
        var tracks = await BBDownT.Core.Parser.ExtractTracksAsync(
            source.AidOri, page.aid, page.cid, page.epid,
            source.Option.UseTvApi, source.Option.UseIntlApi, source.Option.UseAppApi,
            encoding: firstEncoding ?? string.Empty, qn: Config.qualitys.Keys.First(),
            audioLanguage: requestedAudioLanguage);
        Program.OrderTracksForSelection(source.Option, tracks, dfnPriority, encodingPriority);

        var subtitles = new List<GuiSubtitleInfo>();
        try
        {
            var available = await SubUtil.GetSubtitlesAsync(page.aid, page.cid, page.epid, page.index, source.Option.UseIntlApi);
            subtitles.AddRange(available.Select(item => new GuiSubtitleInfo(
                item.id ?? item.path,
                item.lan,
                item.lanDoc,
                item.IsAi)));
        }
        catch (Exception)
        {
            // 字幕拉不到不影响选轨: 页面只把字幕区标成"不可用", 音视频照常可选。
        }

        return new GuiTracksResult(
            tracks.VideoTracks.Select((item, index) => new GuiTrackInfo(index,
                $"[{item.dfn}] {item.res} {item.fps} {item.codecs} {item.bandwith} kbps")).ToArray(),
            tracks.AudioTracks.Select((item, index) => new GuiTrackInfo(index,
                $"[{item.dfn}] {item.codecs} {item.bandwith} kbps")).ToArray(),
            subtitles.ToArray());
    }

    private static async Task<GuiCachedParse> LoadSourceAsync(
        GuiSession session, string key, string arg, string url, MyOption option)
    {
        var cached = session.FindSourceParse(key);
        if (cached is not null) return cached with { Option = option };

        Program.ApplyRequestConfig(option);
        var (aidOri, info, apiType) = await Program.GetVideoInfoAsync(option, arg, url);
        var parsed = new GuiCachedParse(url, info, aidOri, apiType, option);
        session.RememberSourceParse(key, parsed);
        return parsed;
    }
}
