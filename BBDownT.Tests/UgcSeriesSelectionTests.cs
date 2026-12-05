using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class UgcSeriesSelectionTests
{
    private static UgcEpisodeRef Episode(string bvid, string title, int pages = 1) =>
        new(bvid, 0, title, pages);

    private static UgcSectionRef Section(long id, string title, params UgcEpisodeRef[] episodes) =>
        new(id, title, episodes);

    private static VInfo Info(params UgcSectionRef[] sections) => new()
    {
        Title = "测试视频",
        Desc = "",
        Pic = "",
        PubTime = 0,
        PagesInfo = [],
        UgcSeasonId = 1533671,
        UgcSeasonTitle = "高中数学大合集",
        UgcSections = sections,
    };

    private static VInfo Sample() => Info(
        Section(10, "函数", Episode("BV1", "a"), Episode("BV2", "b"), Episode("BV3", "c")),
        Section(20, "导数", Episode("BV4", "d"), Episode("BV5", "e")),
        Section(30, "数列", Episode("BV6", "f")));

    [Fact]
    public void Match_All_KeepsOrderAndGlobalIndex()
    {
        var targets = UgcSeriesSelection.Match(Sample(), true, []);

        Assert.Equal(new[] { "函数", "导数", "数列" }, targets.Select(t => t.Section.Title));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, targets.SelectMany(t => t.Videos).Select(v => v.GlobalIndex));
        Assert.Equal(new[] { 1, 2, 3, 1, 2, 1 }, targets.SelectMany(t => t.Videos).Select(v => v.LocalIndex));
    }

    [Fact]
    public void Match_PicksSectionAndLocalRange()
    {
        var (all, picks) = SeriesSelectionParser.Parse("导数=2");
        var targets = UgcSeriesSelection.Match(Sample(), all, picks);

        var section = Assert.Single(targets);
        Assert.Equal("导数", section.Section.Title);
        var video = Assert.Single(section.Videos);
        Assert.Equal("BV5", video.Episode.Bvid);
        Assert.Equal(5, video.GlobalIndex);
        Assert.Equal(2, video.LocalIndex);
    }

    [Fact]
    public void Match_SectionName_IsCaseInsensitiveAndTrimmed()
    {
        var (all, picks) = SeriesSelectionParser.Parse("  函数  ");
        var targets = UgcSeriesSelection.Match(Sample(), all, picks);

        Assert.Equal("函数", Assert.Single(targets).Section.Title);
        Assert.Equal(3, targets[0].Videos.Count);
    }

    [Fact]
    public void Match_UnknownSection_ListsCandidates()
    {
        var (all, picks) = SeriesSelectionParser.Parse("概率");

        var error = Assert.Throws<ArgumentException>(() => UgcSeriesSelection.Match(Sample(), all, picks));
        Assert.Contains("函数", error.Message);
        Assert.Contains("导数", error.Message);
        Assert.Contains("-S ALL", error.Message);
    }

    [Fact]
    public void Match_DuplicateSection_Throws()
    {
        // 解析器本身会拦掉同名项, 这里直接构造 picks 验证匹配层的兜底
        SeriesPick[] picks = [new("函数", null), new("函数", null)];

        var error = Assert.Throws<ArgumentException>(() => UgcSeriesSelection.Match(Sample(), false, picks));
        Assert.Contains("重复指定", error.Message);
    }

    [Fact]
    public void Match_DuplicateDirectoryNames_GetSectionIdSuffix()
    {
        // 分区标题在同一个合集里通常唯一, 但清理后可能撞名(全角/半角、结尾点等)
        var info = Info(
            Section(10, "函数", Episode("BV1", "a")),
            Section(20, "函数.", Episode("BV2", "b")));

        var targets = UgcSeriesSelection.Match(info, true, []);

        Assert.Equal(new[] { "函数", "函数_20" }, targets.Select(t => t.DirectoryName));
    }

    [Fact]
    public void Match_NoSections_Throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() => UgcSeriesSelection.Match(Info(), true, []));
        Assert.Contains("不属于任何 UGC 合集", error.Message);
    }

    [Fact]
    public void Match_SingleUntitledSection_IsFlat()
    {
        var info = Info(Section(10, "", Episode("BV1", "a"), Episode("BV2", "b")));

        var target = Assert.Single(UgcSeriesSelection.Match(info, true, []));

        Assert.Equal("", target.DirectoryName);
        Assert.Equal("正片", target.Section.Title);
        Assert.Equal(new[] { 1, 2 }, target.Videos.Select(v => v.GlobalIndex));
        Assert.Equal(new[] { 1, 2 }, target.Videos.Select(v => v.LocalIndex));
    }

    [Fact]
    public void Match_SingleDefaultSection_IsFlat()
    {
        var info = Info(Section(10, "正片", Episode("BV1", "a"), Episode("BV2", "b")));

        var target = Assert.Single(UgcSeriesSelection.Match(info, true, []));

        Assert.Equal("", target.DirectoryName);
        Assert.Equal("正片", target.Section.Title);
        Assert.Equal(2, target.Videos.Count);
    }

    [Fact]
    public void Match_FlatCollection_SelectsByNumber()
    {
        var info = Info(Section(10, "正片",
            Episode("BV1", "a"), Episode("BV2", "b"), Episode("BV3", "c"), Episode("BV4", "d")));

        var (all, picks) = SeriesSelectionParser.Parse("1-3");
        var target = Assert.Single(UgcSeriesSelection.Match(info, all, picks));

        Assert.Equal(new[] { "BV1", "BV2", "BV3" }, target.Videos.Select(v => v.Episode.Bvid));
        Assert.Equal(new[] { 1, 2, 3 }, target.Videos.Select(v => v.GlobalIndex));
    }

    [Fact]
    public void Match_FlatCollection_SelectsByLast()
    {
        var info = Info(Section(10, "正片", Episode("BV1", "a"), Episode("BV2", "b")));

        var (all, picks) = SeriesSelectionParser.Parse("LAST");
        var target = Assert.Single(UgcSeriesSelection.Match(info, all, picks));

        Assert.Equal("BV2", Assert.Single(target.Videos).Episode.Bvid);
    }

    [Fact]
    public void Match_FlatCollection_SelectsByZhengPian()
    {
        var info = Info(Section(10, "正片", Episode("BV1", "a"), Episode("BV2", "b"), Episode("BV3", "c")));

        var (all, picks) = SeriesSelectionParser.Parse("正片=2-3");
        var target = Assert.Single(UgcSeriesSelection.Match(info, all, picks));

        Assert.Equal(new[] { "BV2", "BV3" }, target.Videos.Select(v => v.Episode.Bvid));
    }

    [Fact]
    public void Match_FlatCollection_CollectionTitleIsNotAName()
    {
        var info = Info(Section(10, "", Episode("BV1", "a"), Episode("BV2", "b")));

        // 合集标题不再当分区名: 平铺合集统一叫"正片", 否则标题是数字时会和序号打架
        var (all, picks) = SeriesSelectionParser.Parse("高中数学大合集=2");

        var error = Assert.Throws<ArgumentException>(() => UgcSeriesSelection.Match(info, all, picks));
        Assert.Contains("没有叫", error.Message);
        Assert.Contains("正片", error.Message);
        Assert.Contains("-S ALL", error.Message);
        Assert.DoesNotContain("既不是", error.Message);
    }

    [Fact]
    public void Match_SingleCustomSection_IsNotFlat()
    {
        var info = Info(Section(10, "函数", Episode("BV1", "a")));

        var target = Assert.Single(UgcSeriesSelection.Match(info, true, []));
        Assert.Equal("函数", target.DirectoryName);

        var (all, picks) = SeriesSelectionParser.Parse("1-3");
        var error = Assert.Throws<ArgumentException>(() => UgcSeriesSelection.Match(info, all, picks));
        Assert.Contains("没有叫", error.Message);
    }

    [Fact]
    public void Match_LocalRangeOutOfBounds_Throws()
    {
        var (all, picks) = SeriesSelectionParser.Parse("数列=2");

        var error = Assert.Throws<ArgumentException>(() => UgcSeriesSelection.Match(Sample(), all, picks));
        Assert.Contains("超出该分区视频数(1)", error.Message);
    }
}
