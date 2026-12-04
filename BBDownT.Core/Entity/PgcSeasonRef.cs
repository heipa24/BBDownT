namespace BBDownT.Core.Entity;

/// <summary>
/// 系列菜单里的一季。MenuTitle 是界面显示名(season_title), 常被裁剪成
/// "黎明前奏 日配版" "TV(中配)" "总集篇1" 这类短名, 与单季接口的 title 不是同一套字符串。
/// </summary>
/// <param name="SeasonId">该季的 season_id, 也是 ss 链接里的号。</param>
/// <param name="MenuTitle">系列菜单显示名; 接口缺失时回退成 season_id 字符串。</param>
/// <param name="SeasonType">接口的 season_type, 缺失为 0。</param>
public sealed record PgcSeasonRef(long SeasonId, string MenuTitle, int SeasonType);
