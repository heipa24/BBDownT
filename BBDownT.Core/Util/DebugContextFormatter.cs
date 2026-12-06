using System.Text.RegularExpressions;

namespace BBDownT.Core.Util;

/// <summary>
/// 把失败时补打的调试缓冲整理成“截断也看得懂”的短文：
/// 1. 最多保留最近若干行，并明确写出省略了多少行；
/// 2. 超长单行保留头尾，并写出中间省略了多少字符；
/// 3. 提取下载上下文、最近请求序列和最后一次响应摘要，放在最前面。
/// </summary>
public static partial class DebugContextFormatter
{
    public const int MaxLines = 50;
    public const int MaxLineChars = 400;
    public const int MaxBodyPreviewChars = 220;
    private const int HeadChars = 280;
    private const int TailChars = 80;

    public static string Format(string? text) => FormatDetailed(text).Text;

    public static (string Text, bool Truncated) FormatDetailed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ("", false);
        }

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] all = normalized.Split('\n');
        int end = all.Length;
        while (end > 0 && string.IsNullOrWhiteSpace(all[end - 1]))
        {
            end--;
        }
        if (end == 0)
        {
            return ("", false);
        }

        int start = Math.Max(0, end - MaxLines);
        bool truncated = start > 0;
        var lines = new List<string>(end - start + 1);
        if (start > 0)
        {
            lines.Add($"（已省略前 {start} 行，仅显示最近 {end - start} 行）");
        }

        for (int i = start; i < end; i++)
        {
            // 下载上下文由 Summarize 单独置顶，避免在最近日志里重复一遍。
            if (all[i].Contains("下载上下文:", StringComparison.Ordinal))
            {
                continue;
            }
            lines.Add(ClampLine(all[i], out bool lineTruncated));
            truncated |= lineTruncated;
        }

        return (string.Join(Environment.NewLine, lines), truncated);
    }

    private static string ClampLine(string line, out bool truncated)
    {
        truncated = false;
        if (line.Length <= MaxLineChars)
        {
            return line;
        }

        truncated = true;
        int omitted = line.Length - HeadChars - TailChars;
        return $"{line[..HeadChars]} …（本行共 {line.Length} 字符，中间省略 {omitted} 字符）… {line[^TailChars..]}";
    }

    /// <summary>
    /// 从缓冲里提取最后一次请求 URL 和最后一次 Response 的 code/message。
    /// 即使后面的正文被截断，这一行也能说明“是在哪个接口、收到了什么”。
    /// </summary>
    public static string Summarize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string[] sourceLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? response = null;
        string? exception = null;
        int lastRequestIndex = -1;
        int lastResponseIndex = -1;
        int lastExceptionIndex = -1;
        for (int i = 0; i < sourceLines.Length; i++)
        {
            string line = sourceLines[i];
            if (TryExtractRequestUrl(line, out _))
            {
                lastRequestIndex = i;
            }
            if (line.Contains("Response:", StringComparison.Ordinal))
            {
                response = line;
                lastResponseIndex = i;
            }
            if (line.Contains("HttpRequestException:", StringComparison.Ordinal)
                || line.Contains("Exception:", StringComparison.Ordinal))
            {
                exception = line;
                lastExceptionIndex = i;
            }
        }

        var contextLines = ExtractContextLines(sourceLines, 8, out int omittedContextLines);
        var requestUrls = ExtractRequestUrls(sourceLines, 5);
        var summaryParts = new List<string>(3);        bool lastRequestHasNoResponse = lastRequestIndex > lastResponseIndex;
        string body = "";
        if (lastRequestHasNoResponse)
        {
            summaryParts.Add("最后一个请求未收到响应");
            if (!string.IsNullOrWhiteSpace(exception) && lastExceptionIndex >= lastRequestIndex)
            {
                string exceptionText = Regex.Replace(exception.Trim(), @"^\[[^\]]+\]\s*-\s*", "");
                summaryParts.Add("异常 " + Shorten(exceptionText, 220));
            }
        }
        else if (!string.IsNullOrEmpty(response))
        {
            Match code = Regex.Match(response, "\"code\"\\s*:\\s*(-?\\d+)");
            Match message = Regex.Match(response, "\"message\"\\s*:\\s*\"([^\"]*)\"");
            if (code.Success)
            {
                string msg = message.Success ? message.Groups[1].Value : "";
                summaryParts.Add(string.IsNullOrEmpty(msg)
                    ? $"最近响应 code={code.Groups[1].Value}"
                    : $"最近响应 code={code.Groups[1].Value} message={msg}");
            }
            body = ExtractResponseBody(response);
        }

        var outputLines = new List<string>();
        if (contextLines.Count > 0)
        {
            outputLines.Add("【下载上下文】");
            if (omittedContextLines > 0)
            {
                outputLines.Add($"（已省略前 {omittedContextLines} 条下载上下文）");
            }
            outputLines.AddRange(contextLines);
        }
        if (requestUrls.Count > 0)
        {
            outputLines.Add("【最近请求】");
            for (int i = 0; i < requestUrls.Count; i++)
            {
                outputLines.Add($"  {i + 1}. {Shorten(requestUrls[i], 400)}");
            }
        }
        if (summaryParts.Count > 0)
        {
            outputLines.Add("摘要: " + string.Join("；", summaryParts));
        }
        if (body.Length > 0)
        {
            outputLines.Add("正文: " + PreviewBody(body, MaxBodyPreviewChars));
        }
        return string.Join(Environment.NewLine, outputLines);
    }

    private static List<string> ExtractContextLines(string[] lines, int max, out int omitted)
    {
        var context = new List<string>();
        foreach (string line in lines)
        {
            int index = line.IndexOf("下载上下文:", StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }

            string value = line[index..].Trim();
            if (!context.Contains(value))
            {
                context.Add(value);
            }
        }

        if (context.Count <= max)
        {
            omitted = 0;
            return context;
        }

        omitted = context.Count - max;
        return context[^max..];
    }

    private static List<string> ExtractRequestUrls(string[] lines, int max)
    {
        var urls = new List<string>();
        foreach (string line in lines)
        {
            if (!TryExtractRequestUrl(line, out string url) || urls.Contains(url))
            {
                continue;
            }
            urls.Add(url);
        }

        return urls.Count <= max ? urls : urls[^max..];
    }

    private static bool TryExtractRequestUrl(string line, out string url)
    {
        const string webMarker = "获取网页内容: Url:";
        const string downloadMarker = "Start downloading:";
        url = "";

        int index = line.IndexOf(webMarker, StringComparison.Ordinal);
        if (index >= 0)
        {
            string rest = line[(index + webMarker.Length)..].Trim();
            int comma = rest.IndexOf(',');
            if (comma >= 0)
            {
                rest = rest[..comma];
            }
            url = rest.Trim();
            return url.Length > 0;
        }

        index = line.IndexOf(downloadMarker, StringComparison.Ordinal);
        if (index >= 0)
        {
            url = line[(index + downloadMarker.Length)..].Trim();
            return url.Length > 0;
        }

        return false;
    }

    private static string ExtractResponseBody(string response)
    {
        const string prefix = "Response:";
        int index = response.IndexOf(prefix, StringComparison.Ordinal);
        return index < 0 ? "" : response[(index + prefix.Length)..].Trim();
    }

    private static string PreviewBody(string body, int max)
    {
        if (body.Length <= max)
        {
            return body;
        }

        int head = max * 3 / 4;
        int tail = max - head;
        int omitted = body.Length - head - tail;
        return $"{body[..head]} …（正文共 {body.Length} 字符，中间省略 {omitted} 字符）… {body[^tail..]}";
    }

    private static string Shorten(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        return value[..max] + "…";
    }
}
