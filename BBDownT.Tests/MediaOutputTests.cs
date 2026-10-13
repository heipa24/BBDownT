namespace BBDownT.Tests;

public class MediaOutputTests
{
    [Theory]
    [InlineData("result.mp4")]
    [InlineData("音频 sample.m4a")]
    public void SuccessPublishesOnlyAfterWriterCompletes(string name)
    {
        using var files = new MediaTestDirectory();
        var destination = files.FilePath(name);
        string? staged = null;

        Assert.True(MediaOutput.Write(destination, path =>
        {
            staged = path;
            Assert.Equal(files.Root, Path.GetDirectoryName(path));
            Assert.Equal(Path.GetExtension(destination), Path.GetExtension(path));
            File.WriteAllText(path, "completed media");
            Assert.False(File.Exists(destination));
            return 0;
        }));

        Assert.Equal("completed media", File.ReadAllText(destination));
        Assert.False(File.Exists(staged));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NonzeroExitCannotPublishPartialOutputOrOverwriteAnExistingFile(bool existing)
    {
        using var files = new MediaTestDirectory();
        var destination = files.FilePath("result.mp4");
        if (existing) File.WriteAllText(destination, "previous media");
        var unrelated = files.Write("other.partial.mp4", "unrelated");
        string? staged = null;

        Assert.False(MediaOutput.Write(destination, path =>
        {
            staged = path;
            File.WriteAllText(path, "partial media");
            return 1;
        }));

        Assert.False(File.Exists(staged));
        Assert.Equal(existing, File.Exists(destination));
        if (existing) Assert.Equal("previous media", File.ReadAllText(destination));
        Assert.Equal("unrelated", File.ReadAllText(unrelated));
        Assert.Equal(existing, Program.ShouldUseMuxedOutputCache(new(), destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZeroExitRequiresANonemptyOutput(bool createEmpty)
    {
        using var files = new MediaTestDirectory();
        var destination = files.FilePath("result.mp4");

        Assert.False(MediaOutput.Write(destination, path =>
        {
            if (createEmpty) File.WriteAllText(path, "");
            return 0;
        }));

        Assert.Empty(Directory.EnumerateFileSystemEntries(files.Root));
    }

    [Fact]
    public void WriterExceptionPreservesInputAndCleansStagedOutput()
    {
        using var files = new MediaTestDirectory();
        var input = files.Write("downloaded.mp4", "input media");
        var destination = files.FilePath("result.mp4");
        var failure = new IOException("mux interrupted");

        var actual = Assert.Throws<IOException>(() => MediaOutput.Write(destination, path =>
        {
            File.WriteAllText(path, "partial media");
            throw failure;
        }));

        Assert.Same(failure, actual);
        Assert.Equal("input media", File.ReadAllText(input));
        Assert.Equal(new[] { input }, Directory.GetFiles(files.Root));
    }

    [Fact]
    public void CommitFailureKeepsTheExistingDestinationAndRemovesTheStagedFile()
    {
        using var files = new MediaTestDirectory();
        var destination = files.CreateDirectory("result.mp4");

        var error = Record.Exception(() => MediaOutput.Write(destination, path =>
        {
            File.WriteAllText(path, "completed media");
            return 0;
        }));

        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.True(Directory.Exists(destination));
        Assert.Empty(Directory.GetFiles(files.Root));
    }

    [Fact]
    public void ConcurrentWritersDoNotCollideOnStagedNames()
    {
        using var files = new MediaTestDirectory();
        var destinations = Enumerable.Range(1, 8)
            .Select(index => files.FilePath($"result{index}.mp4"))
            .ToArray();

        // --apply-metadata 会并发跑多个 ffmpeg, 每个都往自己的暂存名里写
        Parallel.ForEach(destinations, (destination, _, index) =>
            MediaOutput.Write(destination, staged =>
            {
                File.WriteAllText(staged, $"media {index}");
                return 0;
            }));

        Assert.Empty(Directory.GetFiles(files.Root, "*.partial*"));
        Assert.Equal(destinations, Directory.GetFiles(files.Root).OrderBy(path => path, StringComparer.Ordinal));
        for (var index = 0; index < destinations.Length; index++)
            Assert.Equal($"media {index}", File.ReadAllText(destinations[index]));
    }

    [Fact]
    public void AScratchVolumeReceivesThePayloadWhileTheTargetVolumeOnlySeesARename()
    {
        using var files = new MediaTestDirectory();
        var scratch = files.CreateDirectory("scratch");
        var destination = files.FilePath("result.mp4");
        string? working = null;

        Assert.True(MediaOutput.Write(destination, path =>
        {
            working = path;
            // 整集输出写在另一处, 目标目录里连半截文件都不出现
            Assert.Equal(scratch, Path.GetDirectoryName(path));
            Assert.False(File.Exists(Path.Combine(files.Root, Path.GetFileName(path))));
            File.WriteAllText(path, "completed media");
            return 0;
        }, MediaScratch.ForDirectory(scratch)));

        Assert.Equal("completed media", File.ReadAllText(destination));
        Assert.False(File.Exists(working));
        Assert.Empty(Directory.GetFiles(files.Root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public void AFailedCopyBackLeavesTheExistingFileAlone()
    {
        using var files = new MediaTestDirectory();
        var scratch = files.CreateDirectory("scratch");
        var destination = files.Write("result.mp4", "previous media");
        var failure = new IOException("拷贝中途写满");

        var error = Assert.Throws<IOException>(() => MediaOutput.Write(destination, path =>
        {
            File.WriteAllText(path, "new media");
            return 0;
        }, MediaScratch.ForDirectory(scratch, deliver: (working, staged) =>
        {
            File.WriteAllText(staged, "half a file");
            throw failure;
        })));

        Assert.Same(failure, error);
        Assert.Equal("previous media", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(files.Root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public void AShortCopyBackIsNeverRenamedIntoPlace()
    {
        using var files = new MediaTestDirectory();
        var scratch = files.CreateDirectory("scratch");
        var destination = files.FilePath("result.mp4");

        Assert.False(MediaOutput.Write(destination, path =>
        {
            File.WriteAllText(path, "a complete file");
            return 0;
        }, MediaScratch.ForDirectory(scratch, deliver: (working, staged) => File.WriteAllText(staged, "half"))));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(files.Root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public void ACancelledCopyBackCountsAsNeitherFailureNorPublish()
    {
        using var files = new MediaTestDirectory();
        var scratch = files.CreateDirectory("scratch");
        var destination = files.Write("result.mp4", "previous media");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var previousProvider = BBDownT.Core.Util.CallCancel.Provider;
        try
        {
            BBDownT.Core.Util.CallCancel.Provider = () => cancel.Token;

            Assert.Throws<OperationCanceledException>(() => MediaOutput.Write(destination, path =>
            {
                File.WriteAllText(path, "new media");
                return 0;
            }, MediaScratch.ForDirectory(scratch)));
        }
        finally
        {
            BBDownT.Core.Util.CallCancel.Provider = previousProvider;
        }

        Assert.Equal("previous media", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(files.Root, "*.partial*"));
        Assert.Empty(Directory.GetFiles(scratch));
    }

    [Fact]
    public void OnlyStaleStagedFilesOfThisVideoAreSwept()
    {
        using var files = new MediaTestDirectory();
        var destination = files.Write("result.mp4", "media");
        var stale = files.Write(".result.0123456789abcdef0123456789abcdef.partial.mp4", "半截");
        var otherVideo = files.Write(".other.0123456789abcdef0123456789abcdef.partial.mp4", "别的视频");
        var notAGuid = files.Write(".result.notation.partial.mp4", "同名但不是暂存名");
        var lookalikeExtension = files.Write(".result.0123456789abcdef0123456789abcdef.partial.mkv", "另一种容器");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-5));

        Assert.Equal(1, MediaOutput.SweepStaleStaged(destination));
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(otherVideo));
        Assert.True(File.Exists(notAGuid));
        Assert.True(File.Exists(lookalikeExtension));
    }

    [Fact]
    public void AStagedFileWrittenMomentsAgoBelongsToALiveWriter()
    {
        using var files = new MediaTestDirectory();
        var destination = files.Write("result.mp4", "media");
        var fresh = files.Write(".result.0123456789abcdef0123456789abcdef.partial.mp4", "正在写");

        Assert.Equal(0, MediaOutput.SweepStaleStaged(destination));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void CleanupDoesNotDeleteTheFinalFileWhenInputAndDestinationCoincide()
    {
        using var files = new MediaTestDirectory();
        var destination = files.Write("result.mp4", "completed media");
        var input = files.Write("track.m4a", "raw audio");

        MediaOutput.DeleteInput(destination, Path.Combine(files.Root, ".", "result.mp4"));
        MediaOutput.DeleteInput(input, destination);

        Assert.Equal("completed media", File.ReadAllText(destination));
        Assert.False(File.Exists(input));
    }
}
