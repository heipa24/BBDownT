using System.Text;

namespace BBDownT.Tests;

public class BangumiDisplayNameFileTests : IDisposable
{
    private const string Title = "罗小黑战记";

    public BangumiDisplayNameFileTests() => BangumiOutputDirectoryResolver.ClearCache();

    public void Dispose() => BangumiOutputDirectoryResolver.ClearCache();

    [Theory]
    [InlineData("罗小黑战记_1733", 1733L)]
    [InlineData("罗小黑战记_28198", 28198L)]
    public void RecognizesTheSeasonSuffix(string directoryName, long expected)
    {
        Assert.True(BangumiDisplayNameFile.TryParseSuffixedName(directoryName, Title, out var seasonId));
        Assert.Equal(expected, seasonId);
    }

    [Theory]
    [InlineData("罗小黑战记")]
    [InlineData("罗小黑战记1")]
    [InlineData("罗小黑战记_")]
    [InlineData("罗小黑战记_abc")]
    [InlineData("罗小黑战记_1733_extra")]
    [InlineData("别的番_1733")]
    public void RejectsNamesThatDoNotCarryTheSeasonSuffix(string directoryName)
    {
        Assert.False(BangumiDisplayNameFile.TryParseSuffixedName(directoryName, Title, out _));
    }

    [Fact]
    public void WritesTheLocalizedNameAndTipWithHiddenReadOnlyAttributes()
    {
        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory(Title + "_1733");
        var writer = new RecordingWriter();

        var ok = BangumiDisplayNameFile.Ensure(dir, Title, "https://www.bilibili.com/bangumi/play/ss1733", writer);

        Assert.True(ok);
        var ini = Path.Combine(dir, BangumiDisplayNameFile.FileName);
        var content = Assert.Contains(ini, writer.Written);
        Assert.Contains("LocalizedResourceName=罗小黑战记", content);
        Assert.Contains("InfoTip=", content);
        Assert.Contains("ss1733", content);
        Assert.Contains("另一部同名作品占用", content);
        Assert.Contains("并入", content);
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System, writer.Attributes[ini]);
        Assert.True(writer.Attributes[dir].HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void DoesNothingForADirectoryWithoutTheSeasonSuffix()
    {
        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory(Title);
        var writer = new RecordingWriter();

        Assert.False(BangumiDisplayNameFile.Ensure(dir, Title, "ss1733", writer));
        Assert.Empty(writer.Written);
        Assert.Empty(writer.Attributes);
    }

    [Fact]
    public void KeepsAnExistingDesktopIniUntouched()
    {
        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory(Title + "_1733");
        var ini = Path.Combine(dir, BangumiDisplayNameFile.FileName);
        var writer = new RecordingWriter();
        writer.Existing.Add(ini);

        Assert.True(BangumiDisplayNameFile.Ensure(dir, Title, "ss1733", writer));
        Assert.Empty(writer.Written);
    }

    [Fact]
    public void SkipsWritingWhenDesktopIniIsNotSupported()
    {
        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory(Title + "_1733");
        var writer = new RecordingWriter { IsSupported = false };

        Assert.False(BangumiDisplayNameFile.Ensure(dir, Title, "ss1733", writer));
        Assert.Empty(writer.Written);
    }

    [Fact]
    public void KeepsTheTipOnASingleLineAndCapsTheSource()
    {
        var source = "https://www.bilibili.com/bangumi/play/ss1733?from=search&spm_id_from=" + new string('x', 200);
        var content = BangumiDisplayNameFile.BuildContent(Title, Title + "_1733", 1733, source);

        var tipLine = content.Split("\r\n").Single(line => line.StartsWith("InfoTip=", StringComparison.Ordinal));
        Assert.DoesNotContain('\n', tipLine);
        Assert.True(tipLine.Length < 400);
        Assert.Contains("…", tipLine);
    }

    [Fact]
    public void RealWriterStoresUtf16LeAndMarksTheDirectoryReadOnly()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory(Title + "_1733");
        var ini = Path.Combine(dir, BangumiDisplayNameFile.FileName);
        try
        {
            Assert.True(BangumiDisplayNameFile.Ensure(dir, Title, "https://www.bilibili.com/bangumi/play/ss1733"));

            var bytes = File.ReadAllBytes(ini);
            Assert.Equal(0xFF, bytes[0]);
            Assert.Equal(0xFE, bytes[1]);

            var text = File.ReadAllText(ini, Encoding.Unicode);
            Assert.Contains("LocalizedResourceName=罗小黑战记", text);

            var attributes = File.GetAttributes(ini);
            Assert.True(attributes.HasFlag(FileAttributes.ReadOnly));
            Assert.True(attributes.HasFlag(FileAttributes.Hidden));
            Assert.True(attributes.HasFlag(FileAttributes.System));
            Assert.True(File.GetAttributes(dir).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            // MediaTestDirectory 用 File.Delete 清理且目录按非递归删除, 只读文件与残留的 ini 都会挡住
            if (File.Exists(ini))
            {
                File.SetAttributes(ini, FileAttributes.Normal);
                File.Delete(ini);
            }
            if (Directory.Exists(dir)) new DirectoryInfo(dir).Attributes = FileAttributes.Directory;
        }
    }

    private sealed class RecordingWriter : IDesktopIniWriter
    {
        public bool IsSupported { get; set; } = true;

        internal Dictionary<string, string> Written { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, FileAttributes> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> Existing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool FileExists(string path) => Existing.Contains(path) || Written.ContainsKey(path);

        public void WriteAllText(string path, string content) => Written[path] = content;

        public void SetAttributes(string path, FileAttributes attributes) => Attributes[path] = attributes;

        public FileAttributes GetAttributes(string path) =>
            Attributes.TryGetValue(path, out var attributes) ? attributes : FileAttributes.Directory;
    }
}
