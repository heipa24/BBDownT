using System;
using System.Linq;
using BBDownT.Gui;

namespace BBDownT.Tests;

public class GuiOptionSchemaTests
{
    [Fact]
    public void Describe_SkipsHiddenAndInternalOptions()
    {
        var names = GuiOptionSchema.Describe().Select(item => item.Name).ToArray();

        Assert.DoesNotContain("select-video", names);
        Assert.DoesNotContain("select-audio", names);
        Assert.DoesNotContain("select-subtitle", names);
        Assert.DoesNotContain("update", names);
        Assert.DoesNotContain("migrate", names);
        Assert.Contains("multi-thread", names);
        Assert.Contains("cookie", names);
    }

    [Fact]
    public void Describe_HasNoDuplicateNamesAndUsesKnownControls()
    {
        var options = GuiOptionSchema.Describe();

        Assert.Equal(options.Count, options.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(options, item =>
        {
            Assert.Contains(item.Kind, new[] { "bool", "int", "string" });
            Assert.Contains(item.Control, new[] { "text", "secret", "template", "path" });
            Assert.False(string.IsNullOrWhiteSpace(item.Group));
        });
    }

    [Fact]
    public void Describe_KeepsDefaultsAndSensitiveFields()
    {
        var byName = GuiOptionSchema.Describe().ToDictionary(item => item.Name, StringComparer.Ordinal);

        Assert.Equal("secret", byName["cookie"].Control);
        Assert.Equal("secret", byName["access-token"].Control);
        Assert.Equal("true", byName["multi-thread"].Default);
        Assert.Equal("false", byName["hide-streams"].Default);
        Assert.Equal("bool", byName["multi-thread"].Kind);
    }

    [Fact]
    public void Describe_FlagsUdOnlyAndUdBlockedOptions()
    {
        var byName = GuiOptionSchema.Describe().ToDictionary(item => item.Name, StringComparer.Ordinal);

        Assert.True(byName["json-only"].UdOnly);
        Assert.False(byName["multi-thread"].UdOnly);
        Assert.True(byName["interactive"].UdBlocked);
        Assert.False(byName["hide-streams"].UdBlocked);
    }

    [Theory]
    [InlineData("multi-thread", "MultiThread")]
    [InlineData("skip-ai", "SkipAi")]
    [InlineData("file-pattern", "FilePattern")]
    [InlineData("aria2c-args", "Aria2cArgs")]
    public void ToPascal_MatchesMyOptionPropertyNames(string optionName, string propertyName)
    {
        Assert.Equal(propertyName, GuiOptionSchema.ToPascal(optionName));
        Assert.NotNull(typeof(MyOption).GetProperty(propertyName));
    }
}
