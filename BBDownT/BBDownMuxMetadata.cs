using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.Core.Util.SubUtil;

namespace BBDownT;

/// <summary>
/// 一次元数据封装所需的全部入参，且已经与磁盘现状对齐（封面/字幕存在与否在这里定死）。
/// <see cref="Program.ApplyMetadataFromSidecar"/> 与 <see cref="MetadataFingerprint"/> 共用一份，
/// 免得两处各自判定"这集到底有没有封面可封"。
/// </summary>
/// <param name="CoverPath">空串表示本次不附封面。</param>
/// <param name="Subtitles">本次要封装的字幕轨（已按磁盘现状筛掉不存在/空文件的）。</param>
internal readonly record struct MuxPlan(string Desc, string Title, string Author, string EpisodeId,
    string Lang, long PubTime, bool SimplyMux, bool AudioOnly, bool HasCover, string CoverPath,
    IReadOnlyList<Subtitle> Subtitles, IReadOnlyList<ViewPoint> Chapters, MediaProbe.FileTags Preserved);

/// <summary>
/// 一条元数据写入。<see cref="Stream"/> 为空串表示容器级, 否则是 ffmpeg 的流选择器(v:0 / a:1 / s:0)。
/// </summary>
internal readonly record struct MetadataWrite(string Stream, string Key, string Value);

/// <summary>
/// ffmpeg 元数据写入的单一来源。
///
/// 同一份规则既渲染成实际下发的 -metadata / -metadata:s:X:N 参数, 也被
/// <see cref="MetadataFingerprint"/> 用来推算"封装完成后文件应该长成什么样"。
/// 两处若各写一份, 指纹就可能以为已经一致而跳过写回, 实际却漏更新——所以必须同源。
/// </summary>
internal static class BBDownMuxMetadata
{
    /// <summary>
    /// 字幕是否"可用"必须与真正封装时同一套判定, 否则指纹会拿不存在的字幕去比对。
    /// </summary>
    internal static List<Subtitle> UsableSubtitles(IReadOnlyList<Subtitle>? subs) =>
        subs?.Where(subtitle => File.Exists(subtitle.path) && File.ReadAllText(subtitle.path) != "").ToList() ?? [];

    /// <summary>
    /// 容器级文本标签; --simply-mux 本来就不写这些标签。
    /// </summary>
    internal static List<MetadataWrite> BuildContainerWrites(string desc, string title, string author,
        string episodeId, string lang, long pubTime, bool simplyMux)
    {
        var writes = new List<MetadataWrite>();
        if (simplyMux) return writes;
        writes.Add(new MetadataWrite("", "title", episodeId == "" ? title : episodeId));
        writes.Add(new MetadataWrite("", "comment", desc));
        if (lang != "") writes.Add(new MetadataWrite("a:0", "language", lang));
        writes.Add(new MetadataWrite("", "description", desc));
        if (!string.IsNullOrEmpty(author)) writes.Add(new MetadataWrite("", "artist", author));
        if (episodeId != "") writes.Add(new MetadataWrite("", "album", title));
        if (pubTime != 0)
        {
            writes.Add(new MetadataWrite("", "creation_time",
                DateTimeOffset.FromUnixTimeSeconds(pubTime).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ")));
        }
        return writes;
    }

    /// <summary>
    /// 把原文件已有的容器/流级标签显式写回。刷新用 -map_metadata -1 关闭了继承,
    /// 而音频语言、字幕标题这些信息在接口只返回试看片段时拿不回来, 不补就会把原文件的标签清成 und。
    /// selector 必须跟着 -map 的同一套规则, 见 BBDownTMuxer.UpdateMetadata 的映射段。
    /// </summary>
    internal static List<MetadataWrite> BuildPreservedWrites(MediaProbe.FileTags? preserved, bool hasPic,
        bool audioOnly, int newSubtitleCount, bool simplyMux)
    {
        var writes = new List<MetadataWrite>();
        // --simply-mux 本来就不写描述/作者这类标签, 透传也保持关闭
        if (preserved is null || simplyMux) return writes;

        foreach (var tag in preserved.FormatTags)
            writes.Add(new MetadataWrite("", tag.Key, tag.Value));

        foreach (var stream in preserved.Streams)
        {
            string? selector = stream.CodecType switch
            {
                // 纯音频换封面时不映射任何输入视频流
                "video" when audioOnly && hasPic => null,
                // 换封面只留主视频流, 旧封面流连同它的标签一起丢
                "video" when hasPic && stream.IndexInType > 0 => null,
                "video" => "v",
                "audio" => "a",
                // 有新字幕时旧字幕流不再映射, 其标签也不该套到新字幕头上
                "subtitle" when newSubtitleCount == 0 => "s",
                _ => null,
            };
            if (selector is null) continue;
            foreach (var tag in stream.Tags)
            {
                // mp4 把字幕轨的标题读成 name, 但只认 title 这个写入键
                var key = tag.Key.Equals("name", StringComparison.OrdinalIgnoreCase) ? "title" : tag.Key;
                writes.Add(new MetadataWrite($"{selector}:{stream.IndexInType}", key, tag.Value));
            }
        }
        return writes;
    }

    /// <summary>本次新封装进去的字幕轨标签, 顺序即输出流顺序。</summary>
    internal static List<MetadataWrite> BuildSubtitleWrites(IReadOnlyList<Subtitle> usableSubs)
    {
        var writes = new List<MetadataWrite>();
        for (var i = 0; i < usableSubs.Count; i++)
        {
            var code = GetSubtitleCode(usableSubs[i].lan);
            writes.Add(new MetadataWrite($"s:{i}", "title", code.Item2));
            writes.Add(new MetadataWrite($"s:{i}", "language", code.Item1));
        }
        return writes;
    }

    /// <summary>
    /// 一次刷新的全部写入, 顺序 = 字幕 -> 透传 -> 接口新值, 与 UpdateMetadata 下发给 ffmpeg 的顺序一致
    /// (同键由后出现的胜出)。写回与指纹比对都从这里取, 两者不可能脱钩。
    /// </summary>
    internal static List<MetadataWrite> BuildRefreshWrites(MuxPlan plan)
    {
        var writes = new List<MetadataWrite>();
        writes.AddRange(BuildSubtitleWrites(plan.Subtitles));
        writes.AddRange(BuildPreservedWrites(plan.Preserved, plan.HasCover, plan.AudioOnly,
            plan.Subtitles.Count, plan.SimplyMux));
        writes.AddRange(BuildContainerWrites(plan.Desc, plan.Title, plan.Author, plan.EpisodeId,
            plan.Lang, plan.PubTime, plan.SimplyMux));
        return writes;
    }

    /// <summary>
    /// 渲染成 ffmpeg 参数。同键的胜出规则由出现顺序决定, 因此这里必须保持调用方给的顺序。
    /// </summary>
    internal static List<string> Render(IReadOnlyList<MetadataWrite> writes)
    {
        var args = new List<string>();
        foreach (var write in writes)
        {
            if (write.Stream.Length == 0)
            {
                args.AddRange(["-metadata", $"{write.Key}={write.Value}"]);
                continue;
            }
            args.AddRange([$"-metadata:s:{write.Stream}", $"{write.Key}={write.Value}"]);
        }
        return args;
    }
}
