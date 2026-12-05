using System.Text.Json;
using BBDownT.Gui;

namespace BBDownT.Tests;

public class GuiDefaultSelectionTests
{
    [Fact]
    public void OptionSchema_UsesDirectoryDelayForUd()
    {
        var delay = GuiOptionSchema.Describe().Single(option => option.Name == "delay-per-video");

        Assert.Equal("10", delay.Default);
        Assert.Equal(UpdateDownloaded.DefaultDirectoryDelaySeconds.ToString(), delay.UdDefault);
    }

    /// <summary>解析/取轨必须吃表单参数, 否则页面的轨道顺序和真正执行时不是同一套。</summary>
    [Fact]
    public void ParseBind_UsesFormOptions()
    {
        var root = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        var options = new Dictionary<string, string?>
        {
            ["config-file"] = Path.Combine(Path.GetTempPath(), "bbdownt-no-such.config"),
            ["use-tv-api"] = "true",
            ["audio-language"] = "ja"
        };

        var option = GuiParseService.Bind(root, "https://www.bilibili.com/video/BV1xx411c7mD", options, out var error);

        Assert.Null(error);
        Assert.NotNull(option);
        Assert.True(option!.UseTvApi);
        Assert.Equal("ja", option.AudioLanguage);
    }

    [Fact]
    public void DescribeDefaultPages_AllPages_HasNoNote()
    {
        Assert.Null(GuiParseService.DescribeDefaultPages(null, 10));
    }

    [Fact]
    public void DescribeDefaultPages_SinglePage_NamesThatEpisode()
    {
        var note = GuiParseService.DescribeDefaultPages([3], 26);

        Assert.Contains("第 3 集", note!);
    }

    [Fact]
    public void DescribeDefaultPages_Subset_MentionsCountAndPv()
    {
        var note = GuiParseService.DescribeDefaultPages([1, 2, 3], 10);

        Assert.Contains("3/10", note!);
        Assert.Contains("不含 PV", note!);
    }

    /// <summary>页面按 defaultPages / defaultPageNote 读取, 序列化必须是 camelCase。</summary>
    [Fact]
    public void ParseResult_SerializesDefaultSelectionInCamelCase()
    {
        var result = new GuiParseResult("标题", "web", true, [], [], [], [3], "按地址默认只下第 3 集");

        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        using var document = JsonDocument.Parse(json);
        Assert.Equal(3, document.RootElement.GetProperty("defaultPages")[0].GetInt32());
        Assert.Equal("按地址默认只下第 3 集", document.RootElement.GetProperty("defaultPageNote").GetString());
        Assert.Contains("\"defaultPages\":[3]", json);
    }
}
