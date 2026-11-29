using WinGuiMcp.Action;
using Xunit;

namespace WinGuiMcp.Tests;

// wgui-q1qxw AC-2: the ValuePattern path of type_text replaces the value unless append is set.
public sealed class TypeTextValueTests
{
    [Theory]
    [InlineData("AI mask", "Subject", false, false, "Subject")]
    [InlineData("AI mask", "Subject", true, false, "Subject")]
    [InlineData("AI mask", " Subject", false, true, "AI mask Subject")]
    [InlineData("AI mask", "Subject", true, true, "Subject")]
    [InlineData(null, "x", false, true, "x")]
    public void ComposeValue_replaces_unless_append(string? current, string text, bool clearFirst, bool append, string expected) =>
        Assert.Equal(expected, PatternExecutor.ComposeValue(current, text, clearFirst, append));
}
