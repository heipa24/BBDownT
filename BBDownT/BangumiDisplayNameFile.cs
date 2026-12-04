using System;
using System.IO;
using System.Linq;
using System.Text;
using BBDownT.Core.Util;
using static BBDownT.Core.Logger;

namespace BBDownT;

/// <summary>
/// desktop.ini 的写盘动作, 抽出来是为了在没有资源管理器、甚至不在 Windows 上的测试里也能验证决策。
/// </summary>
internal interface IDesktopIniWriter
{
    bool IsSupported { get; }
    bool FileExists(string path);
    void WriteAllText(string path, string content);
    void SetAttributes(string path, FileAttributes attributes);
    FileAttributes GetAttributes(string path);
}

internal sealed class RealDesktopIniWriter : IDesktopIniWriter
{
    internal static readonly RealDesktopIniWriter Instance = new();

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool FileExists(string path) => File.Exists(path);

    // 必须 UTF-16 LE: 资源管理器只从 Unicode 编码的 desktop.ini 里读本地化字符串
    public void WriteAllText(string path, string content) => File.WriteAllText(path, content, Encoding.Unicode);

    public void SetAttributes(string path, FileAttributes attributes) => File.SetAttributes(path, attributes);

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
}

/// <summary>
/// 给 "{原名}_{season_id}" 目录写 desktop.ini, 让资源管理器仍显示 "{原名}"。
///
/// 生效条件(已在本机验证): desktop.ini 为 UTF-16 LE、带 Hidden|System;
/// 文件夹带只读位, Shell 才会应用 LocalizedResourceName 与 InfoTip。
/// 只处理目录名正好是 "{清洗后的 title}_{数字}" 的目录, 其它目录零副作用。
/// </summary>
internal static class BangumiDisplayNameFile
{
    internal const string FileName = "desktop.ini";

    /// <summary>InfoTip 里来源最多保留这么多字符, 避免整条提示过长被截断。</summary>
    private const int MaxSourceLength = 80;

    /// <summary>
    /// 目录名符合分流命名时补一个 desktop.ini。已存在则原样保留(尊重用户改过的提示), 返回是否已有可用文件。
    /// </summary>
    internal static bool Ensure(string dir, string title, string? source, IDesktopIniWriter? writer = null)
    {
        var target = writer ?? RealDesktopIniWriter.Instance;
        try
        {
            if (!target.IsSupported) return false;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;

            var cleanTitle = BangumiOutputDirectoryResolver.CleanTitle(title);
            if (!TryParseSuffixedName(Path.GetFileName(dir), cleanTitle, out var seasonId)) return false;

            var iniPath = Path.Combine(dir, FileName);
            if (target.FileExists(iniPath)) return true;

            target.WriteAllText(iniPath, BuildContent(cleanTitle, Path.GetFileName(dir), seasonId, source));
            target.SetAttributes(iniPath, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
            target.SetAttributes(dir, target.GetAttributes(dir) | FileAttributes.ReadOnly);
            return true;
        }
        catch (Exception ex)
        {
            LogWarn($"{dir} 的 desktop.ini 写入失败: {ex.Message}; 该目录在资源管理器里仍显示 {Path.GetFileName(dir)}");
            return false;
        }
    }

    internal static bool TryParseSuffixedName(string directoryName, string cleanTitle, out long seasonId)
    {
        seasonId = 0;
        var prefix = cleanTitle + "_";
        if (!directoryName.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var tail = directoryName[prefix.Length..];
        return tail.Length > 0 && tail.All(char.IsAsciiDigit) && long.TryParse(tail, out seasonId) && seasonId > 0;
    }

    internal static string BuildContent(string cleanTitle, string directoryName, long seasonId, string? source)
    {
        var tip = new StringBuilder();
        tip.Append($"原目录「{cleanTitle}」已被另一部同名作品占用, 本目录内部名为「{directoryName}」(season {seasonId}), 资源管理器显示为原名。");
        var trimmed = TrimSource(source);
        if (trimmed.Length > 0) tip.Append($"来源 {trimmed}。");
        tip.Append($"若冲突已解决, 可把本目录内容并入「{cleanTitle}」并删除本文件; 也可去掉本文件的只读属性后直接把目录改名。");

        return
            "[.ShellClassInfo]\r\n" +
            "ConfirmFileOp=0\r\n" +
            $"LocalizedResourceName={SingleLine(cleanTitle)}\r\n" +
            $"InfoTip={SingleLine(tip.ToString())}\r\n";
    }

    private static string TrimSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        var text = SingleLine(source.Trim());
        return text.Length <= MaxSourceLength ? text : text[..MaxSourceLength] + "…";
    }

    // desktop.ini 是逐行 key=value, 值里出现换行会把整段配置拆坏
    private static string SingleLine(string text) =>
        text.Replace("\r", " ").Replace("\n", " ").Trim();
}
