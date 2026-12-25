namespace WinGuiMcp.Tests;

/// <summary>The parts of the desktop gate tests that can be checked without a window.</summary>
public class GateHelperTests
{
    [Theory]
    [InlineData("Display is 5", true)]
    [InlineData("На экране 5", true)]
    [InlineData("На экране 5.", true)]
    [InlineData("Display is 0", false)]
    [InlineData("Display is 15", false)]
    [InlineData("Display is 5.5", false)]
    [InlineData("Display is 0,5", false)]
    [InlineData("", false)]
    public void ShowsNumber_ComparesTheWholeNumber(string name, bool expected) =>
        Assert.Equal(expected, GateTestHelpers.ShowsNumber(name, "5"));

    [Theory]
    [InlineData("gate-rename-me.txt", "gate-renamed.txt")]
    [InlineData("gate-rename-me", "gate-renamed")]
    public void NameToType_HasTheExtensionOnlyWhenExplorerShowsIt(string shown, string expected) =>
        Assert.Equal(expected, GateTestHelpers.NameToType(shown, "gate-rename-me.txt", "gate-renamed.txt"));

    [Fact]
    public void WaitUntil_ChecksOnceEvenWithoutTimeAndReportsFailure()
    {
        Assert.True(GateTestHelpers.WaitUntil(() => true, 0));
        Assert.False(GateTestHelpers.WaitUntil(() => false, 0));
        var calls = 0;
        Assert.True(GateTestHelpers.WaitUntil(() => ++calls == 3, 5000));
    }
}
