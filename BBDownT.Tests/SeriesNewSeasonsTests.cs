using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class SeriesNewSeasonsTests
{
    private static PgcSeasonRef Season(long id, string menu = "季") => new(id, menu, 4);

    private static BbdowntSeason Recorded(long id, string? state = "done") => new(id, "季", "标题", "目录", state);

    private static BbdowntMetadata Series(params BbdowntSeason[] seasons) => new(
        "", "", null, null, [], 0, 0, "series", 6231, "明日方舟", null, 0, null, null, 0, 0,
        "https://www.bilibili.com/bangumi/play/ep789546", seasons);

    [Fact]
    public void Discover_ReturnsSeasonsMissingFromMetadata()
    {
        var menu = new[] { Season(1), Season(2), Season(3) };
        var metadata = Series(Recorded(1), Recorded(2));

        var added = SeriesNewSeasons.Discover(metadata, menu);

        var season = Assert.Single(added);
        Assert.Equal(3, season.SeasonId);
    }

    [Fact]
    public void Discover_KeepsMenuOrder()
    {
        var menu = new[] { Season(9), Season(1), Season(5) };
        var metadata = Series(Recorded(1));

        var added = SeriesNewSeasons.Discover(metadata, menu);

        Assert.Equal(new long[] { 9, 5 }, added.Select(season => season.SeasonId));
    }

    [Fact]
    public void Discover_NoNewSeason_ReturnsEmpty()
    {
        var menu = new[] { Season(1), Season(2) };

        Assert.Empty(SeriesNewSeasons.Discover(Series(Recorded(1), Recorded(2)), menu));
    }

    /// <summary>-S 建清单时会把整份菜单写进来, 没选中的季是 skipped 且没有目录: 这类也要补下。</summary>
    [Fact]
    public void Discover_ReturnsRecordedSkippedSeasonWithoutDirectory()
    {
        var menu = new[] { Season(1), Season(2) };
        var metadata = Series(Recorded(1), new BbdowntSeason(2, "季", null, null, "skipped"));

        var added = SeriesNewSeasons.Discover(metadata, menu);

        Assert.Equal(2, Assert.Single(added).SeasonId);
    }

    [Fact]
    public void Discover_IgnoresSkippedSeasonThatAlreadyHasDirectory()
    {
        var menu = new[] { Season(2) };
        var metadata = Series(new BbdowntSeason(2, "季", "标题", "目录", "skipped"));

        Assert.Empty(SeriesNewSeasons.Discover(metadata, menu));
    }

    /// <summary>旧版 -S 写的 json 没有 seasons[]: 整份菜单都会被当成"新季", 必须拒绝。</summary>
    [Fact]
    public void Discover_MetadataWithoutSeasons_ReturnsEmpty()
    {
        var menu = new[] { Season(1), Season(2) };

        Assert.Empty(SeriesNewSeasons.Discover(Series(), menu));
    }

    [Fact]
    public void Discover_SkipsDuplicateAndInvalidMenuEntries()
    {
        var menu = new[] { Season(0), Season(3), Season(3), Season(4) };

        var added = SeriesNewSeasons.Discover(Series(Recorded(1)), menu);

        Assert.Equal(new long[] { 3, 4 }, added.Select(season => season.SeasonId));
    }

    /// <summary>只以 seasonId 比对: 菜单名改过但季已下载, 不能当成新季重下。</summary>
    [Fact]
    public void Discover_MatchesBySeasonIdNotMenuTitle()
    {
        var menu = new[] { Season(1, "改了名的季") };

        Assert.Empty(SeriesNewSeasons.Discover(Series(Recorded(1)), menu));
    }
}
