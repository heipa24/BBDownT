using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class MetadataApplyTests : IDisposable
{
    private readonly string root;
    private readonly string scratch;

    public MetadataApplyTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        // 与媒体目录分开的暂存目录: CI 上两者同卷, 但跨目录投递这套机制照样能全程跑一遍
        scratch = Path.Combine(Path.GetTempPath(), "bbdown-apply-scratch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
        try { Directory.Delete(scratch, true); } catch (IOException) { }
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

    /// <summary>
    /// ffprobe 桩: 只报时长, 不带任何标签。指纹据此判定"现状与期望不一致", 于是每个文件都会真写回,
    /// 而写回参数里的透传标签只可能来自 sidecar——正好证明写回不再依赖读原文件。
    /// </summary>
    private static Func<string[], string?> ProbeDurationOnly() =>
        args => "{\"format\":{\"duration\":\"1419\"}}";

    /// <summary>现状读起来"已经是期望结果"的 ffprobe 输出，用于测试跳过写回。</summary>
    private const string AlreadyAppliedJson = """
        {"format":{"duration":"1419","tags":{
          "synopsis":"旧简介","title":"P1 第一集","comment":"简介全文","description":"简介全文",
          "artist":"UP名","album":"番剧标题","creation_time":"__CREATION__"}},
         "streams":[
          {"index":0,"codec_type":"video","tags":{"codec_name":"h264"}},
          {"index":1,"codec_type":"audio","tags":{"language":"chi"}}],
         "chapters":[{"start_time":"0","end_time":"1419","tags":{"title":"正片"}}]}
        """;

    private static Func<string[], string?> ProbeAlreadyApplied(string creationTime) =>
        args => AlreadyAppliedJson.Replace("__CREATION__", creationTime);

    [Fact]
    public async Task ApplyTakesEveryTagFromTheSidecarInsteadOfReReadingTheOriginal()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var probed = new List<string>();
        var commands = new List<string[]>();

        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { commands.Add(args.ToArray()); File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            args => { probed.Add(args[^1]); return ProbeDurationOnly()(args); },
            _ => "ffmpeg");

        Assert.Equal("muxed", File.ReadAllText(sidecar.VideoPath));
        var args = Assert.Single(commands);
        Assert.Contains("-i", args);
        Assert.Contains(args, arg => arg == sidecar.VideoPath);
        Assert.Contains("title=P1 第一集", args);
        Assert.Contains("description=简介全文", args);
        Assert.Contains("comment=简介全文", args);
        Assert.Contains("artist=UP名", args);
        // 探测桩没返回任何标签, 这句还能通过 => 透传标签来自 sidecar 而不是现读
        Assert.Contains("synopsis=旧简介", args);
        Assert.Contains("language=chi", args);
        Assert.Contains("-map_chapters", args);
        // 现状探测(指纹) + 暂存校验各一次
        Assert.Contains(sidecar.VideoPath, probed);
        Assert.Contains(probed, path => path.Contains(".partial"));
    }

    [Fact]
    public async Task AFileThatAlreadyCarriesTheMetadataIsNotRewritten_AndLosesItsSidecar()
    {
        var sidecar = WriteSidecar("P01.mp4", "untouched bytes");
        var creation = DateTimeOffset.FromUnixTimeSeconds(1638338400).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
        var calls = 0;

        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeAlreadyApplied(creation), _ => "ffmpeg");

        Assert.Equal(0, calls);
        Assert.Equal("untouched bytes", File.ReadAllText(sidecar.VideoPath));
        Assert.False(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task ASingleDifferentTagStillForcesTheRewrite()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var creation = DateTimeOffset.FromUnixTimeSeconds(1638338400).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
        var calls = 0;

        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            args => ProbeAlreadyApplied(creation)(args)?.Replace("P1 第一集", "旧的标题"),
            _ => "ffmpeg");

        Assert.Equal(1, calls);
        Assert.False(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task ACtrlCAfterTheFirstFileStopsTheRest_AndKeepsTheirSidecars()
    {
        var first = WriteSidecar("P01.mp4");
        var second = WriteSidecar("P02.mp4");
        var started = 0;
        var stoppedOnce = 0;

        var failure = await Assert.ThrowsAsync<OperationCanceledException>(() => MetadataApply.RunAsync(
            new MyOption { ConcurrentMux = 1 }, root,
            (args, _) =>
            {
                Interlocked.Increment(ref started);
                // 第一个文件写到一半时按下 Ctrl+C: 第二个不该再起 ffmpeg
                if (Interlocked.CompareExchange(ref stoppedOnce, 1, 0) == 0) InterruptGate.RequestStop();
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg"));

        Assert.Equal(1, started);
        Assert.Contains("剩余 1", failure.Message);
        Assert.Equal("muxed", File.ReadAllText(first.VideoPath));
        Assert.Equal("original media", File.ReadAllText(second.VideoPath));
        Assert.False(File.Exists(first.SidecarPath));
        Assert.True(File.Exists(second.SidecarPath));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
    }

    [Fact]
    public async Task NoFaststartDropsTheMoovRelocationArgs()
    {
        var captured = new List<string[]>();
        void Record(IEnumerable<string> args)
        {
            captured.Add(args.ToArray());
            File.WriteAllText(StagedPath(args), "muxed");
        }

        WriteSidecar("P01.mp4");
        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { Record(args); return 0; }, ProbeDurationOnly(), _ => "ffmpeg");

        WriteSidecar("P02.mp4");
        await MetadataApply.RunAsync(new MyOption { NoFaststart = true }, root,
            (args, _) => { Record(args); return 0; }, ProbeDurationOnly(), _ => "ffmpeg");

        Assert.Equal(2, captured.Count);
        Assert.Contains("-movflags", captured[0]);
        Assert.DoesNotContain("-movflags", captured[1]);
    }

    [Fact]
    public async Task AFailedFileLeavesTheOriginalUntouched_AndTheOthersStillRun()
    {
        var bad = WriteSidecar("bad.mp4", "bad bytes");
        var good = WriteSidecar("good.mp4", "good bytes");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => MetadataApply.RunAsync(
            new MyOption(), root,
            (args, _) =>
            {
                var staged = StagedPath(args);
                // 暂存名形如 .<视频名>.<guid>.partial.<扩展名>, 按前缀判定, 不受临时目录名影响
                if (Path.GetFileName(staged).StartsWith(".bad.", StringComparison.Ordinal)) return 1;
                File.WriteAllText(staged, "rewritten");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg"));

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
            (args, _) =>
            {
                if (StagedPath(args).Contains("no")) return 1;
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg"));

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
            (args, _) =>
            {
                var current = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref maxInFlight, current);
                Thread.Sleep(50);
                Interlocked.Decrement(ref inFlight);
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg");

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
                (args, _) =>
                {
                    var current = Interlocked.Increment(ref inFlight);
                    InterlockedMax(ref maxInFlight, current);
                    Thread.Sleep(30);
                    Interlocked.Decrement(ref inFlight);
                    File.WriteAllText(StagedPath(args), "muxed");
                    return 0;
                },
                ProbeDurationOnly(), _ => "ffmpeg");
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
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeDurationOnly(), _ => "ffmpeg");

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
            (args, _) =>
            {
                touched.Add(StagedPath(args));
                File.WriteAllText(StagedPath(args), "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg");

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
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeDurationOnly(), _ => "ffmpeg");

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OnlyShowInfoListsPlannedFilesWithoutRunningFfmpeg()
    {
        var sidecar = WriteSidecar("P01.mp4");

        await MetadataApply.RunAsync(new MyOption { OnlyShowInfo = true }, root,
            (args, _) => throw new InvalidOperationException("干跑不该调用 ffmpeg"),
            ProbeDurationOnly(), _ => "ffmpeg");

        Assert.Equal("original media", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task OnlyShowInfoAlsoReportsTheFilesThatNeedNothing()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var creation = DateTimeOffset.FromUnixTimeSeconds(1638338400).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
        var output = new StringWriter();
        var original = Console.Out;

        try
        {
            Console.SetOut(output);
            await MetadataApply.RunAsync(new MyOption { OnlyShowInfo = true }, root,
                (args, _) => throw new InvalidOperationException("干跑不该调用 ffmpeg"),
                ProbeAlreadyApplied(creation), _ => "ffmpeg");
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.Contains("已是最新", output.ToString());
        Assert.Contains("需要写回 0", output.ToString());
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task AScratchDirectoryKeepsTheWholeEpisodeOffTheTargetVolume()
    {
        var sidecar = WriteSidecar("P01.mp4");
        string? staged = null;

        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) =>
            {
                staged = StagedPath(args);
                File.WriteAllText(staged, "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg", MediaScratch.ForDirectory(scratch));

        Assert.Equal(scratch, Path.GetDirectoryName(staged));
        Assert.Equal("muxed", File.ReadAllText(sidecar.VideoPath));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    /// <summary>
    /// 只有 --scratch-dir 真的解析出了另一块盘才算跨卷: 同卷时 Resolve 返回 null, 暂存回到视频旁边。
    /// 这一条盯的是"参数确实被读进来了并交给了解析", 而不是解析算法本身。
    /// </summary>
    [Fact]
    public async Task TheParentOptionValueIsWhatSelectsTheScratchVolume()
    {
        WriteSidecar("P01.mp4");
        string? staged = null;

        await MetadataApply.RunAsync(new MyOption { ScratchDir = scratch }, root,
            (args, _) =>
            {
                staged = StagedPath(args);
                File.WriteAllText(staged, "muxed");
                return 0;
            },
            ProbeDurationOnly(), _ => "ffmpeg");

        Assert.Equal(root, Path.GetDirectoryName(staged));
    }

    [Fact]
    public async Task AFileThatNeedsNoRewriteNeverTouchesTheScratchVolume()
    {
        WriteSidecar("P01.mp4", "untouched bytes");
        var creation = DateTimeOffset.FromUnixTimeSeconds(1638338400).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
        var calls = 0;

        await MetadataApply.RunAsync(new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeAlreadyApplied(creation), _ => "ffmpeg", MediaScratch.ForDirectory(scratch));

        Assert.Equal(0, calls);
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public async Task AnEpisodeThatDoesNotFitTheScratchFailsAlone_AndKeepsItsSidecar()
    {
        var sidecar = WriteSidecar("P01.mp4");
        // 构造时的快照够放下这一集(所以整批预检放行), 逐文件再问一次时盘已被别的 worker 吃掉
        var readings = new Queue<long>([1L << 40, 1024]);
        var calls = 0;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => MetadataApply.RunAsync(
            new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeDurationOnly(), _ => "ffmpeg", MediaScratch.ForDirectory(scratch, _ => readings.Dequeue())));

        Assert.Contains("1/1 个文件失败", failure.Message);
        Assert.Equal(0, calls);
        Assert.Equal("original media", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task AScratchThatCannotHoldEvenOneEpisodeStopsTheWholeBatchBeforeFfmpeg()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var calls = 0;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => MetadataApply.RunAsync(
            new MyOption(), root,
            (args, _) => { calls++; File.WriteAllText(StagedPath(args), "muxed"); return 0; },
            ProbeDurationOnly(), _ => "ffmpeg", MediaScratch.ForDirectory(scratch, _ => 1024)));

        Assert.Contains("放不下最大一集", failure.Message);
        Assert.Equal(0, calls);
        Assert.Equal("original media", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
    }

    [Fact]
    public async Task AnInterruptedCopyBackCountsAsInterrupted_AndLeavesTheOriginalAlone()
    {
        var sidecar = WriteSidecar("P01.mp4");
        var output = new StringWriter();
        var original = Console.Out;
        var scratchInstance = MediaScratch.ForDirectory(scratch, deliver: (working, staged) =>
        {
            // 整集已经拷到一半, 这时按下 Ctrl+C: 改名还没发生, 原文件不该有任何变化
            InterruptGate.RequestStop();
            File.WriteAllText(staged, "半截");
            throw new OperationCanceledException();
        });

        OperationCanceledException failure;
        try
        {
            Console.SetOut(output);
            failure = await Assert.ThrowsAsync<OperationCanceledException>(() => MetadataApply.RunAsync(
                new MyOption(), root,
                (args, _) => { File.WriteAllText(StagedPath(args), "muxed"); return 0; },
                ProbeDurationOnly(), _ => "ffmpeg", scratchInstance));
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.Contains("完成 0, 剩余 1", failure.Message);
        Assert.Contains("在跑被掐断 1", output.ToString());
        Assert.Equal("original media", File.ReadAllText(sidecar.VideoPath));
        Assert.True(File.Exists(sidecar.SidecarPath));
        Assert.Empty(Directory.GetFiles(root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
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
