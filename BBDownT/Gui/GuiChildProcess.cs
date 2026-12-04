using System;
using System.Diagnostics;
using System.IO;

namespace BBDownT.Gui;

/// <summary>
/// 拉起真正干活的那个子进程。句柄不重定向, 于是子进程直接写父进程所在的控制台;
/// 父进程只等它退出并透传退出码, 不读它的输出、也不与它抢 stdin。
/// </summary>
internal static class GuiChildProcess
{
    internal static ProcessStartInfo CreateStartInfo(string[] argv)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前可执行文件路径");
        var isDotnetHost = string.Equals(
            Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);

        var info = new ProcessStartInfo(processPath)
        {
            // 不重定向 stdio: 子进程继承同一个控制台, 进度条与交互提问都还在原处。
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory,
            CreateNoWindow = false
        };
        // dotnet <dll> 宿主形态下必须把程序集路径补回去, 直接执行 dll 会被当成脚本。
        if (isDotnetHost) info.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in argv) info.ArgumentList.Add(argument);
        return info;
    }

    internal static int Run(string[] argv)
    {
        using var process = Process.Start(CreateStartInfo(argv))
            ?? throw new InvalidOperationException("无法启动子进程");
        process.WaitForExit();
        return process.ExitCode;
    }
}
