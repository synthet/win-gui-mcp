using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>wgui-9brc4: the window that gets the input is looked up right before it is sent. Sends nothing for real.</summary>
public sealed class InputReceiverCheckTests
{
    private const nint Open = 0x10, Protected = 0x20;

    private int _sent;
    private nint _focus = Open;
    private int _checks;

    /// <summary>The protected window is right of x = 100.</summary>
    private InputSimulator Input() => new(events => { _sent++; return (uint)events.Length; })
    {
        WindowUnder = (x, _) => x > 100 ? Protected : Open,
        KeyReceiver = () => _focus,
        Foreground = () => Open,
        Pause = () => { }
    };

    private void Check(nint window)
    {
        _checks++;
        if (window == Protected)
            throw new ToolException(ErrorCodes.TargetNotAllowed, "protected");
    }

    private string Run(System.Action<InputSimulator> act)
    {
        try
        {
            InputSimulator.WithCheck(Check, () => { act(Input()); return 0; });
            return _sent > 0 ? "sent" : "nothing";
        }
        catch (ToolException ex) { return $"{ex.Error.Code}, {_sent} sent"; }
    }

    public static TheoryData<string> Actions => ["click", "wheel", "drag from", "drag to", "keys", "text"];

    private void Act(InputSimulator input, string action, bool intoProtected)
    {
        var x = intoProtected ? 150 : 50;
        _focus = intoProtected ? Protected : Open;
        switch (action)
        {
            case "click": input.ClickAt(x, 1, "left", 1); break;
            case "wheel": input.ScrollWheel(x, 1, "down"); break;
            case "drag from": input.Drag(x, 1, 50, 1); break;
            case "drag to": input.Drag(50, 1, x, 1); break;
            case "keys": input.SendHotkey("a"); break;
            default: input.TypeUnicode("abc"); break;
        }
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void InputIntoAProtectedWindow_IsNotSent(string action) =>
        Assert.Equal($"{ErrorCodes.TargetNotAllowed}, 0 sent", Run(input => Act(input, action, intoProtected: true)));

    [Theory]
    [MemberData(nameof(Actions))]
    public void InputIntoAnotherWindow_IsSent(string action) =>
        Assert.Equal("sent", Run(input => Act(input, action, intoProtected: false)));

    [Theory]
    [MemberData(nameof(Actions))]
    public void TheCheck_IsOverAfterTheCall(string action)
    {
        Run(_ => throw new ToolException(ErrorCodes.Timeout, "over"));

        Act(Input(), action, intoProtected: true);

        Assert.Equal(0, _checks);
        Assert.True(_sent > 0);
    }

    /// <summary>The window is asked about again only when the focus is in another one.</summary>
    [Fact]
    public void Typing_StopsWhenTheFocusMovesIntoAProtectedWindow()
    {
        var error = Assert.Throws<ToolException>(() => InputSimulator.WithCheck(Check, () =>
        {
            Input().TypeUnicode("abcd", Open, ch => _focus = ch == 'b' ? Protected : Open);
            return 0;
        })).Error;

        Assert.Equal((ErrorCodes.TargetNotAllowed, 2, true, 2, 2),
            (error.Code, (int)error.Details!["sentCount"]!, (bool)error.Details["outcomeUnknown"]!, _sent, _checks));
    }

    /// <summary>The first click can open or close a window at that place.</summary>
    [Fact]
    public void ASecondClick_IsNotSentIntoAProtectedWindowThatCameUp()
    {
        var clicked = false;
        var input = new InputSimulator(events => { _sent++; clicked = _sent == 3 /* move, down, up */; return (uint)events.Length; })
        {
            WindowUnder = (_, _) => clicked ? Protected : Open, Foreground = () => Open, Pause = () => { }
        };

        var error = Assert.Throws<ToolException>(() => InputSimulator.WithCheck(Check, () => { input.ClickAt(1, 1, "left", 2); return 0; })).Error;

        Assert.Equal((ErrorCodes.TargetNotAllowed, true), (error.Code, (bool)error.Details!["outcomeUnknown"]!));
        Assert.Equal(3, _sent);
    }

    [Fact]
    public void WithoutAFocusedWindow_TheOneInFrontCounts() =>
        Assert.Equal(Open, new InputSimulator(events => (uint)events.Length) { Foreground = () => Open }.KeyReceiver());
}
