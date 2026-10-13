using System.Diagnostics;
using System.Text;
using System.Text.Json;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

/// <summary>
/// 真实跨卷暂存: 用真 ffmpeg 重写一个真 mp4, 整集产物写到另一块盘, 发布仍是目标卷上的一次改名。
/// 这是唯一能抓到"跨卷 File.Move 退化成本目录双写"或"拷贝后文件读不出来"这类回归的用例,
/// 因为它要求一台机器上真的有两个卷。
/// </summary>
public class ScratchMetadataTests
{
    [ScratchMuxFact]
    public void ARealCrossVolumeRewritePublishesByRenamingOnTheTargetVolume()
    {
        var scratchDir = Path.GetFullPath(Environment.GetEnvironmentVariable("BBDOWN_SCRATCH_TEST_DIR")!);
        var media = Path.Combine(Path.GetTempPath(), "bbdownt-scratch-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(media);
        var target = Path.Combine(media, "episode.mp4");
        var points = new List<ViewPoint>
        {
            new() { title = "正片", start = 0, end = 1 },
            new() { title = "片尾", start = 1, end = 2 }
        };

        var ffmpeg = BBDownTUtil.FindExecutable("ffmpeg")!;
        var ffprobe = BBDownTUtil.FindExecutable("ffprobe")!;
        RunTool(ffmpeg, "-v", "error", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=10",
            "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo",
            "-t", "2", "-c:v", "mpeg4", "-c:a", "aac", "-shortest", "-threads", "1",
            "-metadata", "title=旧标题", target);

        // 真走 Resolve: 这条用例同时验证"参数确实被判定为另一块卷", 而不是靠注入位绕过
        var scratch = MediaScratch.Resolve(scratchDir, media);
        Assert.NotNull(scratch);

        var previousFfmpeg = BBDownTMuxer.FFMPEG;
        try
        {
            BBDownTMuxer.FFMPEG = ffmpeg;
            Assert.True(MediaOutput.Write(target, staged =>
            {
                // 整集输出落在暂存卷, 媒体目录里从头到尾不该有半截文件
                Assert.Equal(scratch!.Directory, Path.GetDirectoryName(staged));
                Assert.Empty(Directory.GetFiles(media, "*.partial*"));
                return BBDownTMuxer.UpdateMetadata(target, staged, desc: "新简介", title: "跨卷写回", points: points);
            }, scratch));
        }
        finally
        {
            BBDownTMuxer.FFMPEG = previousFfmpeg;
        }

        using var probe = JsonDocument.Parse(RunTool(ffprobe, "-v", "error",
            "-show_entries", "format=duration:format_tags:stream=index,codec_type", "-show_chapters",
            "-of", "json", target));
        var format = probe.RootElement.GetProperty("format");
        Assert.Equal("跨卷写回", format.GetProperty("tags").GetProperty("title").GetString());
        Assert.Equal("新简介", format.GetProperty("tags").GetProperty("comment").GetString());
        Assert.Equal("2.000000", format.GetProperty("duration").GetString());
        var types = probe.RootElement.GetProperty("streams").EnumerateArray()
            .Select(stream => stream.GetProperty("codec_type").GetString()).ToArray();
        Assert.Contains("video", types);
        Assert.Contains("audio", types);
        Assert.Equal(points.Select(point => point.title), probe.RootElement.GetProperty("chapters").EnumerateArray()
            .Select(chapter => chapter.GetProperty("tags").GetProperty("title").GetString()));

        // 两处都不该留下半集: 暂存卷上的产物发布后就删, 目标卷上压根没写过
        Assert.Empty(Directory.GetFiles(media, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratchDir, "*.partial*"));
        Directory.Delete(media, true);
    }

    private static string RunTool(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Task.WhenAll(output, error).GetAwaiter().GetResult();
            Assert.Fail(executable + " timed out");
        }
        Task.WhenAll(output, error).GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, error.Result);
        return output.Result;
    }
}

/// <summary>
/// 跨卷用例需要三个条件同时成立: 设了目录、有 ffmpeg/ffprobe、那个目录与临时目录真的不同卷。
/// 少任何一个都 Skip 而不是伪造通过——同卷上"跨目录拷贝"永远看不出改名失败的征兆。
/// </summary>
public sealed class ScratchMuxFactAttribute : FactAttribute
{
    public ScratchMuxFactAttribute()
    {
        var dir = Environment.GetEnvironmentVariable("BBDOWN_SCRATCH_TEST_DIR");
        if (string.IsNullOrEmpty(dir))
            Skip = "设置 BBDOWN_SCRATCH_TEST_DIR 为与临时目录不同卷的空目录后执行跨卷暂存回归";
        else if (BBDownTUtil.FindExecutable("ffmpeg") is null || BBDownTUtil.FindExecutable("ffprobe") is null)
            Skip = "跨卷暂存回归需要 ffmpeg 和 ffprobe";
        else if (string.Equals(Path.GetPathRoot(Path.GetFullPath(dir)),
                     Path.GetPathRoot(Path.GetTempPath()),
                     OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            Skip = $"BBDOWN_SCRATCH_TEST_DIR 与临时目录同卷({dir}), 测不到跨卷路径";
    }
}
