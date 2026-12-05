using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class UgcAdditionsTests
{
    private static UgcEpisodeRef Episode(string bvid, string title = "视频") => new(bvid, 0, title, 1);

    private static UgcSectionRef Section(long id, string title, params UgcEpisodeRef[] episodes) =>
        new(id, title, episodes);

    private static BbdowntSource Source(string bvid, int global, int local) =>
        new(bvid, $"https://www.bilibili.com/video/{bvid}/", "已下载", [], global, local);

    private static BbdowntMetadata Metadata(long sectionId, params BbdowntSource[] sources) => new(
        "", "", "ALL", null, [], 0, 0, "partition", 1533671, "高中数学大合集", "ugc", sectionId, "函数", sources);

    [Fact]
    public void Discover_ReturnsTrailingNewVideos()
    {
        var sections = new[]
        {
            Section(10, "函数", Episode("BV1"), Episode("BV2"), Episode("BV3"))
        };
        var metadata = Metadata(10, Source("BV1", 1, 1), Source("BV2", 2, 2));

        var added = UgcAdditions.Discover(metadata, sections);

        var video = Assert.Single(added);
        Assert.Equal("BV3", video.Bvid);
        Assert.Equal(3, video.GlobalIndex);
        Assert.Equal(3, video.LocalIndex);
        Assert.Empty(video.Pages);
    }

    [Fact]
    public void Discover_MiddleInsert_UsesCurrentIndexesWithoutRenumberingKnown()
    {
        var sections = new[]
        {
            Section(10, "函数", Episode("BV1"), Episode("BV9"), Episode("BV3"))
        };
        var metadata = Metadata(10, Source("BV1", 1, 1), Source("BV3", 3, 3));

        var added = UgcAdditions.Discover(metadata, sections);

        var video = Assert.Single(added);
        Assert.Equal("BV9", video.Bvid);
        Assert.Equal(2, video.GlobalIndex);
        Assert.Equal(2, video.LocalIndex);
    }

    [Fact]
    public void Discover_NoNewVideo_ReturnsEmpty()
    {
        var sections = new[] { Section(10, "函数", Episode("BV1"), Episode("BV2")) };
        var metadata = Metadata(10, Source("BV1", 1, 1), Source("BV2", 2, 2));

        Assert.Empty(UgcAdditions.Discover(metadata, sections));
    }

    [Fact]
    public void Discover_CountsGlobalIndexAcrossSections()
    {
        var sections = new[]
        {
            Section(20, "导数", Episode("BV4"), Episode("BV5")),
            Section(10, "函数", Episode("BV1"), Episode("BV6"))
        };
        var metadata = Metadata(10, Source("BV1", 3, 1));

        var added = UgcAdditions.Discover(metadata, sections);

        var video = Assert.Single(added);
        Assert.Equal("BV6", video.Bvid);
        Assert.Equal(4, video.GlobalIndex);
        Assert.Equal(2, video.LocalIndex);
    }

    [Fact]
    public void Discover_UnknownSection_ReturnsEmpty()
    {
        var sections = new[] { Section(10, "函数", Episode("BV1")) };
        var metadata = Metadata(99, Source("BV1", 1, 1));

        Assert.Empty(UgcAdditions.Discover(metadata, sections));
    }

    [Fact]
    public void Discover_NonPartition_ReturnsEmpty()
    {
        var sections = new[] { Section(10, "函数", Episode("BV1")) };
        var metadata = Metadata(10, Source("BV1", 1, 1)) with { Kind = null };

        Assert.Empty(UgcAdditions.Discover(metadata, sections));
    }

    [Fact]
    public void Discover_FlatSectionZeroId_UsesDefaultSection()
    {
        var sections = new[] { Section(0, "正片", Episode("BV1"), Episode("BV2")) };
        var metadata = Metadata(0, Source("BV1", 1, 1));

        var added = UgcAdditions.Discover(metadata, sections);

        var video = Assert.Single(added);
        Assert.Equal("BV2", video.Bvid);
        Assert.Equal(2, video.GlobalIndex);
        Assert.Equal(2, video.LocalIndex);
    }

    [Fact]
    public void Discover_ZeroIdWithMultipleSections_ReturnsEmpty()
    {
        var sections = new[]
        {
            Section(10, "函数", Episode("BV1")),
            Section(20, "导数", Episode("BV2"))
        };
        var metadata = Metadata(0, Source("BV1", 1, 1));

        Assert.Empty(UgcAdditions.Discover(metadata, sections));
    }

    [Fact]
    public void Discover_EmptySources_ReturnsAllEpisodes()
    {
        var sections = new[] { Section(10, "函数", Episode("BV1"), Episode("BV2")) };

        var added = UgcAdditions.Discover(Metadata(10), sections);

        Assert.Equal(new[] { "BV1", "BV2" }, added.Select(source => source.Bvid));
        Assert.Equal(new[] { 1, 2 }, added.Select(source => source.LocalIndex));
    }
}
