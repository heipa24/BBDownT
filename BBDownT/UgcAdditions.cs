using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BBDownT.Core.Entity;
using BBDownT.Core.Fetcher;
using BBDownT.Core.Util;

namespace BBDownT;

/// <summary>
/// ud 追更 UGC 分区时发现合集里新增的视频。
///
/// 分区清单只记已下载过的来源, 光靠它发现不了合集后来加的视频; 这里用清单里的 bvid
/// 重新拉一次 view 的 ugc_season, 按 sectionId 找到本分区, 把 sources[] 里没有的条目补出来。
/// 已有来源的 globalIndex/localIndex 不重排 —— 它们对应磁盘上已经按老前缀命名的文件。
/// </summary>
internal static class UgcAdditions
{
    /// <summary>
    /// 纯逻辑: 从合集分区列表里挑出本分区尚未记录的视频。新视频按当前接口顺序编号。
    /// </summary>
    internal static IReadOnlyList<BbdowntSource> Discover(BbdowntMetadata metadata,
        IReadOnlyList<UgcSectionRef> sections)
    {
        if (!string.Equals(metadata.Kind, PartitionMetadata.KindValue, StringComparison.OrdinalIgnoreCase))
            return [];
        if (sections.Count == 0) return [];

        // 平铺的无分区合集没有可依赖的分区 id: 旧清单可能写 0, 按"唯一的默认分区"认。
        var section = metadata.SectionId > 0
            ? sections.FirstOrDefault(item => item.SectionId == metadata.SectionId)
            : sections.Count == 1 && UgcSeriesSelection.IsDefaultSection(sections[0])
                ? sections[0]
                : null;
        if (section is null) return [];

        var known = metadata.Sources?
            .Select(source => source.Bvid)
            .Where(bvid => !string.IsNullOrWhiteSpace(bvid))
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        var added = new List<BbdowntSource>();
        var global = 0;
        foreach (var current in sections)
        {
            for (var i = 0; i < current.Episodes.Count; i++)
            {
                global++;
                if (current.SectionId != section.SectionId) continue;
                var episode = current.Episodes[i];
                if (known.Contains(episode.Bvid)) continue;
                added.Add(new BbdowntSource(episode.Bvid,
                    $"https://www.bilibili.com/video/{episode.Bvid}/",
                    episode.Title, [], global, i + 1));
            }
        }
        return added;
    }

    /// <summary>用任意一个已知 bvid 重新读合集。失败向上抛, 由调用方决定是否只告警。</summary>
    internal static async Task<IReadOnlyList<UgcSectionRef>> FetchSectionsAsync(string bvid)
    {
        var json = await HTTPUtil.GetWebSourceAsync($"https://api.bilibili.com/x/web-interface/view?bvid={bvid}");
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data)) return [];
        return NormalInfoFetcher.ReadUgcSeason(data).Sections;
    }
}
