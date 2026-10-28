using static BBDownT.Core.Logger;
using System.Net;
using System.Text;
using System.Xml;
using BBDownT.Core.Protobuf;
using BBDownT.Core.Util;

namespace BBDownT.Core;

public static class DanmakuUtil
{
    private const int MONITOR_WIDTH = 1920;         //渲染字幕时的渲染范围的高度
    private const int MONITOR_HEIGHT = 1080;        //渲染字幕时的渲染范围的高度
    private const int FONT_SIZE = 40;               //字体大小
    private const double MOVE_SPEND_TIME = 8.00;    //单条条滚动弹幕存在时间（控制速度）
    private const double TOP_SPEND_TIME = 4.00;     //单条顶部或底部弹幕存在时间
    private const int PROTECT_LENGTH = 50;          //滚动弹幕屏占百分比
    public static readonly DanmakuComparer comparer = new();

    /*public static async Task DownloadAsync(Page p, string xmlPath, bool aria2c, string aria2cProxy)
    {
        string danmakuUrl = "https://comment.bilibili.com/" + p.cid + ".xml";
        await DownloadFile(danmakuUrl, xmlPath, aria2c, aria2cProxy);
    }*/

    public static DanmakuItem[]? ParseXml(string xmlPath)
    {
        // 解析xml文件
        XmlDocument xmlFile = new();
        XmlReaderSettings settings = new()
        {
            IgnoreComments = true//忽略文档里面的注释
        };
        var danmakus = new List<DanmakuItem>();
        using (var reader = XmlReader.Create(xmlPath, settings))
        {
            try
            {
                xmlFile.Load(reader);
            }
            catch (Exception ex)
            {
                LogDebug("解析字幕xml时出现异常: {0}", ex.ToString());
                return null;
            }
        }

        XmlNode? rootNode = xmlFile.SelectSingleNode("i");
        if (rootNode != null)
        {
            XmlElement rootElement = (XmlElement)rootNode;
            XmlNodeList? dNodeList = rootElement.SelectNodes("d");
            if (dNodeList != null)
            {
                foreach (XmlNode node in dNodeList)
                {
                    XmlElement dElement = (XmlElement)node;
                    string attr = dElement.GetAttribute("p").ToString();
                    if (attr != null)
                    {
                        string[] vs = attr.Split(',');
                        if (vs.Length >= 8)
                        {
                            DanmakuItem danmaku = new(vs, dElement.InnerText);
                            danmakus.Add(danmaku);
                        }
                    }
                }
            }
        }
        return danmakus.ToArray();
    }

    /// <summary>单个视频最多请求的弹幕分段数, 防止异常时长导致无限请求。</summary>
    private const int MaxDanmakuSegments = 1000;

    /// <summary>弹幕分段的时长(秒); 服务端 view 接口的 page_size 固定为 360000ms。</summary>
    private const int DanmakuSegmentSeconds = 360;

    private static string BuildSegmentUrl(string cid, int segmentIndex) =>
        $"https://api.bilibili.com/x/v2/dm/web/seg.so?oid={cid}&type=1&segment_index={segmentIndex}";

    /// <summary>
    /// 下载全部分段弹幕并拼成一个 .proto 文件(protobuf 消息拼接即合并 elems)。
    /// 返回弹幕条数: 0 表示确实没有弹幕, -1 表示下载/解析失败且没有产出文件。
    /// 分段数由视频时长推算(6 分钟一段): view 接口的 dm_seg.total 是最大分页数而不是实际段数;
    /// 时长未知时才退化为逐段探测到空响应/304 为止。
    /// </summary>
    public static async Task<int> DownloadProtoAsync(string cid, int durationSeconds, string protoPath)
    {
        var tmpPath = protoPath + ".tmp";
        var count = 0;
        var failed = false;
        var knownSegments = durationSeconds > 0
            ? Math.Min((durationSeconds + DanmakuSegmentSeconds - 1) / DanmakuSegmentSeconds, MaxDanmakuSegments)
            : -1;
        try
        {
            var dir = Path.GetDirectoryName(protoPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            await using (var output = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                for (var index = 1; ; index++)
                {
                    if (knownSegments > 0 && index > knownSegments) break;
                    if (knownSegments < 0 && index > MaxDanmakuSegments) break;

                    var segment = await FetchSegmentAsync(cid, index);
                    // 先退出 using 再删临时文件, 否则 Windows 上文件仍被流占用
                    if (segment is null) { failed = true; break; }
                    if (segment.Value.Elems == 0)
                    {
                        // 时长未知时才把空段当作结束; 已知时长时中间段可能合法为空, 继续往后取
                        if (knownSegments < 0) break;
                        continue;
                    }
                    await output.WriteAsync(segment.Value.Bytes);
                    count += segment.Value.Elems;
                }
            }

            if (failed) return Fail(tmpPath);

            if (count == 0)
            {
                File.Delete(tmpPath);
                return 0;
            }

            File.Move(tmpPath, protoPath, true);
            return count;
        }
        catch (Exception ex)
        {
            LogDebug("下载弹幕Proto时出现异常: {0}", ex.ToString());
            return Fail(tmpPath);
        }

        static int Fail(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            return -1;
        }
    }

    /// <summary>
    /// 已产出的 .proto 是否可用: 非空且能解析出至少一条弹幕。
    /// 与 XML 的内容级校验一致, 避免把空文件/错误页当成完整产物。
    /// </summary>
    public static bool IsUsableDanmakuProto(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var bytes = File.ReadAllBytes(path);
            return bytes.Length > 0 && DmSegMobileReply.Parser.ParseFrom(bytes).Elems.Count > 0;
        }
        catch (Exception ex)
        {
            LogDebug("弹幕Proto校验失败: {0}", ex.Message);
            return false;
        }
    }

    private static async Task<(byte[] Bytes, int Elems)?> FetchSegmentAsync(string cid, int segmentIndex)
    {
        try
        {
            var bytes = await HTTPUtil.GetWebSourceBytesAsync(BuildSegmentUrl(cid, segmentIndex));
            var reply = DmSegMobileReply.Parser.ParseFrom(bytes);
            LogDebug("弹幕Proto第 {0} 段: {1} 条", segmentIndex, reply.Elems.Count);
            return (bytes, reply.Elems.Count);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotModified)
        {
            // 超出实际分段数时 CDN 以 304+空 body 表示"没有更多", 不是错误
            LogDebug("弹幕Proto第 {0} 段: 304, 视为空", segmentIndex);
            return (Array.Empty<byte>(), 0);
        }
        catch (Exception ex)
        {
            LogDebug("下载弹幕Proto第 {0} 段失败: {1}", segmentIndex, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 保存为ASS字幕文件
    /// </summary>
    /// <param name="danmakus">弹幕</param>
    /// <param name="outputPath">保存路径</param>
    /// <returns></returns>
    public static async Task SaveAsAssAsync(DanmakuItem[] danmakus, string outputPath)
    {
        var sb = new StringBuilder();
        // ASS字幕文件头
        sb.AppendLine("[Script Info]");
        sb.AppendLine("Script Updated By: BBDownT(https://github.com/LOVAHE/BBDownT)");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {MONITOR_WIDTH}");
        sb.AppendLine($"PlayResY: {MONITOR_HEIGHT}");
        sb.AppendLine($"Aspect Ratio: {MONITOR_WIDTH}:{MONITOR_HEIGHT}");
        sb.AppendLine("Collisions: Normal");
        sb.AppendLine("WrapStyle: 2");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine("YCbCr Matrix: TV.601");
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine($"Style: BBDOWNT_Style, 黑体, {FONT_SIZE}, &H00FFFFFF, &H00FFFFFF, &H00000000, &H00000000, 0, 0, 0, 0, 100, 100, 0.00, 0.00, 1, 2, 0, 7, 0, 0, 0, 0");
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
            
        PositionController controller = new();   // 弹幕位置控制器
        Array.Sort(danmakus, comparer);
        foreach (DanmakuItem danmaku in danmakus)
        {
            int height = controller.UpdatePosition(danmaku.DanmakuMode, danmaku.Second, danmaku.Content.Length);
            if (height == -1) continue;
            string effect = "";
            effect += danmaku.DanmakuMode switch
            {
                3 => $"\\an8\\pos({MONITOR_WIDTH / 2}, {MONITOR_HEIGHT - FONT_SIZE - height})",
                2 => $"\\an8\\pos({MONITOR_WIDTH / 2}, {height})",
                _ => $"\\move({MONITOR_WIDTH}, {height}, {-danmaku.Content.Length * FONT_SIZE}, {height})",
            };
            if (danmaku.Color != "FFFFFF")
            {
                effect += $"\\c&{danmaku.Color}&";
            }
            sb.AppendLine($"Dialogue: 2,{danmaku.StartTime},{danmaku.EndTime},BBDOWNT_Style,,0000,0000,0000,,{{{effect}}}{danmaku.Content}");
        }

        await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.UTF8);
    }

    protected class PositionController
    {
        readonly int maxLine = MONITOR_HEIGHT * PROTECT_LENGTH / FONT_SIZE / 100;    //总行数
        // 三个位置的弹幕队列，记录弹幕结束时间

        readonly List<double> moveQueue = new();
        readonly List<double> topQueue = new();
        readonly List<double> bottomQueue = new();

        public PositionController()
        {
            for (int i = 0; i < maxLine; i++)
            {
                moveQueue.Add(0.00);
                topQueue.Add(0.00);
                bottomQueue.Add(0.00);
            }
        }

        public int UpdatePosition(int type, double time, int length)
        {
            // 获取可用位置
            List<double> vs;
            double displayTime = TOP_SPEND_TIME;
            if (type == POS_BOTTOM)
            {
                vs = bottomQueue;
            }
            else if (type == POS_TOP)
            {
                vs = topQueue;
            }
            else
            {
                vs = moveQueue;
                displayTime = MOVE_SPEND_TIME * (length + 5) * FONT_SIZE / (MONITOR_WIDTH + (length * MOVE_SPEND_TIME));
            }
            for (int i = 0; i < maxLine; i++)
            {
                if (time >= vs[i])
                {   // 此条弹幕已结束，更新该位置信息
                    vs[i] = time + displayTime;
                    return i * FONT_SIZE;
                }
            }
            return -1;
        }
    }

    public class DanmakuItem
    {
        public DanmakuItem(string[] attrs, string content)
        {
            DanmakuMode = attrs[1] switch
            {
                "4" => POS_BOTTOM,
                "5" => POS_TOP,
                _ => POS_MOVE,
            };
            try
            {
                double second = double.Parse(attrs[0]);
                Second = second;
                StartTime = ComputeTime(second);
                EndTime = ComputeTime(second + (DanmakuMode == 1 ? MOVE_SPEND_TIME : TOP_SPEND_TIME));
            }
            catch (Exception e)
            {
                Log(e.Message);
            }
            FontSize = attrs[2];
            try
            {
                int colorD = int.Parse(attrs[3]);
                Color = string.Format("{0:X6}", colorD);
            }
            catch (FormatException e)
            {
                Log(e.Message);
            }
            Timestamp = attrs[4];
            Content = content;
        }
        private static string ComputeTime(double second)
        {
            int hour = (int)second / 3600;
            int minute = (int)(second - (hour * 3600)) / 60;
            second -= (hour * 3600) + (minute * 60);
            return hour.ToString() + string.Format(":{0:D2}:", minute) + string.Format("{0:00.00}", second);
        }
        public string Content { get; set; } = "";
        // 弹幕内容
        public string StartTime { get; set; } = "";
        // 出现时间
        public double Second { get; set; } = 0.00;
        // 出现时间（秒为单位）
        public string EndTime { get; set; } = "";
        // 消失时间
        public int DanmakuMode { get; set; } = POS_MOVE;
        // 弹幕类型
        public string FontSize { get; set; } = "";
        // 字号
        public string Color { get; set; } = "";
        // 颜色
        public string Timestamp { get; set; } = "";
        // 时间戳
    }

    public class DanmakuComparer : IComparer<DanmakuItem>
    {
        public int Compare(DanmakuItem? x, DanmakuItem? y)
        {
            if (x == null) return -1;
            if (y == null) return 1;
            return x.Second.CompareTo(y.Second);
        }
    }

    private const int POS_MOVE = 1;     //滚动弹幕
    private const int POS_TOP = 2;      //顶部弹幕
    private const int POS_BOTTOM = 3;   //底部弹幕
}
