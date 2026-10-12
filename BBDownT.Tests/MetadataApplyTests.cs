using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class MetadataApplyTests : IDisposable
{
    private readonly string root;

    public MetadataApplyTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static readonly List<MediaProbe.StreamTag> SampleStreams =
    [
        new MediaProbe.StreamTag("video", 0, [new MediaProbe.Tag("codec_name", "h264")]),
        new MediaProbe.StreamTag("audio", 0, [new MediaProbe.Tag("language", "chi")])
    ];

    private MetadataSidecar WriteSidecar(string videoName, string contents = "original media")
    {
        var video = Path.Combine(root, videoName);
        File.WriteAllText(video, contents);
        var sidecar = new MetadataSidecar
        {
            SidecarPath = MetadataSidecarIO.SidecarPathFor(video),
            VideoPath = video,
            AssetDir = MetadataSidecarIO.AssetDirFor(video),
            VideoFileName = Path.GetFileName(video),
            VideoSizeBytes = new FileInfo(video).Length,
            UpdatedAt = DateTimeOffset.Now,
            DurationSeconds = 1419,
            Title = "番剧标题",
            EpisodeTitle = "P1 第一集",
            Artist = "UP名",
            Description = "简介全文",
            Language = "chi",
            PubTime = 1638338400,
            CoverFileName = "cover.jpg",
            Subtitles = [new SidecarSubtitle("sub-1.srt", "zh-Hans")],
            Chapters = [new ViewPoint { title = "正片", start = 0, end = 1419 }],
            FormatTags = [new MediaProbe.Tag("synopsis", "旧简介")],
            Streams = SampleStreams
        };
        MetadataSidecarIO.Write(sidecar);
        return sidecar;
    }

    private static string StagedPath(IEnumerable<string> args) => args.ToArray()[^1];

    /// <summary>ffprobe 桩: 时长恒定, 因此不会触发暂存文件的时长漂移守卫。</summary>
    private static Func<string[], string?> ProbeStagedOnly() =>
        args => "{\"format\":{\"duration\":\"1419\"}}";

    [Fact]
    public async Task ApplyWritesTheExportedTagsWithoutProbingTheOriginalFile()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var probed = new List<string>();
        var commands = new List<string[]>();

        await MetadataApply.RunAsync(new MyOption(), root,
            args => { commands.Add(args.ToArray()); File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            args => { probed.Add(args[^1]); return ProbeStagedOnly()(args); },
            _ => "ffmpeg");

        Assert.Equal("muxed", File.ReadAllText(sidecar.VideoPath));
        // 原文件的标签在导出时已落盘, 写回阶段只允许探测暂存文件
        Assert.NotEmpty(probed);
        Assert.All(probed, path => Assert.Contains(".partial", path));
        var args = Assert.Single(commands);
        Assert.Contains("-i", args);
        Assert.Contains(args, arg => arg == sidecar.VideoPath);
        Assert.Contains("title=P1 第一集", args);
        Assert.Contains("description=简介全文", args);
        Assert.Contains("comment=简介全文", args);
        Assert.Contains("artist=UP名", args);
        Assert.Contains("synopsis=旧简介", args);
        Assert.Contains("language=chi", args);
        Assert.Contains("-map_chapters", args);
    }

    [Fact]
    public async Task AFailedFileLeavesTheOriginalUntouched_AndTheOthersStillRun()
    {
        var bad = WriteSidecar("bad.mp4", "bad bytes");
        var good = WriteSidecar("good.mp4", "good bytes");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => MetadataApply.RunAsync(
            new MyOption(), root,
            args =>
            {
                var staged = StagedPath(args);
                // 暂存名形如 .<视频名>.<guid>.partial.<扩展名>, 按前缀判定, 不受临时目录名影响
                if (Path.GetFileName(staged).StartsWith(".bad.", StringComparison.Ordinal)) return 1;
                File.WriteAllText(staged, "rewritten");
                return 0;
            },
            ProbeStagedOnly(), _ => "ffmpeg"));

        Assert.Contains("其中 1/2 个文件失败", failure.Message);
        Assert.Equal("bad bytes", File.ReadAllText(bad.VideoPath));
        Assert.Equal("rewritten", File.ReadAllText(good.VideoPath));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
        // 失败的文件保留 sidecar, 修好环境后可以直接重试
        Assert.True(File.Exists(bad.SidecarPath));
        Assert.False(File.Exists(good.SidecarPath));
    }

    [Fact]
    public async Task SuccessDeletesTheSidecarAndItsAssetDirectory_FailureKeepsBoth()
    {
        var ok = WriteSidecar("ok.mp4");
        var failed = WriteSidecar("no.mp4");
        foreach (var sidecar in new[] { ok, failed })
        {
            Directory.CreateDirectory(sidecar.AssetDir);
            File.WriteAllText(Path.Combine(sidecar.AssetDir, "cover.jpg"), "jpeg");
            File.WriteAllText(Path.Combine(sidecar.AssetDir, "sub-1.srt"), "1\n00:00:00,000 --> 00:00:01,000\n嗨\n");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => MetadataApply.RunAsync(
            new MyOption(), root,
            args =>
            {
                if (StagedPath(args).Contains("no")) return 1;
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeStagedOnly(), _ => "ffmpeg"));

        Assert.False(File.Exists(ok.SidecarPath));
        Assert.False(Directory.Exists(ok.AssetDir));
        Assert.True(File.Exists(failed.SidecarPath));
        Assert.True(Directory.Exists(failed.AssetDir));
    }

    [Fact]
    public async Task ApplyFansOutBoundedByConcurrentMux()
    {
        for (var index = 1; index <= 8; index++) WriteSidecar($"P{index:D2}.mp4");
        var inFlight = 0;
        var maxInFlight = 0;

        await MetadataApply.RunAsync(new MyOption { ConcurrentMux = 4 }, root,
            args =>
            {
                var current = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref maxInFlight, current);
                Thread.Sleep(50);
                Interlocked.Decrement(ref inFlight);
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeStagedOnly(), _ => "ffmpeg");

        Assert.InRange(maxInFlight, 2, 4);
        Assert.Equal(8, Directory.GetFiles(root, "*.mp4").Length);
    }

    [Fact]
    public async Task DebugModeSerializesTheFanOut()
    {
        for (var index = 1; index <= 4; index++) WriteSidecar($"P{index:D2}.mp4");
        var inFlight = 0;
        var maxInFlight = 0;

        try
        {
            await MetadataApply.RunAsync(new MyOption { Debug = true, ConcurrentMux = 4 }, root,
                args =>
                {
                    var current = Interlocked.Increment(ref inFlight);
                    InterlockedMax(ref maxInFlight, current);
                    Thread.Sleep(30);
                    Interlocked.Decrement(ref inFlight);
                    File.WriteAllText(StagedPath(args), "muxed");
                    return 0;
                },
                ProbeStagedOnly(), _ => "ffmpeg");
        }
        finally
        {
            BBDownT.Core.Config.DEBUG_LOG = false;
        }

        Assert.Equal(1, maxInFlight);
    }

    [Fact]
    public async Task AStaleSidecarIsSkippedWhenTheVideoGrewAfterExport()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var calls = 0;
        File.WriteAllText(sidecar.VideoPath, "重新下载过的完整内容");

        await MetadataApply.RunAsync(new MyOption(), root,
            args => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeStagedOnly(), _ => "ffmpeg");

        Assert.Equal(0, calls);
        Assert.Equal("重新下载过的完整内容", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task AMissingVideoIsSkippedWithoutFailingTheBatch()
    {
        var sidecar = WriteSidecar("gone.mp4");
        File.Delete(sidecar.VideoPath);
        WriteSidecar("kept.mp4");
        var touched = new ConcurrentBag<string>();

        await MetadataApply.RunAsync(new MyOption(), root,
            args =>
            {
                touched.Add(StagedPath(args));
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeStagedOnly(), _ => "ffmpeg");

        Assert.True(File.Exists(sidecar.SidecarPath));
        Assert.Single(touched);
    }

    [Fact]
    public async Task TwoSidecarsPointingAtOneVideoAreAppliedOnce()
    {
        var first = WriteSidecar("P01.mp4");
        var duplicate = first with { SidecarPath = Path.Combine(root, "重复.meta.json") };
        MetadataSidecarIO.Write(duplicate);
        var calls = 0;

        await MetadataApply.RunAsync(new MyOption(), root,
            args => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeStagedOnly(), _ => "ffmpeg");

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OnlyShowInfoListsPlannedFilesWithoutRunningFfmpeg()
    {
        var sidecar = WriteSidecar("P01.mp4");

        await MetadataApply.RunAsync(new MyOption { OnlyShowInfo = true }, root,
            args => throw new InvalidOperationException("干跑不该调用 ffmpeg"),
            ProbeStagedOnly(), _ => "ffmpeg");

        Assert.Equal("original media", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task ApplyIsRejectedOutsideUpdateDownloaded()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Program.ExecuteWorkAsync(new MyOption { MetadataApply = true }));
    }

    private static void InterlockedMax(ref int target, int candidate)
    {
        while (true)
        {
            var observed = Volatile.Read(ref target);
            if (observed >= candidate || Interlocked.CompareExchange(ref target, candidate, observed) == observed) return;
        }
    }
}
