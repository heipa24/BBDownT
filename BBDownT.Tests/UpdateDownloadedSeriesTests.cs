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

    private static void WriteSeasonMetadata(string dir, string url, long seasonId) =>
        File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
            $$"""{"version":2,"url":"{{url}}","seasonId":{{seasonId}},"showSeasonType":4,"pages":[{"page":1}]}""");
}
