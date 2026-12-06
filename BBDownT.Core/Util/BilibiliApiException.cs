using System.Text.Json;

namespace BBDownT.Core.Util;

/// <summary>
/// B 站业务接口返回了非 0 的 code。
/// 把 code 和服务端 message 原样带到上层，避免再靠异常文本猜是 62002、62012 还是 -404。
/// </summary>
public sealed class BilibiliApiException : Exception
{
    public int Code { get; }

    public string ServerMessage { get; }

    public string Api { get; }

    public BilibiliApiException(string context, int code, string? serverMessage, string api)
        : base($"{context}: 接口返回 {code} {(string.IsNullOrWhiteSpace(serverMessage) ? "(无消息)" : serverMessage.Trim())}")
    {
        Code = code;
        ServerMessage = serverMessage?.Trim() ?? "";
        Api = api;
    }

    /// <summary>
    /// code 缺失或为 0 时放行；否则抛出带 code 的异常。
    /// 只负责识别业务错误，不解释具体含义，62002/62012/-404 的分流留给调用方。
    /// </summary>
    public static void ThrowIfError(JsonElement root, string context, string api)
    {
        if (!TryReadCode(root, out int code) || code == 0)
        {
            return;
        }

        string message = "";
        if (root.TryGetProperty("message", out JsonElement messageNode)
            && messageNode.ValueKind == JsonValueKind.String)
        {
            message = messageNode.GetString() ?? "";
        }
        else if (root.TryGetProperty("msg", out JsonElement msgNode)
            && msgNode.ValueKind == JsonValueKind.String)
        {
            // 部分接口用 msg 字段返回错误信息，兜底读取，避免默认分支丢掉服务端原文。
            message = msgNode.GetString() ?? "";
        }

        throw new BilibiliApiException(context, code, message, api);
    }

    private static bool TryReadCode(JsonElement root, out int code)
    {
        code = 0;
        if (!root.TryGetProperty("code", out JsonElement codeNode))
        {
            return false;
        }

        if (codeNode.ValueKind == JsonValueKind.Number)
        {
            return codeNode.TryGetInt32(out code);
        }

        return codeNode.ValueKind == JsonValueKind.String
            && int.TryParse(codeNode.GetString(), out code);
    }
}
