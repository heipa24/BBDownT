using System.Net;
using Google.Protobuf;
using BBDownT.Core;
using BBDownT.Core.Protobuf;
using BBDownT.Core.Util;

namespace BBDownT.Tests;

public class DanmakuProtoTests : IDisposable
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> originalTransport = HTTPUtil.SendTransport;
    private readonly Func<int, Task> originalRetryDelay = HTTPUtil.SendRetryDelay;

    public DanmakuProtoTests()
    {
        HTTPUtil.SendRetryDelay = _ => Task.CompletedTask;
    }

    public void Dispose()
    {
        HTTPUtil.SendTransport = originalTransport;
        HTTPUtil.SendRetryDelay = originalRetryDelay;
    }

    private static byte[] Segment(params string[] contents)
    {
        var reply = new DmSegMobileReply();
        foreach (var content in contents) reply.Elems.Add(new DanmakuElem { Content = content });
        return reply.ToByteArray();
    }

    private static HttpResponseMessage Response(byte[] body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new ByteArrayContent(body) };

    private static int SegmentIndex(string query)
    {
        const string marker = "segment_index=";
        return int.Parse(query[(query.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..]);
    }

    [Fact]
    public async Task DownloadsOneSegmentPerSixMinutes()
    {
        var requested = new List<int>();
        HTTPUtil.SendTransport = request =>
        {
            var index = SegmentIndex(request.RequestUri!.Query);
            requested.Add(index);
            return Task.FromResult(Response(index == 1 ? Segment("a", "b") : Segment("c")));
        };
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 361, path);

        Assert.Equal(3, count);
        Assert.Equal([1, 2], requested);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(3, DmSegMobileReply.Parser.ParseFrom(File.ReadAllBytes(path)).Elems.Count);
    }

    [Fact]
    public async Task KeepsDownloadingAfterEmptyMiddleSegmentWhenDurationKnown()
    {
        var requested = new List<int>();
        HTTPUtil.SendTransport = request =>
        {
            var index = SegmentIndex(request.RequestUri!.Query);
            requested.Add(index);
            return Task.FromResult(Response(index switch
            {
                1 => Segment("a"),
                2 => Array.Empty<byte>(),
                _ => Segment("b"),
            }));
        };
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 721, path);

        Assert.Equal(2, count);
        Assert.Equal([1, 2, 3], requested);
        Assert.Equal(2, DmSegMobileReply.Parser.ParseFrom(File.ReadAllBytes(path)).Elems.Count);
    }

    [Fact]
    public async Task NotModifiedBeyondActualSegmentsCountsAsEmpty()
    {
        var requested = new List<int>();
        HTTPUtil.SendTransport = request =>
        {
            requested.Add(SegmentIndex(request.RequestUri!.Query));
            return Task.FromResult(Response(Array.Empty<byte>(), HttpStatusCode.NotModified));
        };
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 721, path);

        Assert.Equal(0, count);
        Assert.Equal([1, 2, 3], requested);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task ProbesUntilEmptyWhenDurationUnknown()
    {
        var requested = new List<int>();
        HTTPUtil.SendTransport = request =>
        {
            var index = SegmentIndex(request.RequestUri!.Query);
            requested.Add(index);
            return Task.FromResult(Response(index == 1
                ? Segment("a")
                : Array.Empty<byte>(), index == 1 ? HttpStatusCode.OK : HttpStatusCode.NotModified));
        };
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 0, path);

        Assert.Equal(1, count);
        Assert.Equal([1, 2], requested);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task GarbageSegmentLeavesNoArtifact()
    {
        HTTPUtil.SendTransport = _ => Task.FromResult(Response("not protobuf"u8.ToArray()));
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 1, path);

        Assert.Equal(-1, count);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task EmptySegmentsProduceNoFile()
    {
        HTTPUtil.SendTransport = _ => Task.FromResult(Response(Array.Empty<byte>()));
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        var count = await DanmakuUtil.DownloadProtoAsync("123", 1, path);

        Assert.Equal(0, count);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void IsUsableDanmakuProto_RequiresAtLeastOneElem()
    {
        using var files = new MediaTestDirectory();
        var path = files.FilePath("a.proto");

        Assert.False(DanmakuUtil.IsUsableDanmakuProto(path));

        File.WriteAllBytes(path, []);
        Assert.False(DanmakuUtil.IsUsableDanmakuProto(path));

        File.WriteAllBytes(path, "not protobuf"u8.ToArray());
        Assert.False(DanmakuUtil.IsUsableDanmakuProto(path));

        File.WriteAllBytes(path, Segment("x"));
        Assert.True(DanmakuUtil.IsUsableDanmakuProto(path));
    }
}
