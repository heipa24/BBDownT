using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BBDownT.Tests;

/// <summary>
/// --export-metadata-local：元数据全部从本地文件读，一个接口都不调。
/// 手法与 MetadataApplyTests/MetadataExportTests 一致——假 ffprobe 的 JSON 喂 readProbe，
/// 抽流的 ffmpeg 用桩替掉，因此这里不要求机器上有真 ffmpeg（真 ffmpeg 的往返回归在
/// MetadataExportLocalRoundTripTests，按环境变量门控）。
/// </summary>
public class MetadataExportLocalTests : IDisposable
{
    private readonly string root;
    // worker 是并发的(默认 --concurrent-mux 4), 记录命令的容器必须线程安全
    private ConcurrentQueue<string[]> commands = new();

    public MetadataExportLocalTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-local-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private string CreateVideo(string name, string contents = "original media")
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    /// <summary>一个"BBDown 写过完整标签"的成片：系列名在 album、分P名在 title、封面是最后一条视频流、两条中/英字幕。</summary>
    private const string TaggedProbe = """
        {"format":{"duration":"1419.036","tags":{
          "title":"P1 第一集","album":"番剧标题","comment":"简介全文","description":"简介全文",
          "artist":"UP名","creation_time":"2021-12-01T13:20:00.000000Z"}},
         "streams":[
          {"index":0,"codec_type":"video","codec_name":"h264","disposition":{"attached_pic":0},"tags":{"language":"und"}},
          {"index":1,"codec_type":"video","codec_name":"mjpeg","disposition":{"attached_pic":1},"tags":{}},
          {"index":2,"codec_type":"audio","codec_name":"aac","disposition":{"attached_pic":0},"tags":{"language":"chi"}},
          {"index":3,"codec_type":"subtitle","codec_name":"mov_text","disposition":{"attached_pic":0},"tags":{"language":"chi","name":"中文"}},
          {"index":4,"codec_type":"subtitle","codec_name":"mov_text","disposition":{"attached_pic":0},"tags":{"language":"eng","name":"English(USA)"}}],
         "chapters":[{"start_time":"0","end_time":"69","tags":{"title":"OP"}},
                     {"start_time":"69","end_time":"1381","tags":{"title":"正片"}}]}
        """;

    /// <summary>2021-12-01T13:20:00Z</summary>
    private const long TaggedProbePubTime = 1638364800;

    private static string BareProbe(string formatTags, string streams, string chapters = "") =>
        "{\"format\":{\"duration\":\"1419\""
        + (formatTags.Length > 0 ? ",\"tags\":{" + formatTags + "}" : "") + "},\"streams\":[" + streams + "]"
        + (chapters.Length > 0 ? ",\"chapters\":[" + chapters + "]" : "") + "}";

    private static readonly Dictionary<string, string> Shapes = new()
    {
        // 第三方压制: 只有 mp4 必有的占位语言, 一个用户标签都没写
        ["untagged"] = BareProbe("",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"audio\",\"codec_name\":\"aac\",\"tags\":{\"language\":\"und\"}}"),
        // 单P: 容器里只有 title 而没有 album
        ["noAlbum"] = BareProbe("\"title\":\"只有标题\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"disposition\":{\"attached_pic\":0},\"tags\":{}}"),
        // 封面排在 v:0 而正片在 v:1
        ["coverFirst"] = BareProbe("\"title\":\"只有标题\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"disposition\":{\"attached_pic\":1},\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"disposition\":{\"attached_pic\":0},\"tags\":{}}"),
        // 一条 mov_text 加一条位图字幕
        ["pgsSubtitle"] = BareProbe("\"title\":\"只有标题\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"disposition\":{\"attached_pic\":0},\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"disposition\":{\"attached_pic\":1},\"tags\":{}}, "
            + "{\"index\":2,\"codec_type\":\"subtitle\",\"codec_name\":\"mov_text\",\"tags\":{\"language\":\"chi\",\"name\":\"中文\"}}, "
            + "{\"index\":3,\"codec_type\":\"subtitle\",\"codec_name\":\"hdmv_pgs_subtitle\",\"tags\":{\"language\":\"jpn\",\"name\":\"日本語\"}}"),
        // 字幕轨的名字不是本程序写出来的那批
        ["foreignSubtitle"] = BareProbe("\"title\":\"只有标题\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"disposition\":{\"attached_pic\":0},\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"disposition\":{\"attached_pic\":1},\"tags\":{}}, "
            + "{\"index\":2,\"codec_type\":\"subtitle\",\"codec_name\":\"mov_text\",\"tags\":{\"language\":\"fre\",\"name\":\"Français (Québec)\"}}")
    };

    private Func<string[], string?> Probe(string json) => _ => json;

    /// <summary>抽流桩: 记下命令并造出非空产物; code 返回非零时模拟 ffmpeg 失败(不产文件)。</summary>
    private Func<IEnumerable<string>, CancellationToken, int> Extract(Func<string[], int>? code = null) => (args, _) =>
    {
        var array = args.ToArray();
        commands.Enqueue(array);
        if (code?.Invoke(array) is > 0) return 1;
        File.WriteAllText(array[^1], "extracted");
        return 0;
    };

    private static Func<string, string?> Found(string? ffmpeg = "ffmpeg", string? ffprobe = "ffprobe") => name =>
        name == "ffmpeg" ? ffmpeg : ffprobe;

    private Task Export(MyOption? parent = null, string json = TaggedProbe, Func<string[], int>? code = null,
        Func<string, string?>? findBinary = null, Func<string[], string?>? readProbe = null) =>
        MetadataExportLocal.RunAsync(parent ?? new MyOption(), root,
            readProbe ?? Probe(json), Extract(code), findBinary ?? Found());

    private MetadataSidecar Exported(string videoName) =>
        MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(Path.Combine(root, videoName)))!;

    /// <summary>命令的产物在末尾(-- 之后), 且是绝对路径, 断言时只看文件名。</summary>
    private bool Produced(string[] args, string fileName) => Path.GetFileName(args[^1]) == fileName;

    private List<string[]> CoverCommands() => commands.Where(args => Produced(args, "cover.jpg") || Produced(args, "cover.png")).ToList();

    private List<string[]> SubtitleCommands() => commands.Where(args => args.Contains("subrip")).ToList();

    // ---------- 字段映射: 一切都取自文件 ----------

    [Fact]
    public async Task ExportReadsEveryFieldOutOfTheFileAlone()
    {
        var video = CreateVideo("P01.mp4");

        await Export();

        var sidecar = Exported("P01.mp4");
        Assert.Equal(video, sidecar.VideoPath);
        Assert.Equal("P01.mp4", sidecar.VideoFileName);
        Assert.Equal(new FileInfo(video).Length, sidecar.VideoSizeBytes);
        // album 存在 => 容器里的 title 是分P名而 album 才是系列名: 与 BuildContainerWrites 的分支逐字相反
        Assert.Equal("番剧标题", sidecar.Title);
        Assert.Equal("P1 第一集", sidecar.EpisodeTitle);
        Assert.Equal("UP名", sidecar.Artist);
        Assert.Equal("简介全文", sidecar.Description);
        Assert.Equal("chi", sidecar.Language);
        Assert.Equal(TaggedProbePubTime, sidecar.PubTime);
        Assert.Equal(1419.036, sidecar.DurationSeconds, 3);
        Assert.Equal(new[] { "OP", "正片" }, sidecar.Chapters.Select(chapter => chapter.title));
        Assert.Equal(new[] { 0, 69 }, sidecar.Chapters.Select(chapter => chapter.start));
        // 本地没有来源链接, 封面只以文件形式存在
        Assert.Equal("", sidecar.CoverUrl);
        Assert.Equal("", sidecar.SourceUrl);
        Assert.Equal(0, sidecar.Page);
        // 视频文件一个字节都没动, 也没有留下暂存文件
        Assert.Equal("original media", File.ReadAllText(video));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
    }

    [Fact]
    public async Task NewProbeFieldsStayOutOfTheSidecarJson()
    {
        CreateVideo("P01.mp4");

        await Export();

        var sidecar = Exported("P01.mp4");
        // 透传标签照旧落盘, 供写回把原文件的标签补回去
        Assert.Contains(sidecar.FormatTags, tag => tag.Key == "album" && tag.Value == "番剧标题");
        Assert.Equal(5, sidecar.Streams.Count);
        // codec_name/attached_pic 只服务于导出这一刻的判定, sidecar 结构与版本一字未改
        var json = File.ReadAllText(sidecar.SidecarPath);
        Assert.DoesNotContain("mjpeg", json);
        Assert.DoesNotContain("attached", json);
        Assert.DoesNotContain("disposition", json);
    }

    [Fact]
    public async Task TitleFallsBackToTheFileName_WhenTheFileCarriesNoTags()
    {
        CreateVideo("第三方压制.mp4");

        await Export(json: Shapes["untagged"]);

        var sidecar = Exported("第三方压制.mp4");
        Assert.Equal("第三方压制", sidecar.Title);
        Assert.Equal("", sidecar.EpisodeTitle);
        Assert.Equal("", sidecar.Artist);
        Assert.Equal("", sidecar.Description);
        // 音频只有 mp4 的占位 und, 不该被当成用户数据
        Assert.Equal("", sidecar.Language);
        Assert.Equal(0, sidecar.PubTime);
    }

    [Fact]
    public async Task EpisodeTitleStaysEmpty_WhenTheFileHasNoAlbum()
    {
        CreateVideo("P01.mp4");

        await Export(json: Shapes["noAlbum"]);

        var sidecar = Exported("P01.mp4");
        Assert.Equal("只有标题", sidecar.Title);
        Assert.Equal("", sidecar.EpisodeTitle);
        // 没有第二条视频流就没有封面可抽, 也就不会留下一个空的附属目录
        Assert.Equal("", sidecar.CoverFileName);
        Assert.False(Directory.Exists(sidecar.AssetDir));
    }

    [Theory]
    [InlineData("\"comment\":\"甲\",\"description\":\"乙\",\"synopsis\":\"丙\"", "甲")]
    [InlineData("\"description\":\"乙\",\"synopsis\":\"丙\"", "乙")]
    [InlineData("\"synopsis\":\"丙\"", "丙")]
    public async Task DescriptionPrefersCommentThenDescriptionThenSynopsis(string tags, string expected)
    {
        CreateVideo("P01.mp4");

        await Export(json: BareProbe(tags, ""));

        Assert.Equal(expected, Exported("P01.mp4").Description);
    }

    [Theory]
    [InlineData("2021-12-01T13:20:00.000000Z", TaggedProbePubTime)]
    [InlineData("2021-12-01T13:20:00Z", TaggedProbePubTime)]
    [InlineData("2021-12-01T13:20:00", TaggedProbePubTime)] // 没写偏移的按 UTC 理解
    [InlineData("1970-01-01T00:00:00Z", 0)]
    public async Task CreationTimeBecomesUnixSeconds(string creationTime, long expected)
    {
        CreateVideo("P01.mp4");

        await Export(json: BareProbe("\"creation_time\":\"" + creationTime + "\"", ""));

        Assert.Equal(expected, Exported("P01.mp4").PubTime);
    }

    [Theory]
    [InlineData("不是时间")]
    [InlineData(" ")]
    public async Task ABrokenCreationTimeIsDroppedRatherThanGuessed(string creationTime)
    {
        CreateVideo("P01.mp4");

        await Export(json: BareProbe("\"creation_time\":\"" + creationTime + "\"", ""));

        Assert.Equal(0, Exported("P01.mp4").PubTime);
        // PubTime 为 0 时连键都不写, 写回也就不会去动容器里的 creation_time
        Assert.DoesNotContain("creationTime", File.ReadAllText(MetadataSidecarIO.SidecarPathFor(Path.Combine(root, "P01.mp4"))));
    }

    // ---------- 封面 ----------

    [Fact]
    public async Task CoverComesFromTheLastVideoStream()
    {
        CreateVideo("P01.mp4");

        await Export();

        var sidecar = Exported("P01.mp4");
        Assert.Equal("cover.jpg", sidecar.CoverFileName);
        Assert.Equal("extracted", File.ReadAllText(sidecar.CoverPath));
        var args = Assert.Single(CoverCommands());
        Assert.Contains("0:v:1", args);
        Assert.Contains("copy", args);
        FfmpegArgumentOrder.AssertSelectorsFollowInputs(args);
    }

    [Fact]
    public async Task CoverIsSkippedWhenItWouldEatTheMainVideo()
    {
        // 封面排在 v:0 而正片在 v:1: 抽它会让写回用 -map 0:v:0 把正片丢掉
        CreateVideo("P01.mp4");

        await Export(json: Shapes["coverFirst"]);

        Assert.Equal("", Exported("P01.mp4").CoverFileName);
        Assert.Empty(commands);
    }

    [Fact]
    public async Task CoverCopyFailureFallsBackToDecodingOneFrame()
    {
        CreateVideo("P01.mp4");

        await Export(code: args => args.Contains("copy") ? 1 : 0);

        Assert.Equal("cover.jpg", Exported("P01.mp4").CoverFileName);
        var cover = CoverCommands();
        Assert.Equal(2, cover.Count);
        Assert.Contains("copy", cover[0]);
        Assert.DoesNotContain("copy", cover[1]);
        Assert.Contains("-q:v", cover[1]);
        Assert.Contains("0:v:1", cover[1]);
    }

    [Fact]
    public async Task SkipCoverSuppressesTheExtraction()
    {
        CreateVideo("P01.mp4");

        await Export(new MyOption { SkipCover = true });

        Assert.Empty(CoverCommands());
        Assert.Equal("", Exported("P01.mp4").CoverFileName);
        // 字幕与封面各管各的: 不抽封面不该把字幕也一起带走
        Assert.Equal(2, SubtitleCommands().Count);
    }

    [Fact]
    public async Task ACoverOnlyFileKeepsItsCoverRatherThanExportingOne()
    {
        // m4a 那种"只有一条视频流而且它就是封面": 导出来会让写回多留一条视频流, 所以不导, 由封装侧原样搬回
        CreateVideo("歌曲.m4a");

        await Export(json: BareProbe("\"title\":\"歌曲\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"disposition\":{\"attached_pic\":1},\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"audio\",\"codec_name\":\"aac\",\"disposition\":{\"attached_pic\":0},\"tags\":{}}"));

        var sidecar = Exported("歌曲.m4a");
        Assert.Equal("", sidecar.CoverFileName);
        Assert.Empty(CoverCommands());
        // 封面这一项没导, 不代表别的不导: 容器标签照常读回来
        Assert.Equal("歌曲", sidecar.Title);
    }

    // ---------- 字幕: 全有或全无 ----------

    [Fact]
    public async Task EmbeddedSubtitlesBecomeNumberedSrtWithTheirOriginalLanguageKey()
    {
        CreateVideo("P01.mp4");

        await Export();

        var sidecar = Exported("P01.mp4");
        Assert.Equal(new[] { "sub-1.srt", "sub-2.srt" }, sidecar.Subtitles.Select(subtitle => subtitle.FileName));
        // 反查回 BBDown 的 lan 键, 于是写回会把 language/title 原样再写一遍
        Assert.Equal(new[] { "zh", "en-US" }, sidecar.Subtitles.Select(subtitle => subtitle.Lan));
        Assert.Equal("extracted", File.ReadAllText(Path.Combine(sidecar.AssetDir, "sub-2.srt")));
        var subtitleCommands = commands.Where(args => args.Contains("subrip")).ToList();
        Assert.Equal(2, subtitleCommands.Count);
        Assert.Contains("0:s:0", subtitleCommands[0]);
        Assert.Contains("0:s:1", subtitleCommands[1]);
    }

    [Fact]
    public async Task ABitmapSubtitleSkipsTheWholeBatch_RatherThanLettingTheWriteBackDropIt()
    {
        // 只导那条 mov_text 的话, 写回就不再 -map 0:s?, pgs 字幕会从视频里消失
        CreateVideo("P01.mp4");

        await Export(json: Shapes["pgsSubtitle"]);

        Assert.Empty(Exported("P01.mp4").Subtitles);
        Assert.Empty(SubtitleCommands());
        // 封面照常抽: 一条字幕的失败只影响字幕
        Assert.Single(CoverCommands());
    }

    [Fact]
    public async Task ASubtitleTagThatCannotBeMappedSkipsTheWholeBatch()
    {
        // "Français (Québec)" 不是本程序写出来的轨名, 硬还原成某个 lan 键会把原作者起的名字改掉
        CreateVideo("P01.mp4");

        await Export(json: Shapes["foreignSubtitle"]);

        Assert.Empty(Exported("P01.mp4").Subtitles);
        Assert.Empty(SubtitleCommands());
    }

    [Fact]
    public async Task ASingleSubtitleExtractionFailureVoidTheWholeBatch()
    {
        CreateVideo("P01.mp4");

        await Export(code: args => Produced(args, "sub-2.srt") ? 1 : 0);

        var sidecar = Exported("P01.mp4");
        Assert.Empty(sidecar.Subtitles);
        // 已经抽成功的 sub-1.srt 也跟着作废, 不能留下一份对不上清单的素材
        Assert.False(File.Exists(Path.Combine(sidecar.AssetDir, "sub-1.srt")));
    }

    [Fact]
    public async Task SkipSubtitleSuppressesTheExtraction()
    {
        CreateVideo("P01.mp4");

        await Export(new MyOption { SkipSubtitle = true });

        Assert.Empty(Exported("P01.mp4").Subtitles);
        Assert.Empty(SubtitleCommands());
    }

    // ---------- 与 --apply-metadata 的往返 ----------

    [Fact]
    public async Task ExportingAnAlreadyTaggedFileLeavesApplyMetadataNothingToRewrite()
    {
        // 核心验收: 字段映射是 BuildContainerWrites 的逆运算, 于是导出的 sidecar 就是"文件现状的副本"
        var video = CreateVideo("P01.mp4", "untouched bytes");
        var alreadyApplied = AlreadyTaggedProbe();

        await MetadataExportLocal.RunAsync(new MyOption(), root, Probe(alreadyApplied), Extract(), Found());

        var calls = 0;
        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(args.ToArray()[^1], "rewritten"); return 0; },
            Probe(alreadyApplied), _ => "ffmpeg");

        Assert.Equal(0, calls);
        Assert.Equal("untouched bytes", File.ReadAllText(video));
        // 已经是正确结果的文件, --apply-metadata 会连 sidecar 一起收掉: 这是它的既有语义
        Assert.False(File.Exists(MetadataSidecarIO.SidecarPathFor(video)));
    }

    /// <summary>与 MetadataApplyTests.AlreadyAppliedJson 同形: 容器里已经带着 BBDown 该写的那些标签。</summary>
    private static string AlreadyTaggedProbe()
    {
        var creation = DateTimeOffset.FromUnixTimeSeconds(1638338400).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
        return BareProbe("\"synopsis\":\"旧简介\",\"title\":\"P1 第一集\",\"comment\":\"简介全文\","
                + "\"description\":\"简介全文\",\"artist\":\"UP名\",\"album\":\"番剧标题\","
                + "\"creation_time\":\"" + creation + "\"",
            "{\"index\":0,\"codec_type\":\"video\",\"codec_name\":\"h264\",\"tags\":{}}, "
            + "{\"index\":1,\"codec_type\":\"audio\",\"codec_name\":\"aac\",\"tags\":{\"language\":\"chi\"}}",
            "{\"start_time\":\"0\",\"end_time\":\"1419\",\"tags\":{\"title\":\"正片\"}}");
    }

    // ---------- 扫描范围 ----------

    [Theory]
    [InlineData("番.mkv")]
    [InlineData("番.webm")]
    [InlineData("音频.mp3")]
    public async Task ForeignContainersAreSkippedWithoutEvenProbing(string name)
    {
        CreateVideo(name);
        var probed = 0;

        await Export(readProbe: _ => { probed++; return TaggedProbe; });

        Assert.Equal(0, probed);
        Assert.Empty(commands);
        Assert.Empty(Directory.GetFiles(root, "*.meta.json"));
    }

    [Fact]
    public async Task SubtitleAndCoverFilesAreNotMistakenForVideos()
    {
        File.WriteAllText(Path.Combine(root, "sub.srt"), "text");
        File.WriteAllText(Path.Combine(root, "cover.jpg"), "pic");
        File.WriteAllText(Path.Combine(root, "danmaku.xml"), "<i/>");
        var probed = 0;

        await Export(readProbe: _ => { probed++; return TaggedProbe; });

        Assert.Equal(0, probed);
    }

    [Fact]
    public async Task StagedPartialsAndAssetDirectoryContentsAreIgnored()
    {
        CreateVideo("P01.mp4");
        var guid = Guid.NewGuid().ToString("N");
        CreateVideo($".P01.{guid}.partial.mp4");
        CreateVideo(Path.Combine("A.meta", "b.mp4"));
        // 刚留下的附属临时目录还在一分钟保护期内, 不该被删, 也不该被当成视频来源
        CreateVideo(Path.Combine("A.meta.tmp-" + guid, "c.mp4"));

        await Export();

        Assert.Equal(new[] { "P01.meta.json" }, Directory.GetFiles(root, "*.meta.json").Select(Path.GetFileName));
        Assert.True(Directory.Exists(Path.Combine(root, "A.meta.tmp-" + guid)));
    }

    [Fact]
    public void StaleAssetDirectoriesAreSweptWhileFreshOnesAreNot()
    {
        var stale = MediaExtract.AssetStagingFor(Path.Combine(root, "P01.meta"));
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "cover.jpg"), "half written");
        Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-2));
        var fresh = MediaExtract.AssetStagingFor(Path.Combine(root, "P02.meta"));
        Directory.CreateDirectory(fresh);

        Assert.Equal(1, MediaExtract.SweepStaleAssetDirs(root));
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(fresh));
        // 用户自己的目录名有点像但形状不对, 绝不动
        var lookAlike = Path.Combine(root, "A.meta.tmp-notaguid");
        Directory.CreateDirectory(lookAlike);
        Assert.Equal(0, MediaExtract.SweepStaleAssetDirs(root));
        Assert.True(Directory.Exists(lookAlike));
    }

    [Fact]
    public async Task AFreshSidecarIsNotExportedAgain_ButAStaleOneIs()
    {
        var video = CreateVideo("P01.mp4");
        await Export();
        commands = new();

        // 第二次: sidecar 还是新的, 不该重跑 ffmpeg
        await Export();
        Assert.Empty(commands);

        // 视频被换过 => 必须重导
        File.WriteAllText(video, "a different file");
        await Export();
        Assert.NotEmpty(commands);

        // 附属文件被删 => 清单已经指空, 也要重导
        File.Delete(Exported("P01.mp4").CoverPath);
        commands = new();
        await Export();
        Assert.NotEmpty(commands);
    }

    [Fact]
    public async Task BbdowntJsonOnlyFillsSourceUrlAndPage_AndIsNotRequired()
    {
        CreateVideo("P01.mp4");
        File.WriteAllText(Path.Combine(root, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss1","pages":[{"page":3,"file":"P01.mp4"}]}""");

        await Export();

        var sidecar = Exported("P01.mp4");
        Assert.Equal("https://www.bilibili.com/bangumi/play/ss1", sidecar.SourceUrl);
        Assert.Equal(3, sidecar.Page);

        File.Delete(Path.Combine(root, "bbdownt.json"));
        CreateVideo("P02.mp4");
        await Export();

        // 没有 bbdownt.json 一样导出, 只是这两个字段留空
        Assert.Equal("", Exported("P02.mp4").SourceUrl);
        Assert.Equal(0, Exported("P02.mp4").Page);
    }

    [Fact]
    public async Task FilesInSubdirectoriesAreAllExported()
    {
        CreateVideo(Path.Combine("番A", "P01.mp4"));
        CreateVideo(Path.Combine("番B", "P01.mp4"));

        await MetadataExportLocal.RunAsync(new MyOption { ConcurrentMux = 3 }, root,
            Probe(TaggedProbe), Extract(), Found());

        Assert.Equal(2, Directory.GetFiles(root, "*.meta.json", SearchOption.AllDirectories).Length);
        // 每个文件一次封面 + 两次字幕
        Assert.Equal(6, commands.Count);
    }

    // ---------- 环境与干跑 ----------

    [Fact]
    public async Task MissingFfmpegFailsBeforeAnythingIsWritten()
    {
        CreateVideo("P01.mp4");
        // BBDownTMuxer.FFMPEG 是进程级静态, 别的用例可能已经填过真实路径; "找不到"这个前提要自己造
        var previous = BBDownTMuxer.FFMPEG;
        BBDownTMuxer.FFMPEG = "ffmpeg";
        try
        {
            var failure = await Record.ExceptionAsync(() => MetadataExportLocal.RunAsync(new MyOption(), root,
                Probe(TaggedProbe), Extract(), Found(ffmpeg: null)));

            Assert.Contains("--export-metadata-local", failure!.Message);
            Assert.Empty(Directory.GetFiles(root, "*.meta.json"));
        }
        finally
        {
            BBDownTMuxer.FFMPEG = previous;
        }
    }

    [Fact]
    public async Task DryRunNeedsOnlyFfprobe_AndWritesNothing()
    {
        CreateVideo("P01.mp4");

        await MetadataExportLocal.RunAsync(new MyOption { OnlyShowInfo = true }, root,
            Probe(TaggedProbe), Extract(), Found(ffmpeg: null));

        Assert.Empty(commands);
        Assert.Empty(Directory.GetFiles(root, "*.meta.json"));
        Assert.False(Directory.Exists(MetadataSidecarIO.AssetDirFor(Path.Combine(root, "P01.mp4"))));
    }

    // ---------- 探测 ----------

    [Fact]
    public void ReadTagsReportsCodecNameAndAttachedPic()
    {
        string? captured = null;

        var tags = MediaProbe.ReadTags("x.mp4", args =>
        {
            captured = string.Join(" ", args);
            return TaggedProbe;
        });

        Assert.Contains("stream=index,codec_name,codec_type", captured);
        Assert.Contains("stream_disposition=attached_pic", captured);
        Assert.Equal(new[] { "h264", "mjpeg", "aac", "mov_text", "mov_text" }, tags!.Streams.Select(stream => stream.CodecName));
        Assert.Equal(new[] { false, true, false, false, false }, tags.Streams.Select(stream => stream.AttachedPic));
        Assert.Equal("chi", tags.Streams[2].TagValue("language"));
        // 只有"最后一条视频流是封面"才认这个封面
        Assert.Equal(1, MediaExtract.FindCoverStream(tags)!.IndexInType);
    }

    [Fact]
    public void AFileWithoutDispositionStillParses()
    {
        // 老调用方与别的 -show_entries 组合都不会带 disposition 对象来: 不能因此抛异常
        var tags = MediaProbe.ReadTags("x.mp4", Probe(Shapes["untagged"]));

        Assert.Equal(new[] { false, false }, tags!.Streams.Select(stream => stream.AttachedPic));
        Assert.Null(MediaExtract.FindCoverStream(tags));
    }

    [Fact]
    public void FindCoverStreamRefusesAFileWhoseCoverIsNotTheLastVideoStream()
    {
        var tags = MediaProbe.ReadTags("x.mp4", Probe(Shapes["coverFirst"]));

        Assert.Null(MediaExtract.FindCoverStream(tags!));
    }
}
