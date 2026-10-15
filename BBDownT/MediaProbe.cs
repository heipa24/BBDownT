using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using BBDownT.Core.Util;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT;

/// <summary>
/// 读取已存在媒体文件的时长/标签/章节, 供 --metadata-only 刷新前校验与刷新时透传使用。
/// 与 MediaOutput(写侧) 相对, 只读; 任何失败都返回 null, 由调用方决定降级还是拒绝。
/// </summary>
internal static class MediaProbe
{
    internal static string FFPROBE = "ffprobe";

    // 容器/流级的技术性标签不该被当成用户数据带回输出文件
    private static readonly HashSet<string> ignoredTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "encoder", "major_brand", "minor_version", "compatible_brands", "handler_name"
    };

    internal sealed record Tag(string Key, string Value);

    /// <param name="IndexInType">按 codec_type 分组的序号, 即 ffmpeg 的 v:N/a:N/s:N, 不是 ffprobe 的 index</param>
    /// <param name="CodecName">ffprobe 的 codec_name(mjpeg/hdmv_pgs_subtitle/...), 未知编码为空</param>
    /// <param name="AttachedPic">该视频流是封面而非正片</param>
    internal sealed record StreamTag(string CodecType, int IndexInType, List<Tag> Tags,
        string CodecName = "", bool AttachedPic = false)
    {
        /// <summary>取这条流上的标签(不区分大小写); 缺失或空白返回 null。</summary>
        internal string? TagValue(string key) =>
            Tags.FirstOrDefault(tag => string.Equals(tag.Key, key, StringComparison.OrdinalIgnoreCase)) is
                { } found && !string.IsNullOrWhiteSpace(found.Value) ? found.Value : null;
    }

    internal sealed record FileTags(double DurationSeconds, List<Tag> FormatTags, List<StreamTag> Streams, List<ViewPoint> Chapters)
    {
        /// <summary>按容器标签键取用户数据(不区分大小写); 缺失或空白返回 null。</summary>
        internal string? FormatTag(string key) =>
            FormatTags.FirstOrDefault(tag => string.Equals(tag.Key, key, StringComparison.OrdinalIgnoreCase)) is
                { } found && !string.IsNullOrWhiteSpace(found.Value) ? found.Value : null;

        internal IEnumerable<StreamTag> StreamsOf(string codecType) =>
            Streams.Where(stream => string.Equals(stream.CodecType, codecType, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 取容器总时长(秒); ffprobe 不可用或读不出时返回 null
    /// </summary>
    internal static double? DurationSeconds(string path, Func<string[], string?>? read = null)
    {
        var json = Probe(path, ["format=duration"], read);
        if (json is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ReadDuration(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 一次取回时长、容器标签、各流标签(含编码名与封面标记)与章节, 免得刷新流程重复拉起 ffprobe。
    /// 抽封面/抽字幕要用 codec_name 与 disposition.attached_pic, 这两项只有本地导出模式用得到,
    /// 但探测必须与 ReadTags 同源: 另起一次探测就会有第二份"按类型分组的序号", 一旦与这里漂号,
    /// -map 0:v:N 就会抽错流, 而指纹比对看不出来。
    /// </summary>
    internal static FileTags? ReadTags(string path, Func<string[], string?>? read = null)
    {
        var json = Probe(path,
            ["format=duration", "format_tags", "stream=index,codec_name,codec_type", "stream_tags",
             "stream_disposition=attached_pic", "chapter=start_time,end_time", "chapter_tags"],
            read);
        if (json is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var streams = new List<StreamTag>();
            var perType = new Dictionary<string, int>();
            foreach (var stream in Children(root, "streams"))
            {
                var type = stream.TryGetProperty("codec_type", out var found) ? found.GetString() ?? "" : "";
                var codec = stream.TryGetProperty("codec_name", out var name) ? name.GetString() ?? "" : "";
                perType.TryGetValue(type, out var ordinal);
                perType[type] = ordinal + 1;
                streams.Add(new StreamTag(type, ordinal, TagsOf(stream), codec, IsFlagSet(stream, "attached_pic")));
            }
            var chapters = new List<ViewPoint>();
            foreach (var chapter in Children(root, "chapters"))
            {
                chapters.Add(new ViewPoint
                {
                    title = FirstTagValue(chapter, "title") ?? "",
                    start = (int)Math.Round(ParseSeconds(chapter, "start_time")),
                    end = (int)Math.Round(ParseSeconds(chapter, "end_time"))
                });
            }
            return new FileTags(ReadDuration(root) ?? 0, TagsOf(Child(root, "format")), streams, chapters);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Probe(string path, string[] entries, Func<string[], string?>? read)
    {
        read ??= RunFfprobe;
        var args = new List<string>
        {
            "-v", "error", "-hide_banner",
            "-show_entries", string.Join(":", entries),
            "-of", "json", "--", path
        };
        var output = read(args.ToArray());
        return string.IsNullOrWhiteSpace(output) ? null : output;
    }

    private static double? ReadDuration(JsonElement root)
    {
        var format = Child(root, "format");
        return format.TryGetProperty("duration", out var duration)
            && double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 ? seconds : null;
    }

    private static List<Tag> TagsOf(JsonElement node)
    {
        var tags = new List<Tag>();
        if (Child(node, "tags") is not { ValueKind: JsonValueKind.Object } found) return tags;
        foreach (var tag in found.EnumerateObject())
        {
            if (ignoredTags.Contains(tag.Name) || tag.Value.ValueKind != JsonValueKind.String) continue;
            tags.Add(new Tag(tag.Name, tag.Value.GetString()!));
        }
        return tags;
    }

    private static string? FirstTagValue(JsonElement node, string key) =>
        TagsOf(node).FirstOrDefault(tag => string.Equals(tag.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>
    /// 读 stream.disposition 里的一个开关。没有 disposition 对象就是没设过——注意 JsonElement.TryGetProperty
    /// 在未初始化的节点上会直接抛异常而不是返回 false, 所以必须先看 ValueKind(老文件与别的 -show_entries
    /// 调用方都不会带这个对象来)。数字与字符串两种写法都认, 老 ffprobe 输出过 "attached_pic": "1"。
    /// </summary>
    private static bool IsFlagSet(JsonElement stream, string name)
    {
        var disposition = Child(stream, "disposition");
        if (disposition.ValueKind != JsonValueKind.Object
            || !disposition.TryGetProperty(name, out var value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.Number => !value.TryGetInt32(out var number) || number != 0,
            JsonValueKind.String => int.TryParse(value.GetString(), out var text) ? text != 0
                : bool.TryParse(value.GetString(), out var flag) && flag,
            _ => false
        };
    }

    private static double ParseSeconds(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value)
        && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;

    private static JsonElement Child(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value)
        && value.ValueKind != JsonValueKind.Null ? value : default;

    private static IEnumerable<JsonElement> Children(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? RunFfprobe(string[] args)
    {
        try
        {
            using var process = new Process();
            process.StartInfo.FileName = FFPROBE;
            foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            // ffprobe 输出 UTF-8; 不显式指定会按系统代码页解码, 中文标题会乱码
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            if (!process.Start()) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var deadline = Environment.TickCount64 + 10_000;
            while (!process.WaitForExit(200))
            {
                // Ctrl+C 不该为了读一次时长干等满看门狗
                if (CallCancel.Token.IsCancellationRequested)
                {
                    KillSilently(process);
                    throw new OperationCanceledException("ffprobe 已按 Ctrl+C 中断");
                }
                if (Environment.TickCount64 <= deadline) continue;
                KillSilently(process);
                return null;
            }
            return process.ExitCode == 0 ? output.Result : null;
        }
        // 中断不是"探测失败", 要冒到顶层的 130 收尾, 不能被这里降级成 null
        catch (Exception) when (!CallCancel.Token.IsCancellationRequested)
        {
            // ffprobe 缺失/无权限都不该让刷新流程崩成未捕获异常
            return null;
        }
    }

    private static void KillSilently(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        catch { }
    }
}
