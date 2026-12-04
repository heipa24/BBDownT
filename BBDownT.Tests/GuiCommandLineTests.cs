using System;
using System.Collections.Generic;
using System.CommandLine;
using BBDownT.Gui;

namespace BBDownT.Tests;

public class GuiCommandLineTests
{
    [Fact]
    public void Build_OmitsBooleansThatAlreadyMatchTheirDefault()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "BV1xx411c7mD",
            Options = new Dictionary<string, string?>
            {
                ["multi-thread"] = "true",   // 默认就是 true, 写进命令行只是噪音
                ["hide-streams"] = "true"
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.NotNull(built);
        Assert.Equal(["BV1xx411c7mD", "--hide-streams"], built.Argv);
    }

    [Fact]
    public void Build_WritesFalseForBooleansThatDifferFromTheirDefault()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "fixture",
            Options = new Dictionary<string, string?> { ["multi-thread"] = "false" }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.Equal(["fixture", "--multi-thread=false"], built!.Argv);
    }

    [Fact]
    public void Build_UsesShortAliasForSelectPage()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "BV1xx411c7mD",
            Options = new Dictionary<string, string?> { ["select-page"] = "ALL" }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.NotNull(built);
        Assert.Equal(["BV1xx411c7mD", "-p", "ALL"], built.Argv);
        Assert.Equal("BBDownT BV1xx411c7mD -p ALL", built.Echo);
    }

    [Fact]
    public void Build_RejectsSelectSeriesWithSelectPage()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "BV1xx411c7mD",
            Options = new Dictionary<string, string?>
            {
                ["select-series"] = "季名=1-3",
                ["select-page"] = "ALL"
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(built);
        Assert.Contains("-S/--select-series 与 -p/--select-page 不能同时使用", error);
    }

    [Fact]
    public void Build_AllowsTracksWithSelectSeries()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "fixture",
            Options = new Dictionary<string, string?> { ["select-series"] = "ALL" },
            Tracks = new GuiTrackSelection
            {
                Video = new Dictionary<string, int> { ["1"] = 3 }
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.Equal(["fixture", "-S", "ALL", "--select-video", "1:3"], built!.Argv);
        Assert.Equal("BBDownT fixture -S ALL --select-video 1:3", built.Echo);
    }

    [Fact]
    public void Build_AggregatesPerPageTracksIntoSingleSelectionOptions()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "BV1xx411c7mD",
            Tracks = new GuiTrackSelection
            {
                Video = new Dictionary<string, int> { ["3"] = 1, ["1"] = 2 },
                Audio = new Dictionary<string, int> { ["1"] = 0 },
                Subtitles = new Dictionary<string, string[]>
                {
                    ["1"] = ["zh-Hans", "en"],
                    ["3"] = []
                }
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.Equal(
            [
                "BV1xx411c7mD",
                "--select-video", "1:2;3:1",
                "--select-audio", "1:0",
                "--select-subtitle", "1:zh-Hans,en;3:"
            ],
            built!.Argv);
    }

    [Fact]
    public void Build_SkipsTracksWithoutAValidPageNumber()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "fixture",
            Tracks = new GuiTrackSelection
            {
                Video = new Dictionary<string, int> { ["0"] = 1, ["x"] = 2, ["2"] = 3 }
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.Equal(["fixture", "--select-video", "2:3"], built!.Argv);
    }

    [Fact]
    public void Build_RejectsUpdateDownloadedOnlyOptionsOnDownload()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "fixture",
            Options = new Dictionary<string, string?> { ["json-only"] = "true" }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(built);
        Assert.Contains("只能配合 ud", error);
    }

    [Fact]
    public void Build_RejectsInteractiveForUpdateDownloaded()
    {
        var request = new GuiRunRequest
        {
            Command = "update-downloaded",
            Dir = "D:\\downloads",
            Options = new Dictionary<string, string?> { ["interactive"] = "true" }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(built);
        Assert.Contains("--interactive", error);
    }

    [Fact]
    public void Build_KeepsUpdateAndMigrateStandalone()
    {
        var withOptions = GuiCommandLine.Build(new GuiRunRequest
        {
            Command = "update",
            Options = new Dictionary<string, string?> { ["hide-streams"] = "true" }
        }, out var optionError);
        var withTracks = GuiCommandLine.Build(new GuiRunRequest
        {
            Command = "migrate",
            Tracks = new GuiTrackSelection { Video = new Dictionary<string, int> { ["1"] = 1 } }
        }, out var trackError);

        Assert.Null(withOptions);
        Assert.Contains("单独使用", optionError);
        Assert.Null(withTracks);
        Assert.Contains("不接受选轨参数", trackError);
    }

    [Fact]
    public void Build_EchoesTheCommandItWouldRun()
    {
        var request = new GuiRunRequest
        {
            Command = "download",
            Url = "https://www.bilibili.com/video/BV1xx411c7mD",
            Options = new Dictionary<string, string?>
            {
                ["file-pattern"] = "<bvid> [<dfn>]",
                ["work-dir"] = @"D:\我的 下载"
            }
        };

        var built = GuiCommandLine.Build(request, out var error);

        Assert.Null(error);
        Assert.Equal(
            "BBDownT https://www.bilibili.com/video/BV1xx411c7mD --file-pattern \"<bvid> [<dfn>]\" --work-dir \"D:\\我的 下载\"",
            built!.Echo);
    }

    [Fact]
    public void Render_DoublesInnerQuotesSoBothShellsReadTheSameArgument()
    {
        Assert.Equal("BBDownT \"a \"\"b\"\" c\"", GuiCommandLine.Render(["a \"b\" c"]));
    }

    [Fact]
    public void Session_AcceptsOnlyOneLaunch()
    {
        var session = new GuiSession();

        Assert.True(session.TryMarkSubmitted());
        Assert.False(session.TryMarkSubmitted());
    }
}
