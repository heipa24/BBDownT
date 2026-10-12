using System;
using System.Threading;
using BBDownT.Core.Util;

namespace BBDownT;

/// <summary>
/// Ctrl+C 的"让路"闸门：长任务用 <see cref="Begin"/> 声明"这次 Ctrl+C 我自己收尾"。
///
/// 闸门没开时行为一字不改——Program 的 CancelKeyPress 依旧是 Force Exit + Environment.Exit(0)。
/// 闸门打开时第一次 Ctrl+C 交给任务自己收尾（掐掉正在跑的 ffmpeg/aria2c、丢弃半截暂存文件、汇报剩余），
/// 第二次 Ctrl+C 不再拦，于是原来的硬退出继续当逃生舱用。
///
/// 开闸是引用计数的：ud 之类的链路会在外层闸门里再套一层 <see cref="MetadataApply"/>，
/// 嵌套只能加层，换一个 token 会把外层正在跑的活儿变成孤儿取消源。
/// 一旦取消就保持到进程结束——Ctrl+C 就是收工，不存在中途重新武装。
/// </summary>
internal static class InterruptGate
{
    private static readonly object Sync = new();
    private static CancellationTokenSource? source;
    private static int depth;
    private static bool firstHandled;

    /// <summary>本次进程里是否真的按过 Ctrl+C。网络超时同样会以取消异常冒上来，靠它区分两者。</summary>
    internal static bool WasRequested { get; private set; }

    /// <summary>
    /// 当前闸门 token，没开闸时是 <see cref="CancellationToken.None"/>。
    /// 深层调用点(网络重试、子进程等待)不必改签名也能读到取消意图。
    /// </summary>
    internal static CancellationToken Current
    {
        get { lock (Sync) return source?.Token ?? default; }
    }

    internal static CancellationToken Begin()
    {
        lock (Sync)
        {
            if (source is null)
            {
                source = new CancellationTokenSource();
                firstHandled = false;
                WasRequested = false;
                // Core 不认识本类(依赖方向是上层→Core), 由闸门把 token 递进网络层
                CallCancel.Provider = () => Current;
            }
            depth++;
            return source.Token;
        }
    }

    internal static void End()
    {
        lock (Sync)
        {
            if (source is null) return;
            if (--depth > 0) return;
            depth = 0;
            source.Dispose();
            source = null;
            firstHandled = false;
            CallCancel.Provider = static () => default;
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
