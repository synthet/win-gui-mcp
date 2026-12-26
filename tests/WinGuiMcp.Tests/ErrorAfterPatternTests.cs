using System.Runtime.InteropServices;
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
using FakeElement = WinGuiMcp.Tests.RepeatedInputTests.FakeElement;

namespace WinGuiMcp.Tests;

/// <summary>
/// An application can carry out a pattern call and still answer with an error, for example because the click closed the
/// window of the button. Such an error says outcomeUnknown, and nothing does the same again (wgui-7ixqa).
/// Headless: the element is made up, SendInput is replaced, and no window is opened or focused.
/// </summary>
public sealed class ErrorAfterPatternTests : IDisposable
{
    private const int ElementNotAvailable = unchecked((int)0x80040201), ElementNotEnabled = unchecked((int)0x80040200), NotSupportedByUia = unchecked((int)0x80040204), NotSupported = unchecked((int)0x80131515),
        Failed = unchecked((int)0x80004005), InvalidOperation = unchecked((int)0x80131509), NotImplemented = unchecked((int)0x80004001),
        UiaTimeout = unchecked((int)0x80131505);
    private readonly UIA3Automation _automation = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-pattern-").FullName;
    private int _sent;

    public ErrorAfterPatternTests() => UiaWarmUp.Once();

    public void Dispose()
    {
        _automation.Dispose();
        Directory.Delete(_dir, true);
    }

    /// <summary>What a COM call throws when the application answers with this error.</summary>
    private static System.Action Answer(int hresult) => () => throw Marshal.GetExceptionForHR(hresult)!;

    private InputSimulator Input() => new(events => { _sent++; return (uint)events.Length; }) { Foreground = () => FakeElement.Window };

    private PatternExecutor Executor(InputSimulator? input = null) => new(input ?? Input(), new WindowEnumerator())
    {
        HasFocus = _ => true,
        BringToFront = _ => { },
        TopWindowAt = (_, _) => FakeElement.Window
    };

    /// <summary>A field that takes the value and then answers with the error.</summary>
    private static FakeElement WritesThenFails(int hresult, bool readable = true)
    {
        FakeElement element = null!;
        element = new FakeElement
        {
            OnWrite = Answer(hresult),
            OnReadValue = () => element.Written.Count == 0 ? "old" : readable ? element.Written[^1] : throw new COMException("gone", ElementNotAvailable)
        };
        return element;
    }

    [Theory]
    [InlineData(ElementNotAvailable, true)]
    [InlineData(Failed, true)]
    [InlineData(InvalidOperation, false)] // the application refused: InvalidState
    [InlineData(ElementNotEnabled, false)]
    [InlineData(NotImplemented, false)]
    [InlineData(NotSupported, false)]
    [InlineData(NotSupportedByUia, false)]
    public void Click_ThatEndsWithAnError_SaysWhetherItMayHaveActed(int hresult, bool acted)
    {
        var element = new FakeElement { HasInvokePattern = true, OnInvoke = Answer(hresult) };

        var ex = Assert.ThrowsAny<Exception>(() => Executor().Click(element.Entry(_automation), "left", 1));

        Assert.Equal(1, element.Invoked);
        Assert.Equal(0, _sent);
        Assert.Equal(acted, SaysOutcomeUnknown(ex));
        if (acted)
        {
            Assert.Equal(ErrorCodes.InternalError, ((ToolException)ex).Error.Code);
            Assert.Contains($"0x{hresult:X8}", ex.Message);
        }
    }

    /// <summary>The dispatcher reports a timeout and sets outcomeUnknown itself.</summary>
    [Fact]
    public void Click_ThatTimesOut_IsStillATimeout()
    {
        var element = new FakeElement { HasInvokePattern = true, OnInvoke = Answer(UiaTimeout) };

        Assert.Throws<TimeoutException>(() => Executor().Click(element.Entry(_automation), "left", 1));
    }

    [Fact]
    public async Task AClickThatMayHaveActed_IsNotRepeatedByAScenario()
    {
        var element = new FakeElement { HasInvokePattern = true, OnInvoke = Answer(ElementNotAvailable) };
        var session = new SnapshotSession(new SystemClock());
        var index = session.RegisterWindow(FakeElement.Window);
        var entry = element.Entry(_automation);
        session.SetSnapshotId(index, entry.SnapshotId);
        session.RefTable.Add(entry);
        var windows = new WindowEnumerator();
        var input = Input();
        var service = new ToolService(session, windows, new UiaSnapshotBuilder(), Executor(input), input, new WindowCapture());
        var allowed = new WindowOwner((int)FakeElement.Window, 1, "allowed.exe", "Test", "Test");
        var provider = new WinGuiToolStepProvider(service, session, new WindowCapture()) { OwnerOf = _ => allowed, ForegroundOwner = () => allowed };
        var engine = new ScenarioEngine([provider], new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs") });
        var file = Path.Combine(_dir, "click.scenario.yaml");
        File.WriteAllText(file, $"scenario: click\ntarget: {{ processes: [allowed.exe] }}\nsteps:\n  - click: {{ ref: {entry.Ref} }}\n    retry: {{ attempts: 3, backoffMs: [1, 1] }}\n");

        var result = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { AllowWrites = true }, CancellationToken.None);

        Assert.True(element.Invoked == 1, $"{element.Invoked} clicks; {result.ErrorCode}: {result.ErrorMessage}");
        Assert.True(result.OutcomeUnknown);
        Assert.Null(JsonNode.Parse(File.ReadAllText(result.ReceiptPath!))!["steps"]![0]!["retries"]);
    }

    /// <summary>wgui-7ixqa AC-1, also without append: the keyboard path adds to the field unless clearFirst is set.</summary>
    [Theory]
    [InlineData("auto", true, InvalidOperation)]
    [InlineData("auto", false, InvalidOperation)]
    [InlineData("auto", true, ElementNotAvailable)]
    [InlineData("auto", false, Failed)]
    [InlineData("pattern", true, InvalidOperation)]
    [InlineData("pattern", false, ElementNotAvailable)]
    public void TypeText_ThatWroteTheValueAndThenFailed_DoesNotTypeIt(string method, bool append, int hresult)
    {
        var element = WritesThenFails(hresult);

        var ex = Assert.ThrowsAny<Exception>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: true, method, append));

        Assert.Equal([append ? "oldnew" : "new"], element.Written);
        Assert.Equal(0, _sent);
        Assert.True(SaysOutcomeUnknown(ex));
        Assert.Equal(hresult == InvalidOperation ? ErrorCodes.InvalidState : ErrorCodes.InternalError, ((ToolException)ex).Error.Code);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("pattern")]
    public void TypeText_WhoseFieldCannotBeReadAfterAnError_DoesNotTypeIt(string method)
    {
        var element = WritesThenFails(ElementNotAvailable, readable: false);

        var ex = Assert.ThrowsAny<Exception>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false, method));

        Assert.Equal(0, _sent);
        Assert.True(SaysOutcomeUnknown(ex));
    }

    /// <summary>What a password field shows says nothing: it may look empty all the time.</summary>
    [Fact]
    public void TypeText_IntoAPasswordField_DoesNotTypeItAfterAnError()
    {
        var element = new FakeElement { OnWrite = Answer(InvalidOperation), OnReadIsPassword = () => true, OnReadValue = () => "" };

        var ex = Assert.ThrowsAny<Exception>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false));

        Assert.Equal(0, _sent);
        Assert.True(SaysOutcomeUnknown(ex));
    }

    /// <summary>The application changed the text it was given, and then failed.</summary>
    [Fact]
    public void TypeText_WhoseFieldHoldsSomethingElseAfterAnError_DoesNotTypeIt()
    {
        FakeElement element = null!;
        element = new FakeElement { OnWrite = Answer(InvalidOperation), OnReadValue = () => element.Written.Count == 0 ? "old" : "NEW" };

        var ex = Assert.ThrowsAny<Exception>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false));

        Assert.Equal(0, _sent);
        Assert.True(SaysOutcomeUnknown(ex));
    }

    [Fact]
    public void TypeText_WhoseFieldHeldTheTextAlready_DoesNotTypeItAfterAnError()
    {
        var element = new FakeElement { OnWrite = Answer(InvalidOperation), OnReadValue = () => "new" };

        var ex = Assert.ThrowsAny<Exception>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false));

        Assert.Equal(0, _sent);
        Assert.True(SaysOutcomeUnknown(ex));
    }

    [Theory]
    [InlineData(InvalidOperation)]
    [InlineData(NotImplemented)]
    [InlineData(Failed)]
    public void TypeText_WhoseFieldIsUnchangedAfterAnError_StillTypes(int hresult)
    {
        var element = new FakeElement { OnWrite = Answer(hresult) }; // always reads "old"

        var result = Executor().TypeText(element.Entry(_automation), "n", clearFirst: false, submit: false);

        Assert.Equal("SendInput", result.Method);
        Assert.Single(element.Written);
        Assert.True(_sent > 0);
    }

    [Fact]
    public void TypeText_ByPattern_WhoseFieldIsUnchangedAfterAnError_IsPlainlyRefused()
    {
        var element = new FakeElement { OnWrite = Answer(InvalidOperation) };

        Assert.Throws<InvalidOperationException>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false, "pattern"));

        Assert.Equal(0, _sent);
    }

    [Theory]
    [InlineData(ElementNotAvailable, true)]
    [InlineData(Failed, true)]
    [InlineData(InvalidOperation, false)]
    [InlineData(NotImplemented, false)]
    [InlineData(NotSupportedByUia, false)]
    public void SetValue_ThatEndsWithAnError_SaysWhetherItMayHaveActed(int hresult, bool acted)
    {
        var element = WritesThenFails(hresult);

        var ex = Assert.ThrowsAny<Exception>(() => Executor().SetValue(element.Entry(_automation), "new"));

        Assert.Single(element.Written);
        Assert.Equal(acted, SaysOutcomeUnknown(ex));
    }

    /// <summary>Setting the same number again another way does no harm, but when that fails the first try still counts.</summary>
    [Theory]
    [InlineData("5", Failed, null, false)]
    [InlineData("5", Failed, InvalidOperation, true)]
    [InlineData("five", Failed, null, true)]
    [InlineData("5", InvalidOperation, InvalidOperation, false)]
    public void SetValue_ThatTriesTheNumberNext_DoesNotForgetTheFirstError(string value, int first, int? second, bool unclear)
    {
        var element = new FakeElement { OnWrite = Answer(first), OnSetNumber = second is { } hresult ? Answer(hresult) : () => { } };

        var ex = Record.Exception(() => Assert.Equal("RangeValuePattern", Executor().SetValue(element.Entry(_automation), value).Method));

        Assert.Equal(second is not null || unclear, ex is not null);
        Assert.Equal(unclear, ex is not null && SaysOutcomeUnknown(ex));
    }

    private static bool SaysOutcomeUnknown(Exception ex) => ex is ToolException tool && tool.Error.Details?.GetValueOrDefault("outcomeUnknown") is true;
}
