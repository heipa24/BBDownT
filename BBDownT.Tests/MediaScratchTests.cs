using System.IO;
using System.Threading;
using BBDownT.Core.Util;

namespace BBDownT.Tests;

/// <summary>
/// --scratch-dir 的判定与投递。CI 只有一个卷, 所以这里测的是"什么时候不该用"、空间算法与拷贝本身;
/// 真跨卷路由由 <see cref="ScratchMetadataTests"/> 的环境变量门控用例负责。
/// </summary>
public class MediaScratchTests : IDisposable
{
    private const long Mb = 1024 * 1024;

    private readonly string root;
    private readonly string scratch;

    public MediaScratchTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdownt-scratch-" + Guid.NewGuid().ToString("N"));
        scratch = Path.Combine(root, "scratch");
        Directory.CreateDirectory(scratch);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnAbsentOptionValueLeavesTodayBehaviour(string value)
    {
        Assert.Null(MediaScratch.Resolve(value, root));
    }

    [Fact]
    public void AScratchOnTheSameVolumeAsTheTargetIsNotUsed()
    {
        // 同卷时跨卷拷贝只是把整集多写一遍, 所以直接判不用, 回到"在视频旁边暂存"
        Assert.Null(MediaScratch.Resolve(scratch, Path.Combine(root, "media")));
    }

    [Fact]
    public void AnUnusableScratchFallsBackInsteadOfFailingTheRewrite()
    {
        // 目标卷写成字面量以绕过同卷短路, 这里要测的是另一件事: 路径被一个普通文件占着, 建不了目录
        var blocker = Path.Combine(root, "blocker");
        File.WriteAllText(blocker, "不是目录");

        Assert.Null(MediaScratch.Resolve(blocker, @"Z:\media"));
        Assert.True(File.Exists(blocker));
    }

    [Fact]
    public void TheStagedNameIsKeptOnBothSidesOfTheCopy()
    {
        var name = ".P01.0123456789abcdef0123456789abcdef.partial.mp4";

        Assert.Equal(Path.Combine(scratch, name), MediaScratch.ForDirectory(scratch).PathFor(name));
    }

    [Theory]
    [InlineData(0, 64)]
    [InlineData(64, 128)]
    [InlineData(1024, 1088)]
    public void RequiredSpaceKeepsATwentyFivePercentHeadroom(long payloadMb, long expectedMb)
    {
        Assert.Equal(expectedMb * Mb, MediaScratch.RequiredSpaceFor(payloadMb * Mb));
    }

    [Fact]
    public void RoomIsMeasuredAgainForEveryEpisode()
    {
        // 第一次读是构造时的快照, 之后每个文件各问一次: 并发 worker 会互相吃掉余量
        var readings = new Queue<long>([512 * Mb, 1024 * Mb, 128 * Mb]);
        var instance = MediaScratch.ForDirectory(scratch, _ => readings.Dequeue());

        Assert.True(instance.HasRoomFor(256 * Mb));
        Assert.False(instance.HasRoomFor(256 * Mb));
    }

    [Fact]
    public void AnUnmeasurableVolumeIsNotAThreshold()
    {
        // 网络盘/光盘测不出余量: 失败开放, 让真正写满时的 IOException 去说话
        var instance = MediaScratch.ForDirectory(scratch, _ => null);

        Assert.True(instance.HasRoomFor(1L << 60));
    }

    [Fact]
    public void ProbeFreeSpaceFailsOpenForSomethingThatIsNotADrive()
    {
        Assert.Null(MediaScratch.ProbeFreeSpace(@"\\nowhere\media"));
    }

    [Fact]
    public void DeliveryCopiesEveryByteAndLeavesThePayloadOnTheScratchVolume()
    {
        var working = Path.Combine(scratch, "working.bin");
        var staged = Path.Combine(root, "staged.bin");
        File.WriteAllBytes(working, new byte[3 * Mb]);

        MediaScratch.ForDirectory(scratch).Deliver(working, staged);

        Assert.Equal(3 * Mb, new FileInfo(staged).Length);
    }

    [Fact]
    public void DeliveryStopsInsideOneLargeCopyWhenCtrlCArrives()
    {
        var working = Path.Combine(scratch, "working.bin");
        var staged = Path.Combine(root, "staged.bin");
        File.WriteAllBytes(working, new byte[4 * Mb]);
        var cancellations = 0;
        using var source = new CancellationTokenSource();
        var previous = CallCancel.Provider;
        try
        {
            // 第二次询问时按下 Ctrl+C: 取消检查必须落在同一个文件的中间, 而不是等它搬完
            CallCancel.Provider = () =>
            {
                if (++cancellations == 2) source.Cancel();
                return source.Token;
            };

            Assert.Throws<OperationCanceledException>(
                () => MediaScratch.ForDirectory(scratch).Deliver(working, staged));
        }
        finally
        {
            CallCancel.Provider = previous;
        }

        Assert.True(new FileInfo(staged).Length < 4 * Mb);
    }

    [Fact]
    public void OnlyStaleStagedNamesAreSweptFromTheScratchVolume()
    {
        var stale = Write(".P01.0123456789abcdef0123456789abcdef.partial.mp4", "半集");
        var fresh = Write(".P02.0123456789abcdef0123456789abcdef.partial.mp4", "正在写");
        var noGuid = Write(".P03.notation.partial.mp4", "不是暂存名");
        var noLeadingDot = Write("P04.0123456789abcdef0123456789abcdef.partial.mp4", "没有前导点");
        var unrelated = Write("notes.partial.txt", "用户自己的文件");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-5));

        Assert.Equal(1, MediaOutput.SweepStaleScratch(scratch));
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(noGuid));
        Assert.True(File.Exists(noLeadingDot));
        Assert.True(File.Exists(unrelated));
    }

    private string Write(string name, string contents)
    {
        var path = Path.Combine(scratch, name);
        File.WriteAllText(path, contents);
        return path;
    }
}
