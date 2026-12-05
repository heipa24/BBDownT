using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BBDownT.Core.Entity;

namespace BBDownT.Gui;

/// <summary>最近一次解析结果: 选轨要按页取 cid/epid, 不能让页面再触发一次整链解析。</summary>
internal sealed record GuiCachedParse(string Url, VInfo Info, string AidOri, string ApiType, MyOption Option);

/// <summary>一次 GUI 会话的全部可变状态。服务只在这一处写, 免得请求之间互相看到半截结果。</summary>
internal sealed class GuiSession
{
    private readonly object sync = new();

    /// <summary>页面点"开始"后由 /api/run 完成; 主流程等它来决定要不要拉起子进程。</summary>
    internal TaskCompletionSource<GuiBuiltCommand> Launch { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private GuiCachedParse? cache;
    private GuiLoginSession? login;
    private int submitted;
    private readonly Dictionary<long, IReadOnlyList<GuiEpisodeInfo>> seasonEpisodes = new();
    private readonly Dictionary<string, GuiCachedParse> sourceParses = new(StringComparer.Ordinal);

    /// <summary>GUI 期间的日志; 参数阶段终端不输出, 页面轮询这里。</summary>
    internal GuiLog Log { get; } = new();

    internal void RememberSeasonEpisodes(long seasonId, IReadOnlyList<GuiEpisodeInfo> episodes)
    {
        lock (sync) seasonEpisodes[seasonId] = episodes;
    }

    internal IReadOnlyList<GuiEpisodeInfo>? FindSeasonEpisodes(long seasonId)
    {
        lock (sync) return seasonEpisodes.TryGetValue(seasonId, out var episodes) ? episodes : null;
    }

    internal void RememberSourceParse(string key, GuiCachedParse parsed)
    {
        lock (sync) sourceParses[key] = parsed;
    }

    internal GuiCachedParse? FindSourceParse(string key)
    {
        lock (sync) return sourceParses.TryGetValue(key, out var parsed) ? parsed : null;
    }

    /// <summary>同一个窗口只执行一个任务: 双击“开始”时第二个请求必须被挡掉, 不能各起一个子进程。</summary>
    internal bool TryMarkSubmitted() => System.Threading.Interlocked.Exchange(ref submitted, 1) == 0;

    internal void Remember(GuiCachedParse parsed)
    {
        lock (sync) cache = parsed;
    }

    internal GuiCachedParse? Find(string url)
    {
        lock (sync)
        {
            return cache is not null && string.Equals(cache.Url, url, StringComparison.Ordinal) ? cache : null;
        }
    }

    internal GuiLoginSession? ReplaceLogin(GuiLoginSession? session)
    {
        lock (sync)
        {
            var previous = login;
            login = session;
            return previous;
        }
    }

    internal GuiLoginSession? CurrentLogin
    {
        get { lock (sync) return login; }
    }
}
