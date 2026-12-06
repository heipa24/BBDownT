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
    public void ThrowIfError_FallsBackToMsgField()
    {
        using var document = JsonDocument.Parse("""{"code":-403,"msg":"权限不足"}""");

        var ex = Assert.Throws<BilibiliApiException>(
            () => BilibiliApiException.ThrowIfError(document.RootElement, "稿件信息获取失败", "test"));

        Assert.Equal(-403, ex.Code);
        Assert.Equal("权限不足", ex.ServerMessage);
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
    // 命中 AreaLimitPanel(is_block=true)：确认地区限制
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"is_block":true}}]} playurlSSRData = {"status":200}""", true)]
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"foo":1,"is_block":true}}]}""", true)]
    // 正常页：服务端渲染了真实播放数据
    [InlineData("""<script>playurlSSRData = {"status":200,"data":{"code":0}}</script>""", false)]
    // is_block=false 且页面正常
    [InlineData("""{"plugins":[{"name":"AreaLimitPanel","config":{"is_block":false}}]} playurlSSRData = {"status":200}""", false)]
    // 出错页：不存在的 ss/ep 实测返回 200 的“出错啦”
    [InlineData("""<html><head><title>出错啦! - bilibili.com</title></head></html>""", false)]
    // 空壳页：video-page-v2 灰度返回 playurlSSRData = undefined，无法判断
    [InlineData("""<script>playurlSSRData = undefined</script>""", null)]
    [InlineData("""<html><body>not a play page</body></html>""", null)]
    [InlineData("", null)]
    public void PgcPlayPageInspector_ReturnsTriState(string html, bool? expected)
    {
        Assert.Equal(expected, PgcPlayPageInspector.DetectAreaLimit(html));
    }

    [Fact]
    public void DescribeBilibiliFailure_MapsKnownCodes()
    {
        Assert.Contains("删除", Program.DescribeBilibiliFailure(62002, "稿件不可见", "ugc"));
        Assert.Contains("UP 主", Program.DescribeBilibiliFailure(62012, "62012", "ugc"));
        Assert.Contains("审核", Program.DescribeBilibiliFailure(62004, "稿件审核中", "ugc"));
        Assert.Contains("地区", Program.DescribeBilibiliFailure(-404, "啥都木有", "ep", true));
        Assert.Contains("不存在", Program.DescribeBilibiliFailure(-404, "啥都木有", "ep", false));
        Assert.Contains("尚未开播", Program.DescribeBilibiliFailure(-404, "啥都木有", "ep", false));
        Assert.Contains("课程", Program.DescribeBilibiliFailure(-404, "啥都木有", "cheese"));
        Assert.Contains("媒体", Program.DescribeBilibiliFailure(-404, "啥都木有", "md"));
        Assert.Contains("请求错误", Program.DescribeBilibiliFailure(-400, "请求错误", "ugc"));
        Assert.Contains("权限不足", Program.DescribeBilibiliFailure(-403, "权限不足", "ugc"));
        Assert.Contains("风控", Program.DescribeBilibiliFailure(-412, "请求被拦截", "ss"));
        Assert.Contains("国际版", Program.DescribeBilibiliFailure(10003003, "该地区无法访问", "ep"));
    }

    [Theory]
    [InlineData(-101, "ugc", "Cookie")]
    [InlineData(-102, "ugc", "封停")]
    [InlineData(-352, "ugc", "签名")]
    [InlineData(-401, "ugc", "未认证")]
    [InlineData(-509, "ugc", "超出限制")]
    [InlineData(-688, "ep", "地理区域限制")]
    [InlineData(-688, "ugc", "地理区域限制")]
    [InlineData(-689, "ss", "版权")]
    [InlineData(-799, "ugc", "过于频繁")]
    [InlineData(-10403, "ep", "地区不可用")]
    [InlineData(-10403, "ss", "地区不可用")]
    [InlineData(-10403, "ugc", "地区不可用")]
    [InlineData(-500, "ugc", "服务器错误")]
    [InlineData(-503, "ugc", "过载")]
    [InlineData(-504, "ugc", "超时")]
    public void DescribeBilibiliFailure_CoversCommonErrorCodes(int code, string kind, string expectedFragment)
    {
        string message = Program.DescribeBilibiliFailure(code, "", kind);

        Assert.Contains(expectedFragment, message);
        Assert.DoesNotContain("B站接口返回错误", message);
    }

    [Fact]
    public void DescribeBilibiliFailure_UnknownCode_KeepsCodeAndServerMessage()
    {
        string message = Program.DescribeBilibiliFailure(123456, "未知错误", "ugc");

        Assert.Contains("123456", message);
        Assert.Contains("未知错误", message);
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

    [Theory]
    [InlineData("https://api.bilibili.com/pgc/view/web/season?ep_id=422369", "ep", "422369")]
    [InlineData("https://api.bilibili.com/pgc/view/web/season?season_id=38433", "ss", "38433")]
    [InlineData("https://api.bilibili.com/pugv/view/web/season?season_id=123", "cheese", "")]
    [InlineData("https://api.bilibili.com/pgc/review/user?media_id=28235083", "md", "28235083")]
    [InlineData("https://api.bilibili.tv/intl/gateway/v2/ogv/view/app/season?ep_id=30&platform=android", "ep", "30")]
    [InlineData("https://api.bilibili.com/x/web-interface/view?aid=2", "", "")]
    [InlineData("", "", "")]
    public void ClassifyFailureApi_ReadsKindAndIdFromFailedApi(string api, string expectedKind, string expectedId)
    {
        var (kind, id) = Program.ClassifyFailureApi(api);

        Assert.Equal(expectedKind, kind);
        Assert.Equal(expectedId, id);
    }

    [Fact]
    public async Task DescribeInputFailure_ClassifiesByFailedApiNotInputForm()
    {
        // b23.tv 短链在输入形态上是 ugc，但失败接口是番剧 season 接口，
        // 语义必须来自接口而不是输入，否则短链指向的番剧会报“稿件不存在”。
        var bangumi = new BilibiliApiException("番剧信息获取失败", 62002, "稿件不可见",
            "https://api.bilibili.com/pgc/view/web/season?season_id=38433");
        string bangumiMessage = await Program.DescribeInputFailureAsync("https://b23.tv/xyz", bangumi);
        Assert.Contains("内容不可见", bangumiMessage);

        // 接口判不出时退回按输入推断：BV 号仍是稿件语义。
        var ugc = new BilibiliApiException("稿件信息获取失败", 62002, "稿件不可见",
            "https://api.bilibili.com/x/web-interface/view?aid=2");
        string ugcMessage = await Program.DescribeInputFailureAsync("BV1GJ411x7h7", ugc);
        Assert.Contains("稿件不可见", ugcMessage);
    }
}
