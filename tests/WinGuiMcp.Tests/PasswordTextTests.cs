using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using FakeElement = WinGuiMcp.Tests.RepeatedInputTests.FakeElement;

namespace WinGuiMcp.Tests;

/// <summary>The content of a password field is not given out, nor confirmed. The field is made up; its value is "old".</summary>
public sealed class PasswordTextTests : IDisposable
{
    private readonly UIA3Automation _automation = new();

    public PasswordTextTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    private JsonElement GetText(FakeElement element)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(_ => throw new InvalidOperationException("input was sent"));
        var session = new SnapshotSession(new SystemClock());
        var entry = element.Entry(_automation);
        session.SetSnapshotId(session.RegisterWindow(entry.Hwnd), entry.SnapshotId);
        session.RefTable.Add(entry);
        using var builder = new UiaSnapshotBuilder();
        var tools = new ToolService(session, windows, builder, new PatternExecutor(input, windows), input, new WindowCapture());
        return JsonSerializer.SerializeToElement(tools.GetText(entry.Ref));
    }

    [Fact]
    public void GetText_OfAPasswordField_SaysThatItIsProtected()
    {
        var result = GetText(new FakeElement { OnReadIsPassword = () => true });

        Assert.DoesNotContain("old", result.GetRawText());
        Assert.False(result.TryGetProperty("text", out _)); // an empty text would look like an empty field
        Assert.True(result.GetProperty("protected").GetBoolean());
        Assert.True(result.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void GetText_OfAnotherField_IsAsBefore()
    {
        var result = GetText(new FakeElement());

        Assert.Equal("old", result.GetProperty("text").GetString());
        Assert.False(result.TryGetProperty("protected", out _));
    }

    /// <summary>Such as an element that has just vanished: an error, as for any other failed read.</summary>
    [Fact]
    public void GetText_OfAFieldThatCannotSayWhetherItIsAPassword_Fails() =>
        Assert.ThrowsAny<Exception>(() => GetText(new FakeElement { OnReadIsPassword = () => throw new COMException("gone", unchecked((int)0x80040201)) }));

    /// <summary>wait_for value-equals would otherwise tell whether a guess is right.</summary>
    [Theory]
    [InlineData(false, "old", true)]
    [InlineData(false, "new", false)]
    [InlineData(true, "old", false)]
    public void ValueEquals_DoesNotMatchAPassword(bool password, string guess, bool expected) =>
        Assert.Equal(expected, ToolService.HasValue(new FakeElement { OnReadIsPassword = () => password }.Entry(_automation).Element, guess));
}
