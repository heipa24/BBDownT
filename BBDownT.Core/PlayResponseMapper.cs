using System.Text.Json;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Core;

internal static class PlayResponseMapper
{
    // 章节标题: 实测 WEB 番剧接口只给片头/片尾两类分段, 其余空隙统称 Main
    private const string MainChapterTitle = "Main";

    // 接口的 start/end 是秒, 与 timelength/1000 取整后可能只差 1 秒, 短于该值的空隙不值得成为一个章节
    private const int MinGapSeconds = 2;

    internal static void MapIntl(
        JsonElement documentRoot,
        ParsedResult parsedResult,
        Func<string, bool> isExcludedUrl)
    {
        var videoInfo = documentRoot.GetProperty("data").GetProperty("video_info");
        var duration = videoInfo.GetProperty("timelength").GetInt32() / 1000;
        foreach (var stream in videoInfo.GetProperty("stream_list").EnumerateArray())
        {
            if (!stream.TryGetProperty("dash_video", out var dashVideo)
                || string.IsNullOrEmpty(dashVideo.GetProperty("base_url").ToString()))
            {
                continue;
            }
            var videoId = stream.GetProperty("stream_info").GetProperty("quality").ToString();
            var video = new Video
            {
                dur = duration,
                id = videoId,
                dfn = Config.qualitys[videoId],
                bandwith = Convert.ToInt64(dashVideo.GetProperty("bandwidth").ToString()) / 1000,
                baseUrl = SelectPreferredUrl(dashVideo, isExcludedUrl),
                codecs = GetVideoCodec(dashVideo.GetProperty("codecid").ToString()),
                size = dashVideo.TryGetProperty("size", out var sizeNode)
                    ? Convert.ToDouble(sizeNode.ToString())
                    : 0
            };
            if (!parsedResult.VideoTracks.Contains(video))
            {
                parsedResult.VideoTracks.Add(video);
            }
        }

        foreach (var node in videoInfo.GetProperty("dash_audio").EnumerateArray())
        {
            var audioId = node.GetProperty("id").ToString();
            var audio = new Audio
            {
                id = audioId,
                dfn = audioId,
                dur = duration,
                bandwith = Convert.ToInt64(node.GetProperty("bandwidth").ToString()) / 1000,
                baseUrl = SelectPreferredUrl(node, isExcludedUrl),
                codecs = "M4A"
            };
            if (!parsedResult.AudioTracks.Contains(audio))
            {
                parsedResult.AudioTracks.Add(audio);
            }
        }
    }

    internal static int GetDurationSeconds(JsonElement root)
    {
        var duration = 0;
        if (TryGetDash(root, out var dash)
            && dash.TryGetProperty("duration", out var dashDuration)
            && dashDuration.TryGetInt32(out var durationSeconds))
        {
            duration = durationSeconds;
        }
        if (root.TryGetProperty("timelength", out var timeLength)
            && timeLength.TryGetInt32(out var durationMilliseconds))
        {
            duration = durationMilliseconds / 1000;
        }
        return duration;
    }

    internal static void MapDashVideos(
        JsonElement root,
        ParsedResult parsedResult,
        int duration,
        bool tvApi,
        bool appApi,
        Func<string, bool> isExcludedUrl)
    {
        if (!TryGetDash(root, out var dash)
            || !dash.TryGetProperty("video", out var video)
            || video.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var node in video.EnumerateArray())
        {
            var videoId = node.GetProperty("id").ToString();
            var mappedVideo = new Video
            {
                dur = duration,
                id = videoId,
                dfn = Config.qualitys[videoId],
                bandwith = Convert.ToInt64(node.GetProperty("bandwidth").ToString()) / 1000,
                baseUrl = SelectPreferredUrl(node, isExcludedUrl),
                codecs = GetVideoCodec(node.GetProperty("codecid").ToString()),
                size = node.TryGetProperty("size", out var sizeNode)
                    ? Convert.ToDouble(sizeNode.ToString())
                    : 0
            };
            if (!tvApi && !appApi)
            {
                mappedVideo.res = node.GetProperty("width") + "x" + node.GetProperty("height");
                mappedVideo.fps = node.GetProperty("frame_rate").ToString();
            }
            if (!parsedResult.VideoTracks.Contains(mappedVideo))
            {
                parsedResult.VideoTracks.Add(mappedVideo);
            }
        }
    }

    internal static void MapDashAudioAndDubbing(
        JsonElement documentRoot,
        JsonElement root,
        ParsedResult parsedResult,
        int duration,
        string aid,
        string cid,
        bool tvApi,
        bool appApi,
        bool bangumi,
        Func<string, bool> isExcludedUrl)
    {
        if (!TryGetDash(root, out var dash))
        {
            return;
        }
        var audio = new List<JsonElement>();
        var hasRegularAudio = dash.TryGetProperty("audio", out var regularAudio)
            && regularAudio.ValueKind == JsonValueKind.Array;
        if (hasRegularAudio)
        {
            audio.AddRange(regularAudio.EnumerateArray());
        }
        if (hasRegularAudio
            && !tvApi
            && dash.TryGetProperty("dolby", out var dolby)
            && dolby.ValueKind == JsonValueKind.Object
            && dolby.TryGetProperty("audio", out var dolbyAudio)
            && dolbyAudio.ValueKind == JsonValueKind.Array)
        {
            audio.AddRange(dolbyAudio.EnumerateArray());
        }
        if (hasRegularAudio
            && !tvApi
            && dash.TryGetProperty("flac", out var flac)
            && flac.ValueKind == JsonValueKind.Object
            && flac.TryGetProperty("audio", out var flacAudio)
            && flacAudio.ValueKind == JsonValueKind.Object)
        {
            audio.Add(flacAudio);
        }

        foreach (var node in audio)
        {
            parsedResult.AudioTracks.Add(MapAudio(node, duration, isExcludedUrl, normalizeCodec: true));
        }

        if (!appApi
            || !bangumi
            || !documentRoot.TryGetProperty("dubbing_info", out var dubbingInfo)
            || !dubbingInfo.TryGetProperty("background_audio", out var backgroundAudio)
            || backgroundAudio.ValueKind != JsonValueKind.Array
            || !dubbingInfo.TryGetProperty("role_audio_list", out var roleAudio)
            || roleAudio.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var node in backgroundAudio.EnumerateArray())
        {
            parsedResult.BackgroundAudioTracks.Add(
                MapAudio(node, duration, isExcludedUrl, normalizeCodec: false));
        }
        foreach (var role in roleAudio.EnumerateArray())
        {
            var roleAudioTracks = role.GetProperty("audio")
                .EnumerateArray()
                .Select(node => MapAudio(node, duration, isExcludedUrl, normalizeCodec: false))
                .ToList();
            parsedResult.RoleAudioList.Add(new AudioMaterialInfo
            {
                title = role.GetProperty("title").ToString(),
                personName = role.GetProperty("person_name").ToString(),
                path = $"{PathSegmentSanitizer.Sanitize(aid)}/{PathSegmentSanitizer.Sanitize(aid)}.{PathSegmentSanitizer.Sanitize(cid)}.{PathSegmentSanitizer.Sanitize(role.GetProperty("audio_id").ToString())}.m4a",
                audio = roleAudioTracks
            });
        }
    }

    internal static void MapDurl(JsonElement root, ParsedResult parsedResult)
    {
        var quality = root.GetProperty("quality").ToString();
        var videoCodecid = root.GetProperty("video_codecid").ToString();
        double size = 0;
        double length = 0;

        foreach (var node in root.GetProperty("durl").EnumerateArray())
        {
            parsedResult.Clips.Add(node.GetProperty("url").ToString());
            size += node.GetProperty("size").GetDouble();
            length += node.GetProperty("length").GetDouble();
        }

        if (root.TryGetProperty("qn_extras", out var qnExtras))
        {
            parsedResult.Dfns.AddRange(qnExtras.EnumerateArray()
                .Select(node => node.GetProperty("qn").ToString()));
        }
        else if (root.TryGetProperty("accept_quality", out var acceptQuality))
        {
            parsedResult.Dfns.AddRange(acceptQuality.EnumerateArray()
                .Select(node => node.ToString())
                .Where(qn => !string.IsNullOrEmpty(qn)));
        }

        var video = new Video
        {
            id = quality,
            dfn = Config.qualitys[quality],
            baseUrl = string.Empty,
            codecs = GetVideoCodec(videoCodecid),
            dur = (int)length / 1000,
            size = size
        };
        if (!parsedResult.VideoTracks.Contains(video))
        {
            parsedResult.VideoTracks.Add(video);
        }
    }

    internal static void MapClipInfo(JsonElement root, ParsedResult parsedResult)
    {
        if (!root.TryGetProperty("clip_info_list", out var clipList))
        {
            return;
        }

        //番剧接口的 clip_info_list 兼容数组与单个对象两种形态
        var clips = clipList.ValueKind switch
        {
            JsonValueKind.Array => clipList.EnumerateArray().ToList(),
            JsonValueKind.Object => [clipList],
            _ => new List<JsonElement>()
        };

        //实测约六成番剧(PV/花絮分P、动态漫、短篇)返回空数组, 此时不产生任何章节
        if (clips.Count == 0)
        {
            return;
        }

        var duration = parsedResult.TotalDurationSeconds;
        var points = new List<ViewPoint>();
        foreach (var clip in clips)
        {
            var start = clip.GetProperty("start").GetInt32();
            var end = clip.GetProperty("end").GetInt32();
            if (duration > 0)
            {
                start = Math.Min(start, duration);
                end = Math.Min(end, duration);
            }
            if (start < end)
            {
                points.Add(new ViewPoint
                {
                    title = GetClipTitle(clip),
                    start = start,
                    end = end
                });
            }
        }

        points.Sort((left, right) => left.start.CompareTo(right.start));

        var tiledPoints = new List<ViewPoint>();
        var lastEnd = 0;
        foreach (var point in points)
        {
            //分段重叠时以后一段为准, 否则 ffmpeg 会拿到倒序章节
            var start = Math.Max(point.start, lastEnd);
            if (start >= point.end)
            {
                continue;
            }
            if (start - lastEnd >= MinGapSeconds)
            {
                tiledPoints.Add(new ViewPoint
                {
                    title = MainChapterTitle,
                    start = lastEnd,
                    end = start
                });
            }
            point.start = start;
            tiledPoints.Add(point);
            lastEnd = point.end;
        }

        //最后一段之后到整集时长之间同样是正片, 时长未知(0)时不猜
        if (duration > 0 && duration - lastEnd >= MinGapSeconds)
        {
            tiledPoints.Add(new ViewPoint
            {
                title = MainChapterTitle,
                start = lastEnd,
                end = duration
            });
        }

        parsedResult.ExtraPoints = tiledPoints;
    }

    /// <summary>
    /// 番剧分段标题: 片头->Intro, 片尾->Outro, 其它回退接口文案。
    /// 实测 WEB 番剧接口只有 CLIP_TYPE_OP/ED 且文案恒为「即将跳过片头/片尾」,
    /// toastText 回退服务于不带 clipType 的 APP/gRPC 响应与将来可能出现的新枚举。
    /// </summary>
    private static string GetClipTitle(JsonElement clip)
    {
        if (clip.TryGetProperty("clipType", out var clipType) && clipType.ValueKind == JsonValueKind.String)
        {
            switch (clipType.GetString())
            {
                case "CLIP_TYPE_OP": return "Intro";
                case "CLIP_TYPE_ED": return "Outro";
            }
        }

        var raw = clip.TryGetProperty("toastText", out var toastText) ? toastText.GetString() ?? "" : "";
        if (raw.Contains("片头", StringComparison.Ordinal)
            || raw.Contains("OP", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("Intro", StringComparison.OrdinalIgnoreCase))
            return "Intro";
        if (raw.Contains("片尾", StringComparison.Ordinal)
            || raw.Contains("ED", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("Outro", StringComparison.OrdinalIgnoreCase))
            return "Outro";

        var title = raw.Replace("即将跳过", "").Trim();
        return string.IsNullOrEmpty(title) ? MainChapterTitle : title;
    }

    internal static string GetVideoCodec(string code)
    {
        return code switch
        {
            "13" => "AV1",
            "12" => "HEVC",
            "7" => "AVC",
            _ => "UNKNOWN"
        };
    }

    internal static bool HasDashAudio(JsonElement root)
    {
        return TryGetDash(root, out var dash)
            && dash.TryGetProperty("audio", out var audio)
            && audio.ValueKind == JsonValueKind.Array;
    }

    private static Audio MapAudio(
        JsonElement node,
        int duration,
        Func<string, bool> isExcludedUrl,
        bool normalizeCodec)
    {
        var audioId = node.GetProperty("id").ToString();
        var codec = node.GetProperty("codecs").ToString();
        if (normalizeCodec)
        {
            codec = codec switch
            {
                "mp4a.40.2" or "mp4a.40.5" => "M4A",
                "ec-3" => "E-AC-3",
                "fLaC" => "FLAC",
                _ => codec
            };
        }
        return new Audio
        {
            id = audioId,
            dfn = audioId,
            dur = duration,
            bandwith = Convert.ToInt64(node.GetProperty("bandwidth").ToString()) / 1000,
            baseUrl = SelectPreferredUrl(node, isExcludedUrl),
            codecs = codec
        };
    }

    private static string SelectPreferredUrl(JsonElement node, Func<string, bool> isExcludedUrl)
    {
        var urls = new List<string> { node.GetProperty("base_url").ToString() };
        if (node.TryGetProperty("backup_url", out var backupUrl)
            && backupUrl.ValueKind == JsonValueKind.Array)
        {
            urls.AddRange(backupUrl.EnumerateArray().Select(item => item.ToString()));
        }
        return urls.FirstOrDefault(url => !isExcludedUrl(url), urls[0]);
    }

    private static bool TryGetDash(JsonElement root, out JsonElement dash)
    {
        dash = default;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("dash", out dash)
            && dash.ValueKind == JsonValueKind.Object;
    }
}
