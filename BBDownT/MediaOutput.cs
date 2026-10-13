using System;
using System.IO;
using System.Linq;

namespace BBDownT;

internal static class MediaOutput
{
    /// <param name="scratch">跨卷暂存, 见 <see cref="MediaScratch"/>; 不传就是同卷暂存加改名</param>
    internal static bool Write(string destination, Func<string, int> write, MediaScratch? scratch = null)
    {
        destination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        // 上一次被硬杀(走到 Environment.Exit, finally 跑不到)留下的半截暂存文件在这里收掉。
        // 同一个目标文件在同一进程内只会有一个写者, 因此匹配该命名模式的旧文件必然是孤儿。
        SweepStaleStaged(destination);
        var name = StagedNameFor(destination);
        // staged 恒在目标卷上: 发布永远是它的一次同卷改名, 原文件因此只被打开这一次,
        // 跨卷拷贝没跑完就不可能伤到原文件。
        var staged = Path.Combine(directory, name);
        var working = scratch is null ? staged : scratch.PathFor(name);
        try
        {
            if (write(working) != 0 || !File.Exists(working) || new FileInfo(working).Length == 0)
                return false;
            if (working != staged)
            {
                scratch!.Deliver(working, staged);
                // 只比长度: 半截拷贝绝不该被改名发布, 而全文件校验的代价抵不过它防的那点概率
                if (new FileInfo(staged).Length != new FileInfo(working).Length)
                    return false;
            }
            File.Move(staged, destination, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
            try
            {
                if (working != staged && File.Exists(working)) File.Delete(working);
            }
            catch (Exception)
            {
                // 暂存卷上的文件被占用时不该把一次成功的写回翻成异常, 残留交给 SweepStaleScratch
            }
        }
    }

    /// <summary>
    /// 暂存文件的命名, 暂存卷与目标卷共用同一个名字: 于是两处清扫只有一条规则, 跨卷投递也只是改名复制。
    /// 它同时是 <see cref="SweepStaleStaged"/> 与 <see cref="SweepStaleScratch"/> 的匹配依据, 必须与
    /// <see cref="IsStagedShape"/> 严格同构。
    /// </summary>
    private static string StagedNameFor(string destination) =>
        $".{Path.GetFileNameWithoutExtension(destination)}.{Guid.NewGuid():N}.partial{Path.GetExtension(destination)}";

    /// <summary>
    /// 清掉上一次被硬杀(Environment.Exit/崩溃, finally 跑不到)留下的半截暂存文件。
    /// 只删严格匹配本文件命名模式、且已经一分钟没动过的——正在被另一个写者使用的绝不出手。
    /// </summary>
    internal static int SweepStaleStaged(string destination)
    {
        destination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(directory)) return 0;

        var stem = "." + Path.GetFileNameWithoutExtension(destination) + ".";
        var tail = ".partial" + Path.GetExtension(destination);
        var removed = 0;
        foreach (var candidate in Directory.EnumerateFiles(directory, "*" + tail, SearchOption.TopDirectoryOnly))
        {
            try
            {
                var name = Path.GetFileName(candidate);
                if (!IsStagedName(name, stem, tail)) continue;
                if (DateTimeOffset.Now - File.GetLastWriteTimeUtc(candidate).ToUniversalTime() < TimeSpan.FromMinutes(1))
                    continue;
                File.Delete(candidate);
                removed++;
            }
            catch (Exception)
            {
                // 清扫是附加价值, 删不掉(占用/权限)就留着, 绝不让写回批次因此失败
            }
        }
        return removed;
    }

    private static bool IsStagedName(string fileName, string stem, string tail)
    {
        if (!fileName.StartsWith(stem, StringComparison.Ordinal) || !fileName.EndsWith(tail, StringComparison.Ordinal))
            return false;
        var guid = fileName[stem.Length..^tail.Length];
        // 只有 32 位十六进制才可能是 Guid.NewGuid():N, 避免删掉用户自己的 a.<xxx>.partial.mp4
        return guid.Length == 32 && guid.All(Uri.IsHexDigit) && IsStagedShape(fileName);
    }

    /// <summary>
    /// 暂存名的形状: <c>.&lt;主干&gt;.&lt;32 位十六进制&gt;.partial&lt;扩展名&gt;</c>。
    /// 目标卷上的清扫还能比对主干与扩展名, 暂存卷里只知道文件名, 所以判定必须只靠形状且足够严:
    /// 宁可留下一个孤儿占空间, 也不能删掉用户自己的文件。
    /// </summary>
    internal static bool IsStagedShape(string fileName)
    {
        if (!fileName.StartsWith('.')) return false;
        var parts = fileName.Split('.');
        // parts[0] 是前导点的空串, 主干至少占一段, 因此 "partial" 至少要在下标 3 上
        for (var i = parts.Length - 1; i >= 3; i--)
        {
            if (parts[i] != "partial") continue;
            var guid = parts[i - 1];
            return guid.Length == 32 && guid.All(Uri.IsHexDigit);
        }
        return false;
    }

    /// <summary>
    /// 清掉暂存卷上上次被硬杀留下的半截文件。那里没有"哪个孤儿属于哪个视频"的指向关系, 只能按形状判定,
    /// 所以每次运行只调用一次(真实的 %TEMP% 按文件调是 O(n²)), 一分钟新鲜度保护与目标卷一致。
    /// </summary>
    internal static int SweepStaleScratch(string directory)
    {
        if (!Directory.Exists(directory)) return 0;

        var removed = 0;
        foreach (var candidate in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (!IsStagedShape(Path.GetFileName(candidate))) continue;
                if (DateTimeOffset.Now - File.GetLastWriteTimeUtc(candidate).ToUniversalTime() < TimeSpan.FromMinutes(1))
                    continue;
                File.Delete(candidate);
                removed++;
            }
            catch (Exception)
            {
                // 同 SweepStaleStaged: 删不掉(占用/权限)就留着, 绝不让写回批次因此失败
            }
        }
        return removed;
    }

    internal static void DeleteInput(string input, string destination)
    {
        if (string.IsNullOrEmpty(input)) return;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetFullPath(input), Path.GetFullPath(destination), comparison))
            File.Delete(input);
    }
}
