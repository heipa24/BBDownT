using System.IO.Compression;

namespace BBDownT.Tests;

// 非 ud 场景下, 本次要写出的每种弹幕格式都已存在且有效时跳过下载; ud 下总是重新下载覆盖
public class DanmakuSkipTests
{
    private static readonly BBDownTDanmakuFormat[] XmlOnly = [BBDownTDanmakuFormat.Xml];
    private static readonly BBDownTDanmakuFormat[] AssOnly = [BBDownTDanmakuFormat.Ass];
    private static readonly BBDownTDanmakuFormat[] Both = BBDownTDanmakuFormatInfo.DefaultFormats;
    private const string XmlBody = "<i><chatserver>chat.bilibili.com</chatserver></i>";
    private const string AssBody = "[Script Info]\nDialogue: 2,0:00:01.00,0:00:05.00,Style,,0,0,0,,test\n";

    [Fact]
    public void NothingExists_Downloads()
    {
        using var files = new MediaTestDirectory();

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), files.FilePath("a.mp4"), Both));
    }

    [Fact]
    public void BothFormatsPresent_Skips()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);
        files.Write("a.ass", AssBody);

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, Both));
    }

    [Fact]
    public void OnlyXmlPresent_DoesNotSkipWhenAssIsWanted()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, Both));
    }

    [Fact]
    public void OnlyAssPresent_DoesNotSkipWhenXmlIsWanted()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.ass", AssBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, Both));
    }

    [Fact]
    public void XmlOnlyFormat_SkipsOnXmlAlone()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, XmlOnly));
    }

    [Fact]
    public void AssOnlyFormat_SkipsOnAssAlone_AndIgnoresTheXmlItWouldDeleteAnyway()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.ass", AssBody);

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AssOnly));
    }

    [Fact]
    public void EmptyXmlCountsAsMissing()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", "");
        files.Write("a.ass", AssBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, Both));
    }

    [Fact]
    public void GzipXmlCountsAsMissing()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        using (var stream = File.Create(files.FilePath("a.xml")))
        using (var gzip = new GZipStream(stream, CompressionMode.Compress))
        {
            gzip.Write("<i></i>"u8);
        }

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, XmlOnly));
    }

    [Fact]
    public void EmptyAssCountsAsMissing()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.ass", "");

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AssOnly));
    }

    [Fact]
    public void UpdateDownloadedAlwaysDownloads()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);
        files.Write("a.ass", AssBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(
            new MyOption { RefreshExistingDanmaku = true }, savePath, Both));
    }

    [Fact]
    public void EmptyFormatList_Skips()
    {
        using var files = new MediaTestDirectory();

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), files.FilePath("a.mp4"), []));
    }

    [Fact]
    public void FollowsSavePathExtension() // --audio-only 把后缀改写成 .m4a 后仍按同名推导
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.m4a");
        files.Write("a.xml", XmlBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, Both));
        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, XmlOnly));
    }
}
