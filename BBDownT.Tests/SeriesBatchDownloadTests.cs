using System.IO;
using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class SeriesBatchDownloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbdownt-series-batch-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    [Fact]
    public void BuildChild_UsesSeasonUrlAndPerSeasonPages()
    {
        var parent = new MyOption
        {
            Url = "https://www.bilibili.com/bangumi/play/ep789546",
            MultiFilePattern = "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>",
            SelectSeries = "ALL",
            SelectSeriesSpecified = true
        };
        var target = new SeriesTarget(
            new PgcSeasonRef(46628, "小刻的画图写话 中配版", 4),
            new PgcSeasonDetail(46628, "小刻的画图写话 中配版", "小刻的画图写话 中配版", 21128787),
            "1-2");

        var child = SeriesBatchDownload.BuildChild(parent, target, @"C:\work", "明日方舟");

        Assert.Equal("ss46628", child.Url);
        Assert.Equal("1-2", child.SelectPage);
        Assert.True(child.SelectPageSpecified);
        Assert.Null(child.SelectSeries);
        Assert.False(child.SelectSeriesSpecified);
        Assert.Equal("明日方舟/小刻的画图写话 中配版/[P<pageNumber>]<pageTitle>", child.MultiFilePattern);
        Assert.Equal(@"C:\work", child.WorkDir);
    }

    [Fact]
    public void BuildChild_CarriesTrackSelectionsAndInteractive()
    {
        var parent = new MyOption
        {
            Url = "https://www.bilibili.com/bangumi/play/ep789546",
            SelectSeries = "ALL",
            SelectSeriesSpecified = true,
            Interactive = true
        };
        parent.SelectVideoByPage[1] = 3;
        parent.SelectAudioByPage[1] = 2;
        parent.SelectSubtitleByPage[1] = new HashSet<string>(StringComparer.Ordinal) { "zh-Hans" };
        var target = new SeriesTarget(
            new PgcSeasonRef(46628, "小刻的画图写话 中配版", 4),
            new PgcSeasonDetail(46628, "小刻的画图写话 中配版", "小刻的画图写话 中配版", 21128787),
            "1");

        var child = SeriesBatchDownload.BuildChild(parent, target, @"C:\work", "明日方舟");

        Assert.True(child.Interactive);
        Assert.Equal(3, child.SelectVideoByPage[1]);
        Assert.Equal(2, child.SelectAudioByPage[1]);
        Assert.Contains("zh-Hans", child.SelectSubtitleByPage[1]);
    }

    [Fact]
    public void ValidateOptions_RejectsSelectPageWithSelectSeries()
    {
        Assert.Null(SeriesBatchDownload.ValidateOptions(new MyOption
        {
            SelectSeries = "ALL",
            SelectSeriesSpecified = true
        }));
        Assert.Null(SeriesBatchDownload.ValidateOptions(new MyOption
        {
            SelectPage = "1",
            SelectPageSpecified = true
        }));

        var error = SeriesBatchDownload.ValidateOptions(new MyOption
        {
            SelectSeries = "ALL",
            SelectSeriesSpecified = true,
            SelectPage = "1",
            SelectPageSpecified = true
        });

        Assert.NotNull(error);
        Assert.Contains("-p", error);
    }

    [Fact]
    public void DescribePages_FallsBackToGlobalPageThenAll()
    {
        Assert.Equal("1-2", SeriesBatchDownload.DescribePages("1-2", new MyOption()));

        var withGlobal = new MyOption { SelectPage = "3", SelectPageSpecified = true };
        Assert.Equal("3", SeriesBatchDownload.DescribePages(null, withGlobal));

        Assert.Equal("ALL", SeriesBatchDownload.DescribePages(null, new MyOption()));
    }

    /// <summary>只有 -F 与 -M 都用默认值时才由程序准备系列目录; 显式模板交给用户。</summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", "", true)]
    [InlineData("<videoTitle>", null, false)]
    [InlineData(null, "<seasonTitle>/[P<pageNumber>]<pageTitle>", false)]
    [InlineData("<seriesTitle>/<seasonTitle>/x", null, false)]
    public void ShouldPrepareSeriesDirectory_OnlyForDefaultTemplates(string? filePattern, string? multiFilePattern,
        bool expected)
    {
        var option = new MyOption
        {
            FilePattern = filePattern ?? "",
            MultiFilePattern = multiFilePattern ?? ""
        };

        Assert.Equal(expected, SeriesBatchDownload.ShouldPrepareSeriesDirectory(option));
    }

    [Fact]
    public void FindSeasonDirectory_UsesSeasonIdFromSeasonMetadata()
    {
        var seriesDir = Path.Combine(_dir, "罗小黑战记");
        Directory.CreateDirectory(Path.Combine(seriesDir, "罗小黑战记1"));
        File.WriteAllText(Path.Combine(seriesDir, "罗小黑战记1", BbdowntMetadataReader.FileName),
            """{"url":"https://www.bilibili.com/bangumi/play/ss28198","seasonId":28198,"pages":[{"page":1}]}""");

        var found = SeriesBatchDownload.FindSeasonDirectory(seriesDir, 28198);

        Assert.Equal("罗小黑战记1", found);
        Assert.Null(SeriesBatchDownload.FindSeasonDirectory(seriesDir, 1733));
    }
}
