using BBDownT.Core.Util;

namespace BBDownT.Tests;

public class DebugContextFormatterTests
{
    [Fact]
    public void Format_ClampsLongLineButKeepsHeadAndTail()
    {
        string line = "Response: " + new string('a', 1000) + "TAIL";

        string formatted = DebugContextFormatter.Format(line);

        Assert.Contains("本行共", formatted);
        Assert.Contains("中间省略", formatted);
        Assert.Contains("TAIL", formatted);
        Assert.True(formatted.Length < line.Length);
    }

    [Fact]
    public void Format_KeepsRecentLinesAndSaysHowManyWereOmitted()
    {
        string text = string.Join('\n', Enumerable.Range(0, 80).Select(i => $"第 {i} 行"));

        string formatted = DebugContextFormatter.Format(text);

        Assert.DoesNotContain("第 0 行", formatted);
        Assert.Contains("已省略前 30 行", formatted);
        Assert.Contains("第 79 行", formatted);
    }

    [Fact]
    public void FormatDetailed_ReportsTruncationOnlyWhenNeeded()
    {
        Assert.False(DebugContextFormatter.FormatDetailed("短日志").Truncated);
        Assert.True(DebugContextFormatter.FormatDetailed(new string('x', 1000)).Truncated);
        Assert.True(DebugContextFormatter.FormatDetailed(
            string.Join('\n', Enumerable.Range(0, 80).Select(i => $"第 {i} 行"))).Truncated);
    }

    [Fact]
    public void Summarize_ExtractsLastRequestAndResponse()
    {
        const string text = """
            [2026-12-06 19:00:00.000] - 获取网页内容: Url: https://api.bilibili.com/x/web-interface/view?aid=1, Headers: Referer: https://www.bilibili.com/
            [2026-12-06 19:00:00.100] - Response: {"code":62002,"message":"稿件不可见","ttl":1}
            """;

        string summary = DebugContextFormatter.Summarize(text);

        Assert.Contains("https://api.bilibili.com/x/web-interface/view?aid=1", summary);
        Assert.Contains("code=62002", summary);
        Assert.Contains("稿件不可见", summary);
        Assert.Contains("正文:", summary);
    }

    [Fact]
    public void Summarize_IncludesDownloadContextAndRequestSequence()
    {
        const string text = """
            下载上下文: input=https://www.bilibili.com/video/BV1xx | P1 | aid=1 | cid=2
            获取网页内容: Url: https://api.bilibili.com/x/player/playurl?cid=2, Headers: Referer: https://www.bilibili.com/
            获取网页内容: Url: https://upos-sz-mirror.bilivideo.com/video.m4s, Headers: Referer: https://www.bilibili.com/
            Response: {"code":0,"message":"success"}
            """;

        string summary = DebugContextFormatter.Summarize(text);

        Assert.Contains("【下载上下文】", summary);
        Assert.Contains("input=https://www.bilibili.com/video/BV1xx", summary);
        Assert.Contains("【最近请求】", summary);
        Assert.Contains("1. https://api.bilibili.com/x/player/playurl?cid=2", summary);
        Assert.Contains("2. https://upos-sz-mirror.bilivideo.com/video.m4s", summary);
    }

    [Fact]
    public void Summarize_DoesNotReportStaleSuccessWhenLastRequestFailed()
    {
        const string text = """
            获取网页内容: Url: https://api.bilibili.com/x/player/wbi/v2?cid=1, Headers: Referer: https://www.bilibili.com/
            Response: {"code":0,"message":"OK","data":{}}
            获取网页内容: Url: https://api.bilibili.com/pugv/player/web/v2/playurl?ep_id=1, Headers: Referer: https://www.bilibili.com/
            System.Net.Http.HttpRequestException: net_http_message_not_success_statuscode_reason, 404, Not Found
            """;

        string summary = DebugContextFormatter.Summarize(text);

        Assert.Contains("最后一个请求未收到响应", summary);
        Assert.Contains("404", summary);
        Assert.DoesNotContain("code=0", summary);
    }

    [Fact]
    public void Summarize_TreatsCdnDownloadAsRequest()
    {
        const string text = """
            获取网页内容: Url: https://api.bilibili.com/x/player/playurl?cid=2, Headers: Referer: https://www.bilibili.com/
            Response: {"code":0,"message":"OK","data":{}}
            Start downloading: https://upos-sz-mirror.bilivideo.com/video.m4s?e=1
            System.Net.Http.HttpRequestException: net_http_message_not_success_statuscode_reason, 403, Forbidden
            """;

        string summary = DebugContextFormatter.Summarize(text);

        Assert.Contains("最后一个请求未收到响应", summary);
        Assert.Contains("403", summary);
        Assert.Contains("https://upos-sz-mirror.bilivideo.com/video.m4s?e=1", summary);
        Assert.DoesNotContain("code=0", summary);
    }

    [Fact]
    public void Summarize_KeepsAReadableBodyPreview()
    {
        string body = "{\"code\":-404,\"message\":\"啥都木有\",\"detail\":\"" + new string('x', 1000) + "TAIL\"}";

        string summary = DebugContextFormatter.Summarize("Response: " + body);

        Assert.Contains("正文:", summary);
        Assert.Contains("正文共", summary);
        Assert.Contains("中间省略", summary);
        Assert.Contains("TAIL", summary);
    }

    [Fact]
    public void Summarize_ReturnsEmptyWhenThereIsNothingUseful()
    {
        Assert.Equal("", DebugContextFormatter.Summarize("普通日志，没有请求也没有响应"));
        Assert.Equal("", DebugContextFormatter.Summarize(""));
    }
}
