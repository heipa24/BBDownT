using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BBDownT.Gui;

/// <summary>命令行入口: <c>BBDownT gui</c> 与"裸跑 + 真终端"都落到这里。</summary>
internal static class BBDownTGuiEntry
{
    internal static Task<int> RunAsync(RootCommand rootCommand) => BBDownTGuiServer.RunAsync(rootCommand);
}

internal sealed class GuiUrlRequest
{
    public string? Url { get; set; }
    public Dictionary<string, string?>? Options { get; set; }
}

internal sealed class GuiTracksRequest
{
    public string? Url { get; set; }
    public int Page { get; set; }
    public string? Kind { get; set; }
    public long Id { get; set; }
    public Dictionary<string, string?>? Options { get; set; }
}

internal sealed class GuiSeriesEpisodesRequest
{
    public string? Url { get; set; }
    public string? Kind { get; set; }
    public long Id { get; set; }
    public Dictionary<string, string?>? Options { get; set; }
}

internal sealed class GuiLoginStartRequest
{
    public string? Kind { get; set; }
}

/// <summary>
/// 图形参数助手: 只监听 127.0.0.1 的临时端口, 用浏览器把命令行参数点出来。
/// 参数一旦确定, 服务立即停掉, 父进程作为薄壳等待子进程 —— 真正的下载/追更/更新永远是 <c>BBDownT</c> 自己那套代码。
/// </summary>
internal sealed class BBDownTGuiServer
{
    private readonly RootCommand rootCommand;
    private readonly GuiSession session = new();

    private BBDownTGuiServer(RootCommand rootCommand) => this.rootCommand = rootCommand;

    internal static Task<int> RunAsync(RootCommand rootCommand) => new BBDownTGuiServer(rootCommand).RunAsync();

    private async Task<int> RunAsync()
    {
        // 参数阶段的所有 Console 输出都进页面日志; 子进程启动前再恢复真实控制台。
        GuiConsole.Capture(session.Log);
        var builder = WebApplication.CreateSlimBuilder();
        // GUI 的控制台归下载子进程用, 这里一条 Kestrel 日志都不该刷出来。
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // 只认本机 Host: 挡住 DNS rebinding, 页面里可能带着 Cookie 之类的输入。
            var host = context.Request.Host.Host;
            if (host is not ("127.0.0.1" or "localhost" or "::1"))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("只接受本机访问");
                return;
            }
            await next();
        });
        Map(app);

        var cancel = InterruptGate.Begin();
        try
        {
            await app.StartAsync(cancel);
            var address = app.Urls.FirstOrDefault()?.TrimEnd('/') ?? "http://127.0.0.1";
            session.Log.Add($"图形参数助手已启动: {address}");
            session.Log.Add("在浏览器里选好参数并点\"开始\"后, 本窗口会转交命令行执行; 按 Ctrl+C 退出。");
            TryOpenBrowser(address, session.Log);

            var command = await WaitForLaunchAsync(cancel);
            if (command is null)
            {
                await StopAsync(app);
                return 130;
            }
            await StopAsync(app);
            // 从这里开始不再属于“GUI 参数阶段”: 回显与下载输出都回到真实终端。
            GuiConsole.Restore();
            Console.WriteLine();
            Console.WriteLine("执行: " + command.Echo);
            Console.WriteLine("下载输出就在本窗口; 子进程退出后本进程随之退出。");
            try
            {
                return GuiChildProcess.Run(command.Argv);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("启动子进程失败: " + e.Message);
                return 1;
            }
        }
        finally
        {
            GuiConsole.Restore();
            InterruptGate.End();
        }
    }

    private async Task<GuiBuiltCommand?> WaitForLaunchAsync(CancellationToken cancel)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancel.Register(() => stopped.TrySetResult());
        var completed = await Task.WhenAny(session.Launch.Task, stopped.Task);
        if (completed == session.Launch.Task) return await session.Launch.Task;
        // 参数页阶段按了 Ctrl+C: 不拉起任何子进程。
        return null;
    }

    private static async Task StopAsync(WebApplication app)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(timeout.Token);
        }
        catch (Exception)
        {
            // 停不下来也不该把退出码搞乱, 进程退出时监听自然消失。
        }
    }

    private static void TryOpenBrowser(string address, GuiLog log)
    {
        // 无桌面/CI/自动冒烟时不必弹浏览器; 只用环境变量关掉这一步, 不给命令行加参数。
        if (Environment.GetEnvironmentVariable("BBDOWN_GUI_NO_BROWSER") == "1")
        {
            log.Add("已按 BBDOWN_GUI_NO_BROWSER=1 跳过自动打开浏览器。");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            log.Add($"无法自动打开浏览器({e.Message}), 请手动访问 {address}");
            // 浏览器没起来时页面也没了, 地址必须让终端看到, 这是参数阶段唯一允许的终端输出。
            GuiConsole.WriteOriginalError($"无法自动打开浏览器({e.Message}), 请手动访问: {address}");
        }
    }

    private void Map(WebApplication app)
    {
        app.MapGet("/", () => Results.Content(LoadPage(), "text/html; charset=utf-8"));
        app.MapGet("/api/schema", () => Results.Json(new
        {
            ok = true,
            executable = GuiCommandLine.ExecutableName,
            version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "",
            options = GuiOptionSchema.Describe()
        }));
        app.MapGet("/api/status", () => Results.Json(new
        {
            ok = true,
            version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "",
            appDir = Program.APP_DIR,
            workDir = Environment.CurrentDirectory,
            hasWebCookie = File.Exists(Path.Combine(Program.APP_DIR, "BBDownT.data")),
            hasTvToken = File.Exists(Path.Combine(Program.APP_DIR, "BBDownTTV.data")),
            configPath = Path.Combine(Program.APP_DIR, "BBDownT.config"),
            configExists = File.Exists(Path.Combine(Program.APP_DIR, "BBDownT.config")),
            // 与下载侧 FindExecutable 的查找顺序一致(当前目录 -> 程序目录 -> PATH)。
            tools = new
            {
                ffmpeg = BBDownTUtil.FindExecutable("ffmpeg"),
                ffprobe = BBDownTUtil.FindExecutable("ffprobe"),
                mp4box = BBDownTUtil.FindExecutable("mp4box") ?? BBDownTUtil.FindExecutable("MP4box"),
                aria2c = BBDownTUtil.FindExecutable("aria2c")
            }
        }));

        app.MapGet("/api/logs", (int? since) =>
        {
            var snapshot = session.Log.Since(since ?? 0);
            return Results.Json(new { ok = true, next = snapshot.Next, lines = snapshot.Lines });
        });

        app.MapPost("/api/validate", (GuiRunRequest request) =>
        {
            var built = GuiCommandLine.Build(request, out var error);
            if (built is null) return Results.Json(new { ok = false, error });
            var parseError = GuiCommandLine.Validate(rootCommand, request.Command, built.Argv);
            return parseError is null
                ? Results.Json(new { ok = true, command = built.Echo })
                : Results.Json(new { ok = false, error = parseError, command = built.Echo });
        });

        app.MapPost("/api/run", (GuiRunRequest request) =>
        {
            if (session.Launch.Task.IsCompleted)
                return Results.Json(new { ok = false, error = "已经提交过一次, 本窗口只执行一个任务" });
            var built = GuiCommandLine.Build(request, out var error);
            if (built is null) return Results.Json(new { ok = false, error });
            var parseError = GuiCommandLine.Validate(rootCommand, request.Command, built.Argv);
            if (parseError is not null) return Results.Json(new { ok = false, error = parseError });
            // 双击“开始”时两个请求都能通过校验, 用一次性标记保证只有第一个真正拉起子进程。
            if (!session.TryMarkSubmitted())
                return Results.Json(new { ok = false, error = "已经提交过一次, 本窗口只执行一个任务" });
            // 先把响应送出去再停服, 否则页面拿不到这行回显。
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                session.Launch.TrySetResult(built);
            });
            return Results.Json(new { ok = true, command = built.Echo });
        });

        app.MapPost("/api/parse", async (GuiUrlRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Url)) return Results.Json(new { ok = false, error = "缺少视频地址" });
            try
            {
                var parsed = await GuiParseService.ParseAsync(rootCommand, request.Url.Trim(), request.Options);
                session.Remember(parsed.Cache);
                return Results.Json(new { ok = true, data = parsed.Result });
            }
            catch (Exception e)
            {
                return Results.Json(new { ok = false, error = e.Message });
            }
        });

        app.MapPost("/api/tracks", async (GuiTracksRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Url)) return Results.Json(new { ok = false, error = "缺少视频地址" });
            try
            {
                var tracks = await GuiParseService.TracksAsync(
                    rootCommand, session, request.Url.Trim(), request.Page, request.Kind, request.Id, request.Options);
                return Results.Json(new { ok = true, data = tracks });
            }
            catch (Exception e)
            {
                return Results.Json(new { ok = false, error = e.Message });
            }
        });

        app.MapPost("/api/series/episodes", async (GuiSeriesEpisodesRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Url)) return Results.Json(new { ok = false, error = "缺少视频地址" });
            if (request.Id <= 0) return Results.Json(new { ok = false, error = "缺少季或分区 id" });
            try
            {
                var episodes = await GuiParseService.SeriesEpisodesAsync(
                    rootCommand, session, request.Url.Trim(), request.Kind ?? "season", request.Id, request.Options);
                return Results.Json(new { ok = true, data = episodes });
            }
            catch (Exception e)
            {
                return Results.Json(new { ok = false, error = e.Message });
            }
        });

        app.MapPost("/api/login/start", async (GuiLoginStartRequest request) =>
        {
            try
            {
                var previous = session.ReplaceLogin(null);
                previous?.Dispose();
                var kind = (request.Kind ?? "web").Trim().ToLowerInvariant();
                var login = kind == "tv" ? await GuiLoginSession.StartTvAsync() : await GuiLoginSession.StartWebAsync();
                session.ReplaceLogin(login);
                return Results.Json(new { ok = true, kind });
            }
            catch (Exception e)
            {
                return Results.Json(new { ok = false, error = e.Message });
            }
        });

        app.MapGet("/api/login/qr.png", (HttpContext context) =>
        {
            var login = session.CurrentLogin;
            if (login is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return Results.Bytes(login.QrPng, "image/png");
        });

        app.MapGet("/api/login/status", async () =>
        {
            var login = session.CurrentLogin;
            if (login is null) return Results.Json(new { phase = "none" });
            try
            {
                var phase = await login.PollAsync();
                return Results.Json(new
                {
                    phase = phase.ToString().ToLowerInvariant(),
                    message = login.Message,
                    isTv = login.IsTv
                });
            }
            catch (Exception e)
            {
                return Results.Json(new { phase = "failed", message = e.Message });
            }
        });

        app.MapGet("/api/dirs", (string? path) =>
        {
            try
            {
                var full = Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? Environment.CurrentDirectory : path);
                if (!Directory.Exists(full)) return Results.Json(new { ok = false, error = "目录不存在: " + full });
                var parent = Directory.GetParent(full)?.FullName;
                var directories = Directory.EnumerateDirectories(full)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .Take(500)
                    .ToArray();
                var drives = parent is null
                    ? DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => drive.RootDirectory.FullName).ToArray()
                    : [];
                return Results.Json(new { ok = true, path = full, parent, directories, drives });
            }
            catch (Exception e)
            {
                return Results.Json(new { ok = false, error = e.Message });
            }
        });
    }

    private static string? page;

    private static string LoadPage()
    {
        if (page is not null) return page;
        var assembly = typeof(BBDownTGuiServer).Assembly;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith("GuiPage.html", StringComparison.Ordinal));
        if (name is null) return "<!doctype html><meta charset=\"utf-8\"><h1>GUI 页面缺失</h1>";
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        page = reader.ReadToEnd();
        return page;
    }
}
