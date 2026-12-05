using BBDownT.Core.Entity;
using static BBDownT.Core.Entity.Entity;

namespace BBDownT.Tests;

public class UpdateDownloadedTests : IDisposable
{
    private readonly string root;

    public UpdateDownloadedTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bbdown-ud-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static BbdowntMetadata Metadata(int pages = 2, string? selectPage = null, string? danmakuFormats = null, bool everyPageHasArtifact = false, string url = "https://www.bilibili.com/bangumi/play/ss1")
    {
        var list = Enumerable.Range(1, pages)
            .Select(page => new BbdowntPage(page, $"[P{page:D2}]x.mp4", everyPageHasArtifact))
            .ToList();
        return new BbdowntMetadata("/anime", url, selectPage, danmakuFormats, list);
    }

    private string CreateBangumiDir(string name, int pageCount, string extraFields = "")
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        var pages = string.Join(',', Enumerable.Range(1, pageCount)
            .Select(i => $$"""{ "page": {{i}}, "file": "[P{{i:D2}}]x.mp4" }"""));
        File.WriteAllText(Path.Combine(dir, "bbdownt.json"), $$"""
            {
              "sourceId": "ss1",
              "url": "https://www.bilibili.com/bangumi/play/ss1",
              "title": "{{name}}",
              {{extraFields}}
              "pages": [{{pages}}]
            }
            """);
        return dir;
    }

    [Fact]
    public void ResolveTargets_BangumiDirectory_TargetsItselfWithParentAsExecDir()
    {
        var dir = CreateBangumiDir("某番", 2);

        var targets = UpdateDownloaded.ResolveTargets(dir);

        Assert.Equal(Path.GetFullPath(root), targets.ExecDir);
        Assert.Equal(new[] { dir }, targets.MetadataDirs);
    }

    [Fact]
    public void ResolveTargets_LibraryDirectory_TargetsOnlyDirectSubdirectories()
    {
        CreateBangumiDir("番A", 2);
        var deep = Path.Combine(root, "番B", "子目录");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "bbdownt.json"), """{ "url": "BV1xx411c7mD", "pages": [] }""");

        var targets = UpdateDownloaded.ResolveTargets(root);

        Assert.Equal(Path.GetFullPath(root), targets.ExecDir);
        Assert.Equal(2, targets.MetadataDirs.Count);
        Assert.DoesNotContain(deep, targets.MetadataDirs);
    }

    [Fact]
    public void ResolveTargets_MissingDirectory_Throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => UpdateDownloaded.ResolveTargets(Path.Combine(root, "不存在")));
    }

    [Fact]
    public void ResolveTargets_DriveRoot_Throws()
    {
        Assert.Throws<ArgumentException>(() => UpdateDownloaded.ResolveTargets(Directory.GetDirectoryRoot(root)));
    }

    [Theory]
    [InlineData(2, null, null, true)]
    [InlineData(1, "ALL", null, true)]
    [InlineData(1, "all", null, true)]
    [InlineData(1, " ALL ", null, true)]
    [InlineData(1, null, "xml,ass", false)]
    [InlineData(1, null, null, false)]
    [InlineData(0, null, null, false)]
    [InlineData(1, "3-5", null, false)]
    public void IsEligibleDirectory_MatchesRecordedUsage_AndCanBeOverridden(int pages, string? selectPage, string? danmakuFormats, bool expected)
    {
        var metadata = Metadata(pages, selectPage, danmakuFormats);

        Assert.Equal(expected, UpdateDownloaded.IsEligibleDirectory(metadata, new MyOption()));
        Assert.True(UpdateDownloaded.IsEligibleDirectory(metadata, new MyOption { SelectPage = "ALL", SelectPageSpecified = true }));
    }

    [Theory]
    [InlineData(true, false, 1, true)]
    [InlineData(true, false, 0, false)]
    [InlineData(false, true, 1, true)]
    [InlineData(false, true, 0, false)]
    public void IsEligibleDirectory_ExclusiveUpdateModes_NeedOnlyRecordedPages(bool danmakuOnly, bool metadataOnly, int pages, bool expected)
    {
        var parent = new MyOption { DanmakuOnly = danmakuOnly, MetadataOnly = metadataOnly };

        Assert.Equal(expected, UpdateDownloaded.IsEligibleDirectory(Metadata(pages), parent));
        // 当初只下了 -p 3 的目录对刷新模式同样是有效目标
        Assert.Equal(expected, UpdateDownloaded.IsEligibleDirectory(Metadata(pages, "3"), parent));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void IsEligibleDirectory_JsonOnly_TakesAnyDirectoryWithMetadata(int pages)
    {
        Assert.True(UpdateDownloaded.IsEligibleDirectory(Metadata(pages), new MyOption { JsonOnly = true }));
    }

    [Theory]
    [InlineData(1, null, false, true)]
    [InlineData(1, "ALL", true, true)]
    [InlineData(1, "3", false, false)]
    [InlineData(0, null, false, false)]
    public void IsEligibleDirectory_ExplicitDanmakuRelaxesFullCollectionEvidence(int pages, string? selectPage, bool plainExpected, bool danmakuExpected)
    {
        var metadata = Metadata(pages, selectPage);

        Assert.Equal(plainExpected, UpdateDownloaded.IsEligibleDirectory(metadata, new MyOption()));
        Assert.Equal(danmakuExpected, UpdateDownloaded.IsEligibleDirectory(metadata, new MyOption { DownloadDanmaku = true }));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void IsEligibleDirectory_ForcedAllDoesNotManufactureRefreshScope(bool danmakuOnly, bool metadataOnly)
    {
        var parent = new MyOption
        {
            DanmakuOnly = danmakuOnly,
            MetadataOnly = metadataOnly,
            SelectPage = "ALL",
            SelectPageSpecified = true
        };

        Assert.False(UpdateDownloaded.IsEligibleDirectory(Metadata(0), parent));
    }

    [Theory]
    [InlineData(false, null, null, false, false)]
    [InlineData(false, null, null, true, true)]
    [InlineData(false, null, "xml", false, true)]
    [InlineData(false, "3-5", null, false, false)]
    [InlineData(true, "3-5", null, false, true)]
    public void ShouldRefreshDanmaku_PrefersMarkerThenLegacyArtifacts(bool explicitDd, string? selectPage, string? danmakuFormats, bool everyPageHasArtifact, bool expected)
    {
        var metadata = Metadata(2, selectPage, danmakuFormats, everyPageHasArtifact);

        Assert.Equal(expected, UpdateDownloaded.ShouldRefreshDanmaku(metadata, explicitDd));
    }

    [Fact]
    public void Scan_SkipsDirectoryWithoutMetadata()
    {
        CreateBangumiDir("番A", 2);
        Directory.CreateDirectory(Path.Combine(root, "无元数据"));

        var found = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root), new MyOption());

        Assert.Single(found);
        Assert.Equal("番A", Path.GetFileName(found[0].Dir));
    }

    [Fact]
    public void Scan_ReportsADirectoryWhoseMetadataFileCannotBeRead()
    {
        var broken = Path.Combine(root, "坏记录");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "bbdownt.json"), """{ "title": "没有来源字段" }""");
        var output = new StringWriter();
        var original = Console.Out;

        try
        {
            Console.SetOut(output);
            Assert.Empty(UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root), new MyOption { MetadataExport = true }));
        }
        finally
        {
            Console.SetOut(original);
        }

        // 整目录一个产物都不产生却什么都不说, 就只会被当成"莫名其妙被落下"
        Assert.Contains("读不出来源", output.ToString());
        Assert.Contains("坏记录", output.ToString());
    }

    [Fact]
    public void Scan_SinglePageDirectoryIsIgnoredUnlessSelectPageAllIsForced()
    {
        CreateBangumiDir("单P", 1);

        Assert.Empty(UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root), new MyOption()));
        Assert.Single(UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root),
            new MyOption { SelectPage = "ALL", SelectPageSpecified = true }));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Scan_SinglePageDirectoryIsTakenByExclusiveUpdateModes(bool danmakuOnly, bool metadataOnly, bool jsonOnly)
    {
        CreateBangumiDir("单P", 1);

        var found = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root),
            new MyOption { DanmakuOnly = danmakuOnly, MetadataOnly = metadataOnly, JsonOnly = jsonOnly });

        Assert.Single(found);
    }

    [Fact]
    public void Scan_ExplicitDanmakuTakesSinglePageDir_ButNotOneRecordedWithNarrowSelection()
    {
        CreateBangumiDir("单P", 1);
        CreateBangumiDir("只下过P3", 1, """  "selectPage": "3", """);

        var found = UpdateDownloaded.Scan(UpdateDownloaded.ResolveTargets(root), new MyOption { DownloadDanmaku = true });

        Assert.Equal("单P", Path.GetFileName(Assert.Single(found).Dir));
    }

    [Fact]
    public void BuildChild_UsesExecDirAndRecordedUrl()
    {
        var metadata = Metadata(2, "ALL");

        var child = UpdateDownloaded.BuildChild(new MyOption(), metadata, root);

        Assert.Equal(root, child.WorkDir);
        Assert.Equal("https://www.bilibili.com/bangumi/play/ss1", child.Url);
        Assert.False(child.DownloadAll);
    }

    [Fact]
    public void BuildChild_ReplaysSelectPageAll_ForMarkedAndLegacyMultiPageDirs()
    {
        var marked = UpdateDownloaded.BuildChild(new MyOption(), Metadata(1, "ALL"), root);
        var legacy = UpdateDownloaded.BuildChild(new MyOption(), Metadata(3), root);

        Assert.Equal("ALL", marked.SelectPage);
        Assert.True(marked.SelectPageSpecified);
        Assert.Equal("ALL", legacy.SelectPage);
    }

    [Fact]
    public void BuildChild_MdSourceWithoutExplicitRecord_DelegatesToMdDefault()
    {
        var child = UpdateDownloaded.BuildChild(
            new MyOption(), Metadata(5, url: "https://www.bilibili.com/bangumi/media/md28230042"), root);

        Assert.Equal("", child.SelectPage);
        Assert.False(child.SelectPageSpecified);
    }

    [Fact]
    public void BuildChild_MdSourceWithExplicitAllRecord_ReplaysAll()
    {
        var child = UpdateDownloaded.BuildChild(
            new MyOption(), Metadata(6, "ALL", url: "https://www.bilibili.com/bangumi/media/md28230042"), root);

        Assert.Equal("ALL", child.SelectPage);
        Assert.True(child.SelectPageSpecified);
    }

    [Fact]
    public void BuildChild_KeepsExplicitSelectPage()
    {
        var parent = new MyOption { SelectPage = "LAST", SelectPageSpecified = true };

        var child = UpdateDownloaded.BuildChild(parent, Metadata(4, "ALL"), root);

        Assert.Equal("LAST", child.SelectPage);
    }

    [Fact]
    public void BuildChild_TurnsDanmakuOnForMarkedDir_AndOffForPlainDir()
    {
        var marked = UpdateDownloaded.BuildChild(new MyOption(), Metadata(2, "ALL", "xml,ass"), root);
        var plain = UpdateDownloaded.BuildChild(new MyOption(), Metadata(2, "ALL"), root);
        var forced = UpdateDownloaded.BuildChild(new MyOption { DownloadDanmaku = true }, Metadata(2, "ALL"), root);

        Assert.True(marked.DownloadDanmaku);
        Assert.False(plain.DownloadDanmaku);
        Assert.True(forced.DownloadDanmaku);
    }

    [Fact]
    public void BuildChild_DanmakuOnlyTurnsDanmakuOn_EvenForDirThatNeverRecordedIt()
    {
        var unrecorded = UpdateDownloaded.BuildChild(new MyOption { DanmakuOnly = true }, Metadata(1), root);
        var plain = UpdateDownloaded.BuildChild(new MyOption(), Metadata(1), root);

        Assert.True(unrecorded.DownloadDanmaku);
        Assert.False(plain.DownloadDanmaku);
    }

    [Fact]
    public void BuildChild_MarksEveryChildForDanmakuRefresh()
    {
        var danmakuOnly = UpdateDownloaded.BuildChild(new MyOption { DanmakuOnly = true }, Metadata(1), root);
        var plain = UpdateDownloaded.BuildChild(new MyOption(), Metadata(2, "ALL"), root);
        var forced = UpdateDownloaded.BuildChild(new MyOption { DownloadDanmaku = true }, Metadata(2, "ALL"), root);

        // 与 DownloadDanmaku 是否开启无关: 只要走 ud, 弹幕文件就必须重新下载覆盖
        Assert.True(danmakuOnly.RefreshExistingDanmaku);
        Assert.True(plain.RefreshExistingDanmaku);
        Assert.True(forced.RefreshExistingDanmaku);
    }

    [Fact]
    public void ForBatchVideo_NeverCarriesTheDanmakuRefreshMarker()
    {
        // 批量投稿下载与根命令都不在 ud 下: 标记必须留假, 否则它们永远不会跳过已存在的弹幕
        Assert.False(new MyOption().ForBatchVideo("https://www.bilibili.com/video/av1", root).RefreshExistingDanmaku);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BuildChild_RestrictsToRecordedPagesOnlyInExclusiveUpdateModes(bool danmakuOnly, bool metadataOnly)
    {
        var parent = new MyOption { DanmakuOnly = danmakuOnly, MetadataOnly = metadataOnly };

        var child = UpdateDownloaded.BuildChild(parent, Metadata(3, "ALL"), root);

        Assert.Equal(new[] { 1, 2, 3 }, child.UpdateRecordedPages);
    }

    [Fact]
    public void BuildChild_WithoutExclusiveMode_LeavesRecordedPagesUnset()
    {
        var child = UpdateDownloaded.BuildChild(new MyOption(), Metadata(3, "ALL"), root);

        Assert.Null(child.UpdateRecordedPages);
    }

    [Theory]
    [InlineData(nameof(MyOption.SubOnly))]
    [InlineData(nameof(MyOption.CoverOnly))]
    [InlineData(nameof(MyOption.VideoOnly))]
    [InlineData(nameof(MyOption.AudioOnly))]
    [InlineData(nameof(MyOption.DownloadAll))]
    [InlineData(nameof(MyOption.Interactive))]
    public void Validate_RejectsConflictingOptions(string property)
    {
        var option = new MyOption();
        typeof(MyOption).GetProperty(property)!.SetValue(option, true);

        Assert.NotNull(UpdateDownloaded.Validate(option));
    }

    [Fact]
    public void Validate_RejectsBothExclusiveUpdateModesAtOnce()
    {
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { DanmakuOnly = true, MetadataOnly = true }));
    }

    [Fact]
    public void Validate_RejectsSelectSeriesInsteadOfIgnoringIt()
    {
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { SelectSeries = "ALL", SelectSeriesSpecified = true }));
        Assert.Null(UpdateDownloaded.Validate(new MyOption { SelectSeries = "ALL" }));
    }

    [Fact]
    public void Validate_AllowsDryRunAndPlainUpdate()
    {
        Assert.Null(UpdateDownloaded.Validate(new MyOption()));
        Assert.Null(UpdateDownloaded.Validate(new MyOption { OnlyShowInfo = true }));
        Assert.Null(UpdateDownloaded.Validate(new MyOption { DanmakuOnly = true }));
        Assert.Null(UpdateDownloaded.Validate(new MyOption { MetadataOnly = true }));
        Assert.Null(UpdateDownloaded.Validate(new MyOption { JsonOnly = true }));
    }

    [Fact]
    public void Validate_RejectsJsonOnlyWithArtifactRefreshModes()
    {
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { JsonOnly = true, DanmakuOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { JsonOnly = true, MetadataOnly = true }));
    }

    [Fact]
    public void BuildChild_JsonOnly_TargetsTheMetadataDirectory_AndKeepsAllPages()
    {
        var child = UpdateDownloaded.BuildChild(new MyOption { JsonOnly = true }, Metadata(3, "ALL"), root);

        Assert.True(child.JsonOnly);
        Assert.Equal("/anime", child.BbdowntJsonDir);
        Assert.Null(child.UpdateRecordedPages);
    }

    [Fact]
    public void BuildChild_Export_PassesRecordedPages_FileMap_AndMetadataDirectory()
    {
        var child = UpdateDownloaded.BuildChild(new MyOption { MetadataExport = true }, Metadata(3, "ALL"), root);

        Assert.NotNull(child.UpdateRecordedPages);
        Assert.Equal(new[] { 1, 2, 3 }, child.UpdateRecordedPages);
        Assert.Equal("/anime", child.BbdowntJsonDir);
        Assert.Equal("[P02]x.mp4", child.UpdateRecordedFiles![2]);
    }

    [Fact]
    public void BuildChild_WithoutExport_LeavesTheFileMapUnset()
    {
        var child = UpdateDownloaded.BuildChild(new MyOption { MetadataOnly = true }, Metadata(2, "ALL"), root);

        Assert.Null(child.UpdateRecordedFiles);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, false, true)]
    public void IsArtifactOnlyUpdate_ExportIsIncluded(bool danmakuOnly, bool metadataOnly,
        bool metadataExport, bool expected)
    {
        var option = new MyOption
        {
            DanmakuOnly = danmakuOnly,
            MetadataOnly = metadataOnly,
            MetadataExport = metadataExport
        };

        Assert.Equal(expected, UpdateDownloaded.IsArtifactOnlyUpdate(option));
    }

    [Fact]
    public void IsArtifactOnlyUpdate_ApplyModeIsNotAnArtifactRefresh() =>
        Assert.False(UpdateDownloaded.IsArtifactOnlyUpdate(new MyOption { MetadataApply = true }));

    [Fact]
    public void IsArtifactOnlyUpdate_LocalExportIsNotAnArtifactRefresh() =>
        // 与 --apply-metadata 一样: 它按目录树扫描, 不该被"有没有记过分P"这道门筛掉
        Assert.False(UpdateDownloaded.IsArtifactOnlyUpdate(new MyOption { MetadataExportLocal = true }));

    [Fact]
    public void Validate_RejectsSidecarModeCombinations()
    {
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataExport = true, MetadataApply = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataExport = true, MetadataOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataApply = true, MetadataOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataExport = true, JsonOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataApply = true, JsonOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataApply = true, SkipMux = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataExport = true, SubOnly = true }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { ConcurrentMux = 0 }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { ConcurrentMux = 20 }));
        // 本地导出是同一个流程的另一种"导出", 与另两个开关同样互斥
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption
        {
            MetadataExportLocal = true,
            MetadataApply = true
        }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption
        {
            MetadataExportLocal = true,
            MetadataExport = true
        }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption
        {
            MetadataExportLocal = true,
            MetadataOnly = true
        }));
        Assert.NotNull(UpdateDownloaded.Validate(new MyOption { MetadataExportLocal = true, JsonOnly = true }));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Validate_AllowsEachSidecarStepOnItsOwn(bool export, bool apply) =>
        Assert.Null(UpdateDownloaded.Validate(new MyOption { MetadataExport = export, MetadataApply = apply }));

    [Fact]
    public void Validate_AllowsLocalExportOnItsOwn() =>
        Assert.Null(UpdateDownloaded.Validate(new MyOption { MetadataExportLocal = true }));

    [Fact]
    public async Task RunAsync_LocalExport_DispatchesToTreeScan_AndNeverRunsTheDownloadPath()
    {
        var runs = 0;
        var failure = await Record.ExceptionAsync(() => UpdateDownloaded.RunAsync(
            new MyOption { MetadataExportLocal = true }, root,
            _ => { runs++; return Task.CompletedTask; }));

        // 扫描根目录里没有 mp4 就直接收工: 既不重放每个目录的下载, 也不要求 bbdownt.json
        Assert.Null(failure);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task RunAsync_Apply_DispatchesToSidecarScan_AndNeverRunsTheDownloadPath()
    {
        var runs = 0;
        var failure = await Record.ExceptionAsync(() => UpdateDownloaded.RunAsync(
            new MyOption { MetadataApply = true }, root,
            _ => { runs++; return Task.CompletedTask; }));

        Assert.Null(failure);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task RunAsync_Apply_IgnoresDelayPerVideo()
    {
        var waits = new List<int>();
        CreateBangumiDir("番A", 2);

        await UpdateDownloaded.RunAsync(new MyOption { MetadataApply = true, DelayPerVideo = 7 }, root,
            _ => Task.CompletedTask,
            milliseconds => { waits.Add(milliseconds); return Task.CompletedTask; });

        Assert.Empty(waits);
    }

    [Fact]
    public async Task RunAsync_Export_RunsSinglePageDirectory_AndCarriesTheFileMap()
    {
        CreateBangumiDir("单P", 1);
        var runs = new List<MyOption>();

        await UpdateDownloaded.RunAsync(new MyOption { MetadataExport = true }, root,
            option => { runs.Add(option); return Task.CompletedTask; },
            _ => Task.CompletedTask);

        var child = Assert.Single(runs);
        Assert.True(child.MetadataExport);
        Assert.Equal(new[] { 1 }, child.UpdateRecordedPages);
        Assert.Equal("[P01]x.mp4", child.UpdateRecordedFiles![1]);
    }

    [Fact]
    public async Task RunAsync_RunsEveryEligibleDirectory_AndAggregatesFailures()
    {
        CreateBangumiDir("番A", 2);
        CreateBangumiDir("番B", 3);
        var runs = new List<MyOption>();
        var failures = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateDownloaded.RunAsync(
            new MyOption(),
            root,
            option =>
            {
                runs.Add(option);
                // 抛异常走的是"下载失败"分支，先记录再抛，保证两个目录都被尝试过
                return ++failures == 1 ? Task.FromException(new Exception("接口失败")) : Task.CompletedTask;
            },
            milliseconds => Task.CompletedTask));

        Assert.Equal(2, runs.Count);
        Assert.All(runs, option => Assert.Equal("ALL", option.SelectPage));
    }

    [Fact]
    public async Task RunAsync_UsesDelayPerVideoBetweenDirectories()
    {
        CreateBangumiDir("番A", 2);
        CreateBangumiDir("番B", 2);
        var waits = new List<int>();

        await UpdateDownloaded.RunAsync(
            new MyOption { DelayPerVideo = 7 },
            root,
            _ => Task.CompletedTask,
            milliseconds => { waits.Add(milliseconds); return Task.CompletedTask; });

        Assert.Equal(new[] { 7000 }, waits);
    }

    [Fact]
    public async Task RunAsync_RejectsConflictingOptionBeforeTouchingTheFileSystem()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => UpdateDownloaded.RunAsync(
            new MyOption { SubOnly = true }, "/不存在的目录", _ => Task.CompletedTask));
    }

    [Fact]
    public async Task RunAsync_NoEligibleDirectory_RunsNothing()
    {
        CreateBangumiDir("单P", 1);
        var runs = 0;

        await UpdateDownloaded.RunAsync(new MyOption(), root, _ => { runs++; return Task.CompletedTask; });

        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task RunAsync_MetadataOnly_RunsSinglePageDirectory_AndKeepsItInScope()
    {
        CreateBangumiDir("单P", 1);
        var runs = new List<MyOption>();

        await UpdateDownloaded.RunAsync(new MyOption { MetadataOnly = true }, root,
            option => { runs.Add(option); return Task.CompletedTask; });

        var child = Assert.Single(runs);
        Assert.True(child.MetadataOnly);
        Assert.Equal(new[] { 1 }, child.UpdateRecordedPages);
    }

    [Fact]
    public void RetainRecordedPages_DropsPagesTheApiNoLongerReports()
    {
        var info = new VInfo
        {
            Title = "t",
            Desc = "",
            Pic = "",
            PubTime = 0,
            PagesInfo = new List<Page> { new(1, "1", "1", "", "p1", 0, "", 0), new(2, "1", "2", "", "p2", 0, "", 0) }
        };

        var selected = Program.RetainRecordedPages(info, new[] { 1, 2, 7 });

        Assert.Equal(new[] { "1", "2" }, selected);
    }
}
