using System;
using System.Collections.Generic;
using System.IO;
using BBDownT.Core.Util;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// --scratch-dir：把元数据写回的整集暂存放到另一块盘上。
///
/// 收益来自读流与写流分属两块物理盘：媒体库在机械盘（尤其 SMR）时，同卷暂存会让同一个磁头
/// 一边顺序读源文件一边顺序写整集输出，实测 40 MB/s 的盘上单集 1.36GB 要 161～252 秒；
/// 暂存到 NVMe 再拷回只要 33～37 秒——已经贴着"无论如何都要往 HDD 写一遍"的地板。
///
/// 只有两件事是新的：暂存文件写在别的目录，以及发布前多一次可取消的跨卷拷贝。发布仍然是一次
/// 同卷改名（见 <see cref="MediaOutput.Write"/>），所以原文件最多只会被打开一次，拷贝没跑完
/// 绝不可能伤到它。
///
/// 全程是"有没有优化"而不是"对不对"：解析失败、目录不可写、与目标同卷、空间测不出来，一律退回
/// 今天在视频旁边暂存的行为并说明原因。
/// </summary>
internal sealed class MediaScratch
{
    /// <summary>分块拷贝的块大小：取消检查要落在同一个大文件内部，而不是只在文件之间。</summary>
    private const int ChunkSize = 1 << 20;

    private const long HeadroomFloor = 64L * 1024 * 1024;

    internal string Directory { get; }

    /// <summary>解析时量到的一次余量快照, 供扫描日志与整批预检使用。</summary>
    internal long? AvailableFreeBytes { get; private set; }

    /// <summary>本次运行在暂存卷上清掉的孤儿数量, 只在解析时产生一次。</summary>
    internal int SweptStaleFiles { get; private set; }

    private readonly Func<string, long?> freeSpaceProbe;

    /// <summary>投递动作的注入位, 默认为真正的分块拷贝; 失败与半截拷贝只有它能造出来。</summary>
    private readonly Action<string, string>? deliverOverride;

    /// <summary>
    /// 解析结果按(暂存目录, 目标卷根)记忆。正常下载链路每个视频都会走一次 SetUpWork, 没有这张表就会
    /// 在每个视频上重扫一遍暂存目录(真实 %TEMP% 上是 O(n²)), 还会把同一句退回警告刷几十遍。
    /// </summary>
    private static readonly Dictionary<string, MediaScratch?> Resolved = new(StringComparer.Ordinal);

    private static readonly object ResolveGate = new();

    private MediaScratch(string directory, Func<string, long?> freeSpaceProbe, Action<string, string>? deliverOverride = null)
    {
        Directory = directory;
        this.freeSpaceProbe = freeSpaceProbe;
        this.deliverOverride = deliverOverride;
    }

    /// <summary>
    /// 把 --scratch-dir 的值解析成一个可用的暂存卷, 不需要优化时返回 null(即今天的行为)。
    /// 永不抛: 这个参数只决定性能, 不该让一次写回因为目录选错而失败。
    /// </summary>
    /// <param name="optionValue">原始参数值, 允许 %TEMP% 这类环境变量写法</param>
    /// <param name="destinationDir">目标文件所在目录, 用于判定是否真的跨卷</param>
    /// <param name="freeSpaceProbe">空间探测注入位, CI 只有一个卷, 没有它就测不到路由</param>
    internal static MediaScratch? Resolve(string optionValue, string destinationDir,
        Func<string, long?>? freeSpaceProbe = null)
    {
        // 没给参数时一个字都不打印: 未启用的路径日志必须与今天逐字相同
        if (string.IsNullOrWhiteSpace(optionValue)) return null;

        var directory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(optionValue.Trim()));
        var key = directory + "\n" + (Path.GetPathRoot(Path.GetFullPath(destinationDir)) ?? "");
        lock (ResolveGate)
        {
            if (Resolved.TryGetValue(key, out var cached)) return cached;
            var scratch = ResolveOnce(directory, destinationDir, freeSpaceProbe ?? ProbeFreeSpace);
            // 退回也记账: 同一个目录+同一个目标卷只判一次、只说一次
            Resolved[key] = scratch;
            return scratch;
        }
    }

    private static MediaScratch? ResolveOnce(string directory, string destinationDir,
        Func<string, long?> freeSpaceProbe)
    {
        var destinationRoot = Path.GetPathRoot(Path.GetFullPath(destinationDir)) ?? "";
        if (SameVolume(destinationRoot, directory))
        {
            LogDebug($"--scratch-dir {directory} 与目标文件同在 {destinationRoot}, 原地暂存即可, 不做跨卷拷贝");
            return null;
        }

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            // 建目录对已存在但只读的目录会静默成功, "可写不可删"又是企业策略机的真实场景, 所以真写一字节再删掉
            var probeFile = Path.Combine(directory, $".{Guid.NewGuid():N}.scratch-probe");
            File.WriteAllText(probeFile, "0");
            File.Delete(probeFile);
        }
        catch (Exception ex)
        {
            LogWarn($"--scratch-dir {directory} 不可写, 本次改在视频旁边暂存: {ex.Message}");
            return null;
        }

        var scratch = ForDirectory(directory, freeSpaceProbe);
        scratch.SweptStaleFiles = MediaOutput.SweepStaleScratch(directory);
        // --metadata-only 那条链没有扫描日志, 这行是它唯一的"暂存真的换卷了"信号(每个目录+卷只说一次)
        LogDebug($"--scratch-dir 生效: 整集暂存写到 {directory}, 发布仍是目标卷上的一次改名");
        return scratch;
    }

    /// <summary>
    /// 跳过卷判定与可写试探直接按目录建实例: 单元测试要在同一个临时卷上验证"跨目录暂存 + 拷回 + 同卷改名"
    /// 这套机制本身, 真实跨卷由环境变量门控的用例负责。不参与 <see cref="Resolved"/> 记忆。
    /// </summary>
    /// <param name="deliver">投递动作注入位, 用于伪造拷贝失败与半截拷贝</param>
    internal static MediaScratch ForDirectory(string directory, Func<string, long?>? freeSpaceProbe = null,
        Action<string, string>? deliver = null)
    {
        var scratch = new MediaScratch(Path.GetFullPath(directory), freeSpaceProbe ?? ProbeFreeSpace, deliver);
        scratch.AvailableFreeBytes = scratch.freeSpaceProbe(scratch.Directory);
        return scratch;
    }

    internal string PathFor(string stagedName) => Path.Combine(Directory, stagedName);

    /// <summary>
    /// 放下一集所需的余量: -c copy 的输出约等于输入, 再留 1/16(下限 64MB)给文件系统与并发写缓冲。
    /// </summary>
    internal static long RequiredSpaceFor(long payloadBytes) =>
        payloadBytes + Math.Max(HeadroomFloor, payloadBytes / 16);

    /// <summary>
    /// 单个文件起 ffmpeg 前的判定。每次都重新探测: 并发 worker 会互相吃掉余量, 解析时的快照只够看趋势。
    /// 测不出来就当不设限(失败开放), 免得 UNC/配额盘把一条本来能跑的命令挡住。
    /// </summary>
    internal bool HasRoomFor(long payloadBytes)
    {
        var free = freeSpaceProbe(Directory);
        if (free is null) return true;
        AvailableFreeBytes = free;
        return free.Value >= RequiredSpaceFor(payloadBytes);
    }

    /// <summary>
    /// 把整集产物从暂存卷搬回目标卷的发布位。逐块读 <see cref="CallCancel.Token"/>, 所以 Ctrl+C 能落在
    /// 一个 1.36GB 文件的拷贝中间, 而不是等它结束; 被掐断时这里抛 OperationCanceledException,
    /// 调用方按中断处理(原文件尚未被动过)。
    /// </summary>
    internal void Deliver(string working, string staged)
    {
        if (deliverOverride is not null)
        {
            deliverOverride(working, staged);
            return;
        }

        using var source = new FileStream(working, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite, ChunkSize, FileOptions.SequentialScan);
        using var target = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, ChunkSize);
        var buffer = new byte[ChunkSize];
        while (true)
        {
            CallCancel.Token.ThrowIfCancellationRequested();
            var read = source.Read(buffer);
            if (read == 0) break;
            target.Write(buffer.AsSpan(0, read));
        }
    }

    /// <summary>
    /// 可用空间(尊重配额与保留块, 不是 TotalFreeSpace)。测不出来返回 null 表示"不设限"。
    /// </summary>
    internal static long? ProbeFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception)
        {
            // UNC 共享会让 DriveInfo 直接抛 ArgumentException, 光盘/网络盘也一样: 判不了就不设限
            return null;
        }
    }

    /// <summary>
    /// 只比较卷根: 两个分区同属一块物理盘会被判成不同卷, 于是白拷一遍——这只会慢, 不会错。
    /// 引入 GetVolumeNameForVolumeMountPoint 之类的 P/Invoke 去分辨物理设备, 对一个纯性能判定不值。
    /// </summary>
    private static bool SameVolume(string first, string second) => string.Equals(
        Path.GetPathRoot(first) ?? "",
        Path.GetPathRoot(second) ?? "",
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
