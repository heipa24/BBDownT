using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Linq;

namespace BBDownT.Gui;

/// <summary>页面提交的表单。Options 的键是选项的规范名(不带 --), 值是字符串; bool 写 "true"/"false"。</summary>
internal sealed class GuiRunRequest
{
    public string Command { get; set; } = "download";
    public string? Url { get; set; }
    public string? Dir { get; set; }
    public Dictionary<string, string?>? Options { get; set; }
    public GuiTrackSelection? Tracks { get; set; }
}

internal sealed class GuiTrackSelection
{
    /// <summary>页号 -> 视频轨道下标。</summary>
    public Dictionary<string, int>? Video { get; set; }
    public Dictionary<string, int>? Audio { get; set; }
    /// <summary>页号 -> 字幕 id 列表; 空数组表示这一P不要字幕。</summary>
    public Dictionary<string, string[]>? Subtitles { get; set; }
}

internal sealed record GuiBuiltCommand(string[] Argv, string Echo);

/// <summary>
/// 表单 -> 命令行。只有这一处知道页面字段怎么变成参数, /api/validate 与 /api/run 共用同一份结果,
/// 因此"预览的那行命令"与实际执行的一定是同一串 argv。
/// </summary>
internal static class GuiCommandLine
{
    internal const string ExecutableName = "BBDownT";

    internal static GuiBuiltCommand? Build(GuiRunRequest request, out string? error)
    {
        error = null;
        var argv = new List<string>();
        var command = (request.Command ?? "").Trim();
        switch (command)
        {
            case "download":
                if (string.IsNullOrWhiteSpace(request.Url))
                {
                    error = "缺少视频地址";
                    return null;
                }
                argv.Add(request.Url.Trim());
                break;
            case "update-downloaded":
                argv.Add("ud");
                if (!string.IsNullOrWhiteSpace(request.Dir)) argv.Add(request.Dir.Trim());
                break;
            case "update":
                argv.Add("--update");
                break;
            case "migrate":
                argv.Add("--migrate");
                break;
            default:
                error = $"未知命令: {request.Command}";
                return null;
        }

        var options = request.Options ?? new Dictionary<string, string?>();
        if (command is "update" or "migrate")
        {
            if (options.Count > 0)
            {
                error = "--update/--migrate 需要单独使用, 不能与任何参数一起传入";
                return null;
            }
            if (request.Tracks is not null)
            {
                error = "--update/--migrate 不接受选轨参数";
                return null;
            }
            return new GuiBuiltCommand(argv.ToArray(), Render(argv));
        }

        // 与 SeriesBatchDownload.ValidateOptions 保持同一套入口规则: -S 的选集写在值里, 不能再叠加全局 -p。
        if (HasValue(options, "select-series") && HasValue(options, "select-page"))
        {
            error = "-S/--select-series 与 -p/--select-page 不能同时使用: 每个季的选集请写进 -S 的值, 如 -S \"季名=1-3\"";
            return null;
        }

        var schema = GuiOptionSchema.Describe().ToDictionary(item => item.Name, StringComparer.Ordinal);
        foreach (var pair in options)
        {
            if (!schema.TryGetValue(pair.Key, out var info))
            {
                error = $"无法识别的参数: {pair.Key}";
                return null;
            }
            if (info.UdOnly && command == "download")
            {
                error = $"--{info.Name} 只能配合 ud 子命令使用";
                return null;
            }
            if (info.UdBlocked && command == "update-downloaded")
            {
                error = $"--{info.Name} 不能与 ud 同时使用";
                return null;
            }
            var value = pair.Value;
            if (info.Kind == "bool")
            {
                if (value is null) continue;
                var on = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                if (on == (info.Default == "true")) continue; // 与默认一致: 不写进命令行
                argv.Add(on ? $"--{info.Name}" : $"--{info.Name}=false");
                continue;
            }
            if (string.IsNullOrWhiteSpace(value)) continue;
            // 分P/系列选择统一写成 -p/-S, 与 README/CLI 示例一致; argv 本身也用它, 预览不会和执行脱节。
            argv.Add(info.Name switch
            {
                "select-page" => "-p",
                "select-series" => "-S",
                _ => "--" + info.Name
            });
            argv.Add(value);
        }

        if (request.Tracks is not null)
        {
            if (command != "download")
            {
                error = "选轨参数只能用于单次下载";
                return null;
            }
            AppendTracks(argv, request.Tracks);
        }

        return new GuiBuiltCommand(argv.ToArray(), Render(argv));
    }

    private static void AppendTracks(List<string> argv, GuiTrackSelection tracks)
    {
        var video = (tracks.Video ?? new Dictionary<string, int>())
            .Where(pair => TryPage(pair.Key, out _))
            .OrderBy(pair => int.Parse(pair.Key))
            .Select(pair => TrackSelection.VideoEntry(int.Parse(pair.Key), pair.Value))
            .ToArray();
        if (video.Length > 0)
        {
            argv.Add("--select-video");
            argv.Add(string.Join(';', video));
        }
        var audio = (tracks.Audio ?? new Dictionary<string, int>())
            .Where(pair => TryPage(pair.Key, out _))
            .OrderBy(pair => int.Parse(pair.Key))
            .Select(pair => TrackSelection.AudioEntry(int.Parse(pair.Key), pair.Value))
            .ToArray();
        if (audio.Length > 0)
        {
            argv.Add("--select-audio");
            argv.Add(string.Join(';', audio));
        }
        var subtitles = (tracks.Subtitles ?? new Dictionary<string, string[]>())
            .Where(pair => TryPage(pair.Key, out _))
            .OrderBy(pair => int.Parse(pair.Key))
            .Select(pair => TrackSelection.SubtitleEntry(int.Parse(pair.Key), pair.Value ?? []))
            .ToArray();
        if (subtitles.Length > 0)
        {
            argv.Add("--select-subtitle");
            argv.Add(string.Join(';', subtitles));
        }
    }

    private static bool HasValue(IReadOnlyDictionary<string, string?> options, string name) =>
        options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value);

    private static bool TryPage(string key, out int page) => int.TryParse(key, out page) && page > 0;

    /// <summary>
    /// 用与真正执行完全相同的命令树解析一次。System.CommandLine 的连字符/布尔取值/枚举校验都在这里,
    /// 页面因此不必自己维护一套规则。
    /// </summary>
    internal static string? Validate(RootCommand rootCommand, string command, string[] argv)
    {
        if (command is "update" or "migrate") return null;
        var result = rootCommand.Parse(argv);
        var errors = result.Errors.Select(item => item.Message).ToArray();
        return errors.Length == 0 ? null : string.Join(Environment.NewLine, errors);
    }

    /// <summary>
    /// 终端回显: 单引号/双引号都按 "外层双引号 + 内部双引号翻倍" 处理,
    /// cmd 与 PowerShell 都能把它当一个参数读回来。含空格或 shell 元字符时整体加引号。
    /// </summary>
    internal static string Render(IEnumerable<string> argv)
    {
        var parts = new List<string> { ExecutableName };
        parts.AddRange(argv.Select(Quote));
        return string.Join(' ', parts);
    }

    private static string Quote(string value)
    {
        if (value.Length == 0) return "\"\"";
        var needsQuote = value.Any(ch => char.IsWhiteSpace(ch) || "\"';|&<>$`()".Contains(ch));
        return needsQuote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
