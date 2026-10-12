using System;
using System.Collections.Generic;
using System.Linq;

namespace BBDownT;

/// <summary>
/// 判断"按 sidecar 写回一次之后，文件是不是就已经是这个结果了"。
///
/// 期望值不是另写一份规则，而是直接取 <see cref="BBDownTMuxer.BuildUpdateWrites"/>——那正是
/// UpdateMetadata 下发给 ffmpeg 的 -metadata 参数序列。两处不同源的话，指纹以为"已一致"而跳过写回，
/// 实际却漏更新，这是本文件存在的唯一理由。
///
/// 比对方向是"期望 ⊆ 现状"：现状里多出来的键（例如 ffmpeg 自动给每条轨道补的 creation_time）不算不符，
/// 只有期望值缺失或不等才重写；期望里点名的那条流必须在现状里存在，否则按待办处理。
/// 章节要求全等——写回是整体替换章节，差一个就是真的还没写。
/// 任何不确定（探测失败、时长不符、数量对不上）一律返回不匹配，保守重写。
/// </summary>
internal static class MetadataFingerprint
{
    internal readonly record struct Verdict(bool Matched, string Reason);

    private static readonly Dictionary<string, string> CodecBySelector = new()
    {
        ["v"] = "video",
        ["a"] = "audio",
        ["s"] = "subtitle"
    };

    internal static Verdict Compare(MetadataSidecar sidecar, MediaProbe.FileTags? current)
    {
        if (current is null) return new Verdict(false, "读不到现有文件的标签");
        if (sidecar.DurationSeconds > 0 && Math.Abs(current.DurationSeconds - sidecar.DurationSeconds) > 0.5)
            return new Verdict(false, $"时长与导出时不符({current.DurationSeconds:F1}s / {sidecar.DurationSeconds:F1}s)");

        var plan = sidecar.BuildMuxPlan();

        // --simply-mux 会关掉继承又不写任何标签, 于是"已经一致"等于"文件里本来就没用户标签";
        // 只比对期望集合在这里不够用, 期望集是空的。
        if (plan.SimplyMux)
        {
            if (current.FormatTags.Count > 0)
                return new Verdict(false, "--simply-mux 要求清空容器标签, 现文件仍带标签");
            if (current.Streams.Any(stream => stream.Tags.Any(tag => !IsPlaceholderTag(tag))))
                return new Verdict(false, "--simply-mux 要求清空流标签, 现文件仍带标签");
        }

        var counts = CountByCodec(current);
        int Actual(string codec) => counts.TryGetValue(codec, out var found) ? found : 0;
        // 数量只在"本次会主动增删流"时才是约束: 有封面时 -map 0:v:0 只留主流再加新封面,
        // 有新字幕时旧字幕流整体丢弃; 反之 -map 0:v?/0:a?/0:s? 原样搬运, 拿导出时的快照去要求现状只会误判。
        if (plan.HasCover)
        {
            var expectedVideo = plan.AudioOnly ? 1 : 2;
            if (Actual("video") != expectedVideo)
                return new Verdict(false, $"视频流数量不符(现 {Actual("video")}, 写回后应为 {expectedVideo})");
        }
        if (plan.Subtitles.Count > 0 && Actual("subtitle") != plan.Subtitles.Count)
            return new Verdict(false, $"字幕轨数量不符(现 {Actual("subtitle")}, 写回后应为 {plan.Subtitles.Count})");

        var chapters = sidecar.Chapters;
        if (chapters.Count != current.Chapters.Count)
            return new Verdict(false, $"章节数不符(现 {current.Chapters.Count}, 期望 {chapters.Count})");
        for (var i = 0; i < chapters.Count; i++)
        {
            var want = chapters[i];
            var have = current.Chapters[i];
            if (!string.Equals(want.title, have.title, StringComparison.Ordinal)
                || want.start != have.start || want.end != have.end)
            {
                return new Verdict(false, $"第 {i + 1} 个章节不符(现 [{have.start},{have.end}] {have.title}, 期望 [{want.start},{want.end}] {want.title})");
            }
        }

        // 同键后写覆盖先写, 与 ffmpeg 一致地折叠成最终期望值
        var containerWanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var streamWanted = new Dictionary<(string, int), Dictionary<string, string>>();
        foreach (var write in BBDownMuxMetadata.BuildRefreshWrites(plan))
        {
            if (write.Stream.Length == 0)
            {
                containerWanted[write.Key] = write.Value;
                continue;
            }
            var parts = write.Stream.Split(':', 2);
            if (parts.Length != 2 || !int.TryParse(parts[1], out var index) || !CodecBySelector.ContainsKey(parts[0]))
                return new Verdict(false, "无法解析期望的流选择器");
            if (!streamWanted.TryGetValue((CodecBySelector[parts[0]], index), out var bucket))
            {
                bucket = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                streamWanted[(CodecBySelector[parts[0]], index)] = bucket;
            }
            bucket[write.Key] = write.Value;
        }

        var currentContainer = current.FormatTags
            .GroupBy(tag => tag.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in containerWanted)
        {
            if (!currentContainer.TryGetValue(key, out var have))
                return new Verdict(false, $"缺少容器标签 {key}");
            if (!ValuesEqual(value, have))
                return new Verdict(false, $"容器标签 {key} 不符");
        }

        // 期望点名的每条流都必须在现状里, 否则写回才可能把它补出来
        var present = current.Streams
            .Select(stream => (stream.CodecType, stream.IndexInType))
            .ToHashSet();
        foreach (var pair in streamWanted)
        {
            if (!present.Contains(pair.Key))
                return new Verdict(false, $"缺少 {pair.Key.Item1}:{pair.Key.Item2} 这条流");

            var stream = current.Streams.Single(candidate =>
                candidate.CodecType == pair.Key.Item1 && candidate.IndexInType == pair.Key.Item2);
            // mp4 把字幕轨标题读成 name, 写出只认 title
            var actual = stream.Tags
                .GroupBy(tag => tag.Key.Equals("name", StringComparison.OrdinalIgnoreCase) ? "title" : tag.Key,
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
            foreach (var (wantedKey, wantedValue) in pair.Value)
            {
                if (!actual.TryGetValue(wantedKey, out var have))
                    return new Verdict(false, $"{pair.Key.Item1}:{pair.Key.Item2} 缺少标签 {wantedKey}");
                if (!ValuesEqual(wantedValue, have))
                    return new Verdict(false, $"{pair.Key.Item1}:{pair.Key.Item2} 的 {wantedKey} 不符");
            }
        }

        return new Verdict(true,
            $"容器标签 {containerWanted.Count} 项、流标签 {streamWanted.Sum(pair => pair.Value.Count)} 项、"
            + $"章节 {chapters.Count} 个全部一致");
    }

    private static Dictionary<string, int> CountByCodec(MediaProbe.FileTags tags) =>
        tags.Streams.GroupBy(stream => stream.CodecType).ToDictionary(group => group.Key, group => group.Count());

    /// <summary>
    /// mp4 没有"语言为空"这个表示, ffmpeg 一律补 und。把 und/空当作占位而非用户标签,
    /// 否则 --simply-mux 的文件永远"仍带标签", 每次都白重写一遍。
    /// </summary>
    private static bool IsPlaceholderTag(MediaProbe.Tag tag) =>
        string.Equals(tag.Key, "language", StringComparison.OrdinalIgnoreCase)
        && (tag.Value.Length == 0 || tag.Value.Equals("und", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// creation_time 由 ffmpeg 按容器 timescale 取整, 可能与写出的值差若干微秒, 解析成时刻后留 1 秒容差;
    /// 其余值按字面比较(标签内容是我们自己写进去的字符串)。
    /// </summary>
    private static bool ValuesEqual(string wanted, string actual)
    {
        if (string.Equals(wanted, actual, StringComparison.Ordinal)) return true;
        return DateTimeOffset.TryParse(wanted, out var want)
            && DateTimeOffset.TryParse(actual, out var have)
            && (want - have).Duration() < TimeSpan.FromSeconds(1);
    }
}
