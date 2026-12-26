using System.Text.Json.Nodes;
using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// type_text reads the field after typing. In a gate run a slow Notepad got "WinGuiMcp aave gate" for "WinGuiMcp save gate", and
/// the call returned ok. Headless: SendInput, the foreground window and the field are replaced.
/// </summary>
public sealed class TypedTextTests
{
    private const string Typed = "WinGuiMcp save gate";

    [Theory]
    [InlineData("", Typed)]
    [InlineData("old ", "old " + Typed)]
    [InlineData("old", "o" + Typed + "ld")]
    [InlineData("old value", Typed)] // replaced
    [InlineData(Typed + " and more", Typed)]
    [InlineData("", "WINGUIMCP SAVE GATE")]
    [InlineData("", Typed + ".example.com")] // completed
    [InlineData("WinGuiMcp", Typed)]
    public void Arrived(string before, string after) => Assert.Equal(TypedTextResult.Arrived, TypedText.Compare(before, after, Typed));

    [Theory]
    [InlineData("", "(555) 123-4567", "5551234567")]
    [InlineData("()", "(())", "(")]
    [InlineData("ab", "abab", "ba")]
    [InlineData("http://a.com", "http://b.com", "http://b.com")]
    [InlineData("abcabc", "abc", "abc")]
    [InlineData("a\r\nb", "a\rxb", "x")]
    public void Arrived_WhenTheApplicationAddsOrReplaces(string before, string after, string typed) =>
        Assert.Equal(TypedTextResult.Arrived, TypedText.Compare(before, after, typed));

    [Theory]
    [InlineData("", "WinGuiMcp aave gate")]
    [InlineData("", "WinGuiMcp eeeeeeeee")]
    [InlineData("", "inGuiMcp save gate")]
    [InlineData("old value", "inGuiMcp save gate")]
    [InlineData(Typed + " ", Typed + " WinGuiMcp aave gate")] // the right text was there before
    public void Mismatch(string before, string after) => Assert.Equal(TypedTextResult.Mismatch, TypedText.Compare(before, after, Typed));

    [Theory]
    [InlineData(Typed + "\n", Typed + "\nWinGuiMcp sve gate", Typed)]
    [InlineData("yes ", "yes ys", "yes")]
    [InlineData("yes now", "yes ys", "yes")] // "now" was selected
    [InlineData("git status; ", "git status; git sttus", "git status")]
    [InlineData("save the file now", "save the file sve", "save")]
    public void Mismatch_WhenOnlyTheOldCopyIsRight(string before, string after, string typed) =>
        Assert.Equal(TypedTextResult.Mismatch, TypedText.Compare(before, after, typed));

    [Theory]
    [InlineData("", "W")]
    [InlineData("", "WinGuiMcp")]
    [InlineData(Typed + "\n", Typed + "\nW")] // the old copy does not count
    [InlineData("WinGuiMcp", "WinG")] // replaced
    public void Incomplete(string before, string after) => Assert.Equal(TypedTextResult.Incomplete, TypedText.Compare(before, after, Typed));

    [Theory]
    [InlineData("old", "new", "new", "Arrived")]
    [InlineData("new", "new", "new", "Arrived")]
    [InlineData("old", "new.example.com", "new", "Arrived")]
    [InlineData("n", "new.example.com", "new", "Arrived")]
    [InlineData("(555) 123-4567", "(555) 999-8888", "5559998888", "Arrived")]
    [InlineData("old", "oldnew", "new", "Mismatch")] // Ctrl+A was lost
    [InlineData("old", "oldanew", "new", "Mismatch")] // Ctrl+A arrived as a letter
    [InlineData("old", "newold", "new", "Mismatch")] // Ctrl+A was lost, caret at the start
    [InlineData("old", "olnewd", "new", "Mismatch")]
    [InlineData("old", "anewold", "new", "Mismatch")]
    [InlineData("ab", "ababab", "abab", "Mismatch")]
    [InlineData("http://a.com", "http://b.comhttp://a.com", "http://b.com", "Mismatch")]
    [InlineData("0", "5.00", "5", "Arrived")]
    [InlineData("0.00", "10.00", "10", "Arrived")]
    [InlineData("save old", "save old sve", "save", "Mismatch")]
    [InlineData("old", "nww", "new", "Mismatch")]
    [InlineData("old", "ne", "new", "Incomplete")]
    [InlineData("old", "old", "new", "Unknown")]
    public void Cleared(string before, string after, string typed, string expected) =>
        Assert.Equal(expected, TypedText.Compare(before, after, typed, cleared: true).ToString());

    [Theory]
    [InlineData("(555) 123-4567", "(555) 999-8888", "5559998888")] // replaced, with an input mask
    [InlineData("http://a", "http://b.com", "http://b.c")] // replaced and completed
    [InlineData("ab", "abcdab", "abc")] // inserted at the start and completed
    public void Arrived_WhenTheEndsRepeatTheOldText(string before, string after, string typed) =>
        Assert.Equal(TypedTextResult.Arrived, TypedText.Compare(before, after, typed));

    [Theory]
    [InlineData("old", "old")]
    [InlineData("", "e")] // a hidden input field that holds only the last character
    public void Unknown(string before, string after) => Assert.Equal(TypedTextResult.Unknown, TypedText.Compare(before, after, Typed));

    /// <summary>
    /// Typing at any caret position or over any selection, often next to a copy of the same text. The right result is never
    /// called wrong. A text with a lost character is called right only when the field looks exactly as if the whole text had been
    /// typed over some selection, which nothing can tell apart; that has to be rare.
    /// </summary>
    [Fact]
    public void AnyPlace_TellsARightTextFromOneWithALostCharacter()
    {
        var random = new Random(20261225);
        string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + random.Next(26))));
        var alike = 0;
        const int rounds = 20_000;
        for (var i = 0; i < rounds; i++)
        {
            var typed = Letters(random.Next(6, 12));
            var before = Letters(random.Next(0, 8)) + (random.Next(2) == 0 ? typed + " " : "") + Letters(random.Next(0, 8));
            var from = random.Next(before.Length + 1);
            var to = random.Next(2) == 0 ? from : random.Next(from, before.Length + 1);
            var lost = random.Next(typed.Length);

            var right = before[..from] + typed + before[to..];
            if (right != before)
                Assert.True(TypedText.Compare(before, right, typed) == TypedTextResult.Arrived, $"'{before}' -> '{right}', typed '{typed}'");
            Assert.Equal(TypedTextResult.Arrived, TypedText.Compare(before, typed, typed, cleared: true));
            if (before.Length > 0)
                foreach (var ctrlA in new[] { "", "a" })
                {
                    var notCleared = before[..from] + ctrlA + typed + before[from..];
                    Assert.True(TypedText.Compare(before, notCleared, typed, cleared: true) == TypedTextResult.Mismatch, $"cleared: '{before}' -> '{notCleared}', typed '{typed}'");
                }

            var wrong = before[..from] + typed.Remove(lost, 1) + before[to..];
            var explained = Enumerable.Range(0, before.Length + 1).Any(a =>
                Enumerable.Range(a, before.Length + 1 - a).Any(b => before[..a] + typed + before[b..] == wrong));
            if (explained)
                alike++;
            else
                Assert.True(TypedText.Compare(before, wrong, typed) != TypedTextResult.Arrived, $"'{before}' -> '{wrong}', typed '{typed}', lost {lost}");
        }
        Assert.InRange(alike, 0, rounds / 20);
    }

    /// <summary>Runs the real type_text; <paramref name="read"/> gets the characters typed so far and the number of waits since the last one.</summary>
    private sealed class Field : IDisposable
    {
        private readonly UIA3Automation _automation;
        private readonly RepeatedInputTests.FakeElement _fake;
        private readonly RefEntry _entry;
        private int _waits;

        public int Sent { get; private set; }
        public bool HasFocus { get; set; } = true;
        public nint WindowOfField { get; set; } = RepeatedInputTests.FakeElement.Window;
        public PatternExecutor Executor { get; }
        public InputSimulator Input { get; }

        public Field(Func<int, int, string> read, bool password = false, bool valuePattern = true)
        {
            UiaWarmUp.Once();
            _automation = new UIA3Automation();
            _fake = new RepeatedInputTests.FakeElement
            {
                OnReadValue = () => read(Sent, _waits),
                OnReadIsPassword = () => password,
                HasValuePattern = valuePattern
            };
            _entry = _fake.Entry(_automation);
            Input = new InputSimulator(events => { Sent++; _waits = 0; return (uint)events.Length; }) { Foreground = () => RepeatedInputTests.FakeElement.Window, Pause = () => { } };
            Executor = new PatternExecutor(Input, new WindowEnumerator())
            {
                HasFocus = _ => HasFocus,
                BringToFront = _ => { },
                WindowOf = _ => WindowOfField,
                FocusedElement = () => _entry.Element,
                Wait = _ => _waits++
            };
        }

        public ActionResult Type(string text, bool withRef = false, bool submit = true, bool clearFirst = false) =>
            Executor.TypeText(withRef ? _entry : null, text, clearFirst, submit, "keyboard", window: RepeatedInputTests.FakeElement.Window);

        public void Dispose() => _automation.Dispose();
    }

    /// <summary>Only a simulator whose SendInput is replaced skips the check. The real one refuses, for example, an elevated window.</summary>
    [Fact]
    public void TheRealSimulator_ChecksTheWindow() => Assert.Equal(InputBoundary.ThrowIfBlocked, new InputSimulator().CheckTarget);

    private static string Garbled(int sent, int waits) => "WinGuiMcp aave gate"[..Math.Min(sent, Typed.Length)];
    private static string Right(int sent, int waits) => Typed[..Math.Min(sent, Typed.Length)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWrongText_IsAnError_AndEnterIsNotSent(bool withRef)
    {
        using var field = new Field(Garbled);

        var ex = Assert.Throws<ToolException>(() => field.Type(Typed, withRef));

        Assert.Equal(ErrorCodes.TextMismatch, ex.Error.Code);
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
        Assert.Equal(Typed.Length, field.Sent); // no Enter, and nothing typed again
        Assert.DoesNotContain("aave", ex.Message);
        Assert.DoesNotContain("aave", ToolResponse.Serialize(ex.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheRightText_IsVerifiedAndSubmitted(bool withRef)
    {
        using var field = new Field(Right);

        var result = field.Type(Typed, withRef);

        Assert.True(result.Verified);
        Assert.True(result.Submitted);
        Assert.Equal(Typed.Length + 1, field.Sent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)] // 3.5 s in all: longer than a wrong text that no longer changes is given
    public void TextThatArrivesLate_IsWaitedFor(int waitsPerCharacter)
    {
        using var field = new Field((sent, waits) => sent == 0 ? "" : Typed[..Math.Min(4 + waits / waitsPerCharacter, Typed.Length)]);
        Assert.True(field.Type(Typed).Verified);
    }

    [Fact]
    public void AFieldThatNeverSettles_IsNotWaitedForForever()
    {
        using var field = new Field((sent, waits) => sent == 0 ? "" : "WinGuiMcp aave gate" + waits);
        Assert.Equal(ErrorCodes.TextMismatch, Assert.Throws<ToolException>(() => field.Type(Typed)).Error.Code);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("no value")]
    [InlineData("other window")]
    [InlineData("focus moved")]
    [InlineData("unchanged")]
    [InlineData("line break")]
    [InlineData("long")]
    [InlineData("unreadable")]
    public void AFieldThatDoesNotTell_IsNotAnError(string why)
    {
        using var field = new Field(why switch
        {
            "unchanged" => (_, _) => "old",
            "long" => (sent, _) => new string('x', 20_001) + sent,
            "unreadable" => (_, _) => throw new InvalidOperationException("gone"),
            _ => Garbled
        }, password: why == "password", valuePattern: why != "no value");
        field.HasFocus = why != "focus moved";
        if (why == "other window")
            field.WindowOfField = 0x1000;
        var text = why == "line break" ? "one\ntwo" : Typed;

        var result = field.Type(text);

        Assert.Null(result.Verified);
        Assert.True(result.Submitted);
        Assert.Equal(text.Length + 1, field.Sent);
    }

    [Fact]
    public void AnApplicationThatHangsAfterTheText_GetsNoEnter()
    {
        using var field = new Field((sent, waits) => sent < Typed.Length ? Right(sent, waits) : throw new TimeoutException());
        Assert.True(UiaCall.IsTimeout(Record.Exception(() => field.Type(Typed))));
        Assert.Equal(Typed.Length, field.Sent);
    }

    [Fact]
    public void AFieldThatCannotBeReadAfterTyping_IsNotAnError()
    {
        using var field = new Field((sent, _) => sent == 0 ? "" : throw new InvalidOperationException("gone"));
        var result = field.Type(Typed);
        Assert.Null(result.Verified);
        Assert.True(result.Submitted);
    }

    [Theory]
    [InlineData("focus moved")]
    [InlineData("unreadable")]
    [InlineData("emptied")]
    public void AWrongTextThatWasSeen_StaysAnError(string then)
    {
        Field? field = null;
        using var made = field = new Field((sent, waits) =>
        {
            if (waits < 3)
                return Garbled(sent, waits);
            if (then == "unreadable")
                throw new InvalidOperationException("gone");
            if (then == "focus moved")
                field!.HasFocus = false;
            return then == "emptied" ? "" : Garbled(sent, waits);
        });

        Assert.Equal(ErrorCodes.TextMismatch, Assert.Throws<ToolException>(() => made.Type(Typed)).Error.Code);
        Assert.Equal(Typed.Length, made.Sent); // no Enter
    }

    /// <summary>For example a code or date that is entered over several fields.</summary>
    [Fact]
    public void TextThatGoesOnInTheNextField_IsNotAnError()
    {
        Field? field = null;
        using var made = field = new Field((sent, waits) =>
        {
            field!.HasFocus = waits == 0;
            return Typed[..Math.Min(sent, 5)];
        });
        Assert.Null(made.Type(Typed).Verified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOldTextThatWasNotCleared_IsAnError(bool withRef)
    {
        using var field = new Field((sent, _) => "old" + "new"[..Math.Clamp(sent - 1, 0, 3)]);
        Assert.Equal(ErrorCodes.TextMismatch, Assert.Throws<ToolException>(() => field.Type("new", withRef, clearFirst: true)).Error.Code);
        Assert.Equal(4, field.Sent); // Ctrl+A and the text
    }

    [Fact]
    public void TextOfWhichOnlyTheBeginningArrives_IsAnError()
    {
        using var field = new Field((sent, _) => Typed[..Math.Min(sent, 9)]);
        Assert.Equal(ErrorCodes.TextMismatch, Assert.Throws<ToolException>(() => field.Type(Typed)).Error.Code);
        Assert.Equal(Typed.Length, field.Sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheAnswer_SaysWhenTheTextWasRead(bool readable)
    {
        using var field = new Field(Right, valuePattern: readable);
        var tools = CreateTools(field);

        var answer = Assert.IsType<Dictionary<string, object?>>(tools.TypeText(Typed, null, false, false, false));

        Assert.Equal(readable, answer.TryGetValue("verified", out var verified) && verified is true);
        Assert.Equal(readable, answer.ContainsKey("verified"));
    }

    [Fact]
    public async Task AScenario_DoesNotTypeAWrongTextAgain()
    {
        using var field = new Field(Garbled);
        var tools = CreateTools(field);
        var dir = Path.Combine(Path.GetTempPath(), "wgui-typed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "type.scenario.yaml");
            File.WriteAllText(file, $"scenario: type\ntarget: {{ processes: [notepad.exe] }}\nsteps:\n  - type_text: {{ text: '{Typed}' }}\n    retry: {{ attempts: 3, backoffMs: [1, 1] }}\n");
            var engine = new ScenarioEngine([new WinGuiToolStepProvider(tools, new SnapshotSession(new SystemClock()), new WindowCapture())
                {
                    OwnerOf = window => new WindowOwner((int)window, 1, "notepad.exe", "Notepad", "Test"),
                    ForegroundOwner = () => new WindowOwner(1, 1, "notepad.exe", "Notepad", "Test")
                }],
                new ScenarioEngineOptions { RunsDir = Path.Combine(dir, "runs") });

            var result = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { AllowWrites = true }, CancellationToken.None);

            Assert.Equal(ErrorCodes.TextMismatch, result.ErrorCode);
            Assert.True(result.OutcomeUnknown);
            Assert.Equal(Typed.Length, field.Sent);
            Assert.Null(JsonNode.Parse(File.ReadAllText(result.ReceiptPath!))!["steps"]![0]!["retries"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static ToolService CreateTools(Field field) =>
        new(new SnapshotSession(new SystemClock()), new WindowEnumerator(), new UiaSnapshotBuilder(), field.Executor, field.Input, new WindowCapture())
        {
            Foreground = () => RepeatedInputTests.FakeElement.Window
        };
}
