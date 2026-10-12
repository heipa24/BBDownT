using System.IO;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class MetadataSidecarTests : IDisposable
{
    private readonly string root;

    public MetadataSidecarTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-sidecar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static MetadataSidecar Sample(string videoPath, DateTimeOffset? updatedAt = null) => new()
    {
        SidecarPath = MetadataSidecarIO.SidecarPathFor(videoPath),
        VideoPath = videoPath,
        AssetDir = MetadataSidecarIO.AssetDirFor(videoPath),
        VideoFileName = Path.GetFileName(videoPath),
        VideoSizeBytes = 749412301,
        UpdatedAt = updatedAt ?? new DateTimeOffset(2026, 10, 13, 8, 30, 15, TimeSpan.FromHours(8)),
        SourceUrl = "https://www.bilibili.com/bangumi/play/ss44787",
        Page = 3,
        DurationSeconds = 1419.036,
        Title = "番剧标题",
        EpisodeTitle = "P3 明日之歌",
        Artist = "UP名",
        Description = "简介全文",
        Language = "chi",
        PubTime = 1638338400,
        SimplyMux = false,
        CoverFileName = "cover.jpg",
        CoverUrl = "https://i0.hdslb.com/bfs/archive/x.jpg",
        Subtitles = [new SidecarSubtitle("sub-1.srt", "zh-Hans"), new SidecarSubtitle("sub-2.ass", "en")],
        Chapters = [new ViewPoint { title = "正片", start = 0, end = 1419 }],
        FormatTags = [new MediaProbe.Tag("synopsis", "旧简介")],
        Streams =
        [
            new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("handler_name", "VideoHandler")]),
            new MediaProbe.StreamTag("audio", 0, [new MediaProbe.Tag("language", "chi")])
        ]
    };

    [Fact]
    public void RoundTripsEveryField()
    {
        var video = Path.Combine(root, "P03 明日之歌.mp4");
        var written = Sample(video);

        MetadataSidecarIO.Write(written);
        var read = MetadataSidecarIO.Read(written.SidecarPath);

        Assert.NotNull(read);
        Assert.Equal(video, read.VideoPath);
        Assert.Equal(MetadataSidecarIO.AssetDirFor(video), read.AssetDir);
        Assert.Equal(written.VideoSizeBytes, read.VideoSizeBytes);
        Assert.Equal(written.UpdatedAt, read.UpdatedAt);
        Assert.Equal(written.SourceUrl, read.SourceUrl);
        Assert.Equal(3, read.Page);
        Assert.Equal(written.DurationSeconds, read.DurationSeconds);
        Assert.Equal("番剧标题", read.Title);
        Assert.Equal("P3 明日之歌", read.EpisodeTitle);
        Assert.Equal("UP名", read.Artist);
        Assert.Equal("简介全文", read.Description);
        Assert.Equal("chi", read.Language);
        Assert.Equal(1638338400, read.PubTime);
        Assert.False(read.SimplyMux);
        Assert.Equal("cover.jpg", read.CoverFileName);
        Assert.Equal("https://i0.hdslb.com/bfs/archive/x.jpg", read.CoverUrl);
        Assert.Equal(new[] { "sub-1.srt", "sub-2.ass" }, read.Subtitles.Select(subtitle => subtitle.FileName));
        Assert.Equal(new[] { "zh-Hans", "en" }, read.Subtitles.Select(subtitle => subtitle.Lan));
        Assert.Equal("正片", Assert.Single(read.Chapters).title);
        Assert.Equal("旧简介", Assert.Single(read.FormatTags).Value);
        Assert.Equal(2, read.Streams.Count);
        Assert.True(read.HasVideoStream);
    }

    [Fact]
    public void AssetAndCoverPathsAreResolvedAgainstTheSidecarDirectory()
    {
        var video = Path.Combine(root, "sub", "ep 01.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        var sidecar = Sample(video);

        MetadataSidecarIO.Write(sidecar);
        var read = MetadataSidecarIO.Read(sidecar.SidecarPath)!;

        Assert.Equal(Path.Combine(root, "sub", "ep 01.meta.json"), read.SidecarPath);
        Assert.Equal(Path.Combine(root, "sub", "ep 01.meta"), read.AssetDir);
        Assert.Equal(Path.Combine(root, "sub", "ep 01.meta", "cover.jpg"), read.CoverPath);
        Assert.Equal(Path.Combine(root, "sub", "ep 01.meta", "sub-1.srt"), read.BuildSubtitles()[0].path);
        Assert.Equal("zh-Hans", read.BuildSubtitles()[0].lan);
    }

    [Fact]
    public void PreservedTagsCarryTheOriginalStreamTags_ButNoChapters()
    {
        var read = MetadataSidecarIO.Read(WriteSample("P1.mp4"))!;

        var preserved = read.BuildPreserved();

        Assert.Equal(1419.036, preserved.DurationSeconds);
        Assert.Equal("chi", Assert.Single(preserved.Streams.Where(stream => stream.CodecType == "audio"))
            .Tags.Single(tag => tag.Key == "language").Value);
        // 导出时已把最终章节写进 Chapters, 回退链在写回侧不该再次触发
        Assert.Empty(preserved.Chapters);
    }

    [Fact]
    public void AnAudioOnlyFileHasNoVideoStream()
    {
        var video = Path.Combine(root, "只含音频.m4a");
        var sidecar = Sample(video) with { Streams = [new MediaProbe.StreamTag("audio", 0, [])] };

        MetadataSidecarIO.Write(sidecar);

        Assert.False(MetadataSidecarIO.Read(sidecar.SidecarPath)!.HasVideoStream);
    }

    [Theory]
    [InlineData("{}.json")]
    [InlineData("broken")]
    [InlineData("""{"version": 99, "media": {}}""")]
    [InlineData("""{"version": 1, "media": {}}""")]
    public void UnreadableOrUnrecognisedSidecarsAreNotRead(string body)
    {
        var path = Path.Combine(root, "ep.meta.json");
        File.WriteAllText(path, body == "{}.json" ? "{}" : body);

        Assert.Null(MetadataSidecarIO.Read(path));
    }

    [Fact]
    public void SidecarAndAssetNamesFollowTheVideoName()
    {
        var video = Path.Combine(root, "[P01]旧.名.mp4");

        Assert.Equal(Path.Combine(root, "[P01]旧.名.meta.json"), MetadataSidecarIO.SidecarPathFor(video));
        Assert.Equal(Path.Combine(root, "[P01]旧.名.meta"), MetadataSidecarIO.AssetDirFor(video));
    }

    [Fact]
    public void StagedSidecarNamesAreNotMatchedByTheSidecarGlob()
    {
        var sidecar = WriteSample("P01.mp4");
        File.WriteAllText(Path.Combine(root, ".P01.meta.0123456789abcdef.partial.json"), "{}");

        var found = MetadataSidecarIO.Enumerate(root);

        Assert.Equal(new[] { sidecar }, found);
    }

    [Fact]
    public void EnumerateWalksSubDirectoriesInAStableOrder()
    {
        var sub = Path.Combine(root, "番B");
        Directory.CreateDirectory(sub);
        WriteSample("P01.mp4");
        File.WriteAllText(Path.Combine(sub, "P02.meta.json"), """{ "version": 1, "media": { "file": "P02.mp4" } }""");

        var found = MetadataSidecarIO.Enumerate(root);

        Assert.Equal(2, found.Count);
        Assert.Equal(MetadataSidecarIO.SidecarPathFor(Path.Combine(root, "P01.mp4")), found[0]);
        Assert.Equal(Path.Combine(sub, "P02.meta.json"), found[1]);
    }

    private string WriteSample(string videoName)
    {
        var sidecar = Sample(Path.Combine(root, videoName));
        MetadataSidecarIO.Write(sidecar);
        return sidecar.SidecarPath;
    }
}
