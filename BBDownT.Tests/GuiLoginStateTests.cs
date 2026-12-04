using BBDownT.Gui;

namespace BBDownT.Tests;

/// <summary>登录轮询的状态判定。都是纯函数, 不联网也不写文件。</summary>
public class GuiLoginStateTests
{
    [Theory]
    [InlineData(86101, "Waiting")]
    [InlineData(86090, "Scanned")]
    [InlineData(86038, "Expired")]
    public void WebPoll_MapsTheDocumentedCodes(int code, string expected)
    {
        var poll = GuiLoginSession.InterpretWebPoll($"{{\"code\":0,\"data\":{{\"code\":{code}}}}}");

        Assert.Equal(expected, poll.Phase.ToString());
        Assert.Null(poll.RedirectUrl);
        Assert.Null(poll.RefreshToken);
    }

    [Fact]
    public void WebPoll_ReadsRedirectAndRefreshTokenOnSuccess()
    {
        var poll = GuiLoginSession.InterpretWebPoll(
            "{\"code\":0,\"data\":{\"code\":0,\"url\":\"https://passport.bilibili.com/x/passport-login/web/crossDomain?DedeUserID=42\",\"refresh_token\":\"rt\"}}");

        Assert.Equal(GuiLoginPhase.Success, poll.Phase);
        Assert.StartsWith("https://passport.bilibili.com", poll.RedirectUrl);
        Assert.Equal("rt", poll.RefreshToken);
    }

    [Theory]
    [InlineData("86039", "Waiting")]
    [InlineData("86038", "Expired")]
    public void TvPoll_MapsTheDocumentedCodes(string code, string expected)
    {
        var poll = GuiLoginSession.InterpretTvPoll($"{{\"code\":{code}}}");

        Assert.Equal(expected, poll.Phase.ToString());
        Assert.Null(poll.AccessToken);
    }

    [Fact]
    public void TvPoll_ReadsAccessTokenWhenTheResponseCarriesIt()
    {
        var poll = GuiLoginSession.InterpretTvPoll("{\"code\":0,\"data\":{\"access_token\":\"token-42\"}}");

        Assert.Equal(GuiLoginPhase.Success, poll.Phase);
        Assert.Equal("token-42", poll.AccessToken);
    }

    [Fact]
    public void TvPoll_WithoutTokenIsTreatedAsFailed()
    {
        var poll = GuiLoginSession.InterpretTvPoll("{\"code\":-1,\"message\":\"error\"}");

        Assert.Equal(GuiLoginPhase.Failed, poll.Phase);
        Assert.Null(poll.AccessToken);
    }
}
