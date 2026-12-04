using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Core.Entity;

public class VInfo
{
    /// <summary>
    /// 视频标题
    /// </summary>
    public required string Title { get; set; }

    /// <summary>
    /// 视频描述
    /// </summary>
    public required string Desc { get; set; }

    /// <summary>
    /// 视频封面
    /// </summary>
    public required string Pic { get; set; }

    /// <summary>
    /// 视频发布时间
    /// </summary>
    public required long PubTime { get; set; }
    public bool IsBangumi { get; set; }
    public bool IsCheese { get; set; }

    /// <summary>
    /// PGC 后台归属类型: 1 番剧 / 2 电影 / 3 纪录片 / 4 国创 / 5 电视剧 / 7 综艺 / 8 短剧。0 表示接口未提供。
    /// </summary>
    public int SeasonType { get; set; }

    /// <summary>
    /// 前端展示类型。通常等于 <see cref="SeasonType"/>, 但番剧库里的单片剧场版会被覆盖成 2(电影),
    /// 页面上的类型标签跟随此字段。0 表示接口未提供。
    /// </summary>
    public int ShowSeasonType { get; set; }

    /// <summary>
    /// 所属系列 id, 同一系列的各季/各语言版本共用一个值。0 表示无关联系列。
    /// </summary>
    public long SeriesId { get; set; }

    /// <summary>
    /// 所属系列名(series.series_title), 系列模式用它做顶层目录。null 表示接口没给。
    /// </summary>
    public string? SeriesTitle { get; set; }

    /// <summary>
    /// 同系列下的全部季(接口 seasons[])。只含菜单短名, 完整 title 需要按 season_id 另查。
    /// 非 PGC 或国际版接口可能为空。
    /// </summary>
    public IReadOnlyList<PgcSeasonRef> Seasons { get; set; } = [];

    /// <summary>
    /// UGC 合集 id(普通投稿的 ugc_season.id)。0 表示这个视频不属于任何合集。
    /// </summary>
    public long UgcSeasonId { get; set; }

    /// <summary>
    /// UGC 合集标题(ugc_season.title)。null 表示接口没给。
    /// </summary>
    public string? UgcSeasonTitle { get; set; }

    /// <summary>
    /// UGC 合集的分区列表。每个分区下是一串独立投稿; 为空表示不是合集或合集没有分区。
    /// </summary>
    public IReadOnlyList<UgcSectionRef> UgcSections { get; set; } = [];

    /// <summary>
    /// 本季的 season_id。不同季、不同语言版各有一个值, 用于判定两个同名目录是不是同一部作品。0 表示接口未提供。
    /// </summary>
    public long SeasonId { get; set; }

    /// <summary>
    /// 番剧是否完结
    /// </summary>
    public bool IsBangumiEnd { get; set; }

    /// <summary>
    /// 视频index 用于番剧或课程判断当前选择的是第几集
    /// </summary>
    public string? Index { get; set; }

    /// <summary>
    /// 视频分P信息
    /// </summary>
    public required List<Page> PagesInfo { get; set; }

    /// <summary>
    /// 是否为互动视频
    /// </summary>
    public bool IsSteinGate { get; set; }
}