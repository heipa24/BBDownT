using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using BBDownT.Core.Util;
using QRCoder;
using static BBDownT.BBDownTUtil;

namespace BBDownT.Gui;

internal enum GuiLoginPhase
{
    /// <summary>等待扫码。</summary>
    Waiting,
    /// <summary>已扫码, 等待手机确认。</summary>
    Scanned,
    /// <summary>登录成功, Cookie/Token 已经落盘。</summary>
    Success,
    /// <summary>二维码过期, 需要重新生成。</summary>
    Expired,
    /// <summary>接口返回了无法处理的内容。</summary>
    Failed
}

/// <summary>一次扫码登录的完整生命周期: 生成二维码 -> 轮询状态 -> 成功后写 BBDownT.data / BBDownTTV.data。</summary>
/// <remarks>
/// 命令行与图形界面共用这一份实现: 命令行只多一步"把二维码画到终端", 网页则直接把 <see cref="QrPng"/> 当图片返回。
/// 轮询的判定抽成 <see cref="InterpretWebPoll"/> / <see cref="InterpretTvPoll"/> 两个纯函数, 便于离线单测。
/// </remarks>
internal sealed class GuiLoginSession : IDisposable
{
    private const string WebLoginUrl = "https://passport.bilibili.com/x/passport-login/web/qrcode/generate?source=main-fe-header";
    private const string TvLoginUrl = "https://passport.snm0516.aisee.tv/passport-tv-login/qrcode/auth_code";
    private const string TvPollUrl = "https://passport.bilibili.com/x/passport-tv-login/qrcode/poll";

    private readonly bool tv;
    private string qrcodeKey = "";
    private NameValueCollection? tvParms;
    private bool completed;

    private GuiLoginSession(bool tv, QRCodeData qr, string? qrcodeKey, NameValueCollection? tvParms)
    {
        this.tv = tv;
        this.qrcodeKey = qrcodeKey ?? "";
        this.tvParms = tvParms;
        Qr = qr;
        using var png = new PngByteQRCode(qr);
        QrPng = png.GetGraphic(8);
    }

    internal QRCodeData Qr { get; }

    internal byte[] QrPng { get; }

    /// <summary>TV 登录成功时的 access_token, 供命令行按原样打印。</summary>
    internal string? AccessToken { get; private set; }

    internal string? Message { get; private set; }

    internal bool IsTv => tv;

    internal static async Task<GuiLoginSession> StartWebAsync()
    {
        // 登录请求走 GetAuthenticatedWebSourceAsync 的强制认证指纹; 不先加载 BBDownT.web.json 的话,
        // 二维码生成/轮询会用进程内随机生成的临时指纹, 与之后下载请求加载的持久化指纹不一致,
        // 且 412 重试的指纹轮换也不会回写。TV 登录走独立接口, 与旧版一致不做这一步。
        AuthenticatedWebProfileStore.Configure(Program.APP_DIR);
        var payload = await HTTPUtil.GetAuthenticatedWebSourceAsync(WebLoginUrl);
        using var document = JsonDocument.Parse(payload);
        var data = document.RootElement.GetProperty("data");
        var loginUri = data.GetProperty("url").ToString();
        var key = GetQueryString("qrcode_key", loginUri);
        return new GuiLoginSession(false, CreateQrCodeData(loginUri), key, null);
    }

    internal static async Task<GuiLoginSession> StartTvAsync()
    {
        var parms = GetTVLoginParms();
        byte[] bytes = await (await HTTPUtil.AppHttpClient.PostAsync(TvLoginUrl,
            new FormUrlEncodedContent(parms.ToDictionary()), CallCancel.Token)).Content.ReadAsByteArrayAsync();
        var payload = Encoding.UTF8.GetString(bytes);
        using var document = JsonDocument.Parse(payload);
        var data = document.RootElement.GetProperty("data");
        var loginUri = data.GetProperty("url").ToString();
        parms.Set("auth_code", data.GetProperty("auth_code").ToString());
        parms.Set("ts", GetTimeStamp(true));
        parms.Remove("sign");
        parms.Add("sign", GetSign(ToQueryString(parms)));
        return new GuiLoginSession(true, CreateQrCodeData(loginUri), null, parms);
    }

    internal async Task<GuiLoginPhase> PollAsync()
    {
        if (completed) return GuiLoginPhase.Success;
        return tv ? await PollTvAsync() : await PollWebAsync();
    }

    private async Task<GuiLoginPhase> PollWebAsync()
    {
        var query = $"https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key={qrcodeKey}&source=main-fe-header";
        using var request = new HttpRequestMessage(HttpMethod.Get, query);
        HTTPUtil.ApplyWebRequestHeaders(request, query, sendCookie: false, forceAuthenticatedProfile: true);
        request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
        request.Headers.CacheControl = CacheControlHeaderValue.Parse("no-cache");

        using var response = (await HTTPUtil.AppHttpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, CallCancel.Token)).EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        var setCookieHeaders = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? new List<string>(values).ToArray()
            : [];
        var poll = InterpretWebPoll(body);
        if (poll.Phase != GuiLoginPhase.Success) return poll.Phase;

        // 成功分支必须先确认 Cookie 齐了再落盘, 否则会把用户原来的登录态覆盖成半截。
        var cookie = BBDownTCookieRefreshUtil.NormalizeLoginCookie(poll.RedirectUrl ?? "", poll.RefreshToken, setCookieHeaders);
        if (!BBDownTCookieRefreshUtil.HasRequiredLoginCookies(cookie))
            throw new InvalidOperationException("登录响应缺少SESSDATA或bili_jct，未覆盖现有Cookie文件。");
        await File.WriteAllTextAsync(Path.Combine(Program.APP_DIR, "BBDownT.data"), cookie);
        completed = true;
        Message = "登录成功";
        return GuiLoginPhase.Success;
    }

    private async Task<GuiLoginPhase> PollTvAsync()
    {
        var parms = tvParms ?? throw new InvalidOperationException("TV 登录会话缺少请求参数");
        parms.Set("ts", GetTimeStamp(true));
        parms.Remove("sign");
        parms.Add("sign", GetSign(ToQueryString(parms)));
        byte[] bytes = await (await HTTPUtil.AppHttpClient.PostAsync(TvPollUrl,
            new FormUrlEncodedContent(parms.ToDictionary()), CallCancel.Token)).Content.ReadAsByteArrayAsync();
        var poll = InterpretTvPoll(Encoding.UTF8.GetString(bytes));
        if (poll.Phase != GuiLoginPhase.Success) return poll.Phase;

        var token = poll.AccessToken ?? "";
        await File.WriteAllTextAsync(Path.Combine(Program.APP_DIR, "BBDownTTV.data"), "access_token=" + token);
        AccessToken = token;
        completed = true;
        Message = "登录成功";
        return GuiLoginPhase.Success;
    }

    internal readonly record struct GuiWebPoll(GuiLoginPhase Phase, string? RedirectUrl, string? RefreshToken);

    /// <summary>WEB 轮询响应 -> 状态。纯函数: 不联网、不写文件。</summary>
    internal static GuiWebPoll InterpretWebPoll(string body)
    {
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        var code = data.GetProperty("code").GetInt32();
        return code switch
        {
            86101 => new GuiWebPoll(GuiLoginPhase.Waiting, null, null),
            86090 => new GuiWebPoll(GuiLoginPhase.Scanned, null, null),
            86038 => new GuiWebPoll(GuiLoginPhase.Expired, null, null),
            _ => new GuiWebPoll(
                GuiLoginPhase.Success,
                data.TryGetProperty("url", out var url) ? url.GetString() : null,
                data.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null)
        };
    }

    internal readonly record struct GuiTvPoll(GuiLoginPhase Phase, string? AccessToken);

    /// <summary>TV 轮询响应 -> 状态。纯函数: 不联网、不写文件。</summary>
    internal static GuiTvPoll InterpretTvPoll(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var code = root.TryGetProperty("code", out var codeElement) ? codeElement.ToString() : "";
        return code switch
        {
            "86038" => new GuiTvPoll(GuiLoginPhase.Expired, null),
            "86039" => new GuiTvPoll(GuiLoginPhase.Waiting, null),
            _ => root.TryGetProperty("data", out var data) && data.TryGetProperty("access_token", out var token)
                ? new GuiTvPoll(GuiLoginPhase.Success, token.ToString())
                : new GuiTvPoll(GuiLoginPhase.Failed, null)
        };
    }

    private static QRCodeData CreateQrCodeData(string url) =>
        new QRCodeGenerator().CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);

    public void Dispose() => Qr.Dispose();
}
