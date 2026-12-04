using System.CommandLine;
using System.Linq;

namespace BBDownT.Tests;

public class CommandLineInvokerTests
{
    [Fact]
    public async Task SimplyMuxOption_IsRegisteredAndBound()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        var exitCode = await rootCommand.InvokeAsync(["BV1xx411c7mD", "--simply-mux"]);

        Assert.Equal(0, exitCode);
        Assert.NotNull(boundOption);
        Assert.True(boundOption.SimplyMux);
    }

    [Fact]
    public async Task SelectSeriesOption_IsRegisteredAndBoundAlongsideScratchDir()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        var exitCode = await rootCommand.InvokeAsync(
            ["BV1xx411c7mD", "-S", "黎明前奏 日配版=1-3,U探泰拉", "-sd", @"C:\temp"]);

        Assert.Equal(0, exitCode);
        Assert.NotNull(boundOption);
        Assert.True(boundOption.SelectSeriesSpecified);
        Assert.Equal("黎明前奏 日配版=1-3,U探泰拉", boundOption.SelectSeries);
        // -S 不能被 -sd 的大小写前缀吞掉
        Assert.Equal(@"C:\temp", boundOption.ScratchDir);
    }

    [Fact]
    public async Task SelectSeriesOption_DefaultsToUnspecified()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        var exitCode = await rootCommand.InvokeAsync(["BV1xx411c7mD"]);

        Assert.Equal(0, exitCode);
        Assert.NotNull(boundOption);
        Assert.False(boundOption.SelectSeriesSpecified);
        Assert.Null(boundOption.SelectSeries);
    }

    [Fact]
    public async Task MetadataOnlyOption_IsRegisteredAndBound()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        var exitCode = await rootCommand.InvokeAsync(["BV1xx411c7mD", "--metadata-only"]);

        Assert.Equal(0, exitCode);
        Assert.NotNull(boundOption);
        Assert.True(boundOption.MetadataOnly);
    }

    [Fact]
    public async Task MetadataOnlyOption_DefaultsToDisabled()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        await rootCommand.InvokeAsync(["BV1xx411c7mD"]);

        Assert.NotNull(boundOption);
        Assert.False(boundOption.MetadataOnly);
    }

    [Fact]
    public async Task JsonOnlyOption_IsRegisteredAndBound()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        var exitCode = await rootCommand.InvokeAsync(["BV1xx411c7mD", "--json-only"]);

        Assert.Equal(0, exitCode);
        Assert.NotNull(boundOption);
        Assert.True(boundOption.JsonOnly);
    }

    [Fact]
    public void UpdateDownloaded_RegistersUdAlias()
    {
        var command = CommandLineInvoker.GetUpdateDownloadedCommand((option, dir) => Task.CompletedTask);

        Assert.True(command.HasAlias("ud"));
    }

    [Fact]
    public void BuildUsageLine_ForUpdateDownloaded_DoesNotIncludeRootUrlArgument()
    {
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((_, _) => Task.CompletedTask));
        var updateDownloaded = rootCommand.Subcommands.Single(command => command.HasAlias("ud"));

        var usage = CommandLineHelp.BuildUsageLine(updateDownloaded);

        Assert.EndsWith(" update-downloaded [<dir>] [options]", usage);
        Assert.DoesNotContain("<url>", usage);
        Assert.EndsWith("<url> [command] [options]", CommandLineHelp.BuildUsageLine(rootCommand));
    }

    [Fact]
    public async Task SidecarMetadataOptions_AreRegisteredAndBound()
    {
        var export = await BindAsync(["-em"]);
        var apply = await BindAsync(["--apply-metadata"]);

        Assert.True(export.MetadataExport);
        Assert.False(apply.MetadataExport);
        Assert.True(apply.MetadataApply);
    }

    [Fact]
    public void RootExecution_RejectsUpdateDownloadedOnlyOptions()
    {
        var ex = Assert.Throws<ArgumentException>(() => Program.RejectUpdateDownloadedOnlyOptions(
            new MyOption { MetadataExport = true, JsonOnly = true, ScratchDir = @"D:\scratch" }));

        Assert.Contains("-em/--export-metadata", ex.Message);
        Assert.Contains("--json-only", ex.Message);
        Assert.Contains("-sd/--scratch-dir", ex.Message);
        Assert.Contains("update-downloaded(ud)", ex.Message);
    }

    [Fact]
    public void RootExecution_AllowsPlainDownloadOptions()
    {
        Program.RejectUpdateDownloadedOnlyOptions(new MyOption());
    }

    [Fact]
    public async Task ConcurrentMuxOption_DefaultsToFour_AndBindsExplicitValue()
    {
        var defaults = await BindAsync([]);
        var explicitValue = await BindAsync(["-cm", "8"]);

        Assert.Equal(4, defaults.ConcurrentMux);
        Assert.Equal(8, explicitValue.ConcurrentMux);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("17")]
    public async Task ConcurrentMuxOption_RejectsOutOfRange(string value)
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        Assert.NotEqual(0, await rootCommand.InvokeAsync(["BV1xx411c7mD", "-cm", value]));
        Assert.Null(boundOption);
    }

    [Fact]
    public async Task UpdateDownloaded_BindsExportAndApplyAliases()
    {
        MyOption? boundOption = null;
        string? boundDir = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, dir) =>
        {
            boundOption = option;
            boundDir = dir;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", "D:\\anime", "--export-metadata", "-cm", "6"]));

        Assert.NotNull(boundOption);
        Assert.Equal("D:\\anime", boundDir);
        Assert.Equal("", boundOption.Url);
        Assert.True(boundOption.MetadataExport);
        Assert.Equal(6, boundOption.ConcurrentMux);
    }

    [Fact]
    public async Task UpdateDownloaded_BindsLocalExportAlias()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, _) =>
        {
            boundOption = option;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", "D:\\anime", "-eml"]));

        Assert.NotNull(boundOption);
        Assert.True(boundOption!.MetadataExportLocal);
        Assert.False(boundOption.MetadataExport);
        Assert.False(boundOption.MetadataApply);
    }

    [Theory]
    [InlineData("-ns")]
    [InlineData("--new-seasons")]
    public async Task UpdateDownloaded_BindsNewSeasons(string alias)
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, _) =>
        {
            boundOption = option;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", "D:\\anime", alias]));

        Assert.NotNull(boundOption);
        Assert.True(boundOption!.NewSeasons);
    }

    [Fact]
    public async Task UpdateDownloaded_NewSeasonsOffByDefault()
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, _) =>
        {
            boundOption = option;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", "D:\\anime"]));

        Assert.NotNull(boundOption);
        Assert.False(boundOption!.NewSeasons);
    }

    [Fact]
    public async Task NoFaststartOption_IsRegisteredBoundAndOffByDefault()    {
        var defaults = await BindAsync([]);
        var explicitValue = await BindAsync(["--no-faststart"]);

        Assert.False(defaults.NoFaststart);
        Assert.True(explicitValue.NoFaststart);
    }

    [Fact]
    public async Task ScratchDirOption_DefaultsToEmpty_AndBindsExplicitValue()
    {
        var defaults = await BindAsync([]);
        var explicitValue = await BindAsync(["-sd", "%TEMP%\\bbdown-scratch"]);

        Assert.Equal("", defaults.ScratchDir);
        Assert.Equal("%TEMP%\\bbdown-scratch", explicitValue.ScratchDir);
    }

    /// <summary>
    /// 值必须是必填的: 若允许缺值, "--scratch-dir -cm 2" 就会把 -cm 当成目录名吞掉,
    /// 而 binder 补默认值也救不回这种歧义。
    /// </summary>
    [Theory]
    [InlineData("-sd")]
    [InlineData("--scratch-dir")]
    public async Task ScratchDirOption_RequiresAValue(string alias)
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });

        Assert.NotEqual(0, await rootCommand.InvokeAsync(["BV1xx411c7mD", alias, "-cm", "2"]));
        Assert.Null(boundOption);
    }

    [Fact]
    public async Task UpdateDownloaded_BindsScratchDirForTheApplyStep()
    {
        MyOption? boundOption = null;
        string? boundDir = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, dir) =>
        {
            boundOption = option;
            boundDir = dir;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", @"D:\anime", "-am", "-sd", @"D:\scratch"]));

        Assert.Equal(@"D:\anime", boundDir);
        Assert.True(boundOption!.MetadataApply);
        Assert.Equal(@"D:\scratch", boundOption.ScratchDir);
    }

    private static async Task<MyOption> BindAsync(string[] args)
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(option =>
        {
            boundOption = option;
            return Task.CompletedTask;
        });
        await rootCommand.InvokeAsync(["BV1xx411c7mD", ..args]);
        return boundOption!;
    }

    [Fact]
    public async Task UpdateDownloaded_BindsDirectoryAndInheritedRootOptions()
    {
        MyOption? boundOption = null;
        string? boundDir = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, dir) =>
        {
            boundOption = option;
            boundDir = dir;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["ud", "D:\\anime", "-dd", "-p", "ALL", "--delay-per-video", "3"]));

        Assert.NotNull(boundOption);
        Assert.Equal("D:\\anime", boundDir);
        Assert.Equal("", boundOption.Url);
        Assert.True(boundOption.DownloadDanmaku);
        Assert.Equal("ALL", boundOption.SelectPage);
        Assert.True(boundOption.SelectPageSpecified);
        Assert.Equal(3, boundOption.DelayPerVideo);
    }

    [Theory]
    [InlineData("", 3)]
    [InlineData("0", 0)]
    [InlineData("20", 20)]
    public async Task UpdateDownloaded_BindsThreeSecondDirectoryDelayUnlessOverridden(string delayArgument, int expected)
    {
        MyOption? boundOption = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, _) =>
        {
            boundOption = option;
            return Task.CompletedTask;
        }));

        var args = new List<string> { "ud" };
        if (delayArgument.Length > 0)
        {
            args.Add("--delay-per-video");
            args.Add(delayArgument);
        }

        Assert.Equal(0, await rootCommand.InvokeAsync(args.ToArray()));

        Assert.NotNull(boundOption);
        Assert.Equal(expected, boundOption.DelayPerVideo);
    }

    [Fact]
    public async Task UpdateDownloaded_WithoutDirectory_BindsEmptyDirectory()
    {
        string? boundDir = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((option, dir) =>
        {
            boundDir = dir;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["update-downloaded"]));

        Assert.Equal("", boundDir);
    }

    [Fact]
    public async Task Login_BindsImageAndStyleOptions()
    {
        LoginQr? bound = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetLoginCommand("login", "登录", qr =>
        {
            bound = qr;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["login", "-img", "--qr-style", "block"]));

        Assert.NotNull(bound);
        Assert.True(bound.Value.OpenImage);
        Assert.Equal("block", bound.Value.Style);
    }

    [Fact]
    public async Task Login_WithoutOptions_DefaultsToTerminalCompact()
    {
        LoginQr? bound = null;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetLoginCommand("login", "登录", qr =>
        {
            bound = qr;
            return Task.CompletedTask;
        }));

        Assert.Equal(0, await rootCommand.InvokeAsync(["login"]));

        Assert.NotNull(bound);
        Assert.False(bound.Value.OpenImage);
        Assert.Null(bound.Value.Style);
        Assert.True(QrConsoleRender.UsesHalfBlocks(bound.Value.Style));
    }

    [Fact]
    public async Task Login_InvalidStyle_IsRejectedBeforeHandlerRuns()
    {
        var invoked = false;
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetLoginCommand("login", "登录", _ =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));

        Assert.NotEqual(0, await rootCommand.InvokeAsync(["login", "-qs", "half"]));

        Assert.False(invoked);
    }
}
