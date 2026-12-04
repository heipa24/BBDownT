using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BBDownT.Gui;

internal sealed record GuiLogLine(int Seq, string Text);

internal sealed record GuiLogSnapshot(int Next, IReadOnlyList<GuiLogLine> Lines);

/// <summary>
/// GUI 期间的终端输出暂存处。页面轮询 /api/logs 从这里取, 终端在参数阶段保持安静;
/// 子进程启动前恢复真实控制台, 下载输出仍然走终端。
/// </summary>
internal sealed class GuiLog
{
    private const int Capacity = 2000;
    private readonly object sync = new();
    private readonly Queue<GuiLogLine> lines = new();
    private int next;

    internal void Add(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (sync)
        {
            lines.Enqueue(new GuiLogLine(++next, text));
            while (lines.Count > Capacity) lines.Dequeue();
        }
    }

    internal void AddLines(IEnumerable<string> parts)
    {
        foreach (var part in parts) Add(part);
    }

    internal GuiLogSnapshot Since(int seq)
    {
        lock (sync)
        {
            return new GuiLogSnapshot(next, lines.Where(line => line.Seq > seq).ToArray());
        }
    }

    internal int Next
    {
        get { lock (sync) return next; }
    }
}

/// <summary>把 Console.Out/Error 接到 GuiLog: 去掉 ANSI 控制序列与进度条的回车重绘。</summary>
internal sealed class GuiLogWriter : TextWriter
{
    private static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private readonly GuiLog log;
    private readonly StringBuilder pending = new();
    private bool pendingCarriageReturn;

    internal GuiLogWriter(GuiLog log) => this.log = log;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        // Windows 的换行是 \r\n: 先记住 \r, 见到 \n 才结束一行;
        // 单独出现的 \r 才是进度条的原地重画, 丢掉旧内容只保留最后一帧。
        if (value == '\r')
        {
            pendingCarriageReturn = true;
            return;
        }
        if (value == '\n')
        {
            pendingCarriageReturn = false;
            FlushLine();
            return;
        }
        if (pendingCarriageReturn)
        {
            pendingCarriageReturn = false;
            pending.Clear();
        }
        if (pending.Length < 4000) pending.Append(value);
    }

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        foreach (var ch in value) Write(ch);
    }

    public override void WriteLine(string? value)
    {
        Write(value);
        Write('\n');
    }

    public override void Flush()
    {
        pendingCarriageReturn = false;
        if (pending.Length > 0) FlushLine();
    }

    private void FlushLine()
    {
        var text = Ansi.Replace(pending.ToString(), "").TrimEnd();
        pending.Clear();
        if (text.Length == 0) return;
        log.Add(text);
    }
}

/// <summary>GUI 进程内的控制台接管。子进程继承的是 OS 句柄, 不受 Console.SetOut 影响。</summary>
internal static class GuiConsole
{
    private static readonly object Sync = new();
    private static TextWriter? originalOut;
    private static TextWriter? originalError;
    private static bool captured;

    internal static void Capture(GuiLog log)
    {
        lock (Sync)
        {
            if (captured) return;
            originalOut = Console.Out;
            originalError = Console.Error;
            Console.SetOut(new GuiLogWriter(log));
            Console.SetError(new GuiLogWriter(log));
            captured = true;
        }
    }

    internal static void Restore()
    {
        lock (Sync)
        {
            if (!captured) return;
            Console.SetOut(originalOut!);
            Console.SetError(originalError!);
            Console.ResetColor();
            captured = false;
        }
    }

    /// <summary>只有自动打开浏览器失败这类必须让用户看到地址的情况才写回真实终端。</summary>
    internal static void WriteOriginalError(string text)
    {
        var writer = originalError ?? Console.Error;
        try
        {
            writer.WriteLine(text);
            writer.Flush();
        }
        catch (Exception)
        {
            // 终端已经不可写时不再抛, 页面日志里仍有一条。
        }
    }
}
