using System.Text.Json.Nodes;
using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class UpdateDownloadedUgcTests : IDisposable
{
    private readonly string root;

    public UpdateDownloadedUgcTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-ud-ugc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private string CreateSeries(string sourceTitle, params (long sectionId, string title)[] sections)
    {
        var dir = Path.Combine(root, sourceTitle);
        Directory.CreateDirectory(dir);
        var seasons = new JsonArray();
        foreach (var (sectionId, title) in sections)
        {
            seasons.Add(new JsonObject
            {
                ["seasonId"] = sectionId,
                ["state"] = "done",
                ["menuTitle"] = title,
                ["dir"] = title
            });
        }
        var json = new JsonObject
        {
            ["version"] = 2,
            ["kind"] = "series",
            ["source"] = "ugc",
            ["seriesId"] = 1533671,
            ["seriesTitle"] = sourceTitle,
            ["sourceUrl"] = "https://www.bilibili.com/video/BV1NGxxzhEka",
            ["seasons"] = seasons
        };
        File.WriteAllText(Path.Combine(dir, "bbdownt.json"), json.ToJsonString());
        return dir;
    }

    private string CreatePartition(string parent, string name,
        params (string bvid, string title, int global, int local, string file)[] sources)
        => CreatePartition(parent, name, danmakuFormats: null, sources);

    private string CreatePartition(string parent, string name, string? danmakuFormats,
        params (string bvid, string title, int global, int local, string file)[] sources)
    {
        var dir = Path.Combine(parent, name);
        Directory.CreateDirectory(dir);
        var array = new JsonArray();
        foreach (var source in sources)
        {
            array.Add(new JsonObject
            {
                ["bvid"] = source.bvid,
                ["url"] = $"https://www.bilibili.com/video/{source.bvid}/",
                ["title"] = source.title,
                ["globalIndex"] = source.global,
                ["localIndex"] = source.local,
                ["selectPage"] = "ALL",
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["page"] = 1,
                    ["file"] = source.file,
                    ["title"] = source.title
                })
            });
        }
        var json = new JsonObject
        {
            ["version"] = 2,
            ["kind"] = "partition",
            ["title"] = name,
            ["sectionId"] = 1807308,
            ["seriesId"] = 1533671,
            ["seriesTitle"] = "高中数学大合集",
            ["sources"] = array
        };
        if (danmakuFormats is not null) json["danmakuFormats"] = danmakuFormats;
        File.WriteAllText(Path.Combine(dir, "bbdownt.json"), json.ToJsonString());
        return dir;
    }

    [Fact]
    public void ResolveTargets_PartitionDirectory_ReturnsItself()
    {
        var dir = CreatePartition(root, "函数", ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"));

        var targets = UpdateDownloaded.ResolveTargets(dir);

        Assert.Equal(dir, targets.ExecDir);
        Assert.Equal(new[] { dir }, targets.MetadataDirs);
    }

    [Fact]
    public void Scan_Partition_ExpandsEverySource()
    {
        var dir = CreatePartition(root, "函数",
            ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"),
            ("BV16Q4y1W7ZK", "b", 18, 2, "[P18]2 b.mp4"));
        var targets = UpdateDownloaded.ResolveTargets(dir);

        var found = UpdateDownloaded.Scan(targets, new MyOption());

        Assert.Equal(2, found.Count);
        Assert.Equal("https://www.bilibili.com/video/BV1o841117AL/", found[0].Url);
        Assert.Equal("https://www.bilibili.com/video/BV16Q4y1W7ZK/", found[1].Url);
        Assert.All(found, m => Assert.Equal("partition", m.Kind));
        Assert.Equal(new[] { 17, 18 }, found.Select(m => m.GlobalIndex));
        Assert.Equal(new[] { 1, 2 }, found.Select(m => m.LocalIndex));
        Assert.All(found, m => Assert.Equal("ALL", m.SelectPage));
    }

    [Fact]
    public void Scan_SeriesRoot_FindsPartitionChildren()
    {
        var series = CreateSeries("高中数学大合集", (1807308, "函数"), (1884804, "衔接"));
        CreatePartition(series, "函数", ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"));
        CreatePartition(series, "衔接", ("BV1xx", "b", 1, 1, "[P1]1 b.mp4"));

        var targets = UpdateDownloaded.ResolveTargets(series);
        var found = UpdateDownloaded.Scan(targets, new MyOption());

        Assert.Equal(2, found.Count);
        Assert.All(found, m => Assert.Equal("partition", m.Kind));
    }

    [Fact]
    public void BuildChild_Partition_RebuildsPrefixAndJsonDir()
    {
        var dir = CreatePartition(root, "函数", ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"));
        var metadata = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(dir), new MyOption()).Single();

        var child = UpdateDownloaded.BuildChild(new MyOption(), metadata, dir);

        Assert.Equal(dir, child.WorkDir);
        Assert.Equal(dir, child.BbdowntJsonDir);
        Assert.Equal("[P17]1 <videoTitle>", child.FilePattern);
        Assert.Equal("[P17]1 <videoTitle>_P<pageNumber>_<pageTitle>", child.MultiFilePattern);
        Assert.Equal("ALL", child.SelectPage);
        Assert.True(child.SelectPageSpecified);
        Assert.Equal("[P17]1 a.mp4", child.UpdateRecordedFiles![1]);
        Assert.NotNull(child.Partition);
        Assert.Equal("函数", child.Partition!.SectionTitle);
        Assert.Equal(1807308, child.Partition.SectionId);
        Assert.Equal(17, child.Partition.GlobalIndex);
        Assert.Equal(1, child.Partition.LocalIndex);
        Assert.Equal("", child.Partition.SourceUrl);
    }

    [Fact]
    public void BuildChild_Partition_ReplaysRecordedDanmakuAndSkipsSplit()
    {
        var dir = CreatePartition(root, "函数", "xml/ass", ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"));
        var metadata = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(dir), new MyOption()).Single();

        var child = UpdateDownloaded.BuildChild(new MyOption(), metadata, dir);

        Assert.True(child.DownloadDanmaku, "分区 json 记载了弹幕产物, 常规 ud 也要重放 -dd, 否则补的新集没有弹幕");
        Assert.True(child.RefreshExistingDanmaku, "ud 的语义就是刷新弹幕: 已存在的弹幕文件也要覆盖");
        Assert.True(child.SkipOutputDirectorySplit, "产物钉在分区目录本身, 同名分流不应改道");
    }

    [Fact]
    public void BuildChild_Partition_DanmakuOnly_ForcesRefresh()
    {
        var dir = CreatePartition(root, "函数", ("BV1o841117AL", "a", 17, 1, "[P17]1 a.mp4"));
        var metadata = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(dir), new MyOption()).Single();

        var child = UpdateDownloaded.BuildChild(new MyOption { DanmakuOnly = true }, metadata, dir);

        Assert.True(child.DownloadDanmaku);
        Assert.True(child.RefreshExistingDanmaku, "--danmaku-only 下分区目录已有的弹幕文件也要重新下载而不是跳过");
        Assert.True(child.SkipOutputDirectorySplit);
    }
}
