using System.CommandLine;

namespace BBDownT.Tests;

public class CommandLineEntryTests
{
    [Fact]
    public async Task StandaloneVersion_ExitsSuccessfullyWithoutMigrationOrDownload()
    {
        var result = await Invoke(["--version"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Matches(@"^\d+\.\d+\.\d+", result.Output.Trim());
        Assert.Equal("", result.Error);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("-?")]
    public async Task HelpAliases_KeepWorkingWithoutStartingADownload(string alias)
    {
        var result = await Invoke([alias], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--download-all", result.Output);
        Assert.Contains("--delay-per-video", result.Output);
        Assert.Contains("--migrate", result.Output);
        Assert.Contains("--update", result.Output);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("url-and-unknown")]
    [InlineData("combined-version")]
    public async Task InvalidArguments_RemainRejected(string scenario)
    {
        string[] args = scenario switch
        {
            "missing" => [],
            "url-and-unknown" => ["fixture", "--unknown-option"],
            "combined-version" => ["fixture", "--version"],
            _ => throw new InvalidOperationException()
        };
        var result = await Invoke(args, config: "");

        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.Error);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task UnknownFirstToken_StillReachesTheExistingUrlValidation()
    {
        // System.CommandLine binds an otherwise-unrecognized first token to
        // the string URL argument. URL validation belongs to the work handler.
        var result = await Invoke(["--unknown-option"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.DownloadCalls);
        Assert.NotNull(result.Option);
        Assert.Equal("--unknown-option", result.Option.Url);
    }

    [Fact]
    public async Task NormalInvocation_PreservesConfigMergingAndBindingWithoutMigration()
    {
        var result = await Invoke(
            ["fixture", "--simply-mux", "--delay-per-video", "7", "--select-page", "2"],
            config: "--hide-streams\n");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(1, result.DownloadCalls);
        Assert.NotNull(result.Option);
        Assert.Equal("fixture", result.Option.Url);
        Assert.True(result.Option.SimplyMux);
        Assert.True(result.Option.HideStreams);
        Assert.Equal(7, result.Option.DelayPerVideo);
        Assert.Equal("2", result.Option.SelectPage);
        Assert.True(result.Option.SelectPageSpecified);
    }

    [Fact]
    public async Task CombinedOptions_ReachTheWorkHandlerAndOverrideConfig()
    {
        var result = await Invoke([
            "https://space.bilibili.com/42", "--download-all", "--delay-per-video=15",
            "--delay-per-page", "2", "--audio-only", "--multi-thread=false", "--force-http=false",
            "--skip-ai=false", "--subtitle-language", "zh,en", "--ai-subtitle-policy", "include",
            "-e", "hevc,avc", "-q", "1080P 高清", "-p", "2",
            "--work-dir", "downloads", "--file-pattern", "<bvid>[<dfn>]"
        ], config: "--delay-per-video\n99\n--multi-thread\ntrue\n");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.DownloadCalls);
        var option = Assert.IsType<MyOption>(result.Option);
        Assert.True(option.DownloadAll);
        Assert.Equal(15, option.DelayPerVideo);
        Assert.Equal("2", option.DelayPerPage);
        Assert.True(option.AudioOnly);
        Assert.False(option.MultiThread);
        Assert.False(option.ForceHttp);
        Assert.False(option.SkipAi);
        Assert.Equal("zh,en", option.SubtitleLanguage);
        Assert.Equal("include", option.AiSubtitlePolicy);
        Assert.Equal("hevc,avc", option.EncodingPriority);
        Assert.Equal("1080P 高清", option.DfnPriority);
        Assert.True(option.EncodingPriorityFirst);
        Assert.Equal("2", option.SelectPage);
        Assert.Equal("downloads", option.WorkDir);
        Assert.Equal("<bvid>[<dfn>]", option.FilePattern);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Migration_IsExplicitAndReturnsItsResult(int exitCode)
    {
        var result = await Invoke(["--migrate"], migrationExitCode: exitCode);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(1, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("fixture")]
    [InlineData("--version")]
    public async Task MigrationWithOtherArguments_IsRejectedWithoutMigration(string other)
    {
        var result = await Invoke(["--migrate", other]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task MigrationInConfig_IsRejectedWithoutMigrationOrDownload()
    {
        var result = await Invoke(["fixture"], config: "--migrate\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Update_IsExplicitAndReturnsItsResult(int exitCode)
    {
        var result = await Invoke(["--update"], updateExitCode: exitCode);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(1, result.UpdateCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    public static TheoryData<string[]> InvalidUpdateArguments => new()
    {
        new[] { "--update", "--help" },
        new[] { "--update", "--migrate" },
        new[] { "--update", "fixture" },
        new[] { "fixture", "--update" },
        new[] { "--update", "serve" },
        new[] { "serve", "--update" },
        new[] { "--update=true" },
        new[] { "-update" }
    };

    [Theory]
    [MemberData(nameof(InvalidUpdateArguments))]
    public async Task UpdateWithOtherArgumentsOrUnsupportedSpelling_IsRejected(string[] args)
    {
        var result = await Invoke(args);

        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.Error);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task UpdateWithConfigFile_IsRejectedBeforeReadingConfig()
    {
        var result = await Invoke(["--update"], config: "--definitely-unknown\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--update", result.Error);
        Assert.DoesNotContain("--definitely-unknown", result.Error);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task UpdateInConfig_IsRejectedWithoutUpdateOrDownload()
    {
        var result = await Invoke(["fixture"], config: "--update\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SetUpdateSource_IsExplicitAndReturnsItsResult(int exitCode)
    {
        var result = await Invoke(["--set-update-source", "artifacts"], setUpdateSourceExitCode: exitCode);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(1, result.SetUpdateSourceCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    public static TheoryData<string[]> InvalidSetUpdateSourceArguments => new()
    {
        new[] { "--set-update-source", "artifacts", "--help" },
        new[] { "--set-update-source", "artifacts", "--update" },
        new[] { "--set-update-source", "artifacts", "--migrate" },
        new[] { "fixture", "--set-update-source" },
        new[] { "--set-update-source" }
    };

    [Theory]
    [MemberData(nameof(InvalidSetUpdateSourceArguments))]
    public async Task SetUpdateSource_RejectsBeingCombinedWithOtherArguments(string[] args)
    {
        var result = await Invoke(args);

        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.Error);
        Assert.Equal(0, result.SetUpdateSourceCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task SetUpdateSource_IsRejectedBeforeReadingConfig()
    {
        var result = await Invoke(["--set-update-source", "artifacts"], config: "--definitely-unknown\n");

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("--definitely-unknown", result.Error);
        Assert.Equal(0, result.SetUpdateSourceCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task SetUpdateSourceInConfig_IsRejectedWithoutUpdateOrDownload()
    {
        var result = await Invoke(["fixture"], config: "--set-update-source .\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.SetUpdateSourceCalls);
        Assert.Equal(0, result.MigrationCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task HelpAliases_ListBothUpdateOptions()
    {
        var result = await Invoke(["--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--update", result.Output);
        Assert.Contains("--set-update-source", result.Output);
        Assert.Equal(0, result.SetUpdateSourceCalls);
        Assert.Equal(0, result.UpdateCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task MissingUrl_WithExportMetadata_PointsToUd()
    {
        var result = await Invoke(["-em"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.DownloadCalls);
        Assert.Contains("以下参数只能配合 ud 子命令使用:", result.Error);
        Assert.Contains("-em/--export-metadata 只能配合 ud 子命令使用", result.Error);
        Assert.Contains("BBDownT ud \"<目录>\" -em", result.Error);
        Assert.DoesNotContain("BBDownT \"<视频地址>\" -em", result.Error);
        Assert.DoesNotContain("Required argument missing", result.Error);
    }

    [Fact]
    public async Task MissingUrl_WithApplyMetadata_PointsToUd()
    {
        var result = await Invoke(["-am"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.DownloadCalls);
        Assert.Contains("以下参数只能配合 ud 子命令使用:", result.Error);
        Assert.Contains("-am/--apply-metadata 只能配合 ud 子命令使用", result.Error);
        Assert.Contains("BBDownT ud \"<目录>\" -am", result.Error);
        Assert.DoesNotContain("Required argument missing", result.Error);
    }

    [Fact]
    public async Task MissingUrl_WithJsonOnly_PointsToUd()
    {
        var result = await Invoke(["--json-only"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.DownloadCalls);
        Assert.Contains("以下参数只能配合 ud 子命令使用:", result.Error);
        Assert.Contains("BBDownT ud \"<目录>\" --json-only", result.Error);
        Assert.DoesNotContain("BBDownT \"<视频地址>\" --json-only", result.Error);
    }

    [Fact]
    public async Task MissingUrl_WithScratchDir_PointsToUd()
    {
        var result = await Invoke(["-sd", @"D:\scratch"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.DownloadCalls);
        Assert.Contains("以下参数只能配合 ud 子命令使用:", result.Error);
        Assert.Contains("BBDownT ud \"<目录>\" -am -sd", result.Error);
        Assert.DoesNotContain("BBDownT \"<视频地址>\" --metadata-only -sd", result.Error);
    }

    [Fact]
    public async Task MissingUrl_WithoutArguments_PrintsUsageSummary()
    {
        var result = await Invoke([]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.DownloadCalls);
        Assert.Contains("BBDownT <url> [选项]", result.Error);
        Assert.Contains("BBDownT ud <目录> [选项]", result.Error);
        Assert.DoesNotContain("Required argument missing", result.Error);
    }

    [Fact]
    public async Task RootHelp_OmitsUpdateDownloadedOnlyOptions()
    {
        var result = await Invoke(["--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("【仅 ud】", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -em, --export-metadata", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -eml, --export-metadata-local", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -am, --apply-metadata", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -cm, --concurrent-mux", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -sd, --scratch-dir", result.Output);
        Assert.DoesNotMatch(@"(?m)^  --json-only", result.Output);
        Assert.Contains("仅 ud 可用的参数见 BBDownT ud --help", result.Output);
    }

    [Fact]
    public async Task UpdateDownloadedHelp_ListsUpdateDownloadedOnlyOptions()
    {
        var result = await Invoke(["ud", "--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("-em, --export-metadata", result.Output);
        Assert.Contains("-eml, --export-metadata-local", result.Output);
        Assert.Contains("-am, --apply-metadata", result.Output);
        Assert.Contains("-cm, --concurrent-mux", result.Output);
        Assert.Contains("-sd, --scratch-dir", result.Output);
        Assert.Contains("--json-only", result.Output);
        Assert.Contains("【仅 ud】", result.Output);
    }

    [Fact]
    public async Task LoginHelp_OmitsUpdateDownloadedOnlyOptions()
    {
        var result = await Invoke(["login", "--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotMatch(@"(?m)^  -em, --export-metadata", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -eml, --export-metadata-local", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -am, --apply-metadata", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -cm, --concurrent-mux", result.Output);
        Assert.DoesNotMatch(@"(?m)^  -sd, --scratch-dir", result.Output);
        Assert.DoesNotMatch(@"(?m)^  --json-only", result.Output);
    }

    [Fact]
    public async Task UpdateDownloadedHelp_DoesNotAskForUrl()
    {
        var result = await Invoke(["ud", "--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("update-downloaded [<dir>] [options]", result.Output);
        Assert.DoesNotContain("<url>", result.Output);
    }

    [Fact]
    public async Task UpdateWorkerArgument_IsNotRegisteredAsAnOption()
    {
        var result = await Invoke(["--help"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("--update-worker", result.Output);
    }

    [Fact]
    public async Task Login_WithQrOptions_ForwardsArgumentsToHandler()
    {
        // 子命令分发过去只把命令名回填给解析器, 参数留在原args里才不会被丢掉。
        var result = await Invoke(["login", "-img", "--qr-style", "block"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.LoginCalls);
        Assert.NotNull(result.LoginRequest);
        Assert.True(result.LoginRequest.Value.OpenImage);
        Assert.Equal("block", result.LoginRequest.Value.Style);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task Login_WithoutQrOptions_StartsWithTerminalDefaults()
    {
        var result = await Invoke(["login"], config: "");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.LoginCalls);
        Assert.NotNull(result.LoginRequest);
        Assert.False(result.LoginRequest.Value.OpenImage);
        Assert.Null(result.LoginRequest.Value.Style);
    }

    [Fact]
    public async Task Login_WithInvalidQrStyle_FailsBeforeReachingTheHandler()
    {
        var result = await Invoke(["login", "--qr-style", "foo"], config: "");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.LoginCalls);
        Assert.Contains("二维码渲染方式无效", result.Error);
    }

    [Fact]
    public async Task GuiSubcommand_InvokesTheGuiEntryPoint()
    {
        var result = await Invoke(["gui"], config: "", withGui: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.GuiCalls);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public async Task BareInvocation_InARedirectedConsole_KeepsTheMissingUrlError()
    {
        // 裸跑只在真终端里进图形参数助手; 输出被重定向(脚本/测试)时仍然报缺地址。
        var result = await Invoke([], withGui: true);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(0, result.GuiCalls);
        Assert.Contains("BBDownT <url> [选项]", result.Error);
    }

    [Fact]
    public async Task SelectionOptions_BindTracksPerPage()
    {
        var result = await Invoke(
            ["fixture", "--select-video", "1:2;3:1", "--select-audio", "1:0", "--select-subtitle", "1:zh-Hans,en;3:"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, result.DownloadCalls);
        var option = Assert.IsType<MyOption>(result.Option);
        Assert.Equal(2, option.SelectVideoByPage[1]);
        Assert.Equal(1, option.SelectVideoByPage[3]);
        Assert.Equal(0, option.SelectAudioByPage[1]);
        Assert.Equal(new[] { "en", "zh-Hans" }, option.SelectSubtitleByPage[1].OrderBy(id => id, StringComparer.Ordinal));
        Assert.Empty(option.SelectSubtitleByPage[3]);
    }

    [Fact]
    public async Task InvalidSelectionValue_IsRejectedBeforeTheDownload()
    {
        var result = await Invoke(["fixture", "--select-video", "1:-1"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--select-video", result.Error);
        Assert.Equal(0, result.DownloadCalls);
    }

    [Fact]
    public void UpdateDownloaded_RejectsTrackSelection()
    {
        var option = new MyOption();
        option.SelectAudioByPage[1] = 0;

        var error = UpdateDownloaded.Validate(option);

        Assert.NotNull(error);
        Assert.Contains("选轨参数", error);
    }

    private static async Task<InvocationResult> Invoke(
        string[] args,
        string? config = null,
        int migrationExitCode = 0,
        int updateExitCode = 0,
        int setUpdateSourceExitCode = 0,
        bool withGui = false,
        int guiExitCode = 0)
    {
        var originalOutput = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        string? path = null;
        var migrations = 0;
        var updates = 0;
        var downloads = 0;
        var setUpdateSources = 0;
        var logins = 0;
        var guis = 0;
        MyOption? bound = null;
        LoginQr? loginRequest = null;
        Func<RootCommand, Task<int>>? gui = null;
        if (withGui)
        {
            gui = _ =>
            {
                guis++;
                return Task.FromResult(guiExitCode);
            };
        }
        try
        {
            if (config is not null)
            {
                path = Path.GetTempFileName();
                await File.WriteAllTextAsync(path, config);
                args = [.. args, "--config-file", path];
            }
            Console.SetOut(output);
            Console.SetError(error);
            var code = await Program.InvokeCommandLineAsync(args, option =>
            {
                downloads++;
                bound = option;
                return Task.CompletedTask;
            }, () => { migrations++; return migrationExitCode; },
            () =>
            {
                updates++;
                return Task.FromResult(updateExitCode);
            },
            dir =>
            {
                setUpdateSources++;
                return Task.FromResult(setUpdateSourceExitCode);
            },
            qr =>
            {
                logins++;
                loginRequest = qr;
                return Task.CompletedTask;
            },
            _ => Task.CompletedTask,
            gui);
            return new InvocationResult(code, output.ToString(), error.ToString(), migrations, updates, downloads, setUpdateSources, logins, guis, loginRequest, bound);
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalError);
            if (path is not null) File.Delete(path);
        }
    }

    private sealed record InvocationResult(
        int ExitCode, string Output, string Error, int MigrationCalls, int UpdateCalls, int DownloadCalls, int SetUpdateSourceCalls, int LoginCalls, int GuiCalls, LoginQr? LoginRequest, MyOption? Option);
}
