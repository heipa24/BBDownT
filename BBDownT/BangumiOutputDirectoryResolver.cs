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
/// 一次 PGC 反查拿到的作品信息: 展示类型与 season_id。
/// </summary>
internal sealed record PgcWork(int ShowSeasonType, long SeasonId);

/// <summary>
/// 一个目录里存的是哪一类、哪一部作品。SeasonId 为 0 表示只知道类型、判不出作品。
/// </summary>
internal sealed record DirInfo(BbContentKind Kind, long SeasonId)
{
    internal static readonly DirInfo Unknown = new(BbContentKind.Unknown, 0);
}

/// <summary>
/// 决策依赖。默认走真实文件系统 + PGC 接口, 测试可整体替换。
/// </summary>
internal sealed record ResolverDependencies(IDirectoryProbe Probe, Func<string, PgcWork?> FetchWork)
{
    internal static readonly ResolverDependencies Default =
        new(RealDirectoryProbe.Instance, BangumiOutputDirectoryResolver.FetchWorkFromApi);
}

/// <summary>
/// 番剧/电影同名的输出目录分流。
///
/// 背景: PGC 作品的 title 可以完全相同(罗小黑战记 ss28198 电影 / ss1733 国创,
/// 狮子王 ss46258 1994 版 / ss46289 2019 版), 默认模板都会落在同一个 "罗小黑战记" 目录里。
/// 规则:
///   - 下载电影时若同名目录里是非电影作品, 电影改存 "原名1";
///   - 下载非电影作品时若同名目录里是电影, 先把该目录改名 "原名1", 新内容仍写 "原名";
///   - 两边是同一大类但不是同一部(season_id 不同)时, 后来者写 "原名(1)" "原名(2)" 顺延;
///   - 判不出身份时不动目录, 避免把同一部作品拆成两个。
/// 只对目录名正好等于清洗后 title 的主正片生效, 自定义 --file-pattern 与 sectionTitle 分P不参与。
/// </summary>
internal static class BangumiOutputDirectoryResolver
{
    /// <summary>单文件时长达到这个值才算电影; 只用于没有 bbdownt.json 可反查时的兜底。</summary>
    internal static readonly TimeSpan MovieDurationThreshold = TimeSpan.FromMinutes(60);

    /// <summary>同名顺延目录最多找到 "原名(99)", 再往后视为无解, 告警后按原名继续。</summary>
    private const int MaxOrdinalIndex = 99;

    private static readonly Regex BangumiPathId = new(@"/(?<kind>ss|ep)(?<id>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 缓存的是"目录里是什么", 不是最终决议: 决议要区分是否允许改名, 不能混用
    private static readonly ConcurrentDictionary<string, DirInfo> KindCache = new(StringComparer.Ordinal);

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

            var resolved = ResolveDirectory(dir, current, vInfo.SeasonId, allowRename, dependencies);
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

    private static string ResolveDirectory(string dir, BbContentKind current, long currentSeasonId,
        bool allowRename, ResolverDependencies dependencies)
    {
        if (!dependencies.Probe.DirectoryExists(dir)) return dir;

        var existing = Detect(dir, dependencies);
        if (existing.Kind == BbContentKind.Unknown) return dir;

        // 同类型: 电影之间也按作品身份拆(狮子王 1994 / 2019 这种重拍片), 非电影同理
        if (existing.Kind == current) return DifferentWorkDirectory(dir, existing, currentSeasonId, dependencies);

        return current == BbContentKind.Movie
            ? MovieElsewhere(dir, currentSeasonId, dependencies)
            : OtherElsewhere(dir, existing, currentSeasonId, allowRename, dependencies);
    }

    /// <summary>同名目录也是同一大类: 是同一部就继续写, 不是同一部就顺延到 "原名(1)" "原名(2)"。</summary>
    private static string DifferentWorkDirectory(string dir, DirInfo existing, long currentSeasonId,
        ResolverDependencies dependencies)
    {
        if (!IsDifferentWork(existing.SeasonId, currentSeasonId)) return dir;
        return OrdinalDirectory(dir, currentSeasonId, dependencies);
    }

    /// <summary>本次是电影、同名目录是非电影: 电影让位到 "原名1"; 那里已被别的电影占了就顺延到 "原名(1)"。</summary>
    private static string MovieElsewhere(string dir, long currentSeasonId, ResolverDependencies dependencies)
    {
        var alternate = dir + "1";
        if (!dependencies.Probe.DirectoryExists(alternate))
        {
            Log($"“{Path.GetFileName(dir)}” 已存放非电影作品, 本次电影保存到 “{Path.GetFileName(alternate)}”");
            return alternate;
        }

        var alternateInfo = Detect(alternate, dependencies);
        // "原名1" 里若是另一部电影(重拍片/续作), 照样要按作品身份分开, 不能直接混写
        if (alternateInfo.Kind == BbContentKind.Movie)
        {
            if (IsDifferentWork(alternateInfo.SeasonId, currentSeasonId))
                return OrdinalDirectory(dir, currentSeasonId, dependencies);
            return alternate;
        }
        if (alternateInfo.Kind == BbContentKind.Other && IsDifferentWork(alternateInfo.SeasonId, currentSeasonId))
            return OrdinalDirectory(dir, currentSeasonId, dependencies);

        LogWarn($"“{Path.GetFileName(alternate)}” 已被其他内容占用, 先不处理; 本次电影仍写入 “{Path.GetFileName(dir)}”");
        return dir;
    }

    /// <summary>本次是非电影、同名目录是电影: 旧电影目录改名 "原名1", 新内容占用原名目录。</summary>
    private static string OtherElsewhere(string dir, DirInfo existing, long currentSeasonId, bool allowRename,
        ResolverDependencies dependencies)
    {
        var alternate = dir + "1";
        if (!dependencies.Probe.DirectoryExists(alternate))
        {
            if (!allowRename) return dir;
            if (!dependencies.Probe.DirectoryExists(dir)) return dir; // 探测与改名之间被删掉了
            try
            {
                dependencies.Probe.MoveDirectory(dir, alternate);
                // 内容搬到了新名字下: 旧路径的判定作废, 新路径直接记成电影
                KindCache.TryRemove(dir, out _);
                KindCache[alternate] = existing;
                Log($"“{Path.GetFileName(dir)}” 已存放电影, 目录改名为 “{Path.GetFileName(alternate)}”, 本次内容继续写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
            catch (Exception ex)
            {
                LogWarn($"同名目录改名失败: {ex.Message}; 先不处理, 本次内容仍写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
        }

        var alternateInfo = Detect(alternate, dependencies);
        if (alternateInfo.Kind == BbContentKind.Other)
        {
            if (IsDifferentWork(alternateInfo.SeasonId, currentSeasonId))
                return OrdinalDirectory(dir, currentSeasonId, dependencies);
            return alternate;
        }

        // "原名1" 里也是电影: 说明同名电影已经先分过流, 把原名下这部挪到顺延名, 本次内容占原名
        if (alternateInfo.Kind == BbContentKind.Movie && existing.SeasonId > 0)
        {
            if (!allowRename) return dir;
            var retired = OrdinalDirectory(dir, existing.SeasonId, dependencies);
            if (string.Equals(retired, dir, StringComparison.Ordinal)) return dir;
            try
            {
                dependencies.Probe.MoveDirectory(dir, retired);
                KindCache.TryRemove(dir, out _);
                KindCache[retired] = existing;
                Log($"“{Path.GetFileName(dir)}” 已存放电影, 目录改名为 “{Path.GetFileName(retired)}”, 本次内容继续写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
            catch (Exception ex)
            {
                LogWarn($"同名目录改名失败: {ex.Message}; 先不处理, 本次内容仍写入 “{Path.GetFileName(dir)}”");
                return dir;
            }
        }

        LogWarn($"“{Path.GetFileName(alternate)}” 已被其他内容占用, 先不处理; 本次内容仍写入 “{Path.GetFileName(dir)}”");
        return dir;
    }

    /// <summary>
    /// "原名" 已被另一部作品占用时, 按 "原名(1)" "原名(2)" 顺延取第一个空位。
    /// 顺延目录里若已经是同一部作品(season_id 相同)则直接复用, 反复下载不会越排越多。
    /// 判不出身份的目录一律当作已占用, 宁可多排一位也不混写。
    /// </summary>
    private static string OrdinalDirectory(string dir, long currentSeasonId, ResolverDependencies dependencies)
    {
        var name = Path.GetFileName(dir);
        for (var index = 1; index <= MaxOrdinalIndex; index++)
        {
            var candidate = $"{dir}({index})";
            if (!dependencies.Probe.DirectoryExists(candidate))
            {
                Log($"“{name}” 已存放另一部同名作品, 本次保存到 “{name}({index})”");
                return candidate;
            }

            var info = Detect(candidate, dependencies);
            if (info.Kind != BbContentKind.Unknown && currentSeasonId > 0 && info.SeasonId == currentSeasonId)
                return candidate;
        }

        LogWarn($"“{name}” 已排到 ({MaxOrdinalIndex}) 仍没有空位, 先不处理; 本次内容仍写入 “{name}”");
        return dir;
    }

    // 只有两边都能证明自己是哪一部、而且确实不是同一部时才算冲突
    private static bool IsDifferentWork(long existingSeasonId, long currentSeasonId) =>
        existingSeasonId != 0 && currentSeasonId != 0 && existingSeasonId != currentSeasonId;

    private static DirInfo Detect(string dir, ResolverDependencies dependencies)
    {
        if (KindCache.TryGetValue(dir, out var cached)) return cached;
        var info = DetectCore(dir, dependencies);
        KindCache[dir] = info;
        return info;
    }

    private static DirInfo DetectCore(string dir, ResolverDependencies dependencies)
    {
        var fromMetadata = DetectFromMetadata(dir, dependencies);
        return fromMetadata.Kind != BbContentKind.Unknown ? fromMetadata : DetectFromFiles(dir, dependencies);
    }

    /// <summary>
    /// 优先读目录里的 bbdownt.json。新版本写入了 seasonId + showSeasonType 时完全离线判定;
    /// 旧文件没有这两个键, 才用 url 里的 ss/ep 号反查 PGC 接口。
    /// </summary>
    private static DirInfo DetectFromMetadata(string dir, ResolverDependencies dependencies)
    {
        var metadata = BbdowntMetadataReader.TryRead(dir);
        if (metadata is null) return DirInfo.Unknown;

        // 两个值都在: 不再查接口, 冲突判定一次网络请求都不需要
        if (metadata.SeasonId > 0 && metadata.ShowSeasonType != 0)
            return new DirInfo(KindFromSeasonType(metadata.ShowSeasonType), metadata.SeasonId);

        var match = BangumiPathId.Match(metadata.Url);
        if (!match.Success) return DirInfo.Unknown;

        PgcWork? work;
        try
        {
            work = dependencies.FetchWork(match.Groups["kind"].Value.ToLowerInvariant() + match.Groups["id"].Value);
        }
        catch (Exception)
        {
            return DirInfo.Unknown;
        }

        if (work is null) return DirInfo.Unknown;
        return new DirInfo(KindFromSeasonType(work.ShowSeasonType), work.SeasonId);
    }

    private static DirInfo DetectFromFiles(string dir, ResolverDependencies dependencies)
    {
        var files = dependencies.Probe.EnumerateVideoFiles(dir);
        if (files.Count == 0) return DirInfo.Unknown;
        if (files.Count > 1) return new DirInfo(BbContentKind.Other, 0);

        var seconds = dependencies.Probe.ProbeDurationSeconds(files[0]);
        if (seconds is not { } value || value <= 0) return DirInfo.Unknown;
        return new DirInfo(value >= MovieDurationThreshold.TotalSeconds ? BbContentKind.Movie : BbContentKind.Other, 0);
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

    internal static string CleanTitle(string title) =>
        BBDownTUtil.GetValidFileName(title, "_", filterSlash: true).Trim().TrimEnd('.').Trim();

    /// <summary>
    /// 反查 PGC 接口。ss 号走 season_id, ep 号走 ep_id; 两者返回的首层都有 show_season_type 与 season_id。
    /// 失败返回 null, 由调用方按"无法判定"处理, 绝不当成电影。
    /// </summary>
    internal static PgcWork? FetchWorkFromApi(string seasonOrEpisodeId)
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
            var seasonId = TryGetLong(result, "season_id");
            return effective == 0 && seasonId == 0 ? null : new PgcWork(effective, seasonId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int TryGetInt(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == System.Text.Json.JsonValueKind.Number
        && value.TryGetInt32(out var parsed) ? parsed : 0;

    private static long TryGetLong(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && value.ValueKind == System.Text.Json.JsonValueKind.Number
        && value.TryGetInt64(out var parsed) ? parsed : 0;
}
