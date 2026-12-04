using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Binding;
using System.CommandLine.Help;
using System.Linq;

namespace BBDownT;

/// <summary>
/// 帮助输出只描述"当前命令真正接受"的参数。
/// System.CommandLine 默认的 Usage/Arguments 分区会把祖先命令的参数一并拼进来，
/// 于是 `BBDownT ud --help` 会写成 `BBDownT <url> update-downloaded [<dir>]`，
/// 照着抄必然缺参；这里替换这两个分区，其余分区保持默认。
/// </summary>
internal static class CommandLineHelp
{
    internal static HelpBuilder Create(BindingContext context)
    {
        var builder = new HelpBuilder(context.ParseResult.CommandResult.LocalizationResources, DetectMaxWidth());
        builder.CustomizeLayout(BuildLayout);
        return builder;
    }

    private static IEnumerable<HelpSectionDelegate> BuildLayout(HelpContext context)
    {
        yield return HelpBuilder.Default.SynopsisSection();
        yield return WriteUsageSection;
        // 子命令只列自己的位置参数；根命令保持默认（description/默认值的展示方式不变）。
        if (context.Command.Arguments.Any(argument => !argument.IsHidden))
        {
            yield return context.Command.Parents.Any()
                ? WriteArgumentsSection
                : HelpBuilder.Default.CommandArgumentsSection();
        }
        yield return HelpBuilder.Default.OptionsSection();
        yield return HelpBuilder.Default.SubcommandsSection();
        yield return HelpBuilder.Default.AdditionalArgumentsSection();
    }

    private static void WriteUsageSection(HelpContext context)
    {
        context.Output.WriteLine(context.HelpBuilder.LocalizationResources.HelpUsageTitle());
        context.Output.WriteLine("  " + BuildUsageLine(context.Command));
    }

    private static void WriteArgumentsSection(HelpContext context)
    {
        var rows = context.Command.Arguments
            .Where(argument => !argument.IsHidden)
            .Select(argument => context.HelpBuilder.GetTwoColumnRow(argument, context))
            .ToArray();
        if (rows.Length == 0) return;
        context.Output.WriteLine(context.HelpBuilder.LocalizationResources.HelpArgumentsTitle());
        context.HelpBuilder.WriteColumns(rows, context);
    }

    /// <summary>
    /// 只拼当前命令自己的名字与参数，不把祖先命令的参数带进来：
    /// 根命令是 `BBDownT <url> [command] [options]`，
    /// ud 是 `BBDownT update-downloaded [<dir>] [options]`（ud 不接受视频地址）。
    /// </summary>
    internal static string BuildUsageLine(Command command)
    {
        var parts = new List<string> { RootOf(command).Name };
        parts.AddRange(CommandPath(command).Select(ancestor => ancestor.Name));
        var arguments = FormatArguments(command.Arguments);
        if (arguments.Length > 0) parts.Add(arguments);
        if (command.Subcommands.Any(subcommand => !subcommand.IsHidden)) parts.Add("[command]");
        if (HasOptions(command)) parts.Add("[options]");
        return string.Join(" ", parts);
    }

    private static Command RootOf(Command command)
    {
        var current = command;
        while (current.Parents.OfType<Command>().FirstOrDefault() is { } parent) current = parent;
        return current;
    }

    private static IEnumerable<Command> CommandPath(Command command)
    {
        var chain = new List<Command>();
        for (Command? current = command; current is not null; current = current.Parents.OfType<Command>().FirstOrDefault())
            chain.Insert(0, current);
        return chain.Skip(1);
    }

    private static string FormatArguments(IReadOnlyList<Argument> arguments)
    {
        var parts = new List<string>();
        foreach (var argument in arguments)
        {
            if (argument.IsHidden) continue;
            var label = $"<{argument.Name}>";
            parts.Add(argument.Arity.MinimumNumberOfValues == 0 ? $"[{label}]" : label);
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// 与默认 Options 分区一致：自己的选项，或从祖先继承来的选项。
    /// ud 自己没有选项，整批参数都是根命令注册的 global option。
    /// （Option.IsGlobal 是 internal，这里按本程序的命令树判断：根命令的选项全部是 global。）
    /// </summary>
    private static bool HasOptions(Command command)
    {
        if (command.Options.Any(option => !option.IsHidden)) return true;
        return command.Parents.OfType<Command>()
            .Any(parent => parent.Options.Any(option => !option.IsHidden));
    }

    /// <summary>
    /// 与 System.CommandLine 的 SystemConsole.GetWindowWidth 保持一致：
    /// 输出被重定向（测试、管道、README 快照）时不折行，真实终端按窗口宽度折行。
    /// </summary>
    private static int DetectMaxWidth() => Console.IsOutputRedirected ? int.MaxValue : Console.WindowWidth;
}
