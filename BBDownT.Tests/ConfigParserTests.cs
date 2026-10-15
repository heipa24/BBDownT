namespace BBDownT.Tests;

public class ConfigParserTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidConfig_AllowsWhitespaceCommentsAndBothPathForms(bool inlinePath)
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, "   \n  # indented comment\n--hide-streams\n");
        var arguments = inlinePath
            ? new List<string> { "serve", $"--config-file={path}" }
            : new List<string> { "serve", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.TreatUnmatchedTokensAsErrors = true;
        try
        {
            Assert.True(BBDownTConfigParser.HandleConfig(arguments, rootCommand, "serve"));
            Assert.Contains("--hide-streams", arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvalidConfig_IsReportedAndNotPartiallyApplied()
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, "--hide-streams\n--unknown-option\n");
        var arguments = new List<string> { "BV1xx411c7mD", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.TreatUnmatchedTokensAsErrors = true;
        var originalOutput = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);

            var success = BBDownTConfigParser.HandleConfig(arguments, rootCommand);

            Assert.False(success);
            Assert.DoesNotContain("--hide-streams", arguments);
            Assert.Contains("unknown-option", output.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Console.SetOut(originalOutput);
            File.Delete(path);
        }
    }

    /// <summary>
    /// 根命令的选项全部注册为 global option 后不再出现在 rootCommand.Options 里，
    /// 配置文件白名单必须改用 CommandLineInvoker.OptionAliases，否则这些老配置会集体失效。
    /// </summary>
    [Fact]
    public async Task ConfigFile_SelectPageAndDanmaku_AreRecognisedAndMerged()
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, "-dd\n-p ALL\n--download-danmaku-formats xml\n");
        var arguments = new List<string> { "BV1xx411c7mD", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        try
        {
            Assert.True(BBDownTConfigParser.HandleConfig(arguments, rootCommand));

            Assert.Contains("--download-danmaku", arguments);
            Assert.Contains("--select-page", arguments);
            Assert.Contains("ALL", arguments);
            Assert.Contains("--download-danmaku-formats", arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 三个 sidecar 开关加并发数都要能写进配置文件: 白名单来自 OptionAliases, 漏注册就会整条配置被判无效。
    /// </summary>
    [Theory]
    [InlineData("-em", "--export-metadata")]
    [InlineData("-eml", "--export-metadata-local")]
    [InlineData("-am", "--apply-metadata")]
    public async Task ConfigFile_SidecarMetadataAliases_AreRecognisedAndMerged(string alias, string longName)
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, $"{alias}\n--concurrent-mux 6\n");
        var arguments = new List<string> { "ud", @"D:\anime", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((_, _) => Task.CompletedTask));
        rootCommand.TreatUnmatchedTokensAsErrors = true;
        try
        {
            Assert.True(BBDownTConfigParser.HandleConfig(arguments, rootCommand, "ud"));

            Assert.Contains(longName, arguments);
            Assert.Contains("--concurrent-mux", arguments);
            Assert.Contains("6", arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// --scratch-dir 带值: 白名单漏注册就会让整条配置被判无效, 有值的参数要单独走一遍。
    /// </summary>
    [Fact]
    public async Task ConfigFile_ScratchDirAlias_IsRecognisedAndMerged()
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, "-sd D:\\scratch\n--apply-metadata\n");
        var arguments = new List<string> { "ud", @"D:\anime", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand((_, _) => Task.CompletedTask));
        rootCommand.TreatUnmatchedTokensAsErrors = true;
        try
        {
            Assert.True(BBDownTConfigParser.HandleConfig(arguments, rootCommand, "ud"));

            Assert.Contains("--scratch-dir", arguments);
            Assert.Contains("D:\\scratch", arguments);
            Assert.Contains("--apply-metadata", arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 二维码呈现参数是 login/logintv 的专属开关, 不进 AllOptions, 配置文件里写它们必须继续被拒,
    /// 否则用户会以为下载流程也能用这两个参数。
    /// </summary>
    [Fact]
    public async Task ConfigFile_RejectsLoginOnlyQrOptions()
    {
        var path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, "--qr-image\n--qr-style compact\n");
        var arguments = new List<string> { "BV1xx411c7mD", "--config-file", path };
        var rootCommand = CommandLineInvoker.GetRootCommand(_ => Task.CompletedTask);
        rootCommand.TreatUnmatchedTokensAsErrors = true;
        var originalOutput = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);

            var success = BBDownTConfigParser.HandleConfig(arguments, rootCommand);

            Assert.False(success);
            Assert.DoesNotContain("--qr-image", arguments);
            Assert.DoesNotContain("--qr-style", arguments);
        }
        finally
        {
            Console.SetOut(originalOutput);
            File.Delete(path);
        }
    }
}
