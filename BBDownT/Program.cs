using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using static BBDownT.Core.Entity.Entity;
using static BBDownT.BBDownTUtil;
using static BBDownT.BBDownTDownloadUtil;
using static BBDownT.Core.Parser;
using static BBDownT.Core.Logger;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BBDownT.Core;
using BBDownT.Core.Util;
using System.Text.Json.Serialization;
using System.CommandLine.Builder;
using System.CommandLine.Invocation;
using BBDownT.Core.Entity;
using BBDownT.Gui;
using AudioMaterial = BBDownT.Core.Entity.Entity.AudioMaterial;

namespace BBDownT;

partial class Program
{
    private static readonly string BACKUP_HOST = "upos-sz-mirrorcoso1.bilivideo.com";
    public static string SinglePageDefaultSavePath { get; set; } = "<videoTitle>";
    // 默认模板刻意不用 <pageNumberWithZero>: 它的补零宽度取自当次抓取的分P总数,
    // 番剧更新集数跨过 9->10 时同一集会被拼成另一个文件名, 于是"已存在"检查失效而重下一遍。
    public static string MultiPageDefaultSavePath { get; set; } = "<videoTitle>/[P<pageNumber>]<pageTitle>";

    public static readonly string APP_DIR = Path.GetDirectoryName(Environment.ProcessPath)!;

    private static string FormatTimeStamp(long ts, string format)
    {
        try
        {
            return ts == 0 ? "null" : DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime().ToString(format);
        }
        catch (Exception ex)
        {
            LogError($"格式化日期出错: {ex.Message}");
            return ts.ToString();
        }
    }

    [JsonSerializable(typeof(MyOption))]
    [JsonSerializable(typeof(ServeRequestOptions))]
    partial class MyOptionJsonContext : JsonSerializerContext { }

    private static void Console_CancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        // 长任务自己接管第一次 Ctrl+C; 第二次仍走下面的硬退。
        if (InterruptGate.DeferToOwner(e)) return;
        LogWarn("Force Exit...");
        ConsoleState.Restore();
        Environment.Exit(0);
    }

    public static Task<int> Main(params string[] args)
    {
        // 分离式 worker：由父进程以 dotnet <临时副本>\BBDownT.dll --update-worker <taskPath> 拉起，绝不经过 RootCommand。
        // 必须是临时副本而不是自己：自己正锁着 store 里要替换的那份 dll。
        if (args is ["--update-worker", var taskPath])
            return BBDownTToolUpdater.RunWorkerAsync(taskPath);
        if (args is not (["--update"] or ["--set-update-source", _]))
        {
            Console.CancelKeyPress += Console_CancelKeyPress;
        }
        return InvokeCommandLineAsync(
            args,
            RunApp,
            () => LegacyLocalFileMigration.Run(APP_DIR),
            BBDownTToolUpdater.RunAsync,
            SetUpdateSourceAsync,
            gui: rootCommand => BBDownTGuiEntry.RunAsync(rootCommand));
    }

    internal static async Task<int> InvokeCommandLineAsync(
        string[] args,
        Func<MyOption, Task> runApp,
        Func<int> migrate,
        Func<Task<int>>? update = null,
        Func<string, Task<int>>? setUpdateSource = null,
        Func<LoginQr, Task>? login = null,
        Func<LoginQr, Task>? loginTv = null,
        Func<RootCommand, Task<int>>? gui = null)
    {
        var rootCommand = CommandLineInvoker.GetRootCommand(runApp);
        var updateOption = new Option<bool>("--update", "使用本机 nupkg 重新打包并重装 dotnet tool；需单独使用")
        {
            Arity = ArgumentArity.Zero
        };
        const string updateUsageError = "--update需要单独使用，不能与视频地址或其他参数一起传入";
        updateOption.AddValidator(result =>
        {
            if (!result.IsImplicit) result.ErrorMessage = updateUsageError;
        });
        rootCommand.AddOption(updateOption);
        var setUpdateSourceOption = new Option<string>("--set-update-source", "记录用于 --update 重装的 nupkg 源目录（含 BBDownT.*.nupkg）；需单独使用")
        {
            Arity = ArgumentArity.ExactlyOne
        };
        const string setUpdateSourceUsageError = "--set-update-source需要单独使用，不能与视频地址、--update、--migrate 或其他参数一起传入";
        setUpdateSourceOption.AddValidator(result =>
        {
            if (!result.IsImplicit) result.ErrorMessage = setUpdateSourceUsageError;
        });
        rootCommand.AddOption(setUpdateSourceOption);
        var migrateOption = new Option<bool>("--migrate", "手动迁移程序目录中的旧版BBDown配置、登录文件和下载记录")
        {
            Arity = ArgumentArity.Zero
        };
        const string migrationUsageError = "--migrate需要单独使用，不能与视频地址或其他参数一起传入";
        migrateOption.AddValidator(result =>
        {
            if (!result.IsImplicit) result.ErrorMessage = migrationUsageError;
        });
        rootCommand.AddOption(migrateOption);
        rootCommand.AddCommand(CommandLineInvoker.GetLoginCommand(
            "login", "通过APP扫描二维码以登录您的WEB账号", login ?? BBDownTLoginUtil.LoginWEB));
        rootCommand.AddCommand(CommandLineInvoker.GetLoginCommand(
            "logintv", "通过APP扫描二维码以登录您的TV账号", loginTv ?? BBDownTLoginUtil.LoginTV));
        var guiCommand = new Command("gui", "启动本地图形参数助手: 在浏览器里选择参数, 确认后以子进程执行同一套命令行");
        guiCommand.SetHandler(context =>
        {
            if (gui is null)
            {
                Console.Error.WriteLine("当前命令入口未配置图形参数助手");
                context.ExitCode = 1;
                return;
            }
            context.ExitCode = gui(rootCommand).GetAwaiter().GetResult();
        });
        rootCommand.AddCommand(guiCommand);
        var serverUrlOpt = new Option<string>(
            ["--listen", "-l"],
            description: "服务器监听url");
        var serverTokenOpt = new Option<string>(
            ["--api-token"],
            description: "服务器API鉴权Token，监听非本机地址且未配置时会自动生成");
        var serverAllowAria2cArgsOpt = new Option<bool>(
            ["--server-allow-aria2c-args"],
            description: "允许服务器任务传入aria2c附加参数");
        var serverAllowCustomOutputOpt = new Option<bool>(
            ["--server-allow-custom-output"],
            description: "允许服务器任务自定义工作目录和绝对/上级输出路径");
        var serverAllowCustomNetworkHostsOpt = new Option<bool>(
            ["--server-allow-custom-network-hosts"],
            description: "允许服务器任务自定义解析和下载相关Host");
        var serverAllowPrivateCallbacksOpt = new Option<bool>(
            ["--server-allow-private-callbacks"],
            description: "允许服务器任务回调内网或本机地址");
        var serverDownloadRootOpt = new Option<string>(
            ["--server-download-root"],
            description: "服务器下载根目录，默认使用当前工作目录");
        var serverMaxQueueOpt = new Option<int>(
            ["--server-max-queue"],
            description: "服务器任务队列最大长度，默认100");
        var serverMaxFinishedOpt = new Option<int>(
            ["--server-max-finished"],
            description: "服务器最多保留的已完成任务数，默认1000");
        var serverFinishedRetentionHoursOpt = new Option<int>(
            ["--server-finished-retention-hours"],
            description: "服务器已完成任务保留小时数，默认24");
        var allowInsecureTlsOpt = new Option<bool>(
            ["--allow-insecure-tls"],
            description: "允许忽略TLS证书错误");
        var cookieAllowedDomainsOpt = new Option<string>(
            ["--cookie-allowed-domains"],
            description: "允许携带Cookie的域名列表，用逗号分隔");
        var maxGrpcMessageMbOpt = new Option<int>(
            ["--max-grpc-message-mb"],
            description: "gRPC响应最大解压大小(MiB)，默认64");
        rootCommand.AddGlobalOption(serverTokenOpt);
        Command runAsServerCommand = new(
                "serve",
                "以服务器模式运行")
            { serverUrlOpt, serverAllowAria2cArgsOpt, serverAllowCustomOutputOpt, serverAllowCustomNetworkHostsOpt, serverAllowPrivateCallbacksOpt, serverDownloadRootOpt, serverMaxQueueOpt, serverMaxFinishedOpt, serverFinishedRetentionHoursOpt, allowInsecureTlsOpt, cookieAllowedDomainsOpt, maxGrpcMessageMbOpt };
        runAsServerCommand.SetHandler(context => StartServer(
            context.ParseResult.GetValueForOption(serverUrlOpt),
            context.ParseResult.GetValueForOption(serverTokenOpt),
            context.ParseResult.GetValueForOption(serverAllowAria2cArgsOpt),
            context.ParseResult.GetValueForOption(serverAllowCustomOutputOpt),
            context.ParseResult.GetValueForOption(serverAllowCustomNetworkHostsOpt),
            context.ParseResult.GetValueForOption(serverAllowPrivateCallbacksOpt),
            context.ParseResult.GetValueForOption(serverDownloadRootOpt),
            context.ParseResult.GetValueForOption(serverMaxQueueOpt),
            context.ParseResult.GetValueForOption(serverMaxFinishedOpt),
            context.ParseResult.GetValueForOption(serverFinishedRetentionHoursOpt),
            context.ParseResult.GetValueForOption(allowInsecureTlsOpt),
            context.ParseResult.GetValueForOption(cookieAllowedDomainsOpt),
            context.ParseResult.GetValueForOption(maxGrpcMessageMbOpt)));
        rootCommand.AddCommand(runAsServerCommand);
        rootCommand.AddCommand(CommandLineInvoker.GetUpdateDownloadedCommand(
            (option, dir) => RunWithFailureReportingAsync(
                () => UpdateDownloaded.RunAsync(option, dir, child => ExecuteWorkAsync(child)))));
        rootCommand.Description = "BBDownT是一个免费且便捷高效的哔哩哔哩下载/解析软件."
            + Environment.NewLine + "下载单个视频: BBDownT <url> [选项]"
            + Environment.NewLine + "追更/批量处理已下载目录: BBDownT ud <目录> [选项]"
            + Environment.NewLine + "仅 ud 可用的参数见 BBDownT ud --help.";
        rootCommand.TreatUnmatchedTokensAsErrors = true;

        var parser = new CommandLineBuilder(rootCommand)
            .UseDefaults()
            .UseHelpBuilder(context => CommandLineHelp.Create(context))
            .EnablePosixBundling(false)
            .UseExceptionHandler((ex, context) =>
            {
                LogError(ex.Message);
                try { Console.CursorVisible = true; } catch { }
                Thread.Sleep(3000);
                Environment.Exit(1);
            }, 1)
            .Build();

        // Let the built-in version middleware run before required-URL checks.
        // A standalone version query must not migrate or load user files.
        if (args.Length == 1 && args[0] == "--version")
        {
            return await parser.InvokeAsync(args);
        }

        if (args.Any(arg => arg == "-update"))
        {
            Console.Error.WriteLine("无法识别选项 '-update'，请使用 '--update'");
            return 1;
        }

        if (args.Length == 1 && args[0] == "--update")
        {
            if (update is null)
            {
                Console.Error.WriteLine("当前命令入口未配置更新程序");
                return 1;
            }
            return await update();
        }

        if (args.Length == 2 && args[0] == "--set-update-source")
        {
            if (setUpdateSource is null)
            {
                Console.Error.WriteLine("当前命令入口未配置更新源记录程序");
                return 1;
            }
            return await setUpdateSource(args[1]);
        }

        if (args.Length == 1 && args[0] == "--migrate")
        {
            return migrate();
        }

        // 裸跑（无参数 + 真实终端）是图形参数助手的入口；带任何参数仍按命令行处理。
        // 输出被重定向时不进 GUI：管道、测试宿主、CI 里等一次人工确认会直接挂死。
        if (args.Length == 0 && gui is not null && !Console.IsOutputRedirected)
        {
            return await gui(rootCommand);
        }

        var newArgsList = new List<string>();
        var commandLineResult = rootCommand.Parse(args);

        if (commandLineResult.FindResultFor(updateOption) is { IsImplicit: false })
        {
            Console.Error.WriteLine(updateUsageError);
            return 1;
        }

        if (commandLineResult.FindResultFor(migrateOption) is { IsImplicit: false })
        {
            Console.Error.WriteLine(migrationUsageError);
            return 1;
        }

        if (commandLineResult.FindResultFor(setUpdateSourceOption) is { IsImplicit: false })
        {
            Console.Error.WriteLine(setUpdateSourceUsageError);
            return 1;
        }

        //显式抛出异常
        if (commandLineResult.Errors.Any())
        {
            // 误把仅 ud 参数用在根命令(如 `bbdownt -em`、`bbdownt --json-only`)时,
            // System.CommandLine 只会说 "Required argument missing for command: 'BBDownT'."，
            // 既不指路也看不出该用 ud。
            if (commandLineResult.CommandResult.Command == rootCommand
                && CommandLineInvoker.IsUrlMissing(commandLineResult))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Error.WriteLine(CommandLineInvoker.HasUpdateDownloadedOnlyOption(commandLineResult)
                    ? "以下参数只能配合 ud 子命令使用:"
                    : "缺少要下载的视频地址 <url>。");
                Console.ResetColor();
                foreach (var line in CommandLineInvoker.DescribeMissingUrlUsage(commandLineResult))
                    Console.Error.WriteLine(line);
                Console.Error.WriteLine("完整参数见 BBDownT --help, ud 子命令见 BBDownT ud --help");
                return 1;
            }
            Console.ForegroundColor = ConsoleColor.Red;
            foreach (var error in commandLineResult.Errors)
                Console.Error.WriteLine(error.Message);
            Console.ResetColor();
            Console.Error.WriteLine("完整参数见 BBDownT --help, ud 子命令见 BBDownT ud --help");
            return 1;
        }

        // 用身份比较而不是拿 ProcessPath 对名字: 以 `dotnet BBDownT.dll ...` 宿主运行时,
        // 名字比较会把子命令误判成根命令, 追更的位置参数会被当成视频地址。
        if (commandLineResult.CommandResult.Command != rootCommand)
        {
            var subcommandName = commandLineResult.CommandResult.Command.Name.ToLower();
            // 服务器模式与追更子命令复用全部 global option, 需要完整的arg列表
            if (subcommandName is "serve" or "update-downloaded")
            {
                newArgsList.AddRange(args);
                if (!BBDownTConfigParser.HandleConfig(newArgsList, rootCommand, subcommandName))
                {
                    return 1;
                }
                return await parser.InvokeAsync(newArgsList.ToArray());
            }
            // 登录子命令自带参数(-img/-qs)，gui 不带参数；都原样转传：只回命令名的话，
            // 参数解析成功后会被丢掉，而 --help 也只有走 InvokeAsync 才会被帮助中间件接住。
            // 不调 HandleConfig, 与这些子命令一直不读 BBDownT.config 的行为保持一致。
            if (subcommandName is "login" or "logintv" or "gui")
            {
                return await parser.InvokeAsync(args);
            }
            newArgsList.Add(commandLineResult.CommandResult.Command.Name);
            return await parser.InvokeAsync(newArgsList.ToArray());
        }

        foreach (var a in commandLineResult.CommandResult.Children.OfType<ArgumentResult>())
        {
            newArgsList.Add(a.Tokens[0].Value);
        }
        foreach (var o in CommandLineOptionOrder.ByAppearance(
            commandLineResult.CommandResult.Children.OfType<OptionResult>(),
            args))
        {
            newArgsList.Add("--" + o.Option.Name);
            newArgsList.AddRange(o.Tokens.Select(t => t.Value));
        }

        if (newArgsList.Contains("--debug"))
        {
            Config.DEBUG_LOG = true;
        }

        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.ForegroundColor = ConsoleColor.White;
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version!;
        Console.Write($"BBDownT version {ver.Major}.{ver.Minor}.{ver.Build}{BuildRevisionSuffix()}, Bilibili Downloader.\r\n");
        Console.ResetColor();
        Console.Write("遇到问题请首先到以下地址查阅有无相关信息：\r\nhttps://github.com/LOVAHE/BBDownT/issues\r\n");
        Console.WriteLine();

        //处理配置文件
        if (!BBDownTConfigParser.HandleConfig(newArgsList, rootCommand))
        {
            return 1;
        }

        return await parser.InvokeAsync(newArgsList.ToArray());
    }

    /// <summary>
    /// 构建号后缀。用户装的常常不是最新源码（同版本重装会静默留下旧程序集），
    /// 打印 commit 短号后，日志能直接对上仓库里的某一次提交。
    /// </summary>
    private static string BuildRevisionSuffix()
    {
        try
        {
            var attributes = typeof(Program).Assembly.GetCustomAttributesData();
            var informational = attributes
                .FirstOrDefault(a => a.AttributeType == typeof(System.Reflection.AssemblyInformationalVersionAttribute))
                ?.ConstructorArguments.FirstOrDefault().Value as string;
            var plus = informational is null ? -1 : informational.IndexOf('+');
            if (plus < 0) return "";
            var revision = informational![(plus + 1)..];
            var dash = revision.IndexOf('-');
            if (dash > 0) revision = revision[..dash];
            // 非 git 构建时 SDK 会填一串 0
            if (revision.Length < 7 || revision.All(c => c == '0')) return "";
            return $", 构建 {revision[..7]}";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static Task RunApp(MyOption myOption)
    {
        // 上次分离式更新（Windows 从 store 内重装）的结果汇报；静默、绝不阻塞正常启动。
        try { UpdateTaskStore.TryReport(APP_DIR); } catch { }
        // 机会性固化作用域记录：首次正常运行且探测到确定作用域时写一份 SourceDirectory=null 的记录。
        // Detect 需要 store 包目录内的 DLL 位置（含 DotnetToolSettings.xml），不能用 ProcessPath（shim 所在目录无标记）。
        try
        {
            var install = DotnetToolInstall.Detect(
                typeof(Program).Assembly.Location,
                DotnetToolInstall.GlobalToolsRoot(Environment.GetEnvironmentVariable),
                Environment.CurrentDirectory,
                Directory.Exists,
                File.Exists);
            UpdateSourceRecordStore.EnsureRecorded(APP_DIR, install);
        }
        catch { }
        return DoWorkAsync(myOption);
    }

    /// <summary>
    /// <c>--set-update-source &lt;目录&gt;</c>：显式记录一次 nupkg 源目录，供后续 <c>--update</c> 使用。
    /// 在读取任何配置文件之前由入口短路调用；校验目录存在，并提示其中是否已有 BBDownT.*.nupkg。
    /// 作用域不在此处确定（每次 --update 重新探测），故记录 scope 记为未知。
    /// </summary>
    internal static Task<int> SetUpdateSourceAsync(string? sourceDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory))
        {
            Console.Error.WriteLine("--set-update-source 需要传入一个包含 BBDownT.*.nupkg 的目录");
            return Task.FromResult(1);
        }
        // 去掉用户可能夹带的引号 / 首尾空白，并归一为绝对路径（更新时的工作目录不可控，相对路径会解析错位）
        sourceDirectory = Path.GetFullPath(sourceDirectory.Trim('"', ' ', '\t'));
        if (!Directory.Exists(sourceDirectory))
        {
            Console.Error.WriteLine($"目录不存在：{sourceDirectory}");
            return Task.FromResult(1);
        }
        var candidate = NupkgInspector.FindCandidateNupkg(sourceDirectory);
        if (candidate is null)
            Console.Error.WriteLine($"提示：{sourceDirectory} 中暂未发现 BBDownT.*.nupkg，--update 时会跳过打包并尝试直接重装。");
        else
            Console.Error.WriteLine($"已在该目录找到候选包：{Path.GetFileName(candidate)}");
        var record = new UpdateSourceRecord
        {
            SchemaVersion = 1,
            PackageId = "BBDownT",
            SourceDirectory = sourceDirectory,
            Scope = "unknown",
            RecordedAtUtc = DateTimeOffset.UtcNow
        };
        if (!UpdateSourceRecordStore.TrySave(APP_DIR, record))
        {
            Console.Error.WriteLine("无法写入更新源记录（APP_DIR 可能只读）。");
            return Task.FromResult(1);
        }
        Console.WriteLine($"已记录更新源目录：{sourceDirectory}");
        return Task.FromResult(0);
    }

    private static void StartServer(
        string? listenUrl,
        string? apiToken,
        bool allowAria2cArgs,
        bool allowCustomOutput,
        bool allowCustomNetworkHosts,
        bool allowPrivateCallbacks,
        string? downloadRoot,
        int maxQueueLength,
        int maxFinishedTasks,
        int finishedRetentionHours,
        bool allowInsecureTls,
        string? cookieAllowedDomains,
        int maxGrpcMessageMb)
    {
        var defaultListenUrl = "http://127.0.0.1:23333";
        var actualListenUrl = string.IsNullOrEmpty(listenUrl) ? defaultListenUrl : listenUrl;
        ApplyServeSecurityOptions(allowInsecureTls, cookieAllowedDomains, maxGrpcMessageMb);
        var serverOptions = new BBDownTServerOptions
        {
            AllowAria2cArgs = allowAria2cArgs,
            AllowCustomOutput = allowCustomOutput,
            AllowCustomNetworkHosts = allowCustomNetworkHosts,
            AllowPrivateCallbacks = allowPrivateCallbacks,
            DownloadRoot = string.IsNullOrWhiteSpace(downloadRoot) ? Environment.CurrentDirectory : downloadRoot,
            MaxQueueLength = maxQueueLength > 0 ? maxQueueLength : 100,
            MaxFinishedTasks = maxFinishedTasks > 0 ? maxFinishedTasks : 1000,
            FinishedTaskRetentionSeconds = (finishedRetentionHours > 0 ? finishedRetentionHours : 24) * 60L * 60L
        };
        var server = new BBDownTApiServer();
        server.SetUpServer(serverOptions);
        server.Run(actualListenUrl, apiToken);
    }

    private static void ApplyServeSecurityOptions(bool allowInsecureTls, string? cookieAllowedDomains, int maxGrpcMessageMb)
    {
        Config.ALLOW_INSECURE_TLS = allowInsecureTls;
        if (!string.IsNullOrWhiteSpace(cookieAllowedDomains))
        {
            Config.COOKIE_ALLOWED_DOMAINS = cookieAllowedDomains
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToArray();
        }
        if (maxGrpcMessageMb > 0)
        {
            Config.MAX_GRPC_MESSAGE_BYTES = checked(maxGrpcMessageMb * 1024 * 1024);
        }
    }

    public static (Dictionary<string, byte> encodingPriority, Dictionary<string, int> dfnPriority, string? firstEncoding,
        bool downloadDanmaku, BBDownTDanmakuFormat[] downloadDanmakuFormats, string input, string savePathFormat, string lang, string aidOri, int delay)
        SetUpWork(MyOption myOption)
    {
        if (SubtitleSelection.ValidateOptions(myOption) is { } subtitleError)
            throw new ArgumentException(subtitleError);
        if (AudioLanguageSelection.ValidateOptions(myOption) is { } audioError)
            throw new ArgumentException(audioError);

        //处理废弃选项
        HandleDeprecatedOptions(myOption);

        //处理冲突选项
        HandleConflictingOptions(myOption);

        //寻找并设置所需的二进制文件路径
        FindBinaries(myOption);

        //切换工作目录
        ChangeWorkingDir(myOption);

        //解析优先级
        var encodingPriority = ParseEncodingPriority(myOption, out var firstEncoding);
        var dfnPriority = ParseDfnPriority(myOption);

        //优先使用用户设置的UA
        if (!string.IsNullOrEmpty(myOption.UserAgent)) HTTPUtil.UserAgent = myOption.UserAgent;

        bool downloadDanmaku = myOption.DownloadDanmaku || myOption.DanmakuOnly;
        BBDownTDanmakuFormat[] downloadDanmakuFormats = ParseDownloadDanmakuFormats(myOption);

        string input = myOption.Url;
        string savePathFormat = myOption.FilePattern;
        string lang = myOption.Language;
        string aidOri = ""; //原始aid
        int delay = Convert.ToInt32(myOption.DelayPerPage);
        Config.DEBUG_LOG = myOption.Debug;
        Config.HOST = myOption.Host;
        Config.EPHOST = myOption.EpHost;
        Config.TVHOST = myOption.TvHost;
        Config.AREA = myOption.Area;
        Config.COOKIE = myOption.Cookie;
        Config.TOKEN = myOption.AccessToken.Replace("access_token=", "");
        TrustConfiguredCookieHosts(myOption);

        LogDebug("AppDirectory: {0}", APP_DIR);
        LogDebug("运行参数：{0}", JsonSerializer.Serialize(myOption, MyOptionJsonContext.Default.MyOption));
        return (encodingPriority, dfnPriority, firstEncoding, downloadDanmaku, downloadDanmakuFormats, input, savePathFormat, lang, aidOri, delay);
    }

    /// <summary>
    /// 把当前请求的网络与凭据字段同步到全局 Config。命令行入口由 SetUpWork 做这件事;
    /// GUI 的解析/取轨不经过 SetUpWork, 若不显式同步, 表单里的 -c/--host/--area 不会生效,
    /// 页面拿到的分P与轨道就会和真正执行时不是同一套接口数据。
    /// </summary>
    internal static void ApplyRequestConfig(MyOption myOption)
    {
        Config.HOST = myOption.Host;
        Config.EPHOST = myOption.EpHost;
        Config.TVHOST = myOption.TvHost;
        Config.AREA = myOption.Area;
        Config.COOKIE = myOption.Cookie;
        Config.TOKEN = myOption.AccessToken.Replace("access_token=", "");
        if (!string.IsNullOrEmpty(myOption.UserAgent)) HTTPUtil.UserAgent = myOption.UserAgent;
        TrustConfiguredCookieHosts(myOption);
    }

    /// <summary>GUI 取轨不经过 GetVideoInfoAsync 的加载凭据步骤, 这里补一次文件回退。</summary>
    internal static void LoadCredentialsForParse(MyOption myOption) => LoadCredentials(myOption);

    private static void TrustConfiguredCookieHosts(MyOption myOption)
    {
        var configuredHosts = new[] { myOption.Host, myOption.EpHost, myOption.TvHost, myOption.UposHost }
            .Select(NormalizeCookieAllowedDomain)
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(host => host!);

        Config.COOKIE_ALLOWED_DOMAINS = Config.COOKIE_ALLOWED_DOMAINS
            .Concat(configuredHosts)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? NormalizeCookieAllowedDomain(string hostOrUrl)
    {
        if (string.IsNullOrWhiteSpace(hostOrUrl))
        {
            return null;
        }

        var value = hostOrUrl.Trim();
        var uriValue = value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value;
        if (!Uri.TryCreate(uriValue, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            return null;
        }

        return uri.Host.Trim('.');
    }

    internal static string DetectInputKind(string input)
    {
        if (input.Contains("/cheese/", StringComparison.OrdinalIgnoreCase)
            || input.StartsWith("cheese/", StringComparison.OrdinalIgnoreCase)
            || input.StartsWith("cheese:", StringComparison.OrdinalIgnoreCase))
        {
            return "cheese";
        }
        if (input.Contains("/ss", StringComparison.OrdinalIgnoreCase)
            || input.StartsWith("ss", StringComparison.OrdinalIgnoreCase))
        {
            return "ss";
        }
        if (input.Contains("/md", StringComparison.OrdinalIgnoreCase)
            || input.StartsWith("md", StringComparison.OrdinalIgnoreCase))
        {
            return "md";
        }
        if (input.Contains("/ep", StringComparison.OrdinalIgnoreCase)
            || input.StartsWith("ep", StringComparison.OrdinalIgnoreCase))
        {
            return "ep";
        }
        return "ugc";
    }

    internal static bool TryExtractPgcId(string input, string prefix, out string id)
    {
        var match = Regex.Match(input, prefix + @"[:/]?(\d+)", RegexOptions.IgnoreCase);
        id = match.Success ? match.Groups[1].Value : "";
        return match.Success;
    }

    /// <summary>
    /// 从失败接口的 URL 判定内容类型和 id：ep_id/season_id/media_id 参数名直接说明语义，
    /// 不依赖用户输入形态（b23.tv 短链、av 号等看不出指向番剧还是稿件）。
    /// 判不出来时返回空 kind，由调用方退回按输入推断。
    /// </summary>
    internal static (string Kind, string Id) ClassifyFailureApi(string? api)
    {
        if (string.IsNullOrEmpty(api))
        {
            return ("", "");
        }

        if (api.Contains("pugv/view/web/season", StringComparison.OrdinalIgnoreCase))
        {
            return ("cheese", "");
        }

        if (api.Contains("/pgc/review/user", StringComparison.OrdinalIgnoreCase))
        {
            return ("md", GetQueryString("media_id", api));
        }

        if (api.Contains("/pgc/view/web/season", StringComparison.OrdinalIgnoreCase)
            || api.Contains("ogv/view/app/season", StringComparison.OrdinalIgnoreCase))
        {
            string epId = GetQueryString("ep_id", api);
            if (!string.IsNullOrEmpty(epId))
            {
                return ("ep", epId);
            }

            return ("ss", GetQueryString("season_id", api));
        }

        return ("", "");
    }

    private const string PgcPageUserAgent = "Mozilla/5.0";

    private static async Task<bool?> TryIsAreaLimitedAsync(string kind, string id)
    {
        try
        {
            string pageUrl = $"https://www.bilibili.com/bangumi/play/{kind}{id}";
            // 用最小请求头拿服务端直出的 playurlSSRData（实测最小 UA 与完整浏览器 UA
            // 都能返回含 AreaLimitPanel 的 SSR 页面，这里保持最小头以减少指纹依赖）。
            using var request = new HttpRequestMessage(HttpMethod.Get, pageUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", PgcPageUserAgent);
            request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CallCancel.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await HTTPUtil.AppHttpClient.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // 实测不存在的 ep 播放页返回 200 的“出错啦”错误页，404 只是防御分支，
                // 两者都按“确认不是地区限制”处理。
                return false;
            }
            response.EnsureSuccessStatusCode();
            string html = await response.Content.ReadAsStringAsync(timeout.Token);
            // 三态: 命中 AreaLimitPanel 为 true；正常页/出错页为 false；
            // 空壳页(playurlSSRData = undefined)为 null，交给上层用兜底文案。
            return PgcPlayPageInspector.DetectAreaLimit(html);
        }
        catch (OperationCanceledException) when (!CallCancel.Token.IsCancellationRequested)
        {
            // 页面探测超时，交给上层用“不存在或当前地区不可用”的兜底文案。
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 页面探测只是补充说明，不能因为它失败把真正的业务错误盖掉。
            return null;
        }
    }

    internal static string DescribeBilibiliFailure(int code, string serverMessage, string kind, bool? areaLimited = null)
    {
        string detail = string.IsNullOrWhiteSpace(serverMessage) ? "(无消息)" : serverMessage.Trim();
        // 语义来源: bilibili-API-collect 公共错误码 docs/misc/errcode.md,
        // 接口级错误码(62002/62004/62012) 见 docs/video/info.md。
        return (code, kind) switch
        {
            (62002, "ugc") => "稿件不可见：可能已删除、锁定，或仅 UP 主可见。",
            (62002, _) => "内容不可见：可能已下架或仅 UP 主可见。",
            (62004, "ugc") => "稿件审核中，暂无法获取，请稍后再试。",
            (62004, _) => "内容审核中，暂无法获取，请稍后再试。",
            (62012, "ugc") => "该稿件仅 UP 主可见，请使用 UP 主账号登录后重试。",
            (62012, _) => "该内容仅 UP 主可见，请使用 UP 主账号登录后重试。",
            (-404, "ep") when areaLimited == true => "当前地区不可用：该番剧/电影仅限其他地区播放。",
            (-404, "ss") when areaLimited == true => "当前地区不可用：该番剧/电影仅限其他地区播放。",
            // 实测未开播的 ep（时间表里已排期、尚未建集）与不存在同形：接口 -404、播放页为“出错啦”。
            (-404, "ep") when areaLimited == false => "番剧/电影不存在、尚未开播或已下架。",
            (-404, "ss") when areaLimited == false => "番剧/电影不存在、尚未开播或已下架。",
            (-404, "ep") => "番剧/电影不存在或当前地区不可用。",
            (-404, "ss") => "番剧/电影不存在或当前地区不可用。",
            (-404, "cheese") => "课程不存在或已下架。",
            (-404, "md") => "媒体不存在或已下架。",
            (-404, _) => "稿件不存在或已下架。",
            (-400, _) => "请求错误：参数或请求格式不正确。",
            (-401, _) => "未认证：请求未携带有效凭证，请检查 Cookie 或 access_key。",
            (-403, _) => "访问权限不足：该内容可能需要登录或特定权限。",
            (-412, _) => "触发风控拦截：请稍后重试，或更换网络环境后重试。",
            (-509, _) => "请求超出限制：请稍后再试。",
            (-101, _) => "账号未登录：Cookie 可能已失效，请重新登录后重试。",
            (-102, _) => "账号已被封停，无法访问该内容。",
            (-352, _) => "风控校验失败：请求签名或 UA 不合法，请更新到最新版本后重试。",
            (-688, "ep") or (-688, "ss") => "当前地区不可用：该番剧/电影存在地理区域限制。",
            (-688, _) => "当前地区不可用：该内容存在地理区域限制。",
            (-689, "ep") or (-689, "ss") => "版权限制：该番剧/电影在当前地区无播放版权。",
            (-689, _) => "版权限制：该内容在当前地区无播放版权。",
            // 播放地址接口对地区限制返回 -10403（message: 抱歉您所在地区不可观看！），
            // 与 season 接口的 -404 不同，是下载链路最主要的地区限制信号。
            (-10403, "ep") or (-10403, "ss") => "当前地区不可用：该番剧/电影仅限其他地区播放。",
            (-10403, _) => "当前地区不可用：该内容仅限其他地区播放。",
            (-799, _) => "请求过于频繁：请稍后再试。",
            (-500, _) => "B站服务器错误，请稍后再试。",
            (-503, _) => "B站服务过载，请稍后再试。",
            (-504, _) => "B站服务调用超时，请稍后再试。",
            (10003003, _) => "国际版接口当前地区无法访问，请去掉 --use-intl-api 后重试。",
            _ => $"B站接口返回错误 {code}: {detail}"
        };
    }

    internal static async Task<string> DescribeInputFailureAsync(string input, BilibiliApiException e)
    {
        // 优先按失败接口的参数判定类型和 id：b23.tv 短链、av 号等输入形态判断不出指向，
        // 接口语义才是可靠的。判不出来再退回按输入推断。
        var (kind, id) = ClassifyFailureApi(e.Api);
        if (kind == "")
        {
            kind = DetectInputKind(input);
            TryExtractPgcId(input, kind, out id);
        }

        bool? areaLimited = null;
        if (e.Code == -404 && (kind == "ss" || kind == "ep") && !string.IsNullOrEmpty(id))
        {
            areaLimited = await TryIsAreaLimitedAsync(kind, id);
        }

        return DescribeBilibiliFailure(e.Code, e.ServerMessage, kind, areaLimited);
    }

    private static async Task<string> DescribeFetcherFailureAsync(string aidOri, BilibiliApiException e)
    {
        var (kind, id) = ClassifyFailureApi(e.Api);
        if (kind == "")
        {
            kind = aidOri.StartsWith("cheese:") ? "cheese" : aidOri.StartsWith("ep:") ? "ep" : "ugc";
            if (kind == "ep" && TryExtractPgcId(aidOri, "ep", out string epId))
            {
                id = epId;
            }
        }

        bool? areaLimited = null;
        if (e.Code == -404 && kind == "ep" && !string.IsNullOrEmpty(id))
        {
            areaLimited = await TryIsAreaLimitedAsync("ep", id);
        }

        return DescribeBilibiliFailure(e.Code, e.ServerMessage, kind, areaLimited);
    }

    public static async Task<(string fetchedAid, VInfo vInfo, string apiType)> GetVideoInfoAsync(MyOption myOption, string aidOri, string input)
    {
        // 加载认证信息
        string? webCookieFilePath = LoadCredentials(myOption);
        await BBDownTCookieRefreshUtil.TryRefreshCookieAsync(webCookieFilePath);
        ClearRecentDebugLines();

        // 检测是否登录了账号
        if (myOption is { UseIntlApi: false, UseTvApi: false } && Config.AREA == "")
        {
            if (BBDownTCookieRefreshUtil.IsMissingBiliJct(Config.COOKIE))
                LogWarn("当前Cookie缺少bili_jct，部分请求可能被拒绝；请重新执行 BBDownT login 或在 -c 中补全Cookie。将继续尝试下载。");
            Log("检测账号登录...");
            if (!await CheckLogin(Config.COOKIE))
            {
                LogWarn("你尚未登录B站账号, 解析可能受到限制");
            }
            ClearRecentDebugLines();
        }

        Log("获取aid...");
        try
        {
            aidOri = await GetAvIdAsync(input);
        }
        catch (BilibiliApiException e)
        {
            // 保留原始异常，调试时能看到真实的 code、服务端 message 和失败接口。
            throw new Exception(await DescribeInputFailureAsync(input, e), e);
        }
        Log($"获取aid结束: {aidOri}");
        ClearRecentDebugLines();

        if (string.IsNullOrEmpty(aidOri))
        {
            throw new Exception("输入有误");
        }

        Log("获取视频信息...");
        IFetcher fetcher = FetcherFactory.CreateFetcher(aidOri, myOption.UseIntlApi);
        VInfo? vInfo = null;

        // md 链接指向整季, 除正片外还要解析全部番外 section
        bool seasonMode = aidOri.StartsWith("ep:") && IsBangumiMdSource(input);

        // EP/SS 只按番剧查找；课程必须由用户显式给出 cheese: 或 /cheese/ 链接。
        // PGC 的 ep id 与课程 ep id 不是同一命名空间，不能再用 "查不到就试课程" 猜。
        try
        {
            vInfo = seasonMode ? await fetcher.FetchSeasonAsync(aidOri) : await fetcher.FetchAsync(aidOri);
        }
        catch (BilibiliApiException e)
        {
            throw new Exception(await DescribeFetcherFailureAsync(aidOri, e), e);
        }
        ClearRecentDebugLines();

        string title = vInfo.Title;
        long pubTime = vInfo.PubTime;
        LogColor("视频标题: " + title);
        if (pubTime != 0)
        {
            Log("发布时间: " + FormatTimeStamp(pubTime, "yyyy-MM-dd HH:mm:ss zzz"));
        }
        var bvid = vInfo.PagesInfo.FirstOrDefault()?.bvid;
        if (!string.IsNullOrEmpty(bvid) && !myOption.UseIntlApi)
        {
            Log($"视频URL: https://www.bilibili.com/video/{bvid}/");
        }
        var mid = vInfo.PagesInfo.FirstOrDefault(p => !string.IsNullOrEmpty(p.ownerMid))?.ownerMid;
        if (!string.IsNullOrEmpty(mid))
        {
            Log($"UP主页: https://space.bilibili.com/{mid}");
        }

        if (vInfo.IsSteinGate && myOption.UseTvApi)
        {
            Log("视频为互动视频，暂时不支持tv下载，修改为默认下载");
            myOption.UseTvApi = false;
        }
        string apiType = myOption.UseTvApi ? "TV" : (myOption.UseAppApi ? "APP" : (myOption.UseIntlApi ? "INTL" : "WEB"));

        //打印分P信息
        List<Page> pagesInfo = vInfo.PagesInfo;
        bool more = false;
        foreach (Page p in pagesInfo)
        {
            if (!myOption.ShowAll)
            {
                if (more && p.index != pagesInfo.Count) continue;
                if (!more && p.index > 5)
                {
                    Log("......");
                    more = true;
                    continue;
                }
            }

            Log($"P{p.index}: [{p.cid}] [{p.title}] [{FormatTime(p.dur)}]");
        }
        return (aidOri, vInfo, apiType);
    }

    public static async Task DownloadPagesAsync(MyOption myOption, VInfo vInfo, Dictionary<string, byte> encodingPriority, Dictionary<string, int> dfnPriority,
        string? firstEncoding, bool downloadDanmaku, BBDownTDanmakuFormat[] downloadDanmakuFormats, string input, string savePathFormat, string lang, string aidOri, int delay, string apiType, DownloadTask? relatedTask = null)
    {
        // Compose legacy side effects here; the runner only owns page scheduling.
        List<string>? selectedPages = myOption.UpdateRecordedPages is { Count: > 0 } recorded
            ? RetainRecordedPages(vInfo, recorded)
            : GetSelectedPages(myOption, vInfo, input);
        Log($"共计 {vInfo.PagesInfo.Count} 个分P, 已选择：" + (selectedPages == null ? "ALL" : string.Join(",", selectedPages)));

        var plan = PageDownloadPlan.Create(
            vInfo, myOption, selectedPages, SinglePageDefaultSavePath, MultiPageDefaultSavePath);

        // --json-only: 只更新 bbdownt.json, 全程不进 playurl/下载链路, 会员过期也能迁移旧目录
        if (myOption.JsonOnly)
        {
            UpdateBbdowntJsonOnly(myOption, vInfo, plan.Pages, plan.SavePathFormat, input, apiType);
            return;
        }

        // --export-metadata: 把元数据写到视频外部的 sidecar, 不下载媒体也不重写视频, 因此比 --metadata-only
        // 逐文件整读整写快得多; 真正写回视频交给 --apply-metadata。章节仍与混流路径同源(view_points -> playurl)。
        if (myOption.MetadataExport)
        {
            await ExportMetadataSidecars(myOption, vInfo, plan.Pages, plan.SavePathFormat, input, apiType, lang,
                aidOri, firstEncoding);
            return;
        }

        var markers = BuildBbdowntMarkers(myOption, downloadDanmaku, downloadDanmakuFormats);

        var runner = new PageDownloadRunner(
            CheckAidFromFile, SaveAidToFile,
            milliseconds => Task.Delay(milliseconds, CallCancel.Token), message => Log(message));

        var useAidArchive = AudioLanguageSelection.UseAidArchive(myOption);
        if (myOption.SaveArchivesToFile && !useAidArchive)
            Log("已选择配音版本，不读写默认配音的下载归档；常规混流模式按带语言后缀的输出文件检查是否已下载。");
        await runner.RunAsync(plan.Pages, useAidArchive, delay,
            page => DownloadPageAsync(page, myOption, vInfo, plan.Pages, encodingPriority, dfnPriority, firstEncoding,
                downloadDanmaku, downloadDanmakuFormats, input, plan.SavePathFormat, lang, aidOri, apiType, markers, relatedTask),
            vInfo.PagesInfo);
    }

    private static async Task<DownloadPageOutcome> DownloadPageAsync(Page p, MyOption myOption, VInfo vInfo, List<Page> selectedPagesInfo, Dictionary<string, byte> encodingPriority, Dictionary<string, int> dfnPriority,
        string? firstEncoding, bool downloadDanmaku, BBDownTDanmakuFormat[] downloadDanmakuFormats, string input, string savePathFormat, string lang, string aidOri, string apiType, BbdowntMarkers markers, DownloadTask? relatedTask = null)
    {
        string desc = string.IsNullOrEmpty(p.desc) ? vInfo.Desc : p.desc;
        bool bangumi = vInfo.IsBangumi;
        var pagesCount = vInfo.PagesInfo.Count;
        List<Subtitle> subtitleInfo = [];
        HashSet<string>? subtitleChoices = null;
        // 图形参数助手选好的字幕: 与 -ia 的多选结果同一条消费路径, 只是来源从 Console 换成了参数。
        if (myOption.SelectSubtitleByPage.TryGetValue(p.index, out var explicitSubtitles))
            subtitleChoices = explicitSubtitles;
        string title = ResolvePageTitle(vInfo, p);
        string pic = vInfo.Pic;
        long pubTime = vInfo.PubTime;
        bool selected = false; //用户是否已经手动选择过了轨道
        int retryCount = 0;
        int transientRetryCount = 0;
        var progressiveSelection = new ProgressiveStreamSelection();
        var requestedAudioLanguage = AudioLanguageSelection.Normalize(myOption.AudioLanguage);
        Task<ParsedResult> FetchTracks(string? language, string? quality = null) =>
            ExtractTracksAsync(aidOri, p.aid, p.cid, p.epid, myOption.UseTvApi, myOption.UseIntlApi,
                myOption.UseAppApi, firstEncoding ?? string.Empty, quality ?? progressiveSelection.RequestedQuality, language);
        // 阶段边界: 每个分P清一次缓冲; 下方 goto 重试不清, 以便保留各次尝试的记录
        ClearRecentDebugLines();
        LogDebug("下载上下文: input={0} | aidOri={1} | api={2} | P{3} | aid={4} | cid={5} | epid={6}",
            input, aidOri, apiType, p.index, p.aid, p.cid, p.epid);
        LogDebug("下载上下文: title={0} | pageTitle={1} | duration={2} | audio={3} | encoding={4} | savePathFormat={5}",
            vInfo.Title, p.title, FormatTime(p.dur), myOption.AudioLanguage ?? "", firstEncoding ?? "", savePathFormat);
        downloadPage:
        try
        {
            // Resolve an explicit language before creating or downloading artifacts.
            var languageTracks = requestedAudioLanguage is null ? null
                : await AudioLanguageSelection.FetchAsync(requestedAudioLanguage, language => FetchTracks(language));
            if (!myOption.SubOnly)
            {
                LogDebug("尝试获取章节信息...");
                p.points = await FetchPointsAsync(p.cid, p.aid);
            }

            string videoPath = AudioLanguageSelection.WithLanguageSuffix($"{p.aid}/{p.aid}.P{p.index}.{p.cid}.mp4", requestedAudioLanguage);
            string audioPath = AudioLanguageSelection.WithLanguageSuffix($"{p.aid}/{p.aid}.P{p.index}.{p.cid}.m4a", requestedAudioLanguage);
            var coverPath = $"{p.aid}/{p.aid}.jpg";

            //处理文件夹以.结尾导致的异常情况
            if (title.EndsWith('.')) title += "_fix";
            //处理文件夹以.开头导致的异常情况
            if (title.StartsWith('.')) title = "_" + title;

            if (!myOption.SkipSubtitle && !myOption.DanmakuOnly && !myOption.CoverOnly)
            {
                var availableSubtitles = await SubUtil.GetSubtitlesAsync(p.aid, p.cid, p.epid, p.index, myOption.UseIntlApi);
                subtitleInfo = subtitleChoices is null
                    ? SubtitleSelection.Choose(availableSubtitles, myOption, Console.In, Console.Out)
                    : availableSubtitles.Where(s => subtitleChoices.Contains(s.id ?? s.path)).ToList();
                // 显式给出的 id 一个都没匹配上时不能静默留空: 多半是接口换了字幕 id 或写错了。
                if (subtitleChoices is { Count: > 0 } && subtitleInfo.Count == 0 && availableSubtitles.Count > 0)
                    LogWarn("按 --select-subtitle 指定的字幕 id 没有匹配到任何可用字幕, 本P不下载字幕");
                if (myOption.Interactive && !myOption.OnlyShowInfo)
                    subtitleChoices ??= subtitleInfo.Select(s => s.id ?? s.path).ToHashSet(StringComparer.Ordinal);
            }
            if (myOption.OnlyShowInfo && myOption.SubOnly) return DownloadPageOutcome.InfoOnly;

            // Resolve media before creating download artifacts, so a preview
            // cannot be saved or archived as a completed episode.
            var parsedResult = myOption.SubOnly ? new ParsedResult()
                : languageTracks ?? await FetchTracks(null);
            var previewCheck = parsedResult.IsPreviewOnly
                ? CheckPreviewMetadataRefresh(myOption, parsedResult, p, pagesCount, apiType, savePathFormat,
                    title, pubTime, requestedAudioLanguage, vInfo: vInfo)
                : PreviewRefreshCheck.NotRequired;
            if (StopPreviewDownload(myOption, parsedResult, previewCheck.Verified))
            {
                if (previewCheck.Reason.Length > 0) LogError(previewCheck.Reason);
                return DownloadPageOutcome.Failed;
            }
            if (parsedResult.IsPreviewOnly) LogWarn("当前接口仅提供试看片段。");

            //处理封面&&字幕
            if (!myOption.OnlyShowInfo)
            {
                if (!Directory.Exists(p.aid))
                {
                    Directory.CreateDirectory(p.aid);
                }
                if (!myOption.SkipCover && !myOption.SubOnly && !File.Exists(coverPath) && !myOption.DanmakuOnly && !myOption.CoverOnly)
                {
                    await DownloadFileAsync(pic == "" ? p.cover! : pic, coverPath, new DownloadConfig());
                }

                if (!myOption.SkipSubtitle && !myOption.DanmakuOnly && !myOption.CoverOnly)
                {
                    foreach (Subtitle s in subtitleInfo)
                    {
                        Log($"下载字幕 {s.lan} => {SubUtil.GetSubtitleCode(s.lan).Item2}...");
                        LogDebug("下载：{0}", s.url);
                        await SubUtil.SaveSubtitleAsync(s.url, s.path);
                        if (myOption.SubOnly && File.Exists(s.path) && File.ReadAllText(s.path) != "")
                        {
                            var _outSubPath = FormatSavePath(savePathFormat, title, null, null, p, pagesCount, apiType, pubTime);
                            var outputDirectory = Path.GetDirectoryName(_outSubPath);
                            if (!string.IsNullOrEmpty(outputDirectory))
                            {
                                Directory.CreateDirectory(outputDirectory);
                            }
                            // Source paths use aid.cid.<language>[.<track>].<extension>.
                            var suffix = Path.GetFileName(s.path).Split('.', 3)[2];
                            _outSubPath = Path.ChangeExtension(_outSubPath, suffix);
                            File.Move(s.path, _outSubPath, true);
                        }
                    }
                }

                if (myOption.SubOnly)
                {
                    DeleteEmptyDownloadDirectory(p.aid);
                    return DownloadPageOutcome.ExclusiveArtifact;
                }
            }

            List<AudioMaterial> audioMaterial = [];
            if (!p.points.Any())
            {
                p.points = parsedResult.ExtraPoints;
            }

            var savePath = "";
            // bbdownt.json 的分P级写值上下文: DASH 分支来自选中轨道, DURL 分支没有轨道信息
            BbdowntPageDetails? pageDetails = null;

            var downloadConfig = new DownloadConfig()
            {
                UseAria2c = myOption.UseAria2c,
                Aria2cArgs = myOption.Aria2cArgs,
                ForceHttp = myOption.ForceHttp,
                MultiThread = myOption.MultiThread,
                RelatedTask = relatedTask,
            };

            //此处代码简直灾难, 后续优化吧
            if ((parsedResult.VideoTracks.Any() || parsedResult.AudioTracks.Any()) && !parsedResult.Clips.Any())   //dash
            {
                if (parsedResult.VideoTracks.Count == 0)
                {
                    LogWarn("没有找到符合要求的视频流");
                    if (myOption.VideoOnly) return DownloadPageOutcome.Failed;
                }
                if (parsedResult.AudioTracks.Count == 0)
                {
                    LogWarn("没有找到符合要求的音频流");
                    if (myOption.AudioOnly) return DownloadPageOutcome.Failed;
                }

                OrderTracksForSelection(myOption, parsedResult, dfnPriority, encodingPriority);

                //打印轨道信息
                if (!myOption.HideStreams)
                {
                    PrintAllTracksInfo(parsedResult, p.dur, myOption.OnlyShowInfo);
                }

                if (myOption.OnlyShowInfo || (!myOption.HideStreams && parsedResult.AudioLanguages.Count > 0))
                {
                    Console.WriteLine();
                    AudioLanguageSelection.PrintAvailable(parsedResult, Console.Out);
                    Console.WriteLine();
                }

                //仅展示 跳过下载
                if (myOption.OnlyShowInfo)
                {
                    return DownloadPageOutcome.InfoOnly;
                }

                // 参数里给了轨道(GUI 网页选轨)就按参数, 没给仍走 -ia 的终端提问。
                // 只给一项时另一项保持 0: 绝不为了补问而把子进程卡在 Console.ReadLine 上。
                bool hasExplicitVideo = myOption.SelectVideoByPage.TryGetValue(p.index, out var explicitVideo);
                bool hasExplicitAudio = myOption.SelectAudioByPage.TryGetValue(p.index, out var explicitAudio);
                bool hasExplicitTrack = hasExplicitVideo || hasExplicitAudio;
                int vIndex = hasExplicitVideo ? explicitVideo : 0; //用户手动选择的视频序号
                int aIndex = hasExplicitAudio ? explicitAudio : 0; //用户手动选择的音频序号
                if (vIndex >= parsedResult.VideoTracks.Count)
                {
                    LogWarn($"--select-video 指定的第 {vIndex} 条视频流超出本P的 {parsedResult.VideoTracks.Count} 条, 改用第 0 条");
                    vIndex = 0;
                }
                if (aIndex >= parsedResult.AudioTracks.Count)
                {
                    LogWarn($"--select-audio 指定的第 {aIndex} 条音频流超出本P的 {parsedResult.AudioTracks.Count} 条, 改用第 0 条");
                    aIndex = 0;
                }

                //选择轨道
                if (myOption.Interactive && !selected && !hasExplicitTrack)
                {
                    SelectTrackManually(parsedResult, ref vIndex, ref aIndex);
                    selected = true;
                }

                Video? selectedVideo = parsedResult.VideoTracks.ElementAtOrDefault(vIndex);
                Audio? selectedAudio = parsedResult.AudioTracks.ElementAtOrDefault(aIndex);
                Audio? selectedBackgroundAudio = parsedResult.BackgroundAudioTracks.ElementAtOrDefault(aIndex);

                LogDebug("Format Before: " + savePathFormat);
                savePath = FormatSavePath(savePathFormat, title, selectedVideo, selectedAudio, p, pagesCount, apiType, pubTime);
                savePath = AudioLanguageSelection.OutputPath(savePath, requestedAudioLanguage, myOption.AudioOnly && !myOption.VideoOnly);
                // 纯音频输出的后缀提前定型, 否则"已存在"判定会去找并不存在的 .mp4
                if (myOption.AudioOnly && !myOption.VideoOnly)
                    savePath = savePath[..^4] + ".m4a";
                // 电影与同名动画共用 title 时在这里分流目录; 改名只发生在真正要落盘的正片路径上
                if (ShouldSplitOutputDirectory(myOption))
                    savePath = BangumiOutputDirectoryResolver.Apply(savePath, vInfo, title);
                LogDebug("Format After: " + savePath);
                LogDebug("下载上下文: type=DASH | P{0} | videoId={1} | dfn={2} | res={3} | codecs={4} | bandwidth={5} | audioId={6} | audioDfn={7} | audioCodecs={8} | audioBandwidth={9} | savePath={10}",
                    p.index, selectedVideo?.id ?? "", selectedVideo?.dfn ?? "", selectedVideo?.res ?? "", selectedVideo?.codecs ?? "", selectedVideo?.bandwith ?? 0,
                    selectedAudio?.id ?? "", selectedAudio?.dfn ?? "", selectedAudio?.codecs ?? "", selectedAudio?.bandwith ?? 0, savePath);

                // 试看响应里的轨道是试看级别的, 不能当作当初下载的流写进 bbdownt.json; view 级字段不受影响
                pageDetails = BbdowntPageDetails.From(p, selectedVideo, selectedAudio, includeStream: !parsedResult.IsPreviewOnly, myOption);

                if (downloadDanmaku)
                {
                    var danmakuXmlPath = Path.ChangeExtension(savePath, ".xml");
                    var danmakuAssPath = Path.ChangeExtension(savePath, ".ass");
                    var danmakuProtoPath = Path.ChangeExtension(savePath, ".proto");
                    // 常规下载(非 ud)遇到齐全的弹幕文件就不必再下一次; ud 靠 RefreshExistingDanmaku 一律刷新
                    var skipDanmaku = ShouldSkipDanmakuDownload(myOption, savePath, downloadDanmakuFormats);
                    if (skipDanmaku)
                    {
                        var existingFormats = string.Join(", ", downloadDanmakuFormats.Select(f => f.ToString().ToLower()));
                        Log(existingFormats.Length > 0
                            ? $"弹幕文件已存在, 跳过下载: {existingFormats}"
                            : "本次不产出弹幕文件, 跳过下载...");
                    }

                    if (!skipDanmaku)
                    {
                        // proto 是独立产物: 只要求 proto 时完全不访问 comment.bilibili.com
                        var needsXmlSource = downloadDanmakuFormats.Contains(BBDownTDanmakuFormat.Xml)
                            || downloadDanmakuFormats.Contains(BBDownTDanmakuFormat.Ass);
                        if (needsXmlSource)
                        {
                            Log("正在下载弹幕Xml文件");
                            var danmakuUrl = $"https://comment.bilibili.com/{p.cid}.xml";
                            // 弹幕 XML 是小体积文本资源, aria2 的多连接/续传没有任何收益。
                            // 且 comment.bilibili.com 恒定返回 Content-Encoding: deflate 而正文是不带
                            // zlib 头的 raw deflate(服务端无视 Accept-Encoding), aria2 按标准 zlib 头
                            // inflate 必然失败并报 libz "incorrect header check", 退出码 1。
                            // 内置下载器(AutomaticDecompression=All)可正常解码, 因此弹幕固定走内置下载器。
                            await DownloadFileAsync(danmakuUrl, danmakuXmlPath, downloadConfig.WithoutAria2c());
                            if (!IsUsableDanmakuXml(danmakuXmlPath))
                            {
                                LogWarn("弹幕Xml下载结果无效(空文件或不是XML内容), 删除Xml...");
                                File.Delete(danmakuXmlPath);
                            }
                            else
                            {
                                var danmakus = DanmakuUtil.ParseXml(danmakuXmlPath);
                                if (danmakus == null)
                                {
                                    Log("弹幕Xml解析失败, 删除Xml...");
                                    File.Delete(danmakuXmlPath);
                                }
                                else if (danmakus.Length == 0)
                                {
                                    Log("当前视频没有弹幕, 删除Xml...");
                                    File.Delete(danmakuXmlPath);
                                }
                                else if (downloadDanmakuFormats.Contains(BBDownTDanmakuFormat.Ass))
                                {
                                    Log("正在保存弹幕Ass文件...");
                                    await DanmakuUtil.SaveAsAssAsync(danmakus, danmakuAssPath);
                                }
                            }

                            // delete xml if possible
                            if (!downloadDanmakuFormats.Contains(BBDownTDanmakuFormat.Xml) && File.Exists(danmakuXmlPath))
                            {
                                File.Delete(danmakuXmlPath);
                            }
                        }

                        if (downloadDanmakuFormats.Contains(BBDownTDanmakuFormat.Proto))
                        {
                            if (string.IsNullOrEmpty(Config.COOKIE))
                            {
                                LogWarn("未设置Cookie, 弹幕Proto接口可能只返回抽样数据");
                            }
                            Log("正在下载弹幕Proto文件...");
                            var protoElems = await DanmakuUtil.DownloadProtoAsync(p.cid, p.dur, danmakuProtoPath);
                            if (protoElems == 0)
                            {
                                Log("当前视频没有弹幕, 删除Proto...");
                                if (File.Exists(danmakuProtoPath)) File.Delete(danmakuProtoPath);
                            }
                            else if (protoElems < 0)
                            {
                                LogWarn("弹幕Proto下载失败, 未产出文件");
                            }
                            else
                            {
                                Log($"弹幕Proto下载完成, 共 {protoElems} 条");
                            }
                        }
                    }

                    // 跳过时也要写: --danmaku-only 的产物就是这些文件, bbdownt.json 得认得它们,
                    // 否则这个目录以后连 ud --danmaku-only 都进不去(没有 danmakuFormats 也没有 pages[])
                    if (myOption.DanmakuOnly)
                    {
                        WriteBbdowntMetadata(savePath, input, title, p, markers, pageDetails,
                            vInfo.SeasonId, vInfo.ShowSeasonType);
                        DeleteEmptyDownloadDirectory(p.aid);
                        return DownloadPageOutcome.ExclusiveArtifact;
                    }
                }

                if (myOption.CoverOnly)
                {
                    var coverUrl = pic == "" ? p.cover! : pic;
                    if (string.IsNullOrWhiteSpace(coverUrl))
                    {
                        LogWarn("当前视频没有可下载的封面");
                        return DownloadPageOutcome.Failed;
                    }
                    var newCoverPath = Path.ChangeExtension(savePath, Path.GetExtension(coverUrl));
                    await DownloadFileAsync(coverUrl, newCoverPath, downloadConfig.WithoutAria2c());
                    if (!IsUsableArtifact(newCoverPath))
                    {
                        LogWarn("封面下载未生成有效文件");
                        return DownloadPageOutcome.Failed;
                    }
                    DeleteEmptyDownloadDirectory(p.aid);
                    relatedTask?.AddSavePath(newCoverPath);
                    return DownloadPageOutcome.ExclusiveArtifact;
                }

                Log($"已选择的流:");
                PrintSelectedTrackInfo(selectedVideo, selectedAudio, p.dur);

                //用户开启了强制替换
                if (myOption.ForceReplaceHost && string.IsNullOrEmpty(myOption.UposHost))
                {
                    myOption.UposHost = BACKUP_HOST;
                }

                //处理PCDN
                HandlePcdn(myOption, selectedVideo, selectedAudio);

                var episodeId = (pagesCount > 1 || (bangumi && !vInfo.IsBangumiEnd)) ? p.title : "";

                if (ShouldUseMuxedOutputCache(myOption, savePath))
                {
                    if (HandlePreviewExistingOutput(parsedResult, myOption, savePath) is { } previewOutcome)
                        return previewOutcome;
                    return HandleExistingOutput(myOption, savePath, desc, title, p.ownerName ?? "", episodeId,
                        File.Exists(coverPath) ? coverPath : "", lang, subtitleInfo, p.points, p.pubTime,
                        input, p, pageDetails, markers, relatedTask, vInfo.SeasonId, vInfo.ShowSeasonType);
                }

                if (StopPreviewMediaDownload(parsedResult)) return DownloadPageOutcome.Failed;

                if (selectedVideo != null)
                {
                    //杜比视界, 若ffmpeg版本小于5.0, 使用mp4box封装
                    if (selectedVideo.dfn == Config.qualitys["126"] && !myOption.UseMP4box && !CheckFFmpegDOVI())
                    {
                        LogWarn($"检测到杜比视界清晰度且您的ffmpeg版本小于5.0,将使用mp4box混流...");
                        myOption.UseMP4box = true;
                    }
                    Log($"开始下载P{p.index}视频...");
                    await DownloadTrackAsync(selectedVideo.baseUrl, videoPath, downloadConfig, video: true);
                }

                if (selectedAudio != null)
                {
                    Log($"开始下载P{p.index}音频...");
                    await DownloadTrackAsync(selectedAudio.baseUrl, audioPath, downloadConfig, video: false);
                }

                if (selectedBackgroundAudio != null)
                {
                    var backgroundPath = $"{p.aid}/{p.aid}.{p.cid}.P{p.index}.back_ground.m4a";
                    Log($"开始下载P{p.index}背景配音...");
                    await DownloadTrackAsync(selectedBackgroundAudio.baseUrl, backgroundPath, downloadConfig, video: false);
                    audioMaterial.Add(new AudioMaterial("背景音频", "", backgroundPath));
                }

                if (parsedResult.RoleAudioList.Any())
                {
                    foreach (var role in parsedResult.RoleAudioList)
                    {
                        Log($"开始下载P{p.index}配音[{role.title}]...");
                        await DownloadTrackAsync(role.audio[aIndex].baseUrl, role.path, downloadConfig, video: false);
                        audioMaterial.Add(new AudioMaterial(role));
                    }
                }

                Log($"下载P{p.index}完毕");
                if (!parsedResult.VideoTracks.Any()) videoPath = "";
                if (!parsedResult.AudioTracks.Any()) audioPath = "";
                if (myOption.SkipMux)
                {
                    RecordDownloadedStreams(
                        relatedTask,
                        [videoPath, audioPath, .. audioMaterial.Select(material => material.path)]);
                    return DownloadPageOutcome.Partial;
                }
                Log($"开始合并音视频{(subtitleInfo.Any() ? "和字幕" : "")}...");

                var isHevc = selectedVideo?.codecs == "HEVC";
                var muxed = MediaOutput.Write(savePath, staged => BBDownTMuxer.MuxAV(myOption.UseMP4box, p.bvid, videoPath, audioPath, audioMaterial, staged,
                    desc,
                    title,
                    p.ownerName ?? "",
                    episodeId,
                    File.Exists(coverPath) ? coverPath : "",
                    lang,
                    subtitleInfo, myOption.AudioOnly, myOption.VideoOnly, p.points, p.pubTime, myOption.SimplyMux, isHevc));
                if (!muxed)
                {
                    // ffmpeg 是被 Ctrl+C 掐断的: 原文件没动、输入分片都在, 这不是"合并失败"
                    CallCancel.Token.ThrowIfCancellationRequested();
                    LogError("合并失败"); return DownloadPageOutcome.Failed;
                }
                Log("清理临时文件...");
                Thread.Sleep(200);
                if (parsedResult.VideoTracks.Any()) MediaOutput.DeleteInput(videoPath, savePath);
                if (parsedResult.AudioTracks.Any()) MediaOutput.DeleteInput(audioPath, savePath);
                if (p.points.Any()) File.Delete(Path.Combine(Path.GetDirectoryName(string.IsNullOrEmpty(videoPath) ? audioPath : videoPath)!, "chapters"));
                foreach (var s in subtitleInfo) File.Delete(s.path);
                foreach (var a in audioMaterial) MediaOutput.DeleteInput(a.path, savePath);
                if (selectedPagesInfo.Count == 1 || p.index == selectedPagesInfo.Last().index || p.aid != selectedPagesInfo.Last().aid)
                    File.Delete(coverPath);
                DeleteEmptyDownloadDirectory(p.aid);
            }
            else if (parsedResult.Clips.Any() && parsedResult.Dfns.Any())   //flv
            {
                if (!CanUseProgressiveStream(myOption))
                {
                    LogError("当前接口仅返回包含音视频的合并流，无法分别下载主视频流和主音频流");
                    return DownloadPageOutcome.Failed;
                }
                if (myOption.Interactive && !selected)
                {
                    parsedResult = await progressiveSelection.ChooseAsync(parsedResult,
                        quality => FetchTracks(null, quality), Console.In, Console.Out);
                    if (StopPreviewDownload(myOption, parsedResult)) return DownloadPageOutcome.Failed;
                    if (!p.points.Any()) p.points = parsedResult.ExtraPoints;
                    selected = true;
                }

                parsedResult.VideoTracks = SortTracks(parsedResult.VideoTracks, dfnPriority, encodingPriority, myOption.VideoAscending, myOption.EncodingPriorityFirst);
                var clips = parsedResult.Clips;

                Log($"共计{parsedResult.VideoTracks.Count}条流(共有{clips.Count}个分段).");
                int index = 0;
                foreach (var v in parsedResult.VideoTracks)
                {
                    LogColor($"{index++}. [{v.dfn}] [{v.res}] [{v.codecs}] [{v.fps}] [~{v.size / 1024 / v.dur * 8:00} kbps] [{FormatFileSize(v.size)}]".Replace("[] ", ""), false);
                    if (myOption.OnlyShowInfo)
                    {
                        clips.ForEach(Console.WriteLine);
                    }
                }
                if (myOption.OnlyShowInfo || (!myOption.HideStreams && parsedResult.AudioLanguages.Count > 0))
                {
                    Console.WriteLine();
                    AudioLanguageSelection.PrintAvailable(parsedResult, Console.Out);
                    Console.WriteLine();
                }
                if (myOption.OnlyShowInfo) return DownloadPageOutcome.InfoOnly;
                savePath = FormatSavePath(savePathFormat, title, parsedResult.VideoTracks.FirstOrDefault(), null, p, pagesCount, apiType, pubTime);
                if (myOption.AudioOnly && !myOption.VideoOnly)
                    savePath = savePath[..^4] + ".m4a";
                if (ShouldSplitOutputDirectory(myOption))
                    savePath = BangumiOutputDirectoryResolver.Apply(savePath, vInfo, title);
                // DURL/分段流没有可选轨道, 只写 view 级字段; 试看响应同样不写流级信息
                pageDetails = BbdowntPageDetails.From(p, null, null, includeStream: !parsedResult.IsPreviewOnly, myOption);
                var durlTrack = parsedResult.VideoTracks.FirstOrDefault();
                LogDebug("下载上下文: type=DURL | P{0} | clips={1} | dfn={2} | res={3} | codecs={4} | savePath={5}",
                    p.index, clips.Count, durlTrack?.dfn ?? "", durlTrack?.res ?? "", durlTrack?.codecs ?? "", savePath);
                if (IsUsableArtifact(savePath))
                {
                    if (HandlePreviewExistingOutput(parsedResult, myOption, savePath) is { } previewOutcome)
                        return previewOutcome;
                    return HandleExistingOutput(myOption, savePath, desc, title, p.ownerName ?? "",
                        (pagesCount > 1 || (bangumi && !vInfo.IsBangumiEnd)) ? p.title : "",
                        File.Exists(coverPath) ? coverPath : "", lang, subtitleInfo, p.points, p.pubTime,
                        input, p, pageDetails, markers, relatedTask, vInfo.SeasonId, vInfo.ShowSeasonType);
                }
                if (StopPreviewMediaDownload(parsedResult)) return DownloadPageOutcome.Failed;
                var pad = string.Empty.PadRight(clips.Count.ToString().Length, '0');
                var files = new List<string>();
                for (int i = 0; i < clips.Count; i++)
                {
                    var link = clips[i];
                    videoPath = $"{p.aid}/{p.aid}.P{p.index}.{p.cid}.{i.ToString(pad)}.mp4";
                    files.Add(videoPath);
                    Log($"开始下载P{p.index}视频, 片段({(i + 1).ToString(pad)}/{clips.Count})...");
                    await DownloadTrackAsync(link, videoPath, downloadConfig, video: true);
                }
                Log($"下载P{p.index}完毕");
                Log("开始合并分段...");
                videoPath = $"{p.aid}/{p.aid}.P{p.index}.{p.cid}.mp4";
                BBDownTMuxer.MergeFLV(files.ToArray(), videoPath);
                if (myOption.SkipMux)
                {
                    RecordDownloadedStreams(relatedTask, videoPath);
                    return DownloadPageOutcome.Partial;
                }
                Log($"开始混流视频{(subtitleInfo.Any() ? "和字幕" : "")}...");
                var muxed = MediaOutput.Write(savePath, staged => BBDownTMuxer.MuxAV(false, p.bvid, videoPath, "", audioMaterial, staged,
                    desc,
                    title,
                    p.ownerName ?? "",
                    (pagesCount > 1 || (bangumi && !vInfo.IsBangumiEnd)) ? p.title : "",
                    File.Exists(coverPath) ? coverPath : "",
                    lang,
                    subtitleInfo, myOption.AudioOnly, myOption.VideoOnly, p.points, p.pubTime, myOption.SimplyMux));
                if (!muxed)
                {
                    // ffmpeg 是被 Ctrl+C 掐断的: 原文件没动、输入分片都在, 这不是"合并失败"
                    CallCancel.Token.ThrowIfCancellationRequested();
                    LogError("合并失败"); return DownloadPageOutcome.Failed;
                }
                Log("清理临时文件...");
                Thread.Sleep(200);
                if (parsedResult.VideoTracks.Count != 0) MediaOutput.DeleteInput(videoPath, savePath);
                foreach (var s in subtitleInfo) File.Delete(s.path);
                foreach (var a in audioMaterial) MediaOutput.DeleteInput(a.path, savePath);
                if (p.points.Any()) File.Delete(Path.Combine(Path.GetDirectoryName(string.IsNullOrEmpty(videoPath) ? audioPath : videoPath)!, "chapters"));
                if (selectedPagesInfo.Count == 1 || p.index == selectedPagesInfo.Last().index || p.aid != selectedPagesInfo.Last().aid)
                    File.Delete(coverPath);
                DeleteEmptyDownloadDirectory(p.aid);
            }
            else
            {
                LogError("解析此分P失败(建议--debug查看详细信息)");
                if (parsedResult.WebJsonString.Length < 100)
                {
                    LogError(parsedResult.WebJsonString);
                }
                LogDebug("{0}", parsedResult.WebJsonString);
                return DownloadPageOutcome.Failed;
            }

            if (!string.IsNullOrWhiteSpace(savePath)) {
                WriteBbdowntMetadata(savePath, input, title, p, markers, pageDetails,
                    vInfo.SeasonId, vInfo.ShowSeasonType);
                relatedTask?.AddSavePath(savePath);
            }
            return DownloadPageOutcome.Completed;
        }
        catch (OperationCanceledException) when (CallCancel.Token.IsCancellationRequested)
        {
            // Ctrl+C 不是"这一页失败了": 不能退避后重下, 直接交给顶层收尾
            throw;
        }
        catch (Exception ex) when (ex is not AudioLanguageUnavailableException && !CallCancel.Token.IsCancellationRequested)
        {
            var decision = DecidePageRetry(ex, retryCount, transientRetryCount);
            if (NetworkRetry.IsTransientNetworkError(ex)) transientRetryCount = decision.Attempt;
            else retryCount = decision.Attempt;
            LogError(WithRootCause(ex.Message, ex, "｜根因: "));
            LogDebug("{0}", ex.ToString());
            if (!decision.ShouldRetry) throw;
            LogWarn($"下载出现异常, 第{decision.Attempt}次重试将在{decision.DelayMilliseconds / 1000}秒后开始(已下载分片会续传)...");
            await Task.Delay(decision.DelayMilliseconds, CallCancel.Token);
            goto downloadPage;
        }
    }

    internal static bool StopPreviewDownload(MyOption option, ParsedResult result, bool verifiedMetadataRefresh = false)
    {
        if (!result.IsPreviewOnly || option.OnlyShowInfo || option.SubOnly) return false;
        // DASH handles attachment-only modes before downloading media. DURL
        // currently takes the media path even with those options enabled.
        if ((option.CoverOnly || option.DanmakuOnly) && result.Clips.Count == 0) return false;
        // 刷新只搬运已存在文件的媒体流, 不会把试看片段写盘, 因此校验通过后可以放行
        if (verifiedMetadataRefresh) return false;
        LogError("当前接口仅返回试看片段，已停止下载；请检查登录状态和会员权限。");
        return true;
    }

    internal readonly record struct PreviewRefreshCheck(bool Verified, string Reason)
    {
        internal static readonly PreviewRefreshCheck NotRequired = new(false, "");
    }

    /// <summary>
    /// 接口只返回试看片段时判断 --metadata-only 能否安全刷新已存在的输出文件。
    /// 关键是先证明那个文件是一集完整正片, 否则会把六分钟的试看片段洗成"已下载完成"并写进归档。
    /// </summary>
    internal static PreviewRefreshCheck CheckPreviewMetadataRefresh(
        MyOption myOption, ParsedResult parsedResult, Page p, int pagesCount, string apiType,
        string savePathFormat, string title, long pubTime, string? requestedAudioLanguage,
        Func<string[], string?>? readProbe = null,
        VInfo? vInfo = null)
    {
        if (!myOption.MetadataOnly) return PreviewRefreshCheck.NotRequired;
        if (UsesTrackPlaceholder(savePathFormat))
            return NoPreviewRefresh("文件名模板含画质/编码等轨道信息, 试看响应拼不出原文件名; 请改用不含这些占位符的 --file-pattern");
        if (parsedResult.TotalDurationSeconds <= 0)
            return NoPreviewRefresh("接口未提供整集时长, 无法确认已存在的文件是否完整");

        var savePath = BuildMetadataRefreshPath(myOption, parsedResult, savePathFormat, title, p, pagesCount, apiType,
            pubTime, requestedAudioLanguage, vInfo);
        if (!ShouldUseMuxedOutputCache(myOption, savePath))
            return NoPreviewRefresh($"{savePath} 不存在或为空, 试看片段不会写入输出文件");

        var actual = MediaProbe.DurationSeconds(savePath, readProbe);
        if (actual is null)
            return NoPreviewRefresh($"{savePath} 无法用 ffprobe 校验时长(缺少 ffprobe 或文件不可读), 已停止刷新");

        if (IsDurationShorterThanEpisode(actual, parsedResult.TotalDurationSeconds))
            return NoPreviewRefresh($"{savePath} 时长 {actual.Value:F0}s 远短于整集 {(double)parsedResult.TotalDurationSeconds:F0}s, 更像试看片段, 不会当作完整成片刷新");

        return new PreviewRefreshCheck(true, "");
    }

    private static PreviewRefreshCheck NoPreviewRefresh(string reason) => new(false, reason);

    /// <summary>
    /// 只有真正要写正片文件的模式才做同名目录分流; 只刷元数据、导出 sidecar、抽弹幕/封面时不改用户的目录名。
    /// </summary>
    private static bool ShouldSplitOutputDirectory(MyOption myOption) =>
        !myOption.SkipOutputDirectorySplit
        && !myOption.MetadataOnly && !myOption.MetadataExport && !myOption.MetadataExportLocal
        && !myOption.MetadataApply && !myOption.DanmakuOnly && !myOption.CoverOnly;

    /// <summary>
    /// 不依赖轨道信息地拼出刷新目标路径, 必须与两个下载分支的算法逐字一致,
    /// 否则校验的是 A 文件而分支去写 B 文件。
    /// </summary>
    internal static string BuildMetadataRefreshPath(MyOption myOption, ParsedResult parsedResult, string savePathFormat,
        string title, Page p, int pagesCount, string apiType, long pubTime, string? requestedAudioLanguage,
        VInfo? vInfo = null)
    {
        var savePath = FormatSavePath(savePathFormat, title, null, null, p, pagesCount, apiType, pubTime);
        // 只预测目录归属, 不在这里改名: 刷新校验可能最终决定不动文件。
        // ud 子任务已钉回记录目录并禁用分流, 这里保持与下载分支一致(否则校验 A 文件而分支写 B 文件)
        if (vInfo is not null && !myOption.SkipOutputDirectorySplit)
            savePath = BangumiOutputDirectoryResolver.Reposition(savePath, vInfo, title);
        // DURL 分支不给路径加配音语言后缀, 只有 DASH 分支会
        if (parsedResult.Clips.Count == 0)
            savePath = AudioLanguageSelection.OutputPath(savePath, requestedAudioLanguage, myOption.AudioOnly && !myOption.VideoOnly);
        if (myOption.AudioOnly && !myOption.VideoOnly) savePath = savePath[..^4] + ".m4a";
        return savePath;
    }

    // FormatSavePath 里这几个占位符的值来自选定轨道, 试看响应下它们与当初下载时的轨道不同
    internal static bool UsesTrackPlaceholder(string savePathFormat) =>
        InfoRegex().Matches(savePathFormat).Select(m => m.Groups[1].Value)
            .Intersect(TrackDependentPlaceholders).Any();

    private static readonly HashSet<string> TrackDependentPlaceholders =
    [
        "dfn", "res", "fps", "videoCodecs", "videoBandwidth", "audioCodecs", "audioBandwidth"
    ];

    /// <summary>
    /// 兜底: 已经走到真正下载媒体的位置, 试看片段一律不写盘。放行条件被改坏时这里还能挡住。
    /// </summary>
    internal static bool StopPreviewMediaDownload(ParsedResult parsedResult)
    {
        if (!parsedResult.IsPreviewOnly) return false;
        LogError("试看片段不会写入输出文件；请检查登录状态和会员权限。");
        return true;
    }

    // 实际时长比整集短出容差(1%, 至少3秒)即视为试看片段; 无法判定(null/整集时长缺失)一律返回 false 保守放行
    internal static bool IsDurationShorterThanEpisode(double? actualSeconds, int totalSeconds)
    {
        if (actualSeconds is not { } actual || totalSeconds <= 0) return false;
        var tolerance = Math.Max(3, totalSeconds * 0.01);
        return actual < totalSeconds - tolerance;
    }

    /// <summary>
    /// 已存在的输出文件可能是旧版本留下的试看片段: 时长不足整集时不能当作已下载缓存跳过。
    /// 返回 null 表示按正常流程继续(试看文件将被重新下载覆盖); MetadataOnly 无法修复试看文件, 返回 Failed。
    /// </summary>
    internal static DownloadPageOutcome? HandlePreviewExistingOutput(
        ParsedResult parsedResult, MyOption myOption, string savePath, Func<string[], string?>? readProbe = null)
    {
        if (parsedResult.TotalDurationSeconds <= 0) return null;
        var actual = MediaProbe.DurationSeconds(savePath, readProbe);
        if (actual is null || !IsDurationShorterThanEpisode(actual, parsedResult.TotalDurationSeconds)) return null;
        if (myOption.MetadataOnly)
        {
            LogError($"{savePath} 是试看片段(时长 {actual.Value:F0}s, 整集 {parsedResult.TotalDurationSeconds:F0}s), --metadata-only 无法修复, 请去掉该参数重新下载");
            return DownloadPageOutcome.Failed;
        }
        LogWarn($"{savePath} 是试看片段(时长 {actual.Value:F0}s, 整集 {parsedResult.TotalDurationSeconds:F0}s), 将重新下载完整版本...");
        return null;
    }

    internal static bool IsUsableArtifact(string path)
    {
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    /// <summary>
    /// 弹幕 Xml 下载结果的粗校验: 文件非空且内容以 '<' 开头。
    /// 用于把"下载到了 gzip 二进制/空文件"和"XML 解析失败"区分开, 输出更准确的日志。
    /// </summary>
    internal static bool IsUsableDanmakuXml(string path)
    {
        if (!IsUsableArtifact(path)) return false;
        try
        {
            using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[256];
            var read = reader.Read(buffer, 0, buffer.Length);
            return new string(buffer, 0, read).TrimStart().StartsWith('<');
        }
        catch (Exception ex)
        {
            LogDebug("弹幕Xml校验失败: {0}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 本次要写出的每种格式的弹幕文件是否都已存在且有效; 齐全就不必再下一次。
    /// ud 下 myOption.RefreshExistingDanmaku 为真, 那里一律不跳过——刷新弹幕正是 ud 的语义。
    /// 空文件/损坏的 xml 与空 ass 都算"没有", 走正常下载流程补齐。
    /// </summary>
    internal static bool ShouldSkipDanmakuDownload(MyOption myOption, string savePath, BBDownTDanmakuFormat[] formats)
    {
        if (myOption.RefreshExistingDanmaku) return false;
        // 没有要写出的格式(如 -ddf ",")时, 下载了也会被删掉, 直接跳过
        if (formats.Length == 0) return true;
        foreach (var format in formats)
        {
            var usable = format switch
            {
                // xml/proto 用内容级校验(空文件/gzip 二进制/HTML 错误页都不算), ass 只要求非空
                BBDownTDanmakuFormat.Xml => IsUsableDanmakuXml(Path.ChangeExtension(savePath, ".xml")),
                BBDownTDanmakuFormat.Ass => IsUsableArtifact(Path.ChangeExtension(savePath, ".ass")),
                BBDownTDanmakuFormat.Proto => DanmakuUtil.IsUsableDanmakuProto(Path.ChangeExtension(savePath, ".proto")),
                _ => false,
            };
            if (!usable) return false;
        }
        return true;
    }

    internal static void ApplyDashStreamSelection(MyOption myOption, ParsedResult parsedResult)
    {
        if (myOption.AudioOnly && myOption.VideoOnly)
        {
            parsedResult.BackgroundAudioTracks.Clear();
            parsedResult.RoleAudioList.Clear();
            return;
        }
        if (myOption.AudioOnly && !myOption.VideoOnly)
        {
            parsedResult.VideoTracks.Clear();
        }
        if (myOption.VideoOnly && !myOption.AudioOnly)
        {
            parsedResult.AudioTracks.Clear();
            parsedResult.BackgroundAudioTracks.Clear();
            parsedResult.RoleAudioList.Clear();
        }
    }

    /// <summary>
    /// 下载与网页选轨共用的轨道整理: 先按 -video-only/-audio-only 裁掉用不上的那一半,
    /// 再按 -q/-e 的优先级排序。网页给出的"第几条"就是这里的下标, 两边必须走同一段代码。
    /// </summary>
    internal static void OrderTracksForSelection(
        MyOption myOption,
        ParsedResult parsedResult,
        Dictionary<string, int> dfnPriority,
        Dictionary<string, byte> encodingPriority)
    {
        ApplyDashStreamSelection(myOption, parsedResult);
        parsedResult.VideoTracks = SortTracks(parsedResult.VideoTracks, dfnPriority, encodingPriority, myOption.VideoAscending, myOption.EncodingPriorityFirst);
        parsedResult.AudioTracks = SortTracks(parsedResult.AudioTracks, encodingPriority, myOption.AudioAscending);
        parsedResult.BackgroundAudioTracks = SortTracks(parsedResult.BackgroundAudioTracks, encodingPriority, myOption.AudioAscending);
        foreach (var role in parsedResult.RoleAudioList)
        {
            role.audio = SortTracks(role.audio, encodingPriority, myOption.AudioAscending);
        }
    }

    internal static void RecordDownloadedStreams(DownloadTask? relatedTask, params string[] paths)
    {
        if (relatedTask is null)
        {
            return;
        }
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path) && IsUsableArtifact(path)))
        {
            relatedTask.AddSavePath(path);
        }
    }

    internal static bool ShouldUseMuxedOutputCache(MyOption myOption, string savePath)
    {
        return !myOption.OnlyShowInfo
            && !myOption.SkipMux
            && IsUsableArtifact(savePath);
    }

    /// <summary>
    /// 输出文件已存在且用户要求只刷新元数据
    /// </summary>
    internal static bool ShouldRefreshExistingMetadata(MyOption myOption, string savePath)
    {
        return myOption.MetadataOnly && ShouldUseMuxedOutputCache(myOption, savePath);
    }

    /// <summary>
    /// 处理已存在的输出文件: 默认仅跳过下载; 开启 --metadata-only 时用 ffmpeg -c copy 重写元数据。
    /// 刷新写入暂存文件, 失败时原文件保持不动并返回 Failed。
    /// </summary>
    private static DownloadPageOutcome HandleExistingOutput(
        MyOption myOption, string savePath, string desc, string title, string author, string episodeId,
        string coverPath, string lang, List<Subtitle> subtitleInfo, List<ViewPoint>? points, long pubTime,
        string input, Page p, BbdowntPageDetails? pageDetails, BbdowntMarkers markers, DownloadTask? relatedTask,
        long seasonId = 0, int showSeasonType = 0)
    {
        var outcome = DownloadPageOutcome.AlreadyExists;
        if (ShouldRefreshExistingMetadata(myOption, savePath))
        {
            Log($"{savePath}已存在, 正在更新元数据...");
            // 就地解析而不是把 MediaScratch 一路穿到这条链上: 同一个(暂存目录, 目标卷)只判一次并记忆,
            // 于是每个视频只是一次查表, 但拿到的一定是这个文件真正要落的那块卷
            var scratch = MediaScratch.Resolve(myOption.ScratchDir, Path.GetDirectoryName(savePath)!);
            if (RefreshExistingMetadata(myOption, savePath, desc, title, author, episodeId, coverPath, lang, subtitleInfo, points, pubTime, scratch: scratch))
            {
                Log($"{savePath}元数据更新完成");
            }
            else
            {
                LogError($"{savePath}元数据更新失败, 原文件未改动");
                // ffmpeg 的输出已由 RunExe 收进调试缓冲(失败时随补打输出), 这里补上常见原因, 免得只剩一句泛泛报错。
                LogError("常见原因: ffmpeg 不在 PATH 或版本过旧、原文件损坏/不完整; 加 --debug 可查看完整 ffmpeg 命令");
                outcome = DownloadPageOutcome.Failed;
            }
        }
        else
        {
            Log($"{savePath}已存在, 跳过下载...");
        }

        if (outcome.IsSuccessful())
        {
            relatedTask?.AddSavePath(savePath);
            WriteBbdowntMetadata(savePath, input, title, p, markers, pageDetails, seasonId, showSeasonType);
        }
        // coverPath 在未下载封面时为空串, 直接 Delete 会抛异常
        if (!string.IsNullOrEmpty(coverPath)) File.Delete(coverPath);
        foreach (var s in subtitleInfo.Where(s => !string.IsNullOrEmpty(s.path))) File.Delete(s.path);
        DeleteEmptyDownloadDirectory(p.aid);
        return outcome;
    }

    /// <summary>
    /// 以已存在的输出文件为输入重新封装, 只写回元数据; 音视频流保持原样
    /// </summary>
    internal static bool RefreshExistingMetadata(
        MyOption myOption, string savePath, string desc, string title, string author, string episodeId,
        string coverPath, string lang, List<Subtitle> subtitleInfo, List<ViewPoint>? points, long pubTime,
        Func<string[], string?>? readProbe = null, Func<IEnumerable<string>, int>? runFfmpeg = null,
        MediaScratch? scratch = null)
    {
        // 要重写整集才要求暂存盘腾地方; 一次 stat 换掉一整轮 ffprobe + ffmpeg, 写满的盘上不至于白跑
        if (scratch is not null)
        {
            var payload = new FileInfo(savePath).Length;
            if (!scratch.HasRoomFor(payload))
            {
                LogError($"{savePath}未刷新: 暂存盘 {scratch.Directory} 的余量放不下这一集"
                    + $"(约需 {FormatFileSize(MediaScratch.RequiredSpaceFor(payload))}), 原文件未改动");
                return false;
            }
        }
        // 刷新关闭了元数据继承, 原文件里 --lang/字幕/作者拿不到的标签(音频语言、字幕标题、章节)
        // 要先读回来, 否则一次刷新就把它们洗成 und/空。
        var original = MediaProbe.ReadTags(savePath, readProbe);
        if (original is null)
            LogWarn($"未能读取 {savePath} 的原有标签与章节, 本次刷新只写接口给出的信息");
        return MediaOutput.Write(savePath, staged =>
        {
            var code = BBDownTMuxer.UpdateMetadata(savePath, staged, desc, title, author, episodeId, coverPath, lang,
                subtitleInfo, myOption.AudioOnly, points, pubTime, myOption.SimplyMux, original, runFfmpeg,
                faststart: !myOption.NoFaststart);
            return code != 0 ? code : StagedDurationDiffers(original?.DurationSeconds ?? 0, staged, readProbe) ? 1 : 0;
        }, scratch);
    }

    /// <summary>
    /// 用 sidecar 里已经存好的入参把元数据写回视频。与 RefreshExistingMetadata 的区别只有两点:
    /// 不再为了取原文件标签而 ffprobe(导出时已读回并落盘), 也不再要求调用方持有 MyOption——
    /// 该路径要并发跑, 必须与进程工作目录和全局选项无关, 所以全部入参都来自 sidecar。
    /// 时长/标签的入参统一由 <see cref="MetadataSidecar.BuildMuxPlan"/> 给出, 指纹比对用同一份。
    /// </summary>
    internal static bool ApplyMetadataFromSidecar(MetadataSidecar sidecar, bool faststart = true,
        CancellationToken cancel = default, Func<string[], string?>? readProbe = null,
        Func<IEnumerable<string>, CancellationToken, int>? runFfmpeg = null, MediaScratch? scratch = null)
    {
        var plan = sidecar.BuildMuxPlan();
        return MediaOutput.Write(sidecar.VideoPath, staged =>
        {
            var code = BBDownTMuxer.UpdateMetadata(sidecar.VideoPath, staged, plan.Desc, plan.Title, plan.Author,
                plan.EpisodeId, plan.CoverPath, plan.Lang, plan.Subtitles.ToList(), plan.AudioOnly,
                plan.Chapters.ToList(), plan.PubTime, plan.SimplyMux, plan.Preserved,
                runFfmpeg is null ? null : args => runFfmpeg(args, cancel), faststart, cancel);
            return code != 0 ? code : StagedDurationDiffers(sidecar.DurationSeconds, staged, readProbe) ? 1 : 0;
        }, scratch);
    }

    /// <summary>
    /// 刷新只改封装不动编码, 暂存文件时长必须与原文件一致; 对不上就丢弃暂存文件保住原文件
    /// </summary>
    private static bool StagedDurationDiffers(double expectedSeconds, string stagedPath,
        Func<string[], string?>? readProbe = null)
    {
        if (expectedSeconds <= 0) return false;
        var staged = MediaProbe.DurationSeconds(stagedPath, readProbe);
        return staged is not null && Math.Abs(staged.Value - expectedSeconds) > 0.5;
    }

    internal static bool CanUseProgressiveStream(MyOption myOption)
    {
        return !(myOption.AudioOnly && myOption.VideoOnly);
    }


    private static async Task DoWorkAsync(MyOption myOption) =>
        await RunWithFailureReportingAsync(() =>
        {
            RejectUpdateDownloadedOnlyOptions(myOption);
            return ExecuteWorkAsync(myOption);
        });

    /// <summary>
    /// -em/--json-only/-sd 只在 ud 的目录扫描语义下有意义；根命令是"给一个视频链接"，
    /// 参数解析阶段仍能识别它们(global option)，但执行前必须拒绝，不能悄悄退化成按目录处理。
    /// </summary>
    internal static void RejectUpdateDownloadedOnlyOptions(MyOption option)
    {
        var given = new List<string>();
        if (option.MetadataExport) given.Add("-em/--export-metadata");
        if (option.JsonOnly) given.Add("--json-only");
        if (!string.IsNullOrWhiteSpace(option.ScratchDir)) given.Add("-sd/--scratch-dir");
        if (given.Count == 0) return;
        throw new ArgumentException($"{string.Join("、", given)} 只能与 update-downloaded(ud) 配合使用: "
            + "它们按目录扫描, 不接受视频链接");
    }

    /// <summary>
    /// 统一的任务失败展示: 根命令下载与追更子命令共用, 保证两条入口都打印根因并按 1 退出。
    /// </summary>
    internal static async Task RunWithFailureReportingAsync(Func<Task> work)
    {
        // 根命令下载与追更/批量子命令共用这个入口, 于是整条任务链路都在同一个闸门里:
        // 第一次 Ctrl+C 由各处协作收尾, 第二次仍旧走 CancelKeyPress 的硬退。
        InterruptGate.Begin();
        try
        {
            await work();
        }
        catch (OperationCanceledException) when (InterruptGate.WasRequested)
        {
            // Ctrl+C 收尾: 不是故障, 不刷红, 退出码沿用 shell 的 128+SIGINT 约定。
            // 只认闸门真正被按过的取消: 网络超时也常以 OperationCanceledException 冒上来, 那些仍走红色失败路径。
            LogWarn("已按 Ctrl+C 中断，未完成的部分见上面的汇总。");
            // Environment.Exit 跳过所有 finally, 控制台状态只能在这里自己收拾
            ConsoleState.Restore();
            Environment.Exit(130);
        }
        catch (Exception e)
        {
            Console.BackgroundColor = ConsoleColor.Red;
            Console.ForegroundColor = ConsoleColor.White;
            var msg = Config.DEBUG_LOG ? e.ToString() : DescribeFailure(e);
            Console.Write($"{msg}{Environment.NewLine}{DescribeFailureHint(e)}{DescribeDebugContext(e)}");
            Console.ResetColor();
            Console.WriteLine();
            Thread.Sleep(1);
            Environment.Exit(1);
        }
        finally
        {
            InterruptGate.End();
        }
    }

    /// <summary>
    /// 非 --debug 的失败描述: 除顶层消息外再补一行根因。分片/接口失败常被逐层包装,
    /// 只打印 e.Message 会让使用者和开发者都看不到真正的原因。
    /// </summary>
    internal static string DescribeFailure(Exception e) =>
        WithRootCause(e.Message, e, Environment.NewLine + "根因: ");

    /// <summary>
    /// 顶层失败提示。aria2c / 网络抖动这类可判定的失败给出可执行建议; 判不出原因时返回空串,
    /// 交给 <see cref="DescribeDebugContext"/> 补上调试线索。
    /// </summary>
    internal static string DescribeFailureHint(Exception e)
    {
        var depth = 0;
        for (Exception? ex = e; ex is not null && depth < 16; ex = ex.InnerException)
        {
            depth++;
            if (ex is Aria2cDownloadException)
            {
                return "该错误来自 aria2c, 可尝试使用 --no-aria2 关闭 aria2 下载后重试!";
            }
        }
        if (NetworkRetry.IsTransientNetworkError(e))
        {
            return "本机网络或 DNS 暂时无法解析 bilibili/CDN 域名(断网、代理出口或 DNS 抖动的典型表现)。已下载分片会保留, 网络恢复后用同一条命令重跑即可续传!";
        }
        return "";
    }

    /// <summary>
    /// 判不出原因时的兜底输出: 优先补打出事阶段的调试信息——分P汇总失败会自带各失败分P的段落,
    /// 否则用缓冲里当前阶段的行(非 --debug 时这些行都没上屏), 缓冲为空才提示用 --debug 重跑。
    /// --debug 下日志本就在屏上, 不重复输出。
    /// </summary>
    internal static string DescribeDebugContext(Exception e)
    {
        if (Config.DEBUG_LOG) return "";
        var stageSections = FindStageDebugSections(e);
        var recent = stageSections.Count > 0
            ? string.Join(Environment.NewLine, stageSections)
            : DrainRecentDebugLines();
        if (recent.Length == 0)
        {
            return "仅凭以上信息通常无法定位问题: 请加 --debug 重跑, 完整堆栈与接口原始响应会一并打印到屏幕上, 反馈问题时请直接粘贴整段输出!";
        }
        string summary = DebugContextFormatter.Summarize(recent);
        var (formatted, truncated) = DebugContextFormatter.FormatDetailed(recent);
        string header = truncated
            ? "---- 出错前最近的调试信息（已截断；加 --debug 可得到完整日志） ----"
            : "---- 出错前最近的调试信息（加 --debug 可得到完整日志） ----";
        string summaryLine = summary.Length == 0 ? "" : summary + Environment.NewLine;
        return $"{Environment.NewLine}{header}{Environment.NewLine}{summaryLine}{formatted}{Environment.NewLine}---- 调试信息结束 ----";
    }

    private static List<string> FindStageDebugSections(Exception e)
    {
        var depth = 0;
        for (Exception? ex = e; ex is not null && depth < 16; ex = ex.InnerException)
        {
            depth++;
            if (ex is PageFailuresException failures && failures.StageDebugSections.Count > 0)
            {
                return [.. failures.StageDebugSections];
            }
        }
        return [];
    }

    internal static List<Video> SortTracks(List<Video> videoTracks, Dictionary<string, int> dfnPriority, Dictionary<string, byte> encodingPriority, bool videoAscending, bool encodingPriorityFirst)
    {
        //用户同时输入了自定义分辨率优先级和自定义编码优先级, 则根据输入顺序依次进行排序
        return dfnPriority.Any() && encodingPriority.Any() && encodingPriorityFirst
            ? videoTracks
                .OrderBy(v => encodingPriority.GetValueOrDefault(v.codecs, (byte)100))
                .ThenBy(v => dfnPriority.GetValueOrDefault(v.dfn, 100))
                .ThenByDescending(v => Convert.ToInt32(v.id))
                .ThenBy(v => videoAscending ? v.bandwith : -v.bandwith)
                .ToList()
            : videoTracks
                .OrderBy(v => dfnPriority.GetValueOrDefault(v.dfn, 100))
                .ThenBy(v => encodingPriority.GetValueOrDefault(v.codecs, (byte)100))
                .ThenByDescending(v => Convert.ToInt32(v.id))
                .ThenBy(v => videoAscending ? v.bandwith : -v.bandwith)
                .ToList();
    }

    private static List<Audio> SortTracks(List<Audio> audioTracks, Dictionary<string, byte> encodingPriority, bool audioAscending)
    {
        return audioTracks
            .OrderBy(a => encodingPriority.GetValueOrDefault(a.shortCodecs, (byte)100))
            .ThenBy(a => audioAscending ? a.bandwith : -a.bandwith)
            .ToList();
    }

    internal static string FormatSavePath(string savePathFormat, string title, Video? videoTrack, Audio? audioTrack, Page p, int pagesCount, string apiType, long pubTime)
    {
        var result = savePathFormat.Replace('\\', '/');
        var regex = InfoRegex();
        foreach (Match m in regex.Matches(result).Cast<Match>())
        {
            var key = m.Groups[1].Value;

            //解析自定义日期格式
            var defaultDateFormat = "yyyy-MM-dd_HH-mm-ss";
            string[] prefixes = ["publishDate:", "videoDate:"];
            foreach (var prefix in prefixes)
            {
                if (key.StartsWith(prefix))
                {
                    defaultDateFormat = key[(key.IndexOf(':') + 1)..];
                    key = prefix.Replace(":", "");
                    break;
                }
            }

            var v = key switch
            {
                "videoTitle" => GetValidFileName(title, filterSlash: true).Trim().TrimEnd('.').Trim(),
                "pageNumber" => p.index.ToString(),
                "pageNumberWithZero" => p.index.ToString().PadLeft(pagesCount.ToString().Length, '0'),
                "pageTitle" => GetValidFileName(p.title, filterSlash: true).Trim().TrimEnd('.').Trim(),
                "bvid" => p.bvid,
                "aid" => p.aid,
                "cid" => p.cid,
                "ownerName" => p.ownerName == null ? "" : GetValidFileName(p.ownerName, filterSlash: true).Trim().TrimEnd('.').Trim(),
                "ownerMid" => p.ownerMid ?? "",
                "dfn" => videoTrack == null ? "" : videoTrack.dfn,
                "res" => videoTrack == null ? "" : videoTrack.res,
                "fps" => videoTrack == null ? "" : videoTrack.fps,
                "videoCodecs" => videoTrack == null ? "" : videoTrack.codecs,
                "videoBandwidth" => videoTrack == null ? "" : videoTrack.bandwith.ToString(),
                "audioCodecs" => audioTrack == null ? "" : audioTrack.codecs,
                "audioBandwidth" => audioTrack == null ? "" : audioTrack.bandwith.ToString(),
                "publishDate" => FormatTimeStamp(pubTime, defaultDateFormat),
                "videoDate" => FormatTimeStamp(p.pubTime, defaultDateFormat),
                "apiType" => apiType,
                _ => $"<{key}>"
            };
            result = result.Replace(m.Value, v);
        }
        if (!result.EndsWith(".mp4")) { result += ".mp4"; }
        return result;
    }

    [GeneratedRegex("<([\\w:\\-.]+?)>")]
    private static partial Regex InfoRegex();
}
