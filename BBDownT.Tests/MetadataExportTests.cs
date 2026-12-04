using BBDownT.Core.Entity;
using System.IO;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class MetadataExportTests : IDisposable
{
    private const string FullEpisodeProbe = """
        { "format": { "duration": "1419.036", "tags": { "synopsis": "旧简介" } },
          "streams": [
            { "index": 0, "codec_type": "video", "tags": { "handler_name": "VideoHandler" } },
            { "index": 1, "codec_type": "audio", "tags": { "language": "chi" } } ],
          "chapters": [ { "start_time": "0.000", "end_time": "1419.036", "tags": { "title": "已有章节" } } ] }
        """;

    private readonly string root;
    private readonly string originalDirectory = Directory.GetCurrentDirectory();

    public MetadataExportTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(originalDirectory);
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static VInfo Info(IReadOnlyList<Page> pages) => new()
    {
        Title = "番剧标题",
        Desc = "简介全文",
        Pic = "https://i0.hdslb.com/bfs/archive/x.jpg",
        PubTime = 1600000000,
        IsBangumi = true,
        // 未完结番剧 + 单分P 也要写 episodeId, 与 DownloadPageAsync 的判定同一套规则
        IsBangumiEnd = false,
        PagesInfo = pages.ToList()
    };

    private static Page Episode(int index = 1, int dur = 1419) =>
        new(index, "100", $"20{index}", "", $"P{index} 第一集", dur, "1920x1080", 1638338400);

    private string CreateVideo(string name, string contents = "original media bytes")
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private static MyOption ExportOption(string videoName, string dir) => new()
    {
        MetadataExport = true,
        SkipSubtitle = true,
        SkipCover = true,
        BbdowntJsonDir = dir,
        UpdateRecordedFiles = new Dictionary<int, string> { [1] = videoName },
        UpdateRecordedPages = [1]
    };

    private static Task<List<ViewPoint>> ApiChapters(string cid, string aid) =>
        Task.FromResult(new List<ViewPoint> { new() { title = "接口章节", start = 0, end = 1419 } });

    [Fact]
    public async Task ExportWritesASidecar_AndNeverTouchesTheVideo()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var option = ExportOption(Path.GetFileName(video), root);
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(option, Info(pages), pages, "<videoTitle>",
            "https://www.bilibili.com/bangumi/play/ss1", "WEB", "", "ep:1", null,
            (_, _) => Task.FromException(new InvalidOperationException("干跑不该下载封面")),
            _ => FullEpisodeProbe, ApiChapters);

        Assert.Equal("original media bytes", File.ReadAllText(video));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video));
        Assert.NotNull(sidecar);
        Assert.Equal(video, sidecar.VideoPath);
        Assert.Equal(new FileInfo(video).Length, sidecar.VideoSizeBytes);
        Assert.Equal("番剧标题", sidecar.Title);
        Assert.Equal("P1 第一集", sidecar.EpisodeTitle);
        Assert.Equal("简介全文", sidecar.Description);
        Assert.Equal(1638338400, sidecar.PubTime);
        Assert.Equal("", sidecar.Language);
        Assert.Equal("https://www.bilibili.com/bangumi/play/ss1", sidecar.SourceUrl);
        // 接口给了章节就用接口的, 否则回退到文件里已有的(与 BBDownTMuxer 的回退链一致)
        Assert.Equal("接口章节", Assert.Single(sidecar.Chapters).title);
        // 原文件标签随 sidecar 落盘, 写回阶段因此不必再 ffprobe
        Assert.Equal("旧简介", Assert.Single(sidecar.FormatTags).Value);
        Assert.Equal("chi", sidecar.Streams.Single(stream => stream.CodecType == "audio").Tags
            .Single(tag => tag.Key == "language").Value);
        Assert.True(sidecar.HasVideoStream);
    }

    private static Task<List<ViewPoint>> NoChapters(string cid, string aid) =>
        Task.FromResult(new List<ViewPoint>());

    private static Task<List<ViewPoint>> NoClipChapters(Page p) => Task.FromResult(new List<ViewPoint>());

    /// <summary>播放接口的 clip_info 才有的形态: 片头片尾命名 + 空隙与尾部铺满 Main。</summary>
    private static Task<List<ViewPoint>> ClipChapters() => Task.FromResult(new List<ViewPoint>
    {
        new() { title = "Main", start = 0, end = 1242 },
        new() { title = "Outro", start = 1242, end = 1332 },
        new() { title = "Main", start = 1332, end = 1415 }
    });

    [Fact]
    public async Task ExportTakesChaptersFromThePlayResponse_WhenTheApiHasNoViewPoints()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ep:259654", "WEB", "", "ep:259654", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, NoChapters, null, _ => ClipChapters());

        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        // 不能再退到文件里那份改名之前的旧章节("已有章节"), 否则 Main/铺满永远刷不出来
        Assert.Equal(new[] { "Main", "Outro", "Main" }, sidecar.Chapters.Select(point => point.title));
        Assert.Equal(1415, sidecar.Chapters[^1].end);
    }

    [Fact]
    public async Task ExportReplacesEmptyChapterTitlesFromThePlayResponse()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ep:259654", "WEB", "", "ep:259654", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, NoChapters, null, _ => ClipChapters());

        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        Assert.All(sidecar.Chapters, point => Assert.NotEqual("", point.title));
    }

    [Fact]
    public async Task ExportPrefersViewPointsAndNeverCallsThePlayResponse()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };
        var clipCalls = 0;

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ss1", "WEB", "", "ss1", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, ApiChapters, null,
            _ => { clipCalls++; return ClipChapters(); });

        // 与混流路径同序: view_points 有值就不该再花一次播放接口
        Assert.Equal(0, clipCalls);
        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        Assert.Equal("接口章节", Assert.Single(sidecar.Chapters).title);
    }

    [Fact]
    public async Task APlayResponseFailureDegradesToFileChapters_WithoutFailingTheExport()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ep:259654", "WEB", "", "ep:259654", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, NoChapters, null,
            _ => Task.FromException<List<ViewPoint>>(new HttpRequestException("大会员专享限制")));

        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        Assert.Equal("已有章节", Assert.Single(sidecar.Chapters).title);
        // 其余字段照常写出, 一个接口失败不该拖垮整页导出
        Assert.Equal("番剧标题", sidecar.Title);
        Assert.Equal("旧简介", Assert.Single(sidecar.FormatTags).Value);
    }

    [Fact]
    public async Task ExportKeepsTheChaptersFromTheFile_WhenTheApiReportsNone()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ss1", "WEB", "", "ep:1", null, (_, _) => Task.CompletedTask, _ => FullEpisodeProbe,
            (_, _) => Task.FromResult(new List<ViewPoint>()), null, NoClipChapters);

        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        Assert.Equal("已有章节", Assert.Single(sidecar.Chapters).title);
    }

    [Fact]
    public void TheSkipReasonNamesBothCandidatePaths()
    {
        var option = ExportOption("从未下载.mp4", root);
        var pages = new List<Page> { Episode() };

        var target = Program.ResolveSidecarTargetPath(option, Info(pages), pages[0], 1,
            "<videoTitle>", "WEB");

        Assert.Null(target.Path);
        // 只说"找不到文件"等于没说: 记录名与模板名都必须可见, 才能分辨没下过 / 模板漂移 / 记录过期
        Assert.Contains("从未下载.mp4", target.Attempts);
        Assert.Contains("番剧标题.mp4", target.Attempts);
    }

    [Fact]
    public async Task ExportStoresCoverAndSubtitleFilesInsideTheAssetDirectory()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode() };
        var option = ExportOption(Path.GetFileName(video), root);
        option.SkipSubtitle = true;
        option.SkipCover = false;

        await Program.ExportMetadataSidecars(option, Info(pages), pages, "<videoTitle>", "ss1", "WEB", "", "ep:1", null,
            (_, path) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "jpeg");
                return Task.CompletedTask;
            },
            _ => FullEpisodeProbe, ApiChapters);

        var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!;
        Assert.Equal("cover.jpg", sidecar.CoverFileName);
        Assert.Equal("https://i0.hdslb.com/bfs/archive/x.jpg", sidecar.CoverUrl);
        Assert.True(File.Exists(sidecar.CoverPath));
        Assert.StartsWith(MetadataSidecarIO.AssetDirFor(video), sidecar.CoverPath);
    }

    [Fact]
    public async Task ExportSkipsAFileWhoseDurationIsShorterThanTheEpisode()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var pages = new List<Page> { Episode(dur: 1419) };

        await Program.ExportMetadataSidecars(ExportOption(Path.GetFileName(video), root), Info(pages), pages,
            "<videoTitle>", "ss1", "WEB", "", "ep:1", null, (_, _) => Task.CompletedTask,
            _ => """{ "format": { "duration": "360" } }""", ApiChapters);

        Assert.False(File.Exists(MetadataSidecarIO.SidecarPathFor(video)));
    }

    [Fact]
    public async Task ExportSkipsAPageWhoseOutputFileIsMissing()
    {
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(ExportOption("没下载.mp4", root), Info(pages), pages,
            "<videoTitle>", "ss1", "WEB", "", "ep:1", null, (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, ApiChapters);

        Assert.Empty(Directory.GetFiles(root, "*.json"));
    }

    [Fact]
    public async Task ExportDryRunWritesNothing()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var option = ExportOption(Path.GetFileName(video), root);
        option.OnlyShowInfo = true;
        var pages = new List<Page> { Episode() };

        await Program.ExportMetadataSidecars(option, Info(pages), pages, "<videoTitle>", "ss1", "WEB", "", "ep:1", null,
            (_, _) => Task.FromException(new InvalidOperationException("干跑不该下载封面")), _ => FullEpisodeProbe,
            ApiChapters);

        Assert.False(File.Exists(MetadataSidecarIO.SidecarPathFor(video)));
        Assert.False(Directory.Exists(MetadataSidecarIO.AssetDirFor(video)));
    }

    [Fact]
    public async Task ExportFollowsTheCurrentTemplate_WhenBbdowntJsonRecordedNoFileName()
    {
        var video = CreateVideo("番剧标题.mp4");
        Directory.SetCurrentDirectory(root);
        var pages = new List<Page> { Episode() };
        var option = new MyOption { MetadataExport = true, SkipSubtitle = true, SkipCover = true };

        await Program.ExportMetadataSidecars(option, Info(pages), pages, "<videoTitle>", "ss1", "WEB", "", "ep:1", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, ApiChapters);

        Assert.True(File.Exists(MetadataSidecarIO.SidecarPathFor(video)));
    }

    [Fact]
    public async Task ExportRefreshesASidecarReplacedWholesale_AndReusesTheSamePath()
    {
        var video = CreateVideo("[P01]番剧标题.mp4");
        var assetDir = MetadataSidecarIO.AssetDirFor(video);
        Directory.CreateDirectory(assetDir);
        File.WriteAllText(Path.Combine(assetDir, "sub-1.srt"), "陈旧字幕");
        var pages = new List<Page> { Episode() };
        var option = ExportOption(Path.GetFileName(video), root);

        await Program.ExportMetadataSidecars(option, Info(pages), pages, "<videoTitle>", "ss1", "WEB", "", "ep:1", null,
            (_, _) => Task.CompletedTask, _ => FullEpisodeProbe, ApiChapters);

        // 上一次导出残留的附属文件不该跟着写回进容器
        Assert.False(File.Exists(Path.Combine(assetDir, "sub-1.srt")));
        Assert.Empty(MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video))!.Subtitles);
    }

    [Fact]
    public void ExportAloneDoesNotTakeTheInPlaceRefreshPath() =>
        Assert.False(Program.ShouldRefreshExistingMetadata(new MyOption { MetadataExport = true }, "x.mp4"));

    [Fact]
    public void ExportDoesNotRequireAMuxer() =>
        Assert.False(Program.NeedsMuxer(new MyOption { MetadataExport = true }));
}
