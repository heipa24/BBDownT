using System.IO;
using BBDownT.Core.Entity;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class SeriesOutputPlanTests
{
    [Fact]
    public void ApplyTemplateVariables_ReplacesBothLayers()
    {
        var format = SeriesOutputPlan.ApplyTemplateVariables(
            "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>", "罗小黑战记", "罗小黑战记 电影");

        Assert.Equal("罗小黑战记/罗小黑战记 电影/[P<pageNumber>]<pageTitle>", format);
    }

    [Fact]
    public void ApplyTemplateVariables_SanitizesPathSeparators()
    {
        var format = SeriesOutputPlan.ApplyTemplateVariables("<seriesTitle>/<seasonTitle>", "A/B", "C:D");

        Assert.Equal("A_B/C_D", format);
    }

    [Fact]
    public void UsesSeriesTitle_DetectsVariable()
    {
        Assert.True(SeriesOutputPlan.UsesSeriesTitle("<seriesTitle>/<seasonTitle>"));
        Assert.False(SeriesOutputPlan.UsesSeriesTitle("<seasonTitle>/[P<pageNumber>]<pageTitle>"));
    }

    [Fact]
    public void LocateSeriesDirectory_FindsTheSeriesSegment()
    {
        var format = SeriesOutputPlan.ApplyTemplateVariables(
            "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>", "明日方舟", "小刻的画图写话");
        var sample = SeriesOutputPlan.SampleSavePath(format, "小刻的画图写话", FirstPage(), 12, "WEB", 0);

        var dir = SeriesOutputPlan.LocateSeriesDirectory(sample, "明日方舟");

        Assert.NotNull(dir);
        Assert.Equal("明日方舟", Path.GetFileName(dir));
        Assert.EndsWith(Path.Combine("明日方舟", "小刻的画图写话"),
            Path.GetDirectoryName(Path.GetFullPath(sample)));
    }

    [Fact]
    public void LocateSeriesDirectory_ReturnsNullWhenVariableIsMissing()
    {
        var sample = SeriesOutputPlan.SampleSavePath("<seasonTitle>/<pageTitle>", "小刻", FirstPage(), 1, "WEB", 0);

        Assert.Null(SeriesOutputPlan.LocateSeriesDirectory(sample, "明日方舟"));
    }

    [Fact]
    public void FindExistingSeriesDirectory_FindsBySeriesIdEvenWhenRenamed()
    {
        var work = NewTemp();
        try
        {
            var dir = Path.Combine(work, "改过名的系列");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
                """{"version":2,"kind":"series","seriesId":6231,"seriesTitle":"明日方舟","seasons":[]}""");

            Assert.Equal(dir, SeriesOutputPlan.FindExistingSeriesDirectory(work, 6231, "明日方舟"));
            Assert.Null(SeriesOutputPlan.FindExistingSeriesDirectory(work, 1157, "罗小黑战记"));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void FindExistingSeriesDirectory_FallsBackToNameOnlyWhenItIsAContainer()
    {
        var work = NewTemp();
        try
        {
            var dir = Path.Combine(work, "明日方舟");
            var season = Path.Combine(dir, "黎明前奏 日配版");
            Directory.CreateDirectory(season);
            File.WriteAllText(Path.Combine(season, BbdowntMetadataReader.FileName),
                """{"url":"https://www.bilibili.com/bangumi/play/ss43057","seasonId":43057,"pages":[{"page":1}]}""");

            Assert.Equal(dir, SeriesOutputPlan.FindExistingSeriesDirectory(work, 6231, "明日方舟"));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void FindExistingSeriesDirectory_DoesNotTakeOverFlatSeasonDirectory()
    {
        var work = NewTemp();
        try
        {
            var dir = Path.Combine(work, "明日方舟");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
                """{"url":"https://www.bilibili.com/bangumi/play/ss46628","seasonId":46628,"pages":[{"page":1}]}""");

            Assert.Null(SeriesOutputPlan.FindExistingSeriesDirectory(work, 6231, "明日方舟"));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void WithTemplatePrefix_PrefixesRelativeTemplatesAndLeavesOriginals()
    {
        var option = new MyOption
        {
            FilePattern = "<videoTitle>",
            MultiFilePattern = "<seasonTitle>/[P<pageNumber>]<pageTitle>"
        };

        var prefixed = option.WithTemplatePrefix("明日方舟");

        Assert.Equal("明日方舟/<videoTitle>", prefixed.FilePattern);
        Assert.Equal("明日方舟/<seasonTitle>/[P<pageNumber>]<pageTitle>", prefixed.MultiFilePattern);
        Assert.Equal("<videoTitle>", option.FilePattern);
        Assert.Equal("<seasonTitle>/[P<pageNumber>]<pageTitle>", option.MultiFilePattern);
    }

    [Fact]
    public void WithTemplatePrefix_SkipsTemplatesThatAlreadyHaveASeriesLayer()
    {
        var option = new MyOption { MultiFilePattern = "<seriesTitle>/<seasonTitle>/x" };

        Assert.Equal("<seriesTitle>/<seasonTitle>/x", option.WithTemplatePrefix("明日方舟").MultiFilePattern);
    }

    [Fact]
    public void WithTemplatePrefix_FillsDefaultTemplatesWhenUnset()
    {
        var prefixed = new MyOption().WithTemplatePrefix("明日方舟");

        Assert.StartsWith("明日方舟/", prefixed.FilePattern);
        Assert.StartsWith("明日方舟/", prefixed.MultiFilePattern);
        Assert.Contains("<pageNumber>", prefixed.MultiFilePattern);
    }

    private static string NewTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bbdownt-series-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Page FirstPage() => new(1, "100", "200", "300", "第1集", 0, "", 0);
}
