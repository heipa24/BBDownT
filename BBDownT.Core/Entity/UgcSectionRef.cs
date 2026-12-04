namespace BBDownT.Core.Entity;

/// <summary>
/// UGC 合集里的一个分区(section)。普通投稿的合集可以有多个分区, 每个分区下是一串独立投稿。
/// </summary>
public sealed record UgcSectionRef(long SectionId, string Title, IReadOnlyList<UgcEpisodeRef> Episodes);

/// <summary>
/// 分区里的一个视频。合集里每个条目都是独立投稿, 各自有 bvid 与自己的分P。
/// </summary>
public sealed record UgcEpisodeRef(string Bvid, long Aid, string Title, int PageCount);
