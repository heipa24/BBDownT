using BBDownT.Gui;

namespace BBDownT.Tests;

/// <summary>GUI 日志缓冲与控制台接管。只测内存里的纯逻辑, 不动真实控制台。</summary>
public class GuiLogTests
{
    [Fact]
    public void Writer_EndsLineOnWindowsNewline()
    {
        var log = new GuiLog();
        var writer = new GuiLogWriter(log);

        writer.Write("第一行\r\n第二行\r\n");

        var snapshot = log.Since(0);
        Assert.Equal([ "第一行", "第二行" ], snapshot.Lines.Select(line => line.Text));
        Assert.Equal(2, snapshot.Next);
    }

    [Fact]
    public void Writer_KeepsOnlyLastProgressFrame()
    {
        var log = new GuiLog();
        var writer = new GuiLogWriter(log);

        writer.Write("下载中 10%\r下载中 55%\r下载中 100%\n");

        Assert.Equal("下载中 100%", Assert.Single(log.Since(0).Lines).Text);
    }

    [Fact]
    public void Writer_StripsAnsiColors()
    {
        var log = new GuiLog();
        var writer = new GuiLogWriter(log);

        writer.Write("\u001b[32m成功\u001b[0m\n");

        Assert.Equal("成功", Assert.Single(log.Since(0).Lines).Text);
    }

    [Fact]
    public void Since_ReturnsOnlyLinesAfterTheCursor()
    {
        var log = new GuiLog();
        log.Add("a");
        log.Add("b");
        log.Add("c");

        var snapshot = log.Since(1);

        Assert.Equal(3, snapshot.Next);
        Assert.Equal([ "b", "c" ], snapshot.Lines.Select(line => line.Text));
        Assert.Empty(log.Since(3).Lines);
    }

    [Fact]
    public void Ring_KeepsNewestLines()
    {
        var log = new GuiLog();
        for (var i = 0; i < 2100; i++) log.Add($"line {i}");

        var snapshot = log.Since(0);

        Assert.Equal(2100, snapshot.Next);
        Assert.Equal(2000, snapshot.Lines.Count);
        Assert.Equal("line 100", snapshot.Lines[0].Text);
        Assert.Equal("line 2099", snapshot.Lines[^1].Text);
    }
}
