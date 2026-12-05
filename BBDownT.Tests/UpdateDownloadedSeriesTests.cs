using System.IO;

namespace BBDownT.Tests;

public class UpdateDownloadedSeriesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bbdownt-ud-series-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (Exception) { }
    }

    [Fact]
    public void ResolveTargets_OnSeriesDirectory_EnumeratesSeasonChildren()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);

        var targets = UpdateDownloaded.ResolveTargets(seriesDir);

        Assert.Equal(seriesDir, targets.ExecDir);
        Assert.Equal(Path.Combine(seriesDir, "动画"), Assert.Single(targets.MetadataDirs));
    }

    [Fact]
    public void ResolveTargets_OnRepositoryRoot_ExpandsSeriesDirectory()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var plainDir = Path.Combine(_root, "孤独摇滚");
        Directory.CreateDirectory(plainDir);
        WriteSeasonMetadata(plainDir, "https://www.bilibili.com/bangumi/play/ss9999", 9999);

        var targets = UpdateDownloaded.ResolveTargets(_root);

        Assert.Equal(_root, targets.ExecDir);
        Assert.Equal(2, targets.MetadataDirs.Count);
        Assert.Contains(Path.Combine(seriesDir, "动画"), targets.MetadataDirs);
        Assert.Contains(plainDir, targets.MetadataDirs);
    }

    [Fact]
    public void ResolveTargets_OnSeasonDirectory_StillUsesItsParent()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var seasonDir = Path.Combine(seriesDir, "动画");

        var targets = UpdateDownloaded.ResolveTargets(seasonDir);

        Assert.Equal(seriesDir, targets.ExecDir);
        Assert.Equal(seasonDir, Assert.Single(targets.MetadataDirs));
    }

    private string CreateSeries(string name, string[] seasonDirs)
    {
        var seriesDir = Path.Combine(_root, name);
        Directory.CreateDirectory(seriesDir);
        File.WriteAllText(Path.Combine(seriesDir, BbdowntMetadataReader.FileName),
            $$"""{"version":2,"kind":"series","seriesId":1157,"seriesTitle":"{{name}}","sourceUrl":"https://www.bilibili.com/bangumi/play/ep32374","seasons":[]}""");
        foreach (var season in seasonDirs)
        {
            var dir = Path.Combine(seriesDir, season);
            Directory.CreateDirectory(dir);
            WriteSeasonMetadata(dir, "https://www.bilibili.com/bangumi/play/ss1733", 1733);
        }
        return seriesDir;
    }

    private static void WriteSeasonMetadata(string dir, string url, long seasonId, int pages = 1)
    {
        var pageJson = string.Join(",", Enumerable.Range(1, pages).Select(i => $$"""{"page":{{i}}}"""));
        File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
            $$"""{"version":2,"url":"{{url}}","seasonId":{{seasonId}},"showSeasonType":4,"pages":[{{pageJson}}]}""");
    }

    [Fact]
    public void PinOutputToMetadataDir_PinsNestedSeasonToItsOwnDirectory()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var seasonDir = Path.Combine(seriesDir, "动画");
        var metadata = BbdowntMetadataReader.TryRead(seasonDir)!;

        var child = UpdateDownloaded.PinOutputToMetadataDir(
            UpdateDownloaded.BuildChild(new MyOption(), metadata, _root), metadata);

        Assert.Equal(seriesDir, child.WorkDir);
        Assert.Equal(Path.Combine(seasonDir, "<videoTitle>"), child.FilePattern);
        Assert.Equal(Path.Combine(seasonDir, "[P<pageNumber>]<pageTitle>"), child.MultiFilePattern);
        Assert.True(child.SkipOutputDirectorySplit);
    }

    [Fact]
    public void PinOutputToMetadataDir_KeepsExplicitCustomTemplates()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var seasonDir = Path.Combine(seriesDir, "动画");
        var metadata = BbdowntMetadataReader.TryRead(seasonDir)!;

        var parent = new MyOption
        {
            FilePattern = "<videoTitle>/<bvid>",
            MultiFilePattern = "<videoTitle>/<bvid>_P<pageNumber>"
        };
        var child = UpdateDownloaded.PinOutputToMetadataDir(
            UpdateDownloaded.BuildChild(parent, metadata, _root), metadata);

        Assert.Equal("<videoTitle>/<bvid>", child.FilePattern);
        Assert.Equal("<videoTitle>/<bvid>_P<pageNumber>", child.MultiFilePattern);
        Assert.Equal(seriesDir, child.WorkDir);
        Assert.True(child.SkipOutputDirectorySplit);
    }

    [Fact]
    public void PinOutputToMetadataDir_PinsOnlyTheUnspecifiedTemplateSide()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var seasonDir = Path.Combine(seriesDir, "动画");
        var metadata = BbdowntMetadataReader.TryRead(seasonDir)!;

        var child = UpdateDownloaded.PinOutputToMetadataDir(
            UpdateDownloaded.BuildChild(new MyOption { FilePattern = "<videoTitle>/<bvid>" }, metadata, _root),
            metadata);

        Assert.Equal("<videoTitle>/<bvid>", child.FilePattern);
        Assert.Equal(Path.Combine(seasonDir, "[P<pageNumber>]<pageTitle>"), child.MultiFilePattern);
    }

    [Fact]
    public async Task RunAsync_NestedSeason_KeepsOutputInsideThatSeason()
    {
        var seriesDir = CreateSeries("罗小黑战记", seasonDirs: ["动画"]);
        var seasonDir = Path.Combine(seriesDir, "动画");
        WriteSeasonMetadata(seasonDir, "https://www.bilibili.com/bangumi/play/ss1733", 1733, pages: 2);
        var runs = new List<MyOption>();

        await UpdateDownloaded.RunAsync(new MyOption(), _root,
            option => { runs.Add(option); return Task.CompletedTask; });

        var child = Assert.Single(runs);
        Assert.Equal(seriesDir, child.WorkDir);
        Assert.Equal(Path.Combine(seasonDir, "[P<pageNumber>]<pageTitle>"), child.MultiFilePattern);
    }
}
