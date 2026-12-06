using System.Text.Json;
using BBDownT.Core.Fetcher;
using BBDownT.Core.Util;

namespace BBDownT.Tests;

public class BilibiliApiErrorTests
{
    [Theory]
    [InlineData("""{"code":62002,"message":"稿件不可见"}""", 62002, "稿件不可见")]
    [InlineData("""{"code":62012,"message":"62012"}""", 62012, "62012")]
    [InlineData("""{"code":-404,"message":"啥都木有"}""", -404, "啥都木有")]
    [InlineData("""{"code":"62002","message":"string code"}""", 62002, "string code")]
    public void ThrowIfError_PreservesCodeAndServerMessage(string json, int expectedCode, string expectedMessage)
    {
        using var document = JsonDocument.Parse(json);

        var ex = Assert.Throws<BilibiliApiException>(
            () => BilibiliApiException.ThrowIfError(document.RootElement, "稿件信息获取失败", "test"));

        Assert.Equal(expectedCode, ex.Code);
        Assert.Equal(expectedMessage, ex.ServerMessage);
        Assert.Contains(expectedCode.ToString(), ex.Message);
    }

    [Fact]
    public void ThrowIfError_AllowsZeroAndMissingCode()
    {
        using var zero = JsonDocument.Parse("""{"code":0,"message":"OK"}""");
        using var missing = JsonDocument.Parse("""{"result":{}}""");

        BilibiliApiException.ThrowIfError(zero.RootElement, "context", "test");
        BilibiliApiException.ThrowIfError(missing.RootElement, "context", "test");
    }

    [Fact]
    public async Task NormalInfoFetcher_62002_IsTypedInsteadOfKeyNotFound()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            NormalInfoFetcher.FetchAsync("114579946347650", _ =>
                Task.FromResult("""{"code":62002,"message":"稿件不可见","ttl":1}""")));

        Assert.Equal(62002, ex.Code);
        Assert.Equal("稿件不可见", ex.ServerMessage);
    }

    [Fact]
    public async Task CheeseFetcher_404_IsTypedInsteadOfKeyNotFound()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            CheeseInfoFetcher.FetchAsync("cheese:717525", _ =>
                Task.FromResult("""{"code":-404,"message":"啥都木有"}""")));

        Assert.Equal(-404, ex.Code);
    }

    [Fact]
    public async Task BangumiFetcher_404_IsTypedInsteadOfKeyNotFound()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            BangumiInfoFetcher.FetchAsync("ep:717525", _ =>
                Task.FromResult("""{"code":-404,"message":"啥都木有"}""")));

        Assert.Equal(-404, ex.Code);
    }

    [Fact]
    public async Task IntlBangumiFetcher_RegionError_IsTypedInsteadOfKeyNotFound()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            IntlBangumiInfoFetcher.FetchAsync("ep:717525", _ =>
                Task.FromResult("""{"code":10003003,"message":"该地区无法访问"}""")));

        Assert.Equal(10003003, ex.Code);
        Assert.Equal("该地区无法访问", ex.ServerMessage);
    }

    [Fact]
    public async Task BangumiSsId_404_IsTyped()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            BBDownT.BBDownTUtil.GetEpIdByBangumiSSIdAsync("38433", _ =>
                Task.FromResult("""{"code":-404,"message":"啥都木有"}""")));

        Assert.Equal(-404, ex.Code);
    }

    [Fact]
    public async Task MdId_RegionLockedMedia_ReturnsEpisodeId()
    {
        string epId = await BBDownT.BBDownTUtil.GetEpIdByMDAsync("28235083", _ =>
            Task.FromResult("""
                {"code":0,"message":"success","result":{"media":{"title":"鬼滅之刃劇場版 無限列車篇 （台配）（僅限港澳台地區）","season_id":39391,"new_ep":{"id":422369}}}}
                """));

        Assert.Equal("422369", epId);
    }

    [Fact]
    public async Task MdId_EmptyMedia_IsTypedAsNotFound()
    {
        var ex = await Assert.ThrowsAsync<BilibiliApiException>(() =>
            BBDownT.BBDownTUtil.GetEpIdByMDAsync("99999999", _ =>
                Task.FromResult("""{"code":0,"message":"success","result":{"media":{"title":"","season_id":0}}}""")));

        Assert.Equal(-404, ex.Code);
        Assert.Contains("不存在", ex.Message);
    }

    [Theory]
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"is_block":true}}]}""", true)]
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"is_block":false}}]}""", false)]
    [InlineData("""<html><body>not a play page</body></html>""", false)]
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"foo":1,"is_block":true}}]}""", true)]
    public void PgcPlayPageInspector_DetectsOnlyBlockedAreaPanel(string html, bool expected)
    {
        Assert.Equal(expected, PgcPlayPageInspector.IsAreaLimited(html));
    }

    [Fact]
    public void DescribeBilibiliFailure_MapsKnownCodes()
    {
        Assert.Contains("删除", Program.DescribeBilibiliFailure(62002, "稿件不可见", "ugc"));
        Assert.Contains("UP 主", Program.DescribeBilibiliFailure(62012, "62012", "ugc"));
        Assert.Contains("地区", Program.DescribeBilibiliFailure(-404, "啥都木有", "ep", true));
        Assert.Contains("不存在", Program.DescribeBilibiliFailure(-404, "啥都木有", "ep", false));
        Assert.Contains("课程", Program.DescribeBilibiliFailure(-404, "啥都木有", "cheese"));
        Assert.Contains("媒体", Program.DescribeBilibiliFailure(-404, "啥都木有", "md"));
        Assert.Contains("国际版", Program.DescribeBilibiliFailure(10003003, "该地区无法访问", "ep"));
    }

    [Theory]
    [InlineData("https://www.bilibili.com/bangumi/play/ss38433", "ss")]
    [InlineData("https://www.bilibili.com/bangumi/media/md28235083", "md")]
    [InlineData("https://www.bilibili.com/bangumi/play/ep717525", "ep")]
    [InlineData("https://www.bilibili.com/cheese/play/ss123", "cheese")]
    [InlineData("BV1GJ411x7h7", "ugc")]
    public void DetectInputKind_ClassifiesPgcInputs(string input, string expected)
    {
        Assert.Equal(expected, Program.DetectInputKind(input));
    }

    [Fact]
    public void TryExtractPgcId_HandlesColonAndUrlForms()
    {
        Assert.True(Program.TryExtractPgcId("ep:717525", "ep", out string epId));
        Assert.Equal("717525", epId);

        Assert.True(Program.TryExtractPgcId("https://www.bilibili.com/bangumi/play/ss38433?x=1", "ss", out string ssId));
        Assert.Equal("38433", ssId);
    }
}
