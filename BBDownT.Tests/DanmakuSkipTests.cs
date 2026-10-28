using System.IO.Compression;
using Google.Protobuf;
using BBDownT.Core.Protobuf;

namespace BBDownT.Tests;

// 非 ud 场景下, 本次要写出的每种弹幕格式都已存在且有效时跳过下载; ud 下总是重新下载覆盖
public class DanmakuSkipTests
{
    private static readonly BBDownTDanmakuFormat[] XmlOnly = [BBDownTDanmakuFormat.Xml];
    private static readonly BBDownTDanmakuFormat[] AssOnly = [BBDownTDanmakuFormat.Ass];
    private static readonly BBDownTDanmakuFormat[] ProtoOnly = [BBDownTDanmakuFormat.Proto];
    private static readonly BBDownTDanmakuFormat[] AllFormats = BBDownTDanmakuFormatInfo.DefaultFormats;
    private const string XmlBody = "<i><chatserver>chat.bilibili.com</chatserver></i>";
    private const string AssBody = "[Script Info]\nDialogue: 2,0:00:01.00,0:00:05.00,Style,,0,0,0,,test\n";

    private static void WriteProto(MediaTestDirectory files, string name = "a.proto")
    {
        var reply = new DmSegMobileReply { Elems = { new DanmakuElem { Content = "x" } } };
        File.WriteAllBytes(files.FilePath(name), reply.ToByteArray());
    }

    [Fact]
    public void NothingExists_Downloads()
    {
        using var files = new MediaTestDirectory();

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), files.FilePath("a.mp4"), AllFormats));
    }

    [Fact]
    public void AllFormatsPresent_Skips()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);
        files.Write("a.ass", AssBody);
        WriteProto(files);

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
    }

    [Fact]
    public void OnlyXmlPresent_DoesNotSkip()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
    }

    [Fact]
    public void OnlyAssPresent_DoesNotSkip()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.ass", AssBody);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
    }

    [Fact]
    public void ProtoOnlyFormat_SkipsOnProtoAlone()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        WriteProto(files);

        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, ProtoOnly));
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
        WriteProto(files);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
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
        WriteProto(files);

        Assert.False(Program.ShouldSkipDanmakuDownload(
            new MyOption { RefreshExistingDanmaku = true }, savePath, AllFormats));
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
        WriteProto(files);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, XmlOnly));
        Assert.True(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, ProtoOnly));
    }

    [Fact]
    public void GarbageProtoCountsAsMissing()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);
        files.Write("a.ass", AssBody);
        File.WriteAllBytes(files.FilePath("a.proto"), "not protobuf"u8.ToArray());

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
    }

    [Fact]
    public void EmptyProtoCountsAsMissing()
    {
        using var files = new MediaTestDirectory();
        var savePath = files.FilePath("a.mp4");
        files.Write("a.xml", XmlBody);
        files.Write("a.ass", AssBody);
        File.WriteAllBytes(files.FilePath("a.proto"), []);

        Assert.False(Program.ShouldSkipDanmakuDownload(new MyOption(), savePath, AllFormats));
    }
}
