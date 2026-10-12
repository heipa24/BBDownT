using System;

namespace BBDownT;

/// <summary>
/// 把控制台恢复到"人还能用这个终端"的状态。
///
/// Ctrl+C 的两条出路都需要它：硬退路径原本就地内联这几行，协作中断路径同样不能把
/// 光标藏起来、把颜色留着就走——进度条在用 ASCII/ANSI 覆盖行的过程中会改这些状态。
/// 每一步都单独吞异常：控制台已经坏掉时不该让收尾再抛一次。
/// </summary>
internal static class ConsoleState
{
    internal static void Restore()
    {
        try { Console.ResetColor(); } catch { }
        try { Console.CursorVisible = true; } catch { }
        try
        {
            // 交互选择会把回显关掉，POSIX 终端上只能靠 stty 打开
            if (!OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start("stty", "echo");
        }
        catch { }
    }
}
