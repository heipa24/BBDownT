using System;
using System.IO;
using System.Linq;

namespace BBDownT;

internal static class MediaOutput
{
    internal static bool Write(string destination, Func<string, int> write)
    {
        destination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        // 上一次被硬杀(走到 Environment.Exit, finally 跑不到)留下的半截暂存文件在这里收掉。
        // 同一个目标文件在同一进程内只会有一个写者, 因此匹配该命名模式的旧文件必然是孤儿。
        SweepStaleStaged(destination);
        var staged = StagedPathFor(destination);
        try
        {
            if (write(staged) != 0 || !File.Exists(staged) || new FileInfo(staged).Length == 0)
                return false;
            File.Move(staged, destination, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }

    /// <summary>
    /// 暂存文件的命名(也是 <see cref="SweepStaleStaged"/> 的匹配依据), 两处必须同源。
    /// </summary>
    private static string StagedPathFor(string destination) => Path.Combine(
        Path.GetDirectoryName(destination)!,
        $".{Path.GetFileNameWithoutExtension(destination)}.{Guid.NewGuid():N}.partial{Path.GetExtension(destination)}");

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
        return guid.Length == 32 && guid.All(Uri.IsHexDigit);
    }

    internal static void DeleteInput(string input, string destination)
    {
        if (string.IsNullOrEmpty(input)) return;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetFullPath(input), Path.GetFullPath(destination), comparison))
            File.Delete(input);
    }
}
