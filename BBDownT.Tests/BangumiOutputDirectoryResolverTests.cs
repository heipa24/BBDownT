using BBDownT.Core.Entity;

namespace BBDownT.Tests;

public class BangumiOutputDirectoryResolverTests : IDisposable
{
    private const string Base = @"C:\bbdownt-fake";
    private const string Title = "罗小黑战记";
    private static readonly string Subject = Path.Combine(Base, Title);

    public BangumiOutputDirectoryResolverTests() => BangumiOutputDirectoryResolver.ClearCache();

    public void Dispose() => BangumiOutputDirectoryResolver.ClearCache();

    [Fact]
    public void LeavesThePathAloneWhenTheDirectoryDoesNotExist()
    {
        var probe = new FakeProbe();
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void RenamesTheMovieDirectoryBeforeWritingAnAnimationIntoTheOriginalName()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 7200);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Equal((Subject, Subject + "1"), Assert.Single(probe.Moves));
    }

    [Fact]
    public void MovesTheMovieIntoASuffixedDirectoryWhenTheOriginalNameHoldsAnAnimation()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(Path.Combine(Subject + "1", "[P1]罗小黑战记.mp4"), result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void ReusesTheSuffixedDirectoryWhenItAlreadyHoldsTheSameKind()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        AddFiles(probe, Subject + "1", 7200);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(Path.Combine(Subject + "1", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void FallsBackToTheOriginalNameWhenTheSuffixedDirectoryIsTakenByAnotherKind()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        AddFiles(probe, Subject + "1", 1440);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void LeavesTheDirectoryAloneWhenTheKindsMatch()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void LeavesTheDirectoryAloneWhenNothingCanProveWhatItHolds()
    {
        var probe = new FakeProbe();
        probe.Dirs.Add(Subject);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void ReadsTheTypeFromBbdowntMetadataBeforeLookingAtFiles()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss28198"}""");
        // 两个文件会被文件特征判成"非电影", 元数据必须优先
        var probe = new FakeProbe();
        AddRealFiles(files, probe, subject, "a.mp4", "b.mp4");
        var deps = Deps(probe, id => id == "ss28198" ? new PgcWork(2, 28198) : null);

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4), Title, deps);

        Assert.Equal(Path.Combine(subject, "[P1]罗小黑战记.mp4"), result);
        Assert.Equal((subject, subject + "1"), Assert.Single(probe.Moves));
    }

    [Fact]
    public void UsesEpisodeIdsFromMetadataForEpisodeUrls()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ep123456"}""");

        var probe = new FakeProbe();
        AddRealFiles(files, probe, subject, "only.mp4");
        var requested = new List<string>();
        var deps = Deps(probe, id => { requested.Add(id); return new PgcWork(2, 28198); });

        BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4), Title, deps);

        Assert.Equal("ep123456", Assert.Single(requested));
    }

    [Fact]
    public void TreatsASingleHourLongFileAsAMovie()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 90 * 60);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Single(probe.Moves);
    }

    [Theory]
    [InlineData(59 * 60)]
    [InlineData(24 * 60)]
    public void TreatsAShorterSingleFileAsANonMovie(int seconds)
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, seconds);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(Path.Combine(Subject + "1", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void IgnoresCustomTemplatesWhoseDirectoryIsNotTheTitle()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Path.Combine(Base, "custom"), 7200);
        var savePath = Path.Combine(Base, "custom", "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void IgnoresNonBangumiVideos()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 7200);
        var info = NewInfo(Title, 2, isBangumi: false);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, info, Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void RepositionPredictsTheMovieDirectoryWithoutRenamingAnything()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Reposition(savePath, Bangumi(2), Title, Deps(probe));

        Assert.Equal(Path.Combine(Subject + "1", "[P1]罗小黑战记.mp4"), result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void RepositionPredictsTheOriginalNameForAnAnimationWithoutRenamingAnything()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 7200);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Reposition(savePath, Bangumi(4), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void RefreshesTheCachedKindAfterRenaming()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 7200);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4), Title, Deps(probe));
        // 改名前把"电影"判定缓存了下来; 目录里现在应该是刚写进来的动画, 不能被再次改名
        AddFiles(probe, Subject, 1440);
        var again = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4), Title, Deps(probe));

        Assert.Equal(savePath, again);
        Assert.Single(probe.Moves);
    }

    [Fact]
    public void FallsBackToFileHeuristicsWhenMetadataHasNoSeasonId()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/video/BV1xx411c7mD"}""");

        var probe = new FakeProbe();
        AddRealFiles(files, probe, subject, "only.mp4");
        probe.Durations[Path.Combine(subject, "only.mp4")] = 1440;
        var deps = Deps(probe, _ => throw new InvalidOperationException("非 PGC 链接不该反查"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(2), Title, deps);

        Assert.Equal(Path.Combine(subject + "1", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void SplitsTwoDifferentNonMoviesIntoTheOrdinalDirectory()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss28198"}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => new PgcWork(4, 28198));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void KeepsWritingWhenBothSidesAreTheSameNonMovieSeason()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss1733"}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => new PgcWork(4, 1733));
        var savePath = Path.Combine(subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4, 1733), Title, deps);

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void KeepsWritingWhenTheExistingSeasonIsUnknown()
    {
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 1440);
        probe.Files[Subject].Add(Path.Combine(Subject, "episode2.mp4"));
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4, 1733), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void KeepsWritingWhenTheCurrentSeasonIsUnknown()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss28198"}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => new PgcWork(4, 28198));
        var savePath = Path.Combine(subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4, 0), Title, deps);

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void ReusesTheOrdinalDirectoryWhenItHoldsTheSameWork()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss28198","seasonId":28198,"showSeasonType":4}""");
        var ordinal = files.CreateDirectory(Title + "(1)");
        files.Write(Path.Combine(Title + "(1)", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss1733","seasonId":1733,"showSeasonType":4}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(ordinal);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(Path.Combine(ordinal, "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void EscalatesToTheNextOrdinalWhenTheFirstHoldsAnotherWork()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss28198","seasonId":28198,"showSeasonType":4}""");
        var first = files.CreateDirectory(Title + "(1)");
        files.Write(Path.Combine(Title + "(1)", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss9999","seasonId":9999,"showSeasonType":4}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(first);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(Path.Combine(subject + "(2)", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void SkipsTheNumberedDirectoryWhenItHoldsAnotherNonMovieSeason()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "movie.mp4"), "x");
        var numbered = files.CreateDirectory(Title + "1");
        files.Write(Path.Combine(Title + "1", "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss9999"}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(numbered);
        probe.Files[subject] = [Path.Combine(subject, "movie.mp4")];
        probe.Durations[Path.Combine(subject, "movie.mp4")] = 7200;
        var deps = Deps(probe, id => id == "ss9999" ? new PgcWork(4, 9999) : null);

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void SplitsTwoDifferentMoviesIntoTheOrdinalDirectory()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(2, 46289), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void KeepsWritingWhenBothSidesAreTheSameMovie()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));
        var savePath = Path.Combine(subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2, 46258), Title, deps);

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void KeepsWritingWhenTheExistingMovieSeasonIsUnknown()
    {
        // 只有文件特征、拿不到 season_id 时不动目录, 免得把同一部电影拆成两个
        var probe = new FakeProbe();
        AddFiles(probe, Subject, 7200);
        var savePath = Path.Combine(Subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(2, 46289), Title, Deps(probe));

        Assert.Equal(savePath, result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void SkipsTheNumberedDirectoryWhenItHoldsAnotherMovie()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss1733","seasonId":1733,"showSeasonType":4}""");
        var numbered = files.CreateDirectory(Title + "1");
        files.Write(Path.Combine(Title + "1", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(numbered);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(2, 46289), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), result);
        Assert.Empty(probe.Moves);
    }

    [Fact]
    public void ReusesTheNumberedDirectoryWhenItHoldsTheSameMovie()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss1733","seasonId":1733,"showSeasonType":4}""");
        var numbered = files.CreateDirectory(Title + "1");
        files.Write(Path.Combine(Title + "1", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(numbered);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(2, 46258), Title, deps);

        Assert.Equal(Path.Combine(numbered, "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void RetiresTheMovieIntoTheOrdinalDirectoryWhenTheNumberedOneHoldsAnotherMovie()
    {
        // 同名电影先按 原名 / 原名1 分开后, 再来同名非电影: 原名下这部退到 原名(1)
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var numbered = files.CreateDirectory(Title + "1");
        files.Write(Path.Combine(Title + "1", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46289","seasonId":46289,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(numbered);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));
        var savePath = Path.Combine(subject, "[P1]罗小黑战记.mp4");

        var result = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4, 1733), Title, deps);

        Assert.Equal(savePath, result);
        Assert.Equal((subject, subject + "(1)"), Assert.Single(probe.Moves));
    }

    [Fact]
    public void RepositionPredictsTheMovieSuffixWithoutRenamingAnything()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var predicted = BangumiOutputDirectoryResolver.Reposition(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(2, 46289), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), predicted);
        Assert.Empty(probe.Moves);
        Assert.Contains(subject, probe.Dirs);
    }

    [Fact]
    public void RepositionPredictsTheOriginalNameWhenAnotherMovieIsRetired()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46258","seasonId":46258,"showSeasonType":2}""");
        var numbered = files.CreateDirectory(Title + "1");
        files.Write(Path.Combine(Title + "1", "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss46289","seasonId":46289,"showSeasonType":2}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        probe.Dirs.Add(numbered);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));
        var savePath = Path.Combine(subject, "[P1]罗小黑战记.mp4");

        var predicted = BangumiOutputDirectoryResolver.Reposition(savePath, Bangumi(4, 1733), Title, deps);
        var moved = BangumiOutputDirectoryResolver.Apply(savePath, Bangumi(4, 1733), Title, deps);

        Assert.Equal(savePath, predicted);
        Assert.Equal(predicted, moved);
    }

    [Fact]
    public void UsesStoredSeasonIdentityWithoutCallingTheApi()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss28198","seasonId":28198,"showSeasonType":4}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var deps = Deps(probe, _ => throw new InvalidOperationException("bbdownt.json 已带季节身份, 不该再查接口"));

        var result = BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(Path.Combine(subject + "(1)", "[P1]罗小黑战记.mp4"), result);
    }

    [Fact]
    public void FallsBackToTheApiWhenOnlySeasonTypeIsStored()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"),
            """{"url":"https://www.bilibili.com/bangumi/play/ss28198","showSeasonType":4}""");
        var probe = new FakeProbe();
        probe.Dirs.Add(subject);
        var calls = 0;
        var deps = Deps(probe, _ => { calls++; return new PgcWork(4, 28198); });

        BangumiOutputDirectoryResolver.Apply(
            Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4, 1733), Title, deps);

        Assert.Equal(1, calls);
    }

    [Fact]
    public void RenamesARealDirectoryThroughTheRealProbe()
    {
        using var files = new MediaTestDirectory();
        var subject = files.CreateDirectory(Title);
        files.Write(Path.Combine(Title, "bbdownt.json"), """{"url":"https://www.bilibili.com/bangumi/play/ss28198"}""");
        var alternate = subject + "1";
        try
        {
            var deps = new ResolverDependencies(RealDirectoryProbe.Instance, _ => new PgcWork(2, 28198));

            var result = BangumiOutputDirectoryResolver.Apply(
                Path.Combine(subject, "[P1]罗小黑战记.mp4"), Bangumi(4), Title, deps);

            Assert.False(Directory.Exists(subject));
            Assert.True(Directory.Exists(alternate));
            Assert.True(File.Exists(Path.Combine(alternate, "bbdownt.json")));
            Assert.Equal(Path.Combine(subject, "[P1]罗小黑战记.mp4"), result);
        }
        finally
        {
            if (Directory.Exists(alternate)) Directory.Delete(alternate, recursive: true);
        }
    }

    [Fact]
    public void RealProbeCountsOnlyFinishedVideoFiles()
    {
        using var files = new MediaTestDirectory();
        var dir = files.CreateDirectory("probe");
        files.Write("probe/a.mp4", "x");
        files.Write("probe/b.mp4.vclip", "x");
        files.Write("probe/c.xml", "x");
        files.Write("probe/d.tmp", "x");

        var names = RealDirectoryProbe.Instance.EnumerateVideoFiles(dir).Select(Path.GetFileName);

        Assert.Equal(["a.mp4"], names);
    }

    private static VInfo Bangumi(int showSeasonType, long seasonId = 0) => NewInfo(Title, showSeasonType, seasonId);

    private static VInfo NewInfo(string title, int showSeasonType, long seasonId = 0, bool isBangumi = true) => new()
    {
        Title = title,
        Desc = "",
        Pic = "",
        PubTime = 0,
        PagesInfo = [],
        IsBangumi = isBangumi,
        ShowSeasonType = showSeasonType,
        SeasonId = seasonId
    };

    private static ResolverDependencies Deps(FakeProbe probe, Func<string, PgcWork?>? fetch = null) =>
        new(probe, fetch ?? (_ => null));

    private static void AddFiles(FakeProbe probe, string dir, double seconds)
    {
        probe.Dirs.Add(dir);
        var file = Path.Combine(dir, "episode.mp4");
        probe.Files[dir] = [file];
        probe.Durations[file] = seconds;
    }

    private static void AddRealFiles(MediaTestDirectory files, FakeProbe probe, string dir, params string[] names)
    {
        var paths = new List<string>();
        foreach (var name in names) paths.Add(files.Write(Path.Combine(Path.GetFileName(dir), name), "fake media"));
        probe.Dirs.Add(dir);
        probe.Files[dir] = paths;
    }

    private sealed class FakeProbe : IDirectoryProbe
    {
        internal HashSet<string> Dirs { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> Files { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, double?> Durations { get; } = new(StringComparer.Ordinal);
        internal List<(string Source, string Destination)> Moves { get; } = [];

        public bool DirectoryExists(string path) => Dirs.Contains(path);

        public IReadOnlyList<string> EnumerateVideoFiles(string dir) =>
            Files.TryGetValue(dir, out var list) ? list : [];

        public double? ProbeDurationSeconds(string file) =>
            Durations.TryGetValue(file, out var seconds) ? seconds : null;

        public void MoveDirectory(string source, string destination)
        {
            Moves.Add((source, destination));
            Dirs.Remove(source);
            Dirs.Add(destination);
        }
    }
}

