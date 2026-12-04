using QRCoder;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using static BBDownT.BBDownTUtil;
using static BBDownT.Core.Logger;
using System.Text;
using System.Text.Json;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Linq;
using BBDownT.Core.Util;
using BBDownT.Gui;

namespace BBDownT;

internal static class BBDownTLoginUtil
{
    public static async Task LoginWEB(LoginQr qr)
    {
        string? qrImagePath = null;
        // 扫码等待会长达到二维码过期(约两分钟): 这期间 Ctrl+C 该立刻收手并清掉临时图片
        var cancel = InterruptGate.Begin();
        try
        {
            Log("获取登录地址...");
            // 二维码生成与轮询都在 GuiLoginSession 里, 这里只负责终端呈现与文案。
            using var session = await GuiLoginSession.StartWebAsync();
            Log("生成二维码...");
            qrImagePath = await ShowQrCodeAsync(session.Qr, qr);

            bool scanned = false;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                await Task.Delay(1000, cancel);
                var phase = await session.PollAsync();
                if (phase == GuiLoginPhase.Waiting) continue;
                if (phase == GuiLoginPhase.Scanned)
                {
                    if (!scanned)
                    {
                        Log("扫码成功, 请确认...");
                        scanned = true;
                    }
                    continue;
                }
                if (phase == GuiLoginPhase.Expired)
                {
                    LogColor("二维码已过期, 请重新执行登录指令.");
                    break;
                }
                if (phase == GuiLoginPhase.Failed) throw new InvalidOperationException(session.Message ?? "登录失败");
                Log("登录成功");
                break;
            }
        }
        // 中断不是登录失败: 不写 Cookie、不刷红, 收尾照常删临时二维码
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            LogWarn("已按 Ctrl+C 取消登录，未写入任何 Cookie。");
        }
        catch (Exception e) { LogError(e.Message); }
        finally { InterruptGate.End(); DeleteQrImage(qrImagePath); }
        ExitIfInterrupted();
    }

    public static async Task LoginTV(LoginQr qr)
    {
        string? qrImagePath = null;
        var cancel = InterruptGate.Begin();
        try
        {
            Log("获取登录地址...");
            using var session = await GuiLoginSession.StartTvAsync();
            Log("生成二维码...");
            qrImagePath = await ShowQrCodeAsync(session.Qr, qr);

            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                await Task.Delay(1000, cancel);
                var phase = await session.PollAsync();
                if (phase == GuiLoginPhase.Waiting) continue;
                if (phase == GuiLoginPhase.Expired)
                {
                    LogColor("二维码已过期, 请重新执行登录指令.");
                    break;
                }
                if (phase == GuiLoginPhase.Failed) throw new InvalidOperationException(session.Message ?? "登录失败");
                Log("登录成功: AccessToken=" + session.AccessToken);
                break;
            }
        }
        // 中断不是登录失败: 不写 Cookie、不刷红, 收尾照常删临时二维码
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            LogWarn("已按 Ctrl+C 取消登录，未写入任何 Cookie。");
        }
        catch (Exception e) { LogError(e.Message); }
        finally { InterruptGate.End(); DeleteQrImage(qrImagePath); }
        ExitIfInterrupted();
    }

    /// <summary>
    /// 扫码被 Ctrl+C 取消时沿用 shell 的 128+SIGINT 约定退出。
    /// 放在 finally 之后: 临时二维码图片必须先删掉, Environment.Exit 会跳过所有收尾。
    /// </summary>
    private static void ExitIfInterrupted()
    {
        if (!InterruptGate.WasRequested) return;
        ConsoleState.Restore();
        Environment.Exit(130);
    }

    /// <summary>
    /// 呈现二维码：默认只在终端画字符图；-img 改成把图片写进临时目录交给系统默认查看器，
    /// 并不再向终端打印。返回临时图片路径（没走 -img 时为 null）供收尾删除。
    /// 工作目录从此不再落 qrcode.png。
    /// </summary>
    private static async Task<string?> ShowQrCodeAsync(QRCodeData qrCodeData, LoginQr qr)
    {
        if (!qr.OpenImage)
        {
            if (Console.IsOutputRedirected)
            {
                LogWarn("输出已被重定向, 无法在终端绘制二维码, 请用 -img 保存图片后打开");
                return null;
            }
            Log("生成二维码成功, 请扫描终端打印的二维码");
            QrConsoleRender.Print(qrCodeData, qr.Style);
            return null;
        }

        // 文件名只放 Guid：qrcode_key 就编在二维码内容里，而 Logger 的脱敏管不到文件名。
        var imagePath = Path.Combine(Path.GetTempPath(), $"BBDownT-qrcode-{Guid.NewGuid():N}.png");
        qrCodeData.ModuleMatrix = PadQrMatrixForViewer(qrCodeData.ModuleMatrix, ViewerBottomPaddingModules);
        using var pngByteCode = new PngByteQRCode(qrCodeData);
        await File.WriteAllBytesAsync(imagePath, pngByteCode.GetGraphic(8, drawQuietZones: true));
        Log($"二维码图片已保存: {imagePath}");
        if (DesktopImageOpener.TryOpen(imagePath))
            Log("已调用系统默认图片查看器, 没弹出请手动打开上面的图片");
        else
            LogWarn("无法调用系统默认图片查看器(可能没有桌面环境), 请手动打开上面的图片");
        return imagePath;
    }

    private const int ViewerBottomPaddingModules = 4;

    /// <summary>
    /// 给图片查看器多留一圈底部白边：查看器窗口常在底部压住二维码，留白够宽才好扫。
    /// QRCoder 的 PngByteQRCode 只认正方形矩阵（宽高都取自行数），所以加高必然要同时加宽，
    /// 多出来的列左右均分以保持二维码居中；顶部仍是自带的 4 模块，底部 8 模块，仍是四边里最宽的。
    /// </summary>
    internal static List<BitArray> PadQrMatrixForViewer(IReadOnlyList<BitArray> modules, int extraModules)
    {
        var side = modules[0].Length;
        var leftOffset = extraModules / 2;
        var padded = new List<BitArray>(side + extraModules);
        for (var y = 0; y < side + extraModules; y++)
        {
            var row = new BitArray(side + extraModules);
            if (y < side)
            {
                for (var x = 0; x < side; x++) row[leftOffset + x] = modules[y][x];
            }
            padded.Add(row);
        }
        return padded;
    }

    private static void DeleteQrImage(string? imagePath)
    {
        if (imagePath is null) return;
        try
        {
            File.Delete(imagePath);
        }
        catch (Exception)
        {
            // 查看器可能还占着文件，而登录流程已经收尾，不值得为此抛错。
        }
    }
}

/// <summary>
/// 登录子命令的二维码呈现选项：Style 只在终端渲染时用，OpenImage 时终端打印整个跳过。
/// </summary>
internal readonly record struct LoginQr(bool OpenImage, string? Style);
