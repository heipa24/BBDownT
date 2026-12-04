namespace BBDownT.Tests;

public class UgcSeriesPlanTests
{
    [Theory]
    [InlineData(1, 1, "[P1]1 ")]
    [InlineData(17, 3, "[P17]3 ")]
    [InlineData(190, 12, "[P190]12 ")]
    public void FilePrefix_UsesGlobalAndLocalIndex(int global, int local, string expected) =>
        Assert.Equal(expected, UgcSeriesPlan.FilePrefix(global, local));

    [Fact]
    public void SinglePagePattern_PutsPrefixBeforeTitle()
    {
        Assert.Equal("[P17]1 <videoTitle>", UgcSeriesPlan.SinglePagePattern(17, 1));
        Assert.Equal("[P17]1 <videoTitle>_BV1xx", UgcSeriesPlan.SinglePagePattern(17, 1, "_BV1xx"));
    }

    [Fact]
    public void MultiPagePattern_AppendsPageSuffix()
    {
        Assert.Equal("[P17]1 <videoTitle>_P<pageNumber>_<pageTitle>", UgcSeriesPlan.MultiPagePattern(17, 1));
    }

    [Fact]
    public void DisplayName_CleansTitle()
    {
        Assert.Equal("[P17]1 函数的概念", UgcSeriesPlan.DisplayName(17, 1, "函数的概念"));
        Assert.Equal("[P17]1 函数的概念", UgcSeriesPlan.DisplayName(17, 1, "函数的概念."));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ALL")]
    public void SelectLocalIndexes_All(string? pages) =>
        Assert.Equal(new[] { 1, 2, 3, 4 }, UgcSeriesPlan.SelectLocalIndexes(pages, 4));

    [Fact]
    public void SelectLocalIndexes_Last() =>
        Assert.Equal(new[] { 4 }, UgcSeriesPlan.SelectLocalIndexes("LAST", 4));

    [Fact]
    public void SelectLocalIndexes_RangeAndItems_AreSortedAndDeduped() =>
        Assert.Equal(new[] { 1, 2, 3, 5 }, UgcSeriesPlan.SelectLocalIndexes("5,1-3,2", 5));

    [Fact]
    public void SelectLocalIndexes_OutOfRange_Throws()
    {
        var error = Assert.Throws<ArgumentException>(() => UgcSeriesPlan.SelectLocalIndexes("6", 5));
        Assert.Contains("超出该分区视频数(5)", error.Message);
    }

    [Fact]
    public void SectionDirectory_FallsBackToSectionId()
    {
        Assert.Equal("函数", UgcSeriesPlan.SectionDirectory("函数", 1807308));
        Assert.Equal("section_1807308", UgcSeriesPlan.SectionDirectory("", 1807308));
        Assert.Equal("section_1807308", UgcSeriesPlan.SectionDirectory("  ", 1807308));
    }
}
