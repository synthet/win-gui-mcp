using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tests;

/// <summary>
/// type_text sends the next character only when the field shows the last one, because a busy application reads a later
/// character in place of an earlier one. Headless: SendInput, the foreground window and the application are replaced.
/// </summary>
public sealed class TypingPaceFieldTests
{
    /// <summary>
    /// Takes one character after <paramref name="busy"/> waits. When another one was sent meanwhile, it reads that one twice, as
    /// Notepad does: "save" became "aave".
    /// </summary>
    private sealed class SlowApp : IDisposable
    {
        private readonly Func<int, int> _busy;
        private readonly UIA3Automation _automation;
        private readonly RefEntry _entry;
        private readonly PatternExecutor _executor;
        private int _pending, _taken, _ticks;
        private char _latest;

        public string Text { get; private set; } = "";
        public string Shown { get; private set; } = "";
        public int Waits { get; private set; }
        public int Reads { get; private set; }
        public int Enters { get; private set; }
        public int Sent { get; private set; }
        public Func<string, string> Show { get; init; } = text => text;
        public System.Action OnRead { get; set; } = () => { };
        public bool Password { get; set; }

        /// <param name="busy">The waits before the application takes a character, by the number of characters it has taken.</param>
        public SlowApp(Func<int, int> busy, bool readable = true)
        {
            UiaWarmUp.Once();
            _busy = busy;
            _automation = new UIA3Automation();
            _entry = new RepeatedInputTests.FakeElement
            {
                HasValuePattern = readable,
                OnReadIsPassword = () => Password,
                OnReadValue = () => { Reads++; OnRead(); return Show(Text); }
            }.Entry(_automation);
            var input = new InputSimulator(Take) { Foreground = () => RepeatedInputTests.FakeElement.Window, Pause = Tick };
            _executor = new PatternExecutor(input, new WindowEnumerator())
            {
                HasFocus = _ => true,
                BringToFront = _ => { },
                WindowOf = _ => RepeatedInputTests.FakeElement.Window,
                FocusedElement = () => _entry.Element,
                Wait = _ => { Waits++; Tick(); },
                NowMs = () => 0 // only the waits count, however slow this machine is
            };
        }

        private uint Take(NativeMethods.INPUT[] inputs)
        {
            if (inputs[0].U.Keyboard.wVk == 0x0D)
                Enters++;
            else
            {
                Sent++;
                _pending++;
                _latest = (char)inputs[0].U.Keyboard.wScan;
            }
            return (uint)inputs.Length;
        }

        private void Tick()
        {
            if (_pending == 0 || ++_ticks <= _busy(_taken))
                return;
            (_ticks, _pending) = (0, _pending - 1);
            _taken++;
            Text += _latest;
        }

        public ActionResult Type(string text, bool withRef = false, bool submit = false) =>
            _executor.TypeText(withRef ? _entry : null, text, clearFirst: false, submit, "keyboard", window: RepeatedInputTests.FakeElement.Window);

        public void Dispose() => _automation.Dispose();
    }

    private const string Typed = "WinGuiMcp save gate";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAppThatIsBusyAfterEachSpace_GetsTheRightText(bool withRef)
    {
        using var app = new SlowApp(taken => taken > 0 && Typed[taken - 1] == ' ' ? 20 : 0);

        var result = app.Type(Typed, withRef, submit: true);

        Assert.Equal(Typed, app.Text);
        Assert.True(result.Verified);
        Assert.Equal(1, app.Enters);
        Assert.Equal(40, app.Waits); // only for the two characters that came late
    }

    [Fact]
    public void WithoutAFieldToRead_TheSameAppGarblesTheText()
    {
        using var app = new SlowApp(taken => taken > 0 && Typed[taken - 1] == ' ' ? 20 : 0, readable: false);
        Assert.Null(app.Type(Typed).Verified);
        Assert.NotEqual(Typed, app.Text);
        Assert.Equal(0, app.Waits);
    }

    [Fact]
    public void ALineBreak_IsWaitedForToo()
    {
        using var app = new SlowApp(_ => 3);
        var result = app.Type("one\ntwo");
        Assert.Equal("one\ntwo", app.Text);
        Assert.Null(result.Verified); // not checked, but in step
    }

    [Fact]
    public void AFieldThatNeverChanges_CostsOnlyTwoWaits()
    {
        using var app = new SlowApp(_ => 0) { Show = _ => "same" };
        Assert.Null(app.Type(new string('x', 200)).Verified);
        Assert.Equal(200, app.Sent);
        Assert.InRange(app.Waits, 100, 125); // twice 0.5 s, then the check after typing
    }

    [Fact]
    public void OneCharacterThatDoesNotShow_DoesNotEndTheWaiting()
    {
        // A space shows only with the next letter. After the last one the application is busy.
        const string text = "one two save gate and more";
        using var app = new SlowApp(taken => taken > 0 && text[taken - 1] == 'g' ? 20 : 0) { Show = shown => shown.TrimEnd() };
        Assert.True(app.Type(text).Verified);
        Assert.Equal(text, app.Text);
    }

    [Fact]
    public void TheWaits_HaveATotalLimit()
    {
        // Each space costs 0.5 s here: 30 s for the first 60, nothing for the other 40.
        using var app = new SlowApp(_ => 0) { Show = shown => shown.TrimEnd() };
        app.Type(string.Concat(Enumerable.Repeat("a ", 100)) + "a");
        Assert.InRange(app.Waits, 60 * 50, 60 * 50 + 200);
    }

    [Fact]
    public void AnEmoji_IsWaitedForAsOneCharacter()
    {
        using var app = new SlowApp(_ => 0) { Show = text => text.Length > 0 && char.IsHighSurrogate(text[^1]) ? text[..^1] : text };
        var emoji = char.ConvertFromUtf32(0x1F600);
        Assert.True(app.Type("a" + emoji + "b").Verified);
        Assert.Equal(0, app.Waits);
    }

    [Fact]
    public void AnAppThatHangs_GetsNoMoreCharacters()
    {
        using var app = new SlowApp(_ => 0);
        app.OnRead = () => { if (app.Sent == 3) throw new TimeoutException(); };

        var ex = Record.Exception(() => app.Type(Typed, submit: true));

        Assert.True(UiaCall.IsTimeout(ex));
        Assert.Equal(3, app.Sent);
        Assert.Equal(0, app.Enters);
    }

    [Fact]
    public void AFieldThatBecomesAPasswordField_IsNotReadAgain()
    {
        using var app = new SlowApp(_ => 0);
        app.OnRead = () => app.Password = app.Sent == 3;

        Assert.Null(app.Type(Typed).Verified);

        Assert.Equal(Typed.Length, app.Sent);
        Assert.Equal(4, app.Reads); // before typing and after each of the first three characters
    }

    [Fact]
    public void AFieldThatCannotBeReadAnyMore_DoesNotStopTheTyping()
    {
        using var app = new SlowApp(_ => 0);
        app.OnRead = () => { if (app.Sent == 3) throw new InvalidOperationException("gone"); };
        app.Type(Typed);
        Assert.Equal(Typed.Length, app.Sent);
    }
}
