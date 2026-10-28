using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using static BBDownT.Core.Logger;

namespace BBDownT.Core.Util;

public static class HTTPUtil
{
    public static readonly HttpClient AppHttpClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 2048,
        ServerCertificateCustomValidationCallback = (_, _, _, sslPolicyErrors) =>
            Config.ALLOW_INSECURE_TLS || sslPolicyErrors == SslPolicyErrors.None
    })
    {
        Timeout = TimeSpan.FromMinutes(2)
    };

    // 幂等请求的发送与重试等待。单元测试整体替换后即可统计重试次数,
    // 既不必真的联网, 也不用睡满退避时间。
    // token 来自 CallCancel: 没接中断闸门时是 None, 行为与原来一致。
    internal static Func<HttpRequestMessage, Task<HttpResponseMessage>> SendTransport { get; set; } =
        static request => AppHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CallCancel.Token);

    internal static Func<int, Task> SendRetryDelay { get; set; } =
        static milliseconds => Task.Delay(milliseconds, CallCancel.Token);

    private static readonly object UserAgentLock = new();
    private static readonly string[] AndroidDevices =
        ["Pixel 4", "Pixel 5", "Pixel 6", "Pixel 7", "Pixel 8", "Pixel 9", "SM-S9080", "SM-S9180",
         "SM-S9280", "SM-S9380", "M2012K11AC", "2210132C", "23127PN0CC", "24031PN0DC", "V2307A", "V2408A"];
    private static readonly string[] CurlUserAgents =
        ["curl/8.10.1", "curl/8.11.1", "curl/8.12.1", "curl/8.13.0", "curl/8.14.1", "curl/8.15.0", "curl/8.16.0"];
    private static string userAgent = GenerateDefaultUserAgent(Random.Shared);
    private static bool automaticUserAgent = true;
    private static BrowserRequestProfile authenticatedBrowserProfile = BrowserRequestProfile.Create(Random.Shared);
    private static Action<BrowserRequestProfile>? persistAuthenticatedBrowserProfile;

    public static string UserAgent
    {
        get
        {
            lock (UserAgentLock) return userAgent;
        }
        set
        {
            lock (UserAgentLock)
            {
                userAgent = value;
                automaticUserAgent = false;
            }
        }
    }

    internal static bool IsAutomaticUserAgent
    {
        get
        {
            lock (UserAgentLock) return automaticUserAgent;
        }
    }

    internal static BrowserRequestProfile AuthenticatedBrowserProfile
    {
        get
        {
            lock (UserAgentLock) return authenticatedBrowserProfile;
        }
    }

    internal static void ConfigureAuthenticatedBrowserProfile(
        BrowserRequestProfile profile,
        Action<BrowserRequestProfile>? persistProfile = null)
    {
        if (!profile.IsValid()) throw new ArgumentException("浏览器请求配置无效", nameof(profile));
        lock (UserAgentLock)
        {
            authenticatedBrowserProfile = profile;
            persistAuthenticatedBrowserProfile = persistProfile;
        }
    }

    internal static string GenerateDefaultUserAgent(Random random)
    {
        return GenerateTransportUserAgent(random);
    }

    internal static string GenerateTransportUserAgent(Random random)
    {
        return random.Next(3) switch
        {
            0 => $"Dart/3.{random.Next(6, 10)} (dart:io)",
            1 => CurlUserAgents[random.Next(CurlUserAgents.Length)],
            _ => BuildDalvikUserAgent(random)
        };
    }

    private static string BuildDalvikUserAgent(Random random)
    {
        string device = AndroidDevices[random.Next(AndroidDevices.Length)];
        int android = random.Next(device == "SM-S9380" ? 15 : 14, 17);
        return $"Dalvik/2.1.0 (Linux; U; Android {android}; {device})";
    }

    internal static bool PrepareRiskControlRetry()
    {
        lock (UserAgentLock)
        {
            if (!automaticUserAgent || !string.IsNullOrEmpty(Config.COOKIE)) return false;
            userAgent = GenerateDifferentTransportUserAgent(userAgent);
            return true;
        }
    }

    private static string GenerateDifferentTransportUserAgent(string previous)
    {
        string replacement;
        do
        {
            replacement = GenerateTransportUserAgent(Random.Shared);
        } while (replacement == previous);
        return replacement;
    }

    public static bool ShouldSendCookie(string url)
    {
        if (string.IsNullOrEmpty(Config.COOKIE) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host;
        return Config.COOKIE_ALLOWED_DOMAINS.Any(domain =>
            string.Equals(host, domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
    }

    public static string GetCookieHeaderValue(string url)
    {
        return (url.Contains("/ep") || url.Contains("/ss")) ? Config.COOKIE + ";CURRENT_FNVAL=4048;" : Config.COOKIE;
    }

    public static void TryAddCookieHeader(HttpRequestMessage request, string url)
    {
        if (ShouldSendCookie(url))
        {
            request.Headers.TryAddWithoutValidation("Cookie", GetCookieHeaderValue(url));
        }
    }

    public static async Task<string> GetWebSourceAsync(string url, string? userAgent = null)
    {
        using var webResponse = (await SendWebRequestAsync(HttpMethod.Get, url, userAgent, sendCookie: true)).EnsureSuccessStatusCode();
        string htmlCode = await webResponse.Content.ReadAsStringAsync();
        LogDebug("Response: {0}", htmlCode);
        return htmlCode;
    }

    /// <summary>
    /// 获取二进制响应(弹幕 seg.so 等 protobuf 接口); 与文本版本共用同一套 cookie/UA/412/网络重试。
    /// </summary>
    public static async Task<byte[]> GetWebSourceBytesAsync(string url)
    {
        using var webResponse = (await SendWebRequestAsync(HttpMethod.Get, url, null, sendCookie: true)).EnsureSuccessStatusCode();
        return await webResponse.Content.ReadAsByteArrayAsync();
    }

    internal static async Task<string> GetAuthenticatedWebSourceAsync(string url)
    {
        using var webResponse = (await SendWebRequestAsync(
            HttpMethod.Get, url, null, sendCookie: true, forceAuthenticatedProfile: true)).EnsureSuccessStatusCode();
        string htmlCode = await webResponse.Content.ReadAsStringAsync();
        LogDebug("Response: {0}", htmlCode);
        return htmlCode;
    }

    private static async Task<HttpResponseMessage> SendWebRequestAsync(
        HttpMethod method,
        string url,
        string? requestedUserAgent,
        bool sendCookie,
        bool forceAuthenticatedProfile = false)
    {
        var firstIdentity = ResolveRequestIdentity(url, requestedUserAgent, sendCookie, forceAuthenticatedProfile);
        var response = await SendWithNetworkRetryAsync(method, url, firstIdentity, sendCookie, "获取网页内容");
        if (response.StatusCode != HttpStatusCode.PreconditionFailed || requestedUserAgent is not null)
        {
            return response;
        }

        var retryIdentity = RotateAutomaticIdentity(firstIdentity);
        if (retryIdentity is null) return response;

        response.Dispose();
        LogDebug(firstIdentity.BrowserProfile is null
            ? "服务端返回HTTP 412，自动更换User-Agent后重试"
            : "服务端返回HTTP 412，自动更换完整浏览器请求配置后重试");
        return await SendWithNetworkRetryAsync(method, url, retryIdentity.Value, sendCookie, "重试获取网页内容");
    }

    /// <summary>
    /// 发送幂等请求(GET/HEAD), 传输层瞬时故障时按退避自动重试。
    /// HttpRequestMessage 不可重复发送, 因此每次尝试用 CreateWebRequest 重建一份。
    /// </summary>
    private static Task<HttpResponseMessage> SendWithNetworkRetryAsync(
        HttpMethod method,
        string url,
        RequestIdentity identity,
        bool sendCookie,
        string logLabel) =>
        NetworkRetry.RunWithNetworkRetryAsync(
            async () =>
            {
                using var request = CreateWebRequest(method, url, identity, sendCookie);
                LogDebug("{0}: Url: {1}, Headers: {2}", logLabel, url, request.Headers);
                return await SendTransport(request);
            },
            SendRetryDelay,
            logLabel,
            message => LogDebug("{0}", message));

    internal static void ApplyWebRequestHeaders(
        HttpRequestMessage request,
        string url,
        bool sendCookie = true,
        bool forceAuthenticatedProfile = false)
    {
        var identity = ResolveRequestIdentity(url, null, sendCookie, forceAuthenticatedProfile);
        ApplyRequestIdentity(request, identity, url);
        if (sendCookie) TryAddCookieHeader(request, url);
        if (request.Method == HttpMethod.Get && url.Contains("api.bilibili.com", StringComparison.OrdinalIgnoreCase))
            request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
    }

    private static HttpRequestMessage CreateWebRequest(
        HttpMethod method,
        string url,
        RequestIdentity identity,
        bool sendCookie)
    {
        var request = new HttpRequestMessage(method, url);
        ApplyRequestIdentity(request, identity, url);
        if (sendCookie) TryAddCookieHeader(request, url);
        if (method == HttpMethod.Get && url.Contains("api.bilibili.com"))
            request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
        request.Headers.CacheControl = CacheControlHeaderValue.Parse("no-cache");
        request.Headers.Connection.Clear();
        return request;
    }

    private static RequestIdentity ResolveRequestIdentity(
        string url,
        string? requestedUserAgent,
        bool sendCookie,
        bool forceAuthenticatedProfile)
    {
        lock (UserAgentLock)
        {
            if (requestedUserAgent is not null)
                return new RequestIdentity(requestedUserAgent, null);

            bool useBrowserProfile = automaticUserAgent
                && (forceAuthenticatedProfile || (sendCookie && ShouldSendCookie(url)));
            return useBrowserProfile
                ? new RequestIdentity(authenticatedBrowserProfile.UserAgent, authenticatedBrowserProfile)
                : new RequestIdentity(userAgent, null);
        }
    }

    private static void ApplyRequestIdentity(HttpRequestMessage request, RequestIdentity identity, string url)
    {
        if (identity.BrowserProfile is not null)
        {
            identity.BrowserProfile.Apply(request);
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", IsBilibiliSameSite(url) ? "same-site" : "cross-site");
            return;
        }

        request.Headers.TryAddWithoutValidation("User-Agent", identity.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate");
    }

    private static bool IsBilibiliSameSite(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase));
    }

    private static RequestIdentity? RotateAutomaticIdentity(RequestIdentity failedIdentity)
    {
        BrowserRequestProfile? changedProfile = null;
        Action<BrowserRequestProfile>? persistProfile = null;
        RequestIdentity retryIdentity;

        lock (UserAgentLock)
        {
            if (!automaticUserAgent) return null;
            if (failedIdentity.BrowserProfile is not null)
            {
                if (authenticatedBrowserProfile != failedIdentity.BrowserProfile)
                    return new RequestIdentity(authenticatedBrowserProfile.UserAgent, authenticatedBrowserProfile);

                do
                {
                    changedProfile = BrowserRequestProfile.Create(Random.Shared);
                } while (changedProfile == authenticatedBrowserProfile);
                authenticatedBrowserProfile = changedProfile;
                persistProfile = persistAuthenticatedBrowserProfile;
                retryIdentity = new RequestIdentity(changedProfile.UserAgent, changedProfile);
            }
            else
            {
                if (userAgent != failedIdentity.UserAgent)
                    return new RequestIdentity(userAgent, null);
                userAgent = GenerateDifferentTransportUserAgent(userAgent);
                retryIdentity = new RequestIdentity(userAgent, null);
            }
        }

        if (changedProfile is not null && persistProfile is not null)
        {
            try
            {
                persistProfile(changedProfile);
            }
            catch (Exception ex)
            {
                LogWarn($"保存浏览器请求配置失败，将仅在本次运行中使用新配置。原因：{ex.Message}");
            }
        }
        return retryIdentity;
    }

    private readonly record struct RequestIdentity(
        string UserAgent,
        BrowserRequestProfile? BrowserProfile);

    // 重写重定向处理, 自动跟随多次重定向
    public static async Task<string> GetWebLocationAsync(string url)
    {
        bool sendCookie = ShouldSendCookie(url);
        using var webResponse = (await SendWebRequestAsync(HttpMethod.Head, url, null, sendCookie)).EnsureSuccessStatusCode();
        string location = webResponse.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
        LogDebug("Location: {0}", location);
        return location;
    }

    public static async Task<byte[]> GetPostResponseAsync(string Url, byte[] postData, Dictionary<string, string>? headers = null)
    {
        LogDebug("Post to: {0}, data: {1}", Url, Convert.ToBase64String(postData));

        using ByteArrayContent content = new(postData);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/grpc");

        using HttpRequestMessage request = new()
        {
            RequestUri = new Uri(Url),
            Method = HttpMethod.Post,
            Content = content,
            //Version = HttpVersion.Version20
        };

        if (headers != null)
        {
            foreach (KeyValuePair<string, string> header in headers)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        else
        {
            request.Headers.TryAddWithoutValidation("User-Agent", "Dalvik/2.1.0 (Linux; U; Android 6.0.1; oneplus a5010 Build/V417IR) 6.10.0 os/android model/oneplus a5010 mobi_app/android build/6100500 channel/bili innerVer/6100500 osVer/6.0.1 network/2");
            request.Headers.TryAddWithoutValidation("grpc-encoding", "gzip");
        }

        using HttpResponseMessage response = await AppHttpClient.SendAsync(request, CallCancel.Token);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();

        return bytes;
    }
}
