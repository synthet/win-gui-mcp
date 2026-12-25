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
    [InlineData("old", "old")]
    [InlineData("", "e")] // a hidden input field that holds only the last character
    public void Unknown(string before, string after) => Assert.Equal(TypedTextResult.Unknown, TypedText.Compare(before, after, Typed));

    /// <summary>Runs the real type_text; <paramref name="read"/> gets the characters typed so far and the number of waits.</summary>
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
            Input = new InputSimulator(_ => { Sent++; return 1; }) { Foreground = () => RepeatedInputTests.FakeElement.Window, Pause = () => { } };
            Executor = new PatternExecutor(Input, new WindowEnumerator())
            {
                HasFocus = _ => HasFocus,
                BringToFront = _ => { },
                WindowOf = _ => WindowOfField,
                FocusedElement = () => _entry.Element,
                Wait = _ => _waits++
            };
        }

        public ActionResult Type(string text, bool withRef = false, bool submit = true) =>
            Executor.TypeText(withRef ? _entry : null, text, clearFirst: false, submit, "keyboard", window: RepeatedInputTests.FakeElement.Window);

        public void Dispose() => _automation.Dispose();
    }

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
        using var field = new Field((sent, waits) => sent == 0 ? "" : Typed[..Math.Min(12 + waits / waitsPerCharacter, Typed.Length)]);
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
        using var field = new Field((sent, _) => sent == 0 ? "" : throw new TimeoutException());
        Assert.ThrowsAny<Exception>(() => field.Type(Typed));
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
