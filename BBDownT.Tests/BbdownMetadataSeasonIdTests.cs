namespace BBDownT.Tests;

public class BbdownMetadataSeasonIdTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "bbdown-season-" + Guid.NewGuid().ToString("N"));

    public BbdownMetadataSeasonIdTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    [Fact]
    public void WriterStoresTheSeasonIdentity()
    {
        Program.UpdateBbdownMetadata(root, "ss1733", "罗小黑战记", default, null, [], 1733, 4);

        var metadata = BbdownMetadataReader.TryRead(root);

        Assert.NotNull(metadata);
        Assert.Equal("https://www.bilibili.com/bangumi/play/ss1733", metadata.Url);
        Assert.Equal(1733, metadata.SeasonId);
        Assert.Equal(4, metadata.ShowSeasonType);
    }

    [Fact]
    public void WriterKeepsThePreviousIdentityWhenThisRunHasNone()
    {
        Program.UpdateBbdownMetadata(root, "ss1733", "罗小黑战记", default, null, [], 1733, 4);
        // 接口这次没给 season 信息: 不能把已有记录洗成 0, 否则下次又要多查一次
        Program.UpdateBbdownMetadata(root, "ss1733", "罗小黑战记", default, null, []);

        var metadata = BbdownMetadataReader.TryRead(root);

        Assert.NotNull(metadata);
        Assert.Equal(1733, metadata.SeasonId);
        Assert.Equal(4, metadata.ShowSeasonType);
    }

    [Fact]
    public void WriterUpgradesALegacyFileAndKeepsUnknownKeys()
    {
        File.WriteAllText(Path.Combine(root, "bbdown.json"), """
            {
              "url": "https://www.bilibili.com/bangumi/play/ss1733",
              "external": { "keep": true }
            }
            """);

        Program.UpdateBbdownMetadata(root, "ss1733", "罗小黑战记", default, null, [], 1733, 4);

        var text = File.ReadAllText(Path.Combine(root, "bbdown.json"));
        Assert.Contains("\"keep\"", text);
        var metadata = BbdownMetadataReader.TryRead(root);
        Assert.Equal(1733, metadata!.SeasonId);
        Assert.Equal(4, metadata.ShowSeasonType);
    }
}
