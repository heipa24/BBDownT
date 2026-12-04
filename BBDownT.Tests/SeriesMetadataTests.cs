using System.IO;
using System.Text.Json.Nodes;
using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class SeriesMetadataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbdownt-series-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    [Fact]
    public void Initialize_WritesSeriesHeaderAndEverySeason()
    {
        SeriesMetadata.Initialize(_dir, 6231, "明日方舟", "https://example.test/ep1",
            [
                new PgcSeasonRef(43057, "黎明前奏 日配版", 4),
                new PgcSeasonRef(43058, "黎明前奏 中配版", 4)
            ],
            new Dictionary<long, string> { [43057] = "明日方舟：黎明前奏" });

        var root = Read();
        Assert.Equal("series", root["kind"]!.GetValue<string>());
        Assert.Equal(6231, root["seriesId"]!.GetValue<long>());
        Assert.Equal("明日方舟", root["seriesTitle"]!.GetValue<string>());
        Assert.Equal("https://example.test/ep1", root["sourceUrl"]!.GetValue<string>());

        var seasons = root["seasons"]!.AsArray();
        Assert.Equal(2, seasons.Count);
        Assert.All(seasons, season => Assert.Equal("skipped", season!["state"]!.GetValue<string>()));
        Assert.Equal("明日方舟：黎明前奏", seasons[0]!["title"]!.GetValue<string>());
        Assert.Null(seasons[1]!["title"]);
    }

    [Fact]
    public void UpdateSeason_ChangesOnlyTheTargetAndKeepsUnknownKeys()
    {
        SeriesMetadata.Initialize(_dir, 6231, "明日方舟", "https://example.test/ep1",
            [new PgcSeasonRef(43057, "黎明前奏 日配版", 4)], new Dictionary<long, string>());

        var root = Read();
        root["custom"] = "keep-me";
        root["seasons"]![0]!["extra"] = "season-extra";
        Write(root);

        SeriesMetadata.UpdateSeason(_dir, 43057, SeriesMetadata.StateDone, "黎明前奏 日配版1", "明日方舟：黎明前奏");

        var updated = Read();
        Assert.Equal("keep-me", updated["custom"]!.GetValue<string>());
        var season = updated["seasons"]![0]!;
        Assert.Equal("season-extra", season["extra"]!.GetValue<string>());
        Assert.Equal("done", season["state"]!.GetValue<string>());
        Assert.Equal("黎明前奏 日配版1", season["dir"]!.GetValue<string>());
        Assert.Equal("明日方舟：黎明前奏", season["title"]!.GetValue<string>());
    }

    [Fact]
    public void Reinitialize_KeepsPreviousState()
    {
        SeriesMetadata.Initialize(_dir, 6231, "明日方舟", "https://example.test/ep1",
            [new PgcSeasonRef(43057, "黎明前奏 日配版", 4)], new Dictionary<long, string>());
        SeriesMetadata.UpdateSeason(_dir, 43057, SeriesMetadata.StateFailed, null);

        SeriesMetadata.Initialize(_dir, 6231, "明日方舟", "https://example.test/ep2",
            [new PgcSeasonRef(43057, "黎明前奏 日配版（改名）", 4)], new Dictionary<long, string>());

        var season = Read()["seasons"]![0]!;
        Assert.Equal("failed", season["state"]!.GetValue<string>());
        Assert.Equal("黎明前奏 日配版（改名）", season["menuTitle"]!.GetValue<string>());
    }

    private JsonObject Read() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, BbdowntMetadataReader.FileName)))!.AsObject();

    private void Write(JsonObject root) =>
        File.WriteAllText(Path.Combine(_dir, BbdowntMetadataReader.FileName), root.ToJsonString());
}
