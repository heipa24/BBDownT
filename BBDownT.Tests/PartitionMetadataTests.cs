using System.Text.Json.Nodes;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class PartitionMetadataTests : IDisposable
{
    private readonly string root;

    public PartitionMetadataTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-partition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static Page NewPage(string aid, int index = 1, string cid = "100", string title = "分P") =>
        new(index, aid, cid, "", title, 60, "1920x1080", 0) { ownerName = "一数" };

    private static PartitionContext Context(long sectionId = 1807308, string title = "函数",
        string sourceUrl = "https://www.bilibili.com/video/BV1NGxxzhEka", int global = 17, int local = 1) =>
        new("", sectionId, title, 1533671, "高中数学大合集",
            sourceUrl, global, local);

    private static void Update(PartitionContext context, Page page, string videoTitle, string? file,
        int pageIndex = 1)
    {
        PartitionMetadata.Update(context, page, videoTitle,
            [new Program.BbdowntPageUpdate(pageIndex, page.title, page.cid, page.dur, page.res, file, null, null, null)],
            new Program.BbdowntMarkers("ALL", null, context), null);
    }

    private JsonObject ReadJson(PartitionContext context) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(context.Directory, "bbdownt.json")))!.AsObject();

    [Fact]
    public void Update_WritesPartitionHeaderAndSource()
    {
        var context = Context() with { Directory = Path.Combine(root, "函数") };
        var page = NewPage("231525106");

        Update(context, page, "高中为何用f(x)表示函数？", "[P17]1 高中为何用f(x)表示函数？.mp4");

        var json = ReadJson(context);
        Assert.Equal("partition", (string?)json["kind"]);
        Assert.Equal("函数", (string?)json["title"]);
        Assert.Equal(1807308, (long?)json["sectionId"]);
        Assert.Equal(1533671, (long?)json["seriesId"]);
        Assert.Equal("https://www.bilibili.com/video/BV1NGxxzhEka", (string?)json["sourceUrl"]);

        var source = json["sources"]!.AsArray().Single()!.AsObject();
        Assert.Equal("BV1o841117AL", (string?)source["bvid"]);
        Assert.Equal(17, (int?)source["globalIndex"]);
        Assert.Equal(1, (int?)source["localIndex"]);
        Assert.Equal("ALL", (string?)source["selectPage"]);
        Assert.Equal(60, (int?)source["pages"]![0]!["dur"]);
    }

    [Fact]
    public void Update_MergesSourcesByBvid()
    {
        var context = Context() with { Directory = Path.Combine(root, "函数") };
        Update(context with { GlobalIndex = 17, LocalIndex = 1 }, NewPage("231525106"), "a", "[P17]1 a.mp4");
        Update(context with { GlobalIndex = 18, LocalIndex = 2 }, NewPage("704674705"), "b", "[P18]2 b.mp4");

        var sources = ReadJson(context)["sources"]!.AsArray();
        Assert.Equal(2, sources.Count);
        Assert.Equal("BV1o841117AL", (string?)sources[0]!["bvid"]);
        Assert.Equal("BV16Q4y1W7ZK", (string?)sources[1]!["bvid"]);
    }

    [Fact]
    public void Update_MergesPagesOfSameSource()
    {
        var context = Context() with { Directory = Path.Combine(root, "多P") };
        var page = NewPage("231525106");

        Update(context, page, "多P视频", "[P17]1 多P视频_P1_x.mp4", pageIndex: 1);
        Update(context, page, "多P视频", "[P17]1 多P视频_P2_y.mp4", pageIndex: 2);

        var source = ReadJson(context)["sources"]!.AsArray().Single()!.AsObject();
        var pages = source["pages"]!.AsArray();
        Assert.Equal(2, pages.Count);
        Assert.Equal("[P17]1 多P视频_P1_x.mp4", (string?)pages[0]!["file"]);
        Assert.Equal("[P17]1 多P视频_P2_y.mp4", (string?)pages[1]!["file"]);
    }

    [Fact]
    public void Update_KeepsUnknownKeys()
    {
        var dir = Path.Combine(root, "函数");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "bbdownt.json"), """
            {
              "version": 2,
              "customTop": "keep",
              "sources": [
                { "bvid": "BV1o841117AL", "note": "keep-source" }
              ]
            }
            """);
        var context = Context() with { Directory = dir };

        Update(context, NewPage("231525106"), "a", "[P17]1 a.mp4");

        var json = ReadJson(context);
        Assert.Equal("keep", (string?)json["customTop"]);
        var source = json["sources"]!.AsArray().Single()!.AsObject();
        Assert.Equal("keep-source", (string?)source["note"]);
    }

    [Fact]
    public void Update_EmptySourceUrl_KeepsRecordedOne()
    {
        var context = Context() with { Directory = Path.Combine(root, "函数") };
        Update(context, NewPage("231525106"), "a", "[P17]1 a.mp4");

        Update(context with { SourceUrl = "" }, NewPage("231525106"), "a", "[P17]1 a.mp4");

        Assert.Equal("https://www.bilibili.com/video/BV1NGxxzhEka", (string?)ReadJson(context)["sourceUrl"]);
    }
}
