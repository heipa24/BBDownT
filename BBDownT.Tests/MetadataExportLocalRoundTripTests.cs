using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace BBDownT.Tests;

/// <summary>
/// 真 ffmpeg/ffprobe 的往返回归: --export-metadata-local 导出 → --apply-metadata 写回。
/// 与 ChapterMetadataTests 一样按 BBDOWN_CHAPTER_TEST_DIR 门控(未设置或缺工具就 Skip), 素材用 lavfi 现场生成。
/// 这里不给任何桩: 要验证的正是"探测参数在真 ffprobe 上出得出数""抽出来的封面与字幕是真文件"
/// "字段映射是 BuildContainerWrites 的逆运算"这三件事——桩只能重复实现自己的假设。
/// </summary>
public class MetadataExportLocalRoundTripTests
{
    // 与 ffmpeg 的 srt 输入自带的 data 轨无关, 那是封装器的副产物, 断言只挑自己在意的流
    [ChapterMuxFact]
    public async Task LocalExportThenApplyRoundTripsTagsCoverChaptersAndSubtitles()
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("BBDOWN_CHAPTER_TEST_DIR")!);
        Directory.CreateDirectory(root);
        var ffmpeg = BBDownTUtil.FindExecutable("ffmpeg")!;
        var ffprobe = BBDownTUtil.FindExecutable("ffprobe")!;
        var video = BuildTaggedVideo(root, ffmpeg);
        var bytesBefore = File.ReadAllBytes(video);

        var previousFfmpeg = BBDownTMuxer.FFMPEG;
        var previousFfprobe = MediaProbe.FFPROBE;
        try
        {
            BBDownTMuxer.FFMPEG = ffmpeg;
            MediaProbe.FFPROBE = ffprobe;

            // ---- 1. 只从文件本身读, 导出的 sidecar 必须逐字对上容器里已有的标签
            await MetadataExportLocal.RunAsync(new MyOption { ConcurrentMux = 1 }, root);

            var sidecar = MetadataSidecarIO.Read(MetadataSidecarIO.SidecarPathFor(video));
            Assert.NotNull(sidecar);
            Assert.Equal("番剧标题", sidecar!.Title);
            Assert.Equal("P1 第一集", sidecar.EpisodeTitle);
            Assert.Equal("UP名", sidecar.Artist);
            Assert.Equal("简介全文", sidecar.Description);
            Assert.Equal("chi", sidecar.Language);
            Assert.Equal(1638364800, sidecar.PubTime);
            Assert.Equal(new[] { "OP", "正片" }, sidecar.Chapters.Select(chapter => chapter.title));
            Assert.Equal(new[] { 0, 1 }, sidecar.Chapters.Select(chapter => chapter.start));
            Assert.Equal(new[] { 1, 2 }, sidecar.Chapters.Select(chapter => chapter.end));
            // 视频一个字节都没动
            Assert.Equal(bytesBefore, File.ReadAllBytes(video));

            // 封面是从 attached_pic 那条流真抽出来的图, 字幕是真能读的 srt
            Assert.Equal("cover.jpg", sidecar.CoverFileName);
            var cover = File.ReadAllBytes(sidecar.CoverPath);
            Assert.True(cover.Length > 2 && cover[0] == 0xFF && cover[1] == 0xD8, "抽出来的封面不是 JPEG");
            var subtitle = Assert.Single(sidecar.Subtitles);
            Assert.Equal("zh", subtitle.Lan); // (chi, 中文) 反查回本程序的 lan 键
            Assert.Contains("字幕测试", File.ReadAllText(Path.Combine(sidecar.AssetDir, subtitle.FileName)));

            // ---- 2. 导出的就是"文件现状", 所以写回该一步都不做
            await MetadataApply.RunAsync(new MyOption { ConcurrentMux = 1 }, root);

            Assert.Equal(bytesBefore, File.ReadAllBytes(video));
            // 已是最新 -> --apply-metadata 连 sidecar 一起收掉, 素材目录也不留
            Assert.False(File.Exists(sidecar.SidecarPath));
            Assert.False(Directory.Exists(sidecar.AssetDir));

            // ---- 3. 手改 sidecar 再写回: 这是这个参数存在的理由(离线编辑闭环)
            await MetadataExportLocal.RunAsync(new MyOption { ConcurrentMux = 1 }, root);
            var json = await File.ReadAllTextAsync(MetadataSidecarIO.SidecarPathFor(video));
            await File.WriteAllTextAsync(MetadataSidecarIO.SidecarPathFor(video),
                json.Replace("\"title\": \"番剧标题\"", "\"title\": \"改过的系列名\""));

            await MetadataApply.RunAsync(new MyOption { ConcurrentMux = 1 }, root);

            using var probe = JsonDocument.Parse(ChapterMetadataTests.RunTool(ffprobe, "-v", "error",
                "-show_entries", "format_tags:stream=index,codec_name,codec_type:stream_tags:stream_disposition=attached_pic",
                "-show_chapters", "-of", "json", video));
            var format = probe.RootElement.GetProperty("format").GetProperty("tags");
            // album 是系列名的落点, title 仍是分P名: 与 BuildContainerWrites 的分支一致
            Assert.Equal("改过的系列名", format.GetProperty("album").GetString());
            Assert.Equal("P1 第一集", format.GetProperty("title").GetString());
            Assert.Equal("UP名", format.GetProperty("artist").GetString());
            Assert.Equal("简介全文", format.GetProperty("comment").GetString());
            // 导出没带进 sidecar 的东西一样不能丢: 章节、封面的 attached_pic 标记、字幕轨名
            var chapters = probe.RootElement.GetProperty("chapters").EnumerateArray()
                .Select(chapter => chapter.GetProperty("tags").GetProperty("title").GetString()).ToList();
            Assert.Equal(new[] { "OP", "正片" }, chapters);
            var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
            var videos = streams.Where(stream => stream.GetProperty("codec_type").GetString() == "video").ToList();
            Assert.Equal(2, videos.Count);
            Assert.Equal(1, videos[1].GetProperty("disposition").GetProperty("attached_pic").GetInt32());
            var subtitleStream = streams.Single(stream => stream.GetProperty("codec_type").GetString() == "subtitle");
            Assert.Equal("chi", Tag(subtitleStream, "language"));
            Assert.Equal("中文", Tag(subtitleStream, "name"));
            Assert.Equal("chi", Tag(streams.Single(stream => stream.GetProperty("codec_type").GetString() == "audio"), "language"));
        }
        finally
        {
            BBDownTMuxer.FFMPEG = previousFfmpeg;
            MediaProbe.FFPROBE = previousFfprobe;
        }
    }

    private static string Tag(JsonElement stream, string key) =>
        stream.GetProperty("tags").TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

    /// <summary>
    /// 造一个"BBDown 已经写完整标签"的成片: 正片 + 尾部的 attached_pic 封面 + 中文字幕 + 两个中文章节
    /// + 容器里的 title/album/comment/description/artist/creation_time。
    /// </summary>
    private static string BuildTaggedVideo(string root, string ffmpeg)
    {
        var base_ = Path.Combine(root, "rt-base.mp4");
        var cover = Path.Combine(root, "rt-cover.jpg");
        var srt = Path.Combine(root, "rt.srt");
        var chapters = Path.Combine(root, "rt-chapters.txt");
        var video = Path.Combine(root, "rt-[P01]第 一 集.mp4");
        File.WriteAllText(srt, "1\n00:00:00,000 --> 00:00:01,000\n字幕测试\n\n2\n00:00:01,000 --> 00:00:02,000\n第二行\n");
        File.WriteAllText(chapters, ";FFMETADATA1\n\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1000\ntitle=OP\n\n"
            + "[CHAPTER]\nTIMEBASE=1/1000\nSTART=1000\nEND=2000\ntitle=正片\n");

        ChapterMetadataTests.RunTool(ffmpeg, "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc=size=64x64:rate=5",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-t", "2", "-shortest",
            "-c:v", "mpeg4", "-c:a", "aac", "-threads", "1", base_);
        ChapterMetadataTests.RunTool(ffmpeg, "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=red:s=64x64:r=1",
            "-frames:v", "1", "-c:v", "mjpeg", "-threads", "1", cover);
        ChapterMetadataTests.RunTool(ffmpeg, "-v", "error", "-y", "-i", base_, "-i", cover, "-i", srt, "-i", chapters,
            "-map", "0", "-map", "1:v:0", "-map", "2:s:0", "-map_chapters", "3",
            "-c", "copy", "-c:s", "mov_text", "-disposition:v:1", "attached_pic", "-threads", "1",
            "-metadata", "title=P1 第一集", "-metadata", "album=番剧标题",
            "-metadata", "comment=简介全文", "-metadata", "description=简介全文", "-metadata", "artist=UP名",
            "-metadata", "creation_time=2021-12-01T13:20:00Z",
            "-metadata:s:a:0", "language=chi", "-metadata:s:s:0", "language=chi", "-metadata:s:s:0", "title=中文",
            video);
        return video;
    }
}
