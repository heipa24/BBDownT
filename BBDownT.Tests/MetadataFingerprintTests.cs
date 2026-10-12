using System.Collections.Generic;
using System.IO;
using System.Linq;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class MetadataFingerprintTests : System.IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "bbdown-print-" + System.Guid.NewGuid().ToString("N"));

    public MetadataFingerprintTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static readonly List<MediaProbe.Tag> OldFormatTags = [new MediaProbe.Tag("synopsis", "旧简介")];

    private static readonly List<MediaProbe.StreamTag> OneVideoOneAudio =
    [
        new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
        new MediaProbe.StreamTag("audio", 0, [new MediaProbe.Tag("language", "jpn")])
    ];

    private MetadataSidecar Sidecar(string videoName = "P01.mp4") => new()
    {
        SidecarPath = MetadataSidecarIO.SidecarPathFor(Path.Combine(root, videoName)),
        VideoPath = Path.Combine(root, videoName),
        AssetDir = MetadataSidecarIO.AssetDirFor(Path.Combine(root, videoName)),
        VideoFileName = videoName,
        DurationSeconds = 1419,
        Title = "番剧标题",
        EpisodeTitle = "P1 第一集",
        Artist = "UP名",
        Description = "简介全文",
        Language = "chi",
        PubTime = 1638338400,
        Chapters = [new ViewPoint { title = "正片", start = 0, end = 1419 }],
        FormatTags = OldFormatTags,
        Streams = OneVideoOneAudio
    };

    /// <summary>写回一次之后文件本该长成的样子（音频语言已被 --language 改写成 chi）。</summary>
    private static MediaProbe.FileTags Applied(string? audioLanguage = null, string? title = null,
        List<ViewPoint>? chapters = null, IEnumerable<MediaProbe.StreamTag>? streams = null)
    {
        var streamsList = (streams ?? AppliedStreams(audioLanguage ?? "chi")).ToList();
        return new MediaProbe.FileTags(
            1419,
            [
                new MediaProbe.Tag("synopsis", "旧简介"),
                new MediaProbe.Tag("title", title ?? "P1 第一集"),
                new MediaProbe.Tag("comment", "简介全文"),
                new MediaProbe.Tag("description", "简介全文"),
                new MediaProbe.Tag("artist", "UP名"),
                new MediaProbe.Tag("album", "番剧标题"),
                new MediaProbe.Tag("creation_time", "2021-12-01T06:00:00.000000Z")
            ],
            streamsList,
            chapters ?? [new ViewPoint { title = "正片", start = 0, end = 1419 }]);
    }

    private static MediaProbe.StreamTag Audio(string language) =>
        new("audio", 0, [new MediaProbe.Tag("language", language)]);

    private static List<MediaProbe.StreamTag> AppliedStreams(string audioLanguage) =>
    [
        new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
        Audio(audioLanguage)
    ];

    /// <summary>--simply-mux 写回之后什么都不该留（ffmpeg 自己补的 und 占位除外）。</summary>
    private static List<MediaProbe.StreamTag> StrippedStreams() =>
    [
        new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("language", "und")]),
        new MediaProbe.StreamTag("audio", 0, [new MediaProbe.Tag("language", "und")])
    ];

    [Fact]
    public void ARealUserTagStillBlocksTheSimplyMuxSkip()
    {
        var sidecar = Sidecar() with { SimplyMux = true };
        var withUserTag = new MediaProbe.FileTags(1419, [],
            [new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("title", "还留着")]), Audio("und")], []);

        Assert.False(MetadataFingerprint.Compare(sidecar, withUserTag).Matched);
    }

    [Fact]
    public void AFileAlreadyCarryingEveryExpectedTagNeedsNoRewrite()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(), Applied());

        Assert.True(verdict.Matched, verdict.Reason);
    }

    [Fact]
    public void AnOlderAudioLanguageTagForcesTheRewrite()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(), Applied(audioLanguage: "jpn"));

        Assert.False(verdict.Matched);
        Assert.Contains("audio:0 的 language 不符", verdict.Reason);
    }

    [Fact]
    public void AMissingContainerTagForcesTheRewrite()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(), Applied(title: null) with
        {
            FormatTags = Applied().FormatTags.Where(tag => tag.Key != "title").ToList()
        });

        Assert.False(verdict.Matched);
        Assert.Contains("缺少容器标签 title", verdict.Reason);
    }

    [Fact]
    public void AStaleChapterForcesTheRewrite()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(),
            Applied(chapters: [new ViewPoint { title = "旧章节", start = 0, end = 1419 }]));

        Assert.False(verdict.Matched);
        Assert.Contains("章节不符", verdict.Reason);
    }

    [Fact]
    public void AnAbsentChapterListIsTreatedAsPendingWork()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(), Applied(chapters: []));

        Assert.False(verdict.Matched);
        Assert.Contains("章节数不符", verdict.Reason);
    }

    [Fact]
    public void ALeftoverCoverStreamIsPendingWorkWhenANewCoverIsComing()
    {
        var sidecar = SidecarWithCover();
        var streams = new List<MediaProbe.StreamTag>
        {
            new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
            new MediaProbe.StreamTag("video", 1, []),
            new MediaProbe.StreamTag("video", 2, []),
            Audio("chi")
        };

        var verdict = MetadataFingerprint.Compare(sidecar, Applied(streams: streams));

        Assert.False(verdict.Matched);
        Assert.Contains("视频流数量不符", verdict.Reason);
    }

    [Fact]
    public void StreamsTheRewriteWouldOnlyKeepAreNotPending()
    {
        // 不带新封面时 -map 0:v? 原样搬运所有视频流, 多一条旧封面流不构成待办
        var streams = new List<MediaProbe.StreamTag>
        {
            new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
            new MediaProbe.StreamTag("video", 1, []),
            Audio("chi")
        };

        var verdict = MetadataFingerprint.Compare(Sidecar(), Applied(streams: streams));

        Assert.True(verdict.Matched, verdict.Reason);
    }

    [Fact]
    public void AStreamThePlanNamesMustExistInTheFile()
    {
        var verdict = MetadataFingerprint.Compare(Sidecar(),
            Applied(streams: [new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")])]));

        Assert.False(verdict.Matched);
        Assert.Contains("缺少 audio:0 这条流", verdict.Reason);
    }

    private MetadataSidecar SidecarWithCover()
    {
        var sidecar = Sidecar("withcover.mp4");
        Directory.CreateDirectory(sidecar.AssetDir);
        File.WriteAllText(Path.Combine(sidecar.AssetDir, "cover.jpg"), "jpeg");
        return sidecar with { CoverFileName = "cover.jpg" };
    }

    [Fact]
    public void ExtraTagsTheRewriteWouldKeepDoNotTriggerAWrite()
    {
        var applied = Applied();
        var current = new MediaProbe.FileTags(1419,
        [
            .. applied.FormatTags,
            new MediaProbe.Tag("synopsis_dup", "别的工具写的")
        ], applied.Streams, applied.Chapters);

        var verdict = MetadataFingerprint.Compare(Sidecar(), current);
        Assert.True(verdict.Matched, verdict.Reason);
    }

    [Fact]
    public void ASubtitleTrackTitleReadBackAsNameCountsAsTitle()
    {
        var sidecar = Sidecar();
        var assetDir = sidecar.AssetDir;
        Directory.CreateDirectory(assetDir);
        File.WriteAllText(Path.Combine(assetDir, "sub-1.srt"), "1\n00:00:00,000 --> 00:00:01,000\n嗨\n");
        var withSub = sidecar with { Subtitles = [new SidecarSubtitle("sub-1.srt", "zh-Hans")] };

        var current = new MediaProbe.FileTags(1419, Applied().FormatTags,
        [
            new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
            new MediaProbe.StreamTag("audio", 0, [new MediaProbe.Tag("language", "chi")]),
            new MediaProbe.StreamTag("subtitle", 0, [new MediaProbe.Tag("name", "中文（简体）"), new MediaProbe.Tag("language", "chi")])
        ], Applied().Chapters);

        Assert.True(MetadataFingerprint.Compare(withSub, current).Matched);
    }

    [Fact]
    public void AnUnreadableFileIsAlwaysRewritten()
    {
        Assert.False(MetadataFingerprint.Compare(Sidecar(), null).Matched);
        Assert.False(MetadataFingerprint.Compare(Sidecar(), null).Reason.Length == 0);
    }

    [Fact]
    public void ADurationChangeIsPendingWork()
    {
        var current = Applied() with { DurationSeconds = 1440 };

        Assert.False(MetadataFingerprint.Compare(Sidecar(), current).Matched);
    }

    [Fact]
    public void SimplyMuxExpectsTheMetadataToBeStripped()
    {
        var sidecar = Sidecar() with { SimplyMux = true };

        // 已经带着标签的文件在 --simply-mux 下仍需重写: 那一次封装会把标签全清掉(章节不受影响)
        Assert.False(MetadataFingerprint.Compare(sidecar, Applied()).Matched);
        var stripped = new MediaProbe.FileTags(1419, [], StrippedStreams(), Applied().Chapters);
        var verdict = MetadataFingerprint.Compare(sidecar, stripped);
        Assert.True(verdict.Matched, verdict.Reason);
    }

    /// <summary>
    /// 指纹的期望值必须与真正下发给 ffmpeg 的 -metadata 参数一字不差, 否则"以为已一致"就等于漏更新。
    /// </summary>
    [Fact]
    public void TheExpectedTagsAreExactlyTheArgumentsFfmpegReceives()
    {
        var sidecar = Sidecar();
        var assetDir = sidecar.AssetDir;
        Directory.CreateDirectory(assetDir);
        File.WriteAllText(Path.Combine(assetDir, "cover.jpg"), "jpeg");
        File.WriteAllText(Path.Combine(assetDir, "sub-1.srt"), "1\n00:00:00,000 --> 00:00:01,000\n嗨\n");
        var withAssets = sidecar with
        {
            CoverFileName = "cover.jpg",
            Subtitles = [new SidecarSubtitle("sub-1.srt", "zh-Hans")]
        };
        var plan = withAssets.BuildMuxPlan();

        List<string>? sent = null;
        BBDownTMuxer.UpdateMetadata(Path.Combine(root, "P01.mp4"), Path.Combine(root, "staged.mp4"),
            plan.Desc, plan.Title, plan.Author, plan.EpisodeId, plan.CoverPath, plan.Lang,
            plan.Subtitles.ToList(), plan.AudioOnly, plan.Chapters.ToList(), plan.PubTime, plan.SimplyMux,
            plan.Preserved, args => { sent = args.ToList(); return 0; });

        var actual = ExtractMetadataPairs(sent!);
        var expected = Collapse(BBDownMuxMetadata.BuildRefreshWrites(plan));

        Assert.Equal(expected, actual);
    }

    private static Dictionary<string, string> ExtractMetadataPairs(IReadOnlyList<string> args)
    {
        var pairs = new Dictionary<string, string>();
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == "-metadata")
            {
                var (key, value) = Split(args[i + 1]);
                pairs[$":{key}"] = value;
            }
            else if (args[i].StartsWith("-metadata:s:", StringComparison.Ordinal))
            {
                var (key, value) = Split(args[i + 1]);
                pairs[$"{args[i].Substring("-metadata:s:".Length)}:{key}"] = value;
            }
        }
        return pairs;
    }

    private static (string, string) Split(string pair)
    {
        var index = pair.IndexOf('=');
        return (pair[..index], pair[(index + 1)..]);
    }

    private static Dictionary<string, string> Collapse(IReadOnlyList<MetadataWrite> writes)
    {
        var result = new Dictionary<string, string>();
        foreach (var write in writes)
            result[$"{write.Stream}:{write.Key}"] = write.Value;
        return result;
    }
}
