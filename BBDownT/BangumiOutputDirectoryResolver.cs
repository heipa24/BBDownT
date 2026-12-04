using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BBDownT.Core;
using BBDownT.Core.Entity;
using BBDownT.Core.Util;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// 同名目录里已经存放的作品类型。Unknown 表示证据不足, 一律不动目录。
/// </summary>
internal enum BbContentKind
{
    Unknown,
    Movie,
    Other
}

/// <summary>
/// 目录探测的可替换实现, 让分流决策能在没有真实文件和网络的测试里跑。
/// </summary>
internal interface IDirectoryProbe
{
    bool DirectoryExists(string path);
    IReadOnlyList<string> EnumerateVideoFiles(string dir);
    double? ProbeDurationSeconds(string file);
    void MoveDirectory(string source, string destination);
}

internal sealed class RealDirectoryProbe : IDirectoryProbe
{
    internal static readonly RealDirectoryProbe Instance = new();

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".flv", ".m4v"
    };

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> EnumerateVideoFiles(string dir) =>
        Directory.EnumerateFiles(dir)
            .Where(file =>
            {
                var name = Path.GetFileName(file);
                // 下载中的临时分片和弹幕/字幕产物不算正片
                if (name.Contains(".vclip", StringComparison.OrdinalIgnoreCase)) return false;
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
                return VideoExtensions.Contains(Path.GetExtension(file));
            })
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToList();

    public double? ProbeDurationSeconds(string file) => MediaProbe.DurationSeconds(file);

    public void MoveDirectory(string source, string destination) => Directory.Move(source, destination);
}

/// <summary>
/// 决策依赖。默认走真实文件系统 + PGC 接口, 测试可整体替换。
/// </summary>
internal sealed record ResolverDependencies(IDirectoryProbe Probe, Func<string, int?> FetchSeasonType)
{
    internal static readonly ResolverDependencies Default =
        new(RealDirectoryProbe.Instance, BangumiOutputDirectoryResolver.FetchSeasonTypeFromApi);
}

/// <summary>
/// 番剧/电影同名的输出目录分流。
///
/// 背景: 电影和动画的 title 可以完全相同(罗小黑战记 ss28198 电影 / ss1733 国创),
/// 默认模板都会落在同一个 "罗小黑战记" 目录里, 单集电影还会和多集动画混在一起。
/// 规则:
///   - 下载电影时若同名目录里是非电影作品, 电影改存 "原名1";
///   - 下载非电影作品时若同名目录里是电影, 先把该目录改名 "原名1", 新内容仍写 "原名";
///   - "原名1" 已被占用且类型不符时不动目录, 告警后按原名继续。
/// 只对目录名正好等于清洗后 title 的主正片生效, 自定义 --file-pattern 与 sectionTitle 分P不参与。
/// </summary>
internal static class BangumiOutputDirectoryResolver
{
    /// <summary>单文件时长达到这个值才算电影; 只用于没有 bbdown.json 可反查时的兜底。</summary>
    internal static readonly TimeSpan MovieDurationThreshold = TimeSpan.FromMinutes(60);

    private static readonly Regex BangumiPathId = new(@"/(?<kind>ss|ep)(?<id>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 缓存的是"目录里是什么", 不是最终决议: 决议要区分是否允许改名, 不能混用
    private static readonly ConcurrentDictionary<string, BbContentKind> KindCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 下载落盘前调用: 返回应当写入的 savePath, 需要时已把旧目录改名。
    /// </summary>
    internal static string Apply(string savePath, VInfo vInfo, string title,
        ResolverDependencies? dependencies = null) =>
        Compute(savePath, vInfo, title, allowRename: true, dependencies ?? ResolverDependencies.Default);

    /// <summary>
    /// 只预测下载会落在哪个目录, 不改名也不建目录; 供刷新路径校验与调用方对齐。
    /// </summary>
    internal static string Reposition(string savePath, VInfo vInfo, string title,
        ResolverDependencies? dependencies = null) =>
        Compute(savePath, vInfo, title, allowRename: false, dependencies ?? ResolverDependencies.Default);

    internal static void ClearCache() => KindCache.Clear();

    private static string Compute(string savePath, VInfo vInfo, string title, bool allowRename,
        ResolverDependencies dependencies)
    {
        try
        {
            var current = CurrentKind(vInfo);
            if (current == BbContentKind.Unknown) return savePath;

            var full = Path.GetFullPath(savePath);
            var dir = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(dir)) return savePath;

            // 只处理默认模板下"一级目录 = 作品标题"的主正片, 自定义模板和分P目录不碰
            if (!string.Equals(Path.GetFileName(dir), CleanTitle(title), StringComparison.Ordinal)) return savePath;

            var resolved = ResolveDirectory(dir, current, allowRename, dependencies);
            return string.Equals(resolved, dir, StringComparison.Ordinal)
                ? savePath
                : Path.Combine(resolved, Path.GetFileName(full));
        }
        catch (Exception ex)
        {
            LogWarn($"同名目录分流失败: {ex.Message}; 本次继续使用原目录");
            return savePath;
        }
    }

    private static string ResolveDirectory(string dir, BbContentKind current, bool allowRename,
        ResolverDependencies dependencies)
    {
        if (!dependencies.Probe.DirectoryExists(dir)) return dir;

        var existing = DetectKind(dir, dependencies);
        if (existing == BbContentKind.Unknown || existing == current) return dir;

        var alternate = dir + "1";

        if (current == BbContentKind.Movie)
        {
            // 同名目录是动画/番剧: 电影让位到 "原名1"
            if (!dependencies.Probe.DirectoryExists(alternate))
            {
                Log($"“{Path.GetFileName(dir)}” 已存放非电影作品, 本次电影保存到 “{Path.GetFileName(alternate)}”");
                return alternate;
            }

            if (DetectKind(alternate, dependencies) == BbContentKind.Movie) return alternate;

            LogWarn($"“{Path.GetFileName(alternate)}” 已被其他内容占用, 先不处理; 本次电影仍写入 “{Path.GetFileName(dir)}”");
            return dir;
        }

        // 同名目录是电影、本次是动画/番剧: 把旧电影目录改名, 新内容占用原名目录
        if (!dependencies.Probe.DirectoryExists(alternate))
        {
            if (!allowRename) return dir;
            if (!dependencies.Probe.DirectoryExists(dir)) return dir; // 探测与改名之间被删掉了
            try
            {
                dependencies.Probe.MoveDirectory(dir, alternate);
                // 内容搬到了新名字下: 旧路径的判定作废, 新路径直接记成电影
                KindCache.TryRemove(dir, out _);
                KindCache[alternate] = BbContentKind.Movie;
                Log($"“{Path.GetFileName(dir)}” 已存放电影, 目录改名为 “{Path.GetFileName(alternate)}”, 本次内容继续写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
            catch (Exception ex)
            {
                LogWarn($"同名目录改名失败: {ex.Message}; 先不处理, 本次内容仍写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
        }

        if (DetectKind(alternate, dependencies) == BbContentKind.Other) return alternate;

        LogWarn($"“{Path.GetFileName(alternate)}” 已被其他内容占用, 先不处理; 本次内容仍写入 “{Path.GetFileName(dir)}”");
        return dir;
    }

    private static BbContentKind DetectKind(string dir, ResolverDependencies dependencies)
    {
        if (KindCache.TryGetValue(dir, out var cached)) return cached;
        var kind = DetectKindCore(dir, dependencies);
        KindCache[dir] = kind;
        return kind;
    }

    private static BbContentKind DetectKindCore(string dir, ResolverDependencies dependencies)
    {
        var fromMetadata = DetectFromMetadata(dir, dependencies);
        return fromMetadata != BbContentKind.Unknown ? fromMetadata : DetectFromFiles(dir, dependencies);
    }

    /// <summary>
    /// 优先读目录里的 bbdown.json, 用 url 里的 ss/ep 号反查 PGC 接口的类型。
    /// </summary>
    private static BbContentKind DetectFromMetadata(string dir, ResolverDependencies dependencies)
    {
        var metadata = BbdownMetadataReader.TryRead(dir);
        if (metadata is null) return BbContentKind.Unknown;

        var match = BangumiPathId.Match(metadata.Url);
        if (!match.Success) return BbContentKind.Unknown;

        int? seasonType;
        try
        {
            seasonType = dependencies.FetchSeasonType(match.Groups["kind"].Value.ToLowerInvariant() + match.Groups["id"].Value);
        }
        catch (Exception)
        {
            return BbContentKind.Unknown;
        }

        return KindFromSeasonType(seasonType);
    }

    private static BbContentKind DetectFromFiles(string dir, ResolverDependencies dependencies)
    {
        var files = dependencies.Probe.EnumerateVideoFiles(dir);
        if (files.Count == 0) return BbContentKind.Unknown;
        if (files.Count > 1) return BbContentKind.Other;

        var seconds = dependencies.Probe.ProbeDurationSeconds(files[0]);
        if (seconds is not { } value || value <= 0) return BbContentKind.Unknown;
        return value >= MovieDurationThreshold.TotalSeconds ? BbContentKind.Movie : BbContentKind.Other;
    }

    private static BbContentKind KindFromSeasonType(int? seasonType) => seasonType switch
    {
        2 => BbContentKind.Movie,
        1 or 3 or 4 or 5 or 7 or 8 => BbContentKind.Other,
        _ => BbContentKind.Unknown
    };

    private static BbContentKind CurrentKind(VInfo vInfo)
    {
        if (!vInfo.IsBangumi) return BbContentKind.Unknown;
        var type = vInfo.ShowSeasonType != 0 ? vInfo.ShowSeasonType : vInfo.SeasonType;
        return KindFromSeasonType(type);
    }

    private static string CleanTitle(string title) =>
        BBDownTUtil.GetValidFileName(title, "_", filterSlash: true).Trim().TrimEnd('.').Trim();

    /// <summary>
    /// 反查 PGC 接口。ss 号走 season_id, ep 号走 ep_id; 两者返回的首层都有 show_season_type。
    /// 失败返回 null, 由调用方按"无法判定"处理, 绝不当成电影。
    /// </summary>
    internal static int? FetchSeasonTypeFromApi(string seasonOrEpisodeId)
    {
        try
        {
            var isEpisode = seasonOrEpisodeId.StartsWith("ep", StringComparison.OrdinalIgnoreCase);
            var number = seasonOrEpisodeId[2..];
            var query = isEpisode ? $"ep_id={number}" : $"season_id={number}";
            var url = $"https://{Config.EPHOST}/pgc/view/web/season?{query}";

            // 同步入口是给同步路径用的; 控制台程序没有 SynchronizationContext, 不会死锁
            var json = HTTPUtil.GetWebSourceAsync(url).GetAwaiter().GetResult();
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var result = document.RootElement.TryGetProperty("result", out var nested) ? nested : document.RootElement;

            var show = TryGetInt(result, "show_season_type");
            var season = TryGetInt(result, "season_type");
            var effective = show != 0 ? show : season;
            return effective != 0 ? effective : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int TryGetInt(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;
}
