using BBDownT.Core.Entity;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class PageDownloadPlanTests
{
    [Fact]
    public void FiltersInSourceOrderAndKeepsOriginalPageInstances()
    {
        var info = Info(3);
        var plan = PageDownloadPlan.Create(info, new(), ["3", "1", "1", "99"], "single", "multi");

        Assert.Equal(new[] { 1, 3 }, plan.Pages.Select(page => page.index));
        Assert.Same(info.PagesInfo[0], plan.Pages[0]);
        Assert.Same(info.PagesInfo[2], plan.Pages[1]);
        Assert.Equal(3, info.PagesInfo.Count);
        Assert.Equal("multi", plan.SavePathFormat);
    }

    [Theory]
    [InlineData(1, false, false, "single")]
    [InlineData(1, true, false, "multi")]
    [InlineData(1, true, true, "single")]
    [InlineData(3, false, false, "multi")]
    public void NamingUsesOriginalCountAndBangumiCompletion(int count, bool bangumi, bool completed, string expected)
    {
        var info = Info(count);
        info.IsBangumi = bangumi;
        info.IsBangumiEnd = completed;
        var plan = PageDownloadPlan.Create(info, new(), ["1"], "single", "multi");

        Assert.Single(plan.Pages);
        Assert.Equal(expected, plan.SavePathFormat);
    }

    [Theory]
    [InlineData(1, "custom-single")]
    [InlineData(2, "custom-multi")]
    public void RespectsSeparateCustomNamingPatterns(int count, string expected)
    {
        var option = new MyOption { FilePattern = "custom-single", MultiFilePattern = "custom-multi" };
        var plan = PageDownloadPlan.Create(Info(count), option, ["1"], "single", "multi");
        Assert.Equal(expected, plan.SavePathFormat);
    }

    [Fact]
    public void NullSelectionKeepsAllPagesAndEmptySelectionKeepsNone()
    {
        var info = Info(2);
        Assert.Same(info.PagesInfo, PageDownloadPlan.Create(info, new(), null, "s", "m").Pages);
        Assert.Empty(PageDownloadPlan.Create(info, new(), [], "s", "m").Pages);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(120)]
    public void DefaultMultiPageName_StaysTheSameWheneverEpisodeCountGrows(int pagesCount)
    {
        // 补零宽度取自 pagesCount 的位数, 于是番剧更新集数跨过 9->10 时同一集会拼出另一个文件名,
        // "已存在"检查失效而重下一遍。默认模板不补零, 这条不变式就是它的回归护栏。
        Assert.DoesNotContain("pageNumberWithZero", Program.MultiPageDefaultSavePath);

        var page = new Page(1, "10", "cid", "", "1 遗忘的过去", 1, "", 0);
        var path = Program.FormatSavePath(
            Program.MultiPageDefaultSavePath, "时光代理人 第三季", null, null, page, pagesCount, "WEB", 0);

        Assert.Equal("时光代理人 第三季/[P1]1 遗忘的过去.mp4", path);
    }

    private static VInfo Info(int count) => new()
    {
        Title = "Video", Desc = "", Pic = "", PubTime = 0,
        PagesInfo = Enumerable.Range(1, count)
            .Select(index => new Page(index, "10", index.ToString(), "", "Page", 1, "", 0)).ToList()
    };
}
