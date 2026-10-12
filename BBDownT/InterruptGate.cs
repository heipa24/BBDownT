using System;
using System.Threading;

namespace BBDownT;

/// <summary>
/// Ctrl+C 的"让路"闸门：只有 --apply-metadata 这类能安全收尾的长任务会打开它。
///
/// 默认行为一字不改——Program 的 CancelKeyPress 依旧是 Force Exit + Environment.Exit(0)。
/// 闸门打开时第一次 Ctrl+C 交给任务自己收尾（取消正在跑的 ffmpeg、丢弃暂存文件、汇报剩余），
/// 第二次 Ctrl+C 不再拦，于是原来的硬退出继续当逃生舱用。
/// </summary>
internal static class InterruptGate
{
    private static readonly object Sync = new();
    private static CancellationTokenSource? source;
    private static bool firstHandled;

    /// <summary>本次进程里是否真的按过 Ctrl+C。网络超时同样会以取消异常冒上来，靠它区分两者。</summary>
    internal static bool WasRequested { get; private set; }

    internal static CancellationToken Begin()
    {
        lock (Sync)
        {
            source?.Dispose();
            source = new CancellationTokenSource();
            firstHandled = false;
            WasRequested = false;
            return source.Token;
        }
    }

    internal static void End()
    {
        lock (Sync)
        {
            source?.Dispose();
            source = null;
            firstHandled = false;
        }
    }

    internal static void RequestStop()
    {
        lock (Sync)
        {
            if (source is null) return;
            WasRequested = true;
            source.Cancel();
        }
    }

    /// <summary>
    /// 由 Program.Console_CancelKeyPress 最先调用。返回 true 表示这次按键交给任务收尾,
    /// 调用方不得再 Environment.Exit; 返回 false 表示按原路硬退。
    /// </summary>
    internal static bool DeferToOwner(ConsoleCancelEventArgs e)
    {
        lock (Sync)
        {
            if (source is null) return false;
            // 第二次 Ctrl+C: 收尾没能停下来, 放行给原来的 Force Exit
            if (firstHandled) return false;
            firstHandled = true;
            WasRequested = true;
            e.Cancel = true;
            source.Cancel();
            return true;
        }
    }
}
