using WinGuiMcp.Action;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>What set_value makes of the text that a classic drop-down list shows afterwards.</summary>
public sealed class SetValueChosenItemTests
{
    [Theory]
    [InlineData("beta", "alpha", "beta", "ok")]
    [InlineData("BETA", "beta", "beta", "ok")]
    [InlineData("beta", "alpha", "beta ", "ok")]
    [InlineData("caf\xe9", "alpha", "cafe\x301", "ok")] // the same letter, written in two ways
    [InlineData("beta", "alpha", null, "ok")] // not readable proves nothing
    [InlineData("", "", "", "ok")]
    [InlineData("other", "alpha", "alpha", "no such item")]
    [InlineData("", "alpha", "alpha", "no such item")]
    [InlineData("item 1", "alpha", "item 10", "another item")]
    [InlineData("item 1", "item 10", "item 10", "another item")] // "item 1" can still be further down
    [InlineData("John", "John Smith", "John Smith", "another item")] // can be a second one with the same name
    [InlineData("other", "alpha", "beta", "another item")]
    public void TheResult_FollowsWhatTheListShows(string value, string before, string? after, string expected)
    {
        var error = (Record.Exception(() => PatternExecutor.CheckChosen(value, before, after)) as ToolException)?.Error;

        Assert.Equal(expected, error is null ? "ok" : error.Details?.ContainsKey("outcomeUnknown") is true ? "another item" : "no such item");
        Assert.True(error is null || error.Code == ErrorCodes.InvalidArgument);
    }
}
