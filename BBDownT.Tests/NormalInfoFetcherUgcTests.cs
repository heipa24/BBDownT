using System.Text.Json;
using BBDownT.Core.Fetcher;

namespace BBDownT.Tests;

public class NormalInfoFetcherUgcTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void ReadUgcSeason_ReadsSectionsAndEpisodes()
    {
        var data = Parse("""
            {
              "bvid": "BV1NGxxzhEka",
              "ugc_season": {
                "id": 1533671,
                "title": "高中数学大合集",
                "sections": [
                  {
                    "id": 1807308,
                    "title": "函数",
                    "episodes": [
                      { "aid": 231525106, "bvid": "BV1o841117AL", "title": "函数的概念", "pages": [ { "cid": 1 }, { "cid": 2 } ] },
                      { "aid": 704674705, "bvid": "BV16Q4y1W7ZK", "title": "函数三要素" }
                    ]
                  },
                  { "id": 1884804, "title": "衔接、集合不等式", "episodes": [] }
                ]
              }
            }
            """);

        var (id, title, sections) = NormalInfoFetcher.ReadUgcSeason(data);

        Assert.Equal(1533671, id);
        Assert.Equal("高中数学大合集", title);
        Assert.Equal(2, sections.Count);
        Assert.Equal(1807308, sections[0].SectionId);
        Assert.Equal("函数", sections[0].Title);
        Assert.Equal(2, sections[0].Episodes.Count);
        Assert.Equal("BV1o841117AL", sections[0].Episodes[0].Bvid);
        Assert.Equal(231525106, sections[0].Episodes[0].Aid);
        Assert.Equal(2, sections[0].Episodes[0].PageCount);
        Assert.Equal(1, sections[0].Episodes[1].PageCount);
        Assert.Empty(sections[1].Episodes);
    }

    [Fact]
    public void ReadUgcSeason_MissingSeason_ReturnsEmpty()
    {
        var (id, title, sections) = NormalInfoFetcher.ReadUgcSeason(Parse("""{ "bvid": "BV1" }"""));

        Assert.Equal(0, id);
        Assert.Null(title);
        Assert.Empty(sections);
    }

    [Fact]
    public void ReadUgcSeason_MissingSections_ReturnsEmptyList()
    {
        var (id, title, sections) = NormalInfoFetcher.ReadUgcSeason(
            Parse("""{ "ugc_season": { "id": 1, "title": "t" } }"""));

        Assert.Equal(1, id);
        Assert.Equal("t", title);
        Assert.Empty(sections);
    }

    [Fact]
    public void ReadUgcSeason_SkipsEpisodesWithoutBvid_AndFallsBackToBvidAsTitle()
    {
        var data = Parse("""
            {
              "ugc_season": {
                "id": 1,
                "sections": [
                  {
                    "id": 2,
                    "title": "分区",
                    "episodes": [
                      { "aid": 1, "title": "没有 bvid" },
                      { "aid": 2, "bvid": "BV1xx" }
                    ]
                  }
                ]
              }
            }
            """);

        var (_, _, sections) = NormalInfoFetcher.ReadUgcSeason(data);

        var episode = Assert.Single(Assert.Single(sections).Episodes);
        Assert.Equal("BV1xx", episode.Bvid);
        Assert.Equal("BV1xx", episode.Title);
        Assert.Equal(1, episode.PageCount);
    }
}
