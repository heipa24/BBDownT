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
    public void FindExistingUgcPartitionDirectory_FindsFlatDirBySeriesIdEvenWhenRenamed()
    {
        var work = NewTemp();
        try
        {
            var dir = Path.Combine(work, "改过名的合集");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
                """{"version":2,"kind":"partition","title":"正片","seriesId":9525605,"seriesTitle":"源能邀请赛","sectionId":10672877,"sources":[]}""");

            Assert.Equal(dir, SeriesOutputPlan.FindExistingUgcPartitionDirectory(work, 9525605, "源能邀请赛", 10672877));
            Assert.Null(SeriesOutputPlan.FindExistingUgcPartitionDirectory(work, 1, "别的合集", 2));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void FindChildUgcPartitionDirectory_FindsLegacyZhengPianDir()
    {
        var work = NewTemp();
        try
        {
            var root = Path.Combine(work, "源能邀请赛");
            var legacy = Path.Combine(root, "正片");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, BbdowntMetadataReader.FileName),
                """{"version":2,"kind":"partition","title":"正片","seriesId":9525605,"seriesTitle":"源能邀请赛","sectionId":10672877,"sources":[]}""");

            Assert.Equal(legacy, SeriesOutputPlan.FindChildUgcPartitionDirectory(root, 9525605, 10672877));
            Assert.Null(SeriesOutputPlan.FindChildUgcPartitionDirectory(root, 1, 2));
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

    [Fact]
    public void EnsureSeriesDirectory_CreatesSeriesLayerWhenMissing()
    {
        var work = NewTemp();
        try
        {
            var dir = SeriesOutputPlan.EnsureSeriesDirectory(work, 6231, "明日方舟",
                [Season(46628, "小刻的画图写话 中配版")]);

            Assert.Equal(Path.Combine(work, "明日方舟"), dir);
            Assert.True(Directory.Exists(dir));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void EnsureSeriesDirectory_MovesFlatSeasonInside()
    {
        var work = NewTemp();
        try
        {
            var flat = Path.Combine(work, "小刻的画图写话 中配版");
            WriteSeason(flat, 46628);

            var dir = SeriesOutputPlan.EnsureSeriesDirectory(work, 6231, "明日方舟",
                [Season(46628, "小刻的画图写话 中配版")]);

            Assert.False(Directory.Exists(flat));
            Assert.True(File.Exists(Path.Combine(dir, "小刻的画图写话 中配版", BbdowntMetadataReader.FileName)));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void EnsureSeriesDirectory_LeavesSeasonsOutsideTheSelectionAlone()
    {
        var work = NewTemp();
        try
        {
            var other = Path.Combine(work, "别的季");
            WriteSeason(other, 11111);

            SeriesOutputPlan.EnsureSeriesDirectory(work, 6231, "明日方舟", [Season(46628, "小刻的画图写话 中配版")]);

            Assert.True(Directory.Exists(other));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [Fact]
    public void EnsureSeriesDirectory_ReusesEmptyDirectory()
    {
        var work = NewTemp();
        try
        {
            var existing = Path.Combine(work, "明日方舟");
            Directory.CreateDirectory(existing);

            Assert.Equal(existing, SeriesOutputPlan.EnsureSeriesDirectory(work, 6231, "明日方舟", []));
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    /// <summary>同名目录已经是一个季: 不能把系列 json 写进去覆盖它的来源信息, 换名另建。</summary>
    [Fact]
    public void EnsureSeriesDirectory_RenamesWhenNameBelongsToASeason()
    {
        var work = NewTemp();
        try
        {
            var flat = Path.Combine(work, "明日方舟");
            WriteSeason(flat, 11111);

            var dir = SeriesOutputPlan.EnsureSeriesDirectory(work, 6231, "明日方舟", []);

            Assert.Equal(Path.Combine(work, "明日方舟_series"), dir);
            var metadata = BbdowntMetadataReader.TryRead(flat);
            Assert.NotNull(metadata);
            Assert.Equal(11111, metadata!.SeasonId);
            Assert.Null(metadata.Kind);
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    private static PgcSeasonDetail Season(long id, string title) => new(id, title, title, 0);

    private static void WriteSeason(string dir, long seasonId)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, BbdowntMetadataReader.FileName),
            $$"""{"url":"https://www.bilibili.com/bangumi/play/ss{{seasonId}}","seasonId":{{seasonId}},"pages":[{"page":1}]}""");
    }

    private static string NewTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bbdownt-series-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Page FirstPage() => new(1, "100", "200", "300", "第1集", 0, "", 0);
}
