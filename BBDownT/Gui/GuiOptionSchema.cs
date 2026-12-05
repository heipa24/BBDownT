using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Linq;
using System.Reflection;

namespace BBDownT.Gui;

/// <summary>页面上的一项参数。字段直接取自实际解析用的 Option 实例, 不另抄一份文案。</summary>
internal sealed record GuiOptionInfo(
    string Name,
    string[] Aliases,
    string Kind,
    string Control,
    string Description,
    bool UdOnly,
    bool UdBlocked,
    string Group,
    string Default,
    string UdDefault);

internal static class GuiOptionSchema
{
    /// <summary>追更会在 Validate 里直接拒绝的参数: 页面把它们从 ud 表单里去掉, 而不是让用户提交后才报错。</summary>
    private static readonly HashSet<string> UdBlockedNames = new(StringComparer.Ordinal)
    {
        "interactive", "video-only", "audio-only", "sub-only", "cover-only", "download-all"
    };

    internal static IReadOnlyList<GuiOptionInfo> Describe()
    {
        var defaults = new MyOption();
        var result = new List<GuiOptionInfo>();
        foreach (var option in CommandLineInvoker.OptionInstances)
        {
            if (option.IsHidden) continue;
            var type = OptionValueType(option);
            // 选轨项按分P重复出现, 由页面的轨道区生成, 不作为普通文本框出现。
            if (type == typeof(string[])) continue;
            var kind = type == typeof(bool) ? "bool" : type == typeof(int) ? "int" : "string";
            var name = option.Name;
            result.Add(new GuiOptionInfo(
                name,
                option.Aliases.ToArray(),
                kind,
                ControlOf(name),
                option.Description ?? "",
                CommandLineInvoker.IsUpdateDownloadedOnly(option),
                UdBlockedNames.Contains(name),
                GroupOf(name),
                DefaultOf(defaults, name),
                UdDefaultOf(defaults, name)));
        }
        return result;
    }

    private static Type OptionValueType(Option option)
    {
        var type = option.GetType();
        if (!type.IsGenericType) return typeof(string);
        var arguments = type.GetGenericArguments();
        return arguments.Length == 1 ? arguments[0] : typeof(string);
    }

    private static string ControlOf(string name) => name switch
    {
        "cookie" or "access-token" => "secret",
        "file-pattern" or "multi-file-pattern" => "template",
        "work-dir" or "scratch-dir" or "ffmpeg-path" or "mp4box-path" or "aria2c-path" or "config-file" => "path",
        _ => "text"
    };

    private static string GroupOf(string name) => name switch
    {
        "use-tv-api" or "use-app-api" or "use-intl-api" or "encoding-priority" or "dfn-priority"
            or "video-ascending" or "audio-ascending" or "hide-streams" or "show-all" or "only-show-info"
            or "audio-language" or "language" or "subtitle-language" or "ai-subtitle-policy" or "skip-ai"
            => "接口与画质",
        "select-page" or "select-series" or "interactive" or "download-all"
            or "delay-per-page" or "delay-per-video"
            => "内容选择",
        "work-dir" or "file-pattern" or "multi-file-pattern" or "force-http" or "multi-thread"
            or "use-aria2c" or "no-aria2" or "aria2c-args" or "aria2c-path" or "ffmpeg-path" or "mp4box-path"
            or "upos-host" or "force-replace-host" or "allow-pcdn" or "save-archives-to-file"
            => "下载与输出",
        "skip-mux" or "no-faststart" or "simply-mux" or "skip-subtitle" or "skip-cover"
            or "sub-only" or "cover-only" or "danmaku-only" or "download-danmaku" or "download-danmaku-formats"
            => "产物",
        "metadata-only" or "metadata-export" or "metadata-export-local" or "metadata-apply"
            or "concurrent-mux" or "scratch-dir" or "json-only" or "new-seasons"
            => "元数据（仅 ud）",
        "cookie" or "access-token" or "user-agent" or "host" or "ep-host" or "tv-host" or "area"
            => "网络与凭据",
        _ => "其他"
    };

    private static string DefaultOf(MyOption defaults, string name)
    {
        var property = typeof(MyOption).GetProperty(
            ToPascal(name), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (property is null) return "";
        var value = property.GetValue(defaults);
        return value switch
        {
            null => "",
            bool flag => flag ? "true" : "false",
            _ => value.ToString() ?? ""
        };
    }

    /// <summary>
    /// ud 的 binder 会把没写 --delay-per-video 的默认值改成目录间 3 秒;
    /// 页面按命令分别显示, 否则追更页会写着 10、实际只等 3。
    /// </summary>
    private static string UdDefaultOf(MyOption defaults, string name) =>
        name == "delay-per-video"
            ? UpdateDownloaded.DefaultDirectoryDelaySeconds.ToString()
            : DefaultOf(defaults, name);

    internal static string ToPascal(string name) =>
        string.Concat(name.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
