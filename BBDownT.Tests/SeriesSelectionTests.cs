using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class SeriesSelectionTests
{
    [Fact]
    public void Parser_All_IsCaseInsensitive()
    {
        var (all, picks) = SeriesSelectionParser.Parse(" all ");

        Assert.True(all);
        Assert.Empty(picks);
    }

    [Fact]
    public void Parser_ReadsPagesAfterEquals()
    {
        var (all, picks) = SeriesSelectionParser.Parse("黎明前奏 日配版=1-3,U探泰拉");

        Assert.False(all);
        Assert.Collection(picks,
            pick =>
            {
                Assert.Equal("黎明前奏 日配版", pick.Name);
                Assert.Equal("1-3", pick.Pages);
            },
            pick =>
            {
                Assert.Equal("U探泰拉", pick.Name);
                Assert.Null(pick.Pages);
            });
    }

    [Theory]
    [InlineData("")]
    [InlineData("A,,B")]
    [InlineData("=1")]
    [InlineData("A=")]
    [InlineData("A,A")]
    public void Parser_RejectsMalformedInput(string value) =>
        Assert.Throws<ArgumentException>(() => SeriesSelectionParser.Parse(value));

    [Fact]
    public async Task Match_PrefersMenuTitle()
    {
        var info = Info();
        var (all, picks) = SeriesSelectionParser.Parse("动画");

        var targets = await SeriesSelection.MatchAsync(info, all, picks, StubDetails);

        var target = Assert.Single(targets);
        Assert.Equal(1733, target.Season.SeasonId);
        Assert.Equal("罗小黑战记", target.Detail.Title);
        Assert.Null(target.Pages);
    }

    [Fact]
    public async Task Match_FullTitleSharedByTwoSeasons_ListsBothCandidates()
    {
        var info = Info();
        var (all, picks) = SeriesSelectionParser.Parse("罗小黑战记");

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => SeriesSelection.MatchAsync(info, all, picks, StubDetails));

        Assert.Contains("命中多季", error.Message);
        Assert.Contains("1733", error.Message);
        Assert.Contains("28198", error.Message);
    }

    [Fact]
    public async Task Match_UnknownName_ListsEveryCandidate()
    {
        var info = Info();
        var (all, picks) = SeriesSelectionParser.Parse("不存在的季");

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => SeriesSelection.MatchAsync(info, all, picks, StubDetails));

        Assert.Contains("没有叫", error.Message);
        Assert.Contains("动画", error.Message);
        Assert.Contains("罗小黑战记 电影", error.Message);
        Assert.Contains("-S ALL", error.Message);
    }

    [Fact]
    public async Task Match_All_KeepsMenuOrder()
    {
        var info = Info();
        var (all, picks) = SeriesSelectionParser.Parse("ALL");

        var targets = await SeriesSelection.MatchAsync(info, all, picks, StubDetails);

        Assert.Collection(targets,
            target => Assert.Equal(1733, target.Season.SeasonId),
            target => Assert.Equal(28198, target.Season.SeasonId));
    }

    [Fact]
    public async Task Match_PerSeasonPages_AreCarried()
    {
        var info = Info();
        var (all, picks) = SeriesSelectionParser.Parse("罗小黑战记 电影=2,动画=1-2");

        var targets = await SeriesSelection.MatchAsync(info, all, picks, StubDetails);

        Assert.Collection(targets,
            target =>
            {
                Assert.Equal(1733, target.Season.SeasonId);
                Assert.Equal("1-2", target.Pages);
            },
            target =>
            {
                Assert.Equal(28198, target.Season.SeasonId);
                Assert.Equal("2", target.Pages);
            });
    }

    [Fact]
    public async Task Match_WithoutSeasons_ExplainsWhy()
    {
        var info = new VInfo
        {
            Title = "普通视频", Desc = "", Pic = "", PubTime = 0,
            IsBangumi = true, PagesInfo = []
        };
        var (all, picks) = SeriesSelectionParser.Parse("ALL");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SeriesSelection.MatchAsync(info, all, picks, StubDetails));

        Assert.Contains("不属于任何系列", error.Message);
    }

    private static Task<PgcSeasonDetail?> StubDetails(long id) => Task.FromResult<PgcSeasonDetail?>(id switch
    {
        1733 => new PgcSeasonDetail(1733, "罗小黑战记", "动画", 1),
        28198 => new PgcSeasonDetail(28198, "罗小黑战记", "罗小黑战记 电影", 2),
        _ => null
    });

    private static VInfo Info() => new()
    {
        Title = "罗小黑战记",
        Desc = "",
        Pic = "",
        PubTime = 0,
        IsBangumi = true,
        SeriesId = 1157,
        SeriesTitle = "罗小黑战记",
        Seasons = [new PgcSeasonRef(1733, "动画", 4), new PgcSeasonRef(28198, "罗小黑战记 电影", 2)],
        PagesInfo = []
    };
}
