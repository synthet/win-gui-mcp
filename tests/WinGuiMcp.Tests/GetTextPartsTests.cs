using System.Text;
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

/// <summary>ADR-0006: get_text returns a long text in parts. The elements are made up; the numbers are the criteria of the specification.</summary>
public sealed class GetTextPartsTests : IDisposable
{
    // Two halves that belong together, and each half alone.
    private static readonly string Emoji = char.ConvertFromUtf32(0x1F600);
    private static readonly string High = Emoji[..1], Low = Emoji[1..];
    private readonly UIA3Automation _automation = new();

    public GetTextPartsTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    private ToolService Tools(FakeElement element)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(_ => throw new InvalidOperationException("input was sent"));
        var session = new SnapshotSession(new SystemClock());
        var entry = element.Entry(_automation);
        session.SetSnapshotId(session.RegisterWindow(entry.Hwnd), entry.SnapshotId);
        session.RefTable.Add(entry);
        return new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture());
    }

    private ToolService Tools(string text) => Tools(new FakeElement { OnReadValue = () => text });

    private static JsonObject Json(object result) => JsonNode.Parse(ToolResponse.Serialize(result))!.AsObject();

    private static string[] Fields(JsonObject result) => [.. result.Select(p => p.Key)];

    private static string Digits(int length) => string.Concat(Enumerable.Range(0, length).Select(i => (char)('0' + i % 10)));

    private static async Task<JsonObject> Execute(ToolService tools, string arguments) =>
        Json(await ToolCatalogRegistry.ExecuteToolAsync(tools, "get_text", JsonNode.Parse(arguments)!.AsObject()));

    [Theory] // AC-1
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10_000)]
    public void AShortText_HasTheSameResultAsBefore(int length)
    {
        var result = Json(Tools(Digits(length)).GetText("w1e1"));

        Assert.Equal(["ok", "ref", "text"], Fields(result));
        Assert.Equal(Digits(length), result["text"]!.ToString());
    }

    [Fact] // AC-1
    public void ALongText_IsCut_AndSaysHowToReadOn()
    {
        var result = Json(Tools(Digits(10_001)).GetText("w1e1"));

        Assert.Equal(Digits(10_000), result["text"]!.ToString());
        Assert.True(result["truncated"]!.GetValue<bool>());
        Assert.Equal(0, result["start"]!.GetValue<int>());
        Assert.Equal(10_001, result["total"]!.GetValue<int>());
        Assert.Equal(10_000, result["nextStart"]!.GetValue<int>());
    }

    [Fact]
    public void TheLastPart_HasNoNextStart()
    {
        var result = Json(Tools(Digits(10_001)).GetText("w1e1", start: 10_000));

        Assert.Equal(["ok", "ref", "text", "start", "total"], Fields(result));
        Assert.Equal("0", result["text"]!.ToString());
        Assert.Equal(10_000, result["start"]!.GetValue<int>());
        Assert.Equal(10_001, result["total"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(null, 5)]
    [InlineData(null, int.MaxValue)]
    public void WithAnArgument_AWholeText_AlsoHasStartAndTotal(int? start, int? limit)
    {
        var result = Json(Tools("01234").GetText("w1e1", start, limit));

        Assert.Equal(["ok", "ref", "text", "start", "total"], Fields(result));
        Assert.Equal("01234", result["text"]!.ToString());
    }

    [Fact]
    public void AHighLimit_ReturnsEverything()
    {
        var result = Json(Tools(Digits(25_000)).GetText("w1e1", limit: int.MaxValue));

        Assert.Equal(Digits(25_000), result["text"]!.ToString());
        Assert.False(result.ContainsKey("truncated"));
    }

    [Fact] // also start + limit above the range of an integer
    public void AHighLimit_WorksFromAnyStart() =>
        Assert.Equal("34", Json(Tools("01234").GetText("w1e1", 3, int.MaxValue))["text"]!.ToString());

    [Fact] // AC-2
    public void TheParts_MakeTheWholeText_AndSplitNoPair()
    {
        // Pairs next to each other and at both ends, a line break, and halves of pairs without the other one.
        var text = Emoji + "ab" + Emoji + Emoji + "\r\n" + Low + High + High + Emoji + Low + "c" + High + "e" + Emoji;
        for (var limit = 1; limit <= text.Length + 1; limit++)
        {
            var joined = new StringBuilder();
            for (var start = 0; start < text.Length;)
            {
                var part = TextPart.Of(text, start, limit);
                Assert.Equal(start, part.Start);
                Assert.True(part.End > start, $"limit {limit} stays at {start}");
                Assert.False(InsidePair(text, part.End), $"limit {limit} splits a pair at {part.End}");
                Assert.True(part.End - start <= Math.Max(limit, 2));
                joined.Append(text, start, part.End - start);
                start = part.End;
            }
            Assert.Equal(text, joined.ToString());
        }
    }

    [Fact] // AC-2: also for a start that the caller made up
    public void FromAnyStart_APartBeginsAtAWholeCharacter_AndGoesOn()
    {
        var text = "a" + Emoji + Emoji + "b";
        for (var start = 0; start < text.Length; start++)
            for (var limit = 1; limit <= text.Length; limit++)
            {
                var part = TextPart.Of(text, start, limit);
                Assert.Equal(InsidePair(text, start) ? start - 1 : start, part.Start);
                Assert.True(part.End > start);
                Assert.False(InsidePair(text, part.End));
            }
    }

    private static bool InsidePair(string text, int at) =>
        at > 0 && at < text.Length && char.IsHighSurrogate(text[at - 1]) && char.IsLowSurrogate(text[at]);

    [Fact]
    public void TheResult_SaysWhereAPartReallyBegins()
    {
        var result = Json(Tools("a" + Emoji + "bc").GetText("w1e1", 2, 1));

        Assert.Equal(Emoji, result["text"]!.ToString());
        Assert.Equal(1, result["start"]!.GetValue<int>());
        Assert.Equal(3, result["nextStart"]!.GetValue<int>());
    }

    [Fact] // AC-3
    public void AtTheEnd_TheTextIsEmpty()
    {
        var result = Json(Tools("01234").GetText("w1e1", start: 5));

        Assert.Equal(["ok", "ref", "text", "start", "total"], Fields(result));
        Assert.Equal("", result["text"]!.ToString());
    }

    [Fact] // AC-3
    public void BehindTheEnd_IsAnError_WithTheLength()
    {
        var error = Assert.Throws<ToolException>(() => Tools("01234").GetText("w1e1", start: 6)).Error;

        Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
        Assert.Equal(5, Json(error.Details!)["total"]!.GetValue<int>());
    }

    [Theory] // AC-3
    [InlineData(-1, null)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    [InlineData(int.MinValue, int.MinValue)]
    public void ImpossibleNumbers_AreRefusedWithoutReading(int? start, int? limit)
    {
        var tools = Tools(new FakeElement
        {
            OnReadIsPassword = () => throw new InvalidOperationException("the element was read"),
            OnReadValue = () => throw new InvalidOperationException("the element was read")
        });

        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<ToolException>(() => tools.GetText("w1e1", start, limit)).Error.Code);
    }

    [Theory] // AC-4: ignoring them would return the first part again and again
    [InlineData("""{"ref":"w1e1","start":"2"}""")]
    [InlineData("""{"ref":"w1e1","start":1.5}""")]
    [InlineData("""{"ref":"w1e1","start":true}""")]
    [InlineData("""{"ref":"w1e1","start":[2]}""")]
    [InlineData("""{"ref":"w1e1","start":3000000000}""")]
    [InlineData("""{"ref":"w1e1","limit":"2"}""")]
    [InlineData("""{"ref":"w1e1","limit":2.5}""")]
    [InlineData("""{"ref":"w1e1","limit":3000000000}""")]
    public async Task UnreadableNumbers_AreRefused(string arguments)
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => Execute(Tools("01234"), arguments));

        Assert.Equal(ErrorCodes.InvalidArgument, error.Error.Code);
    }

    [Theory] // AC-4
    [InlineData("""{"ref":"w1e1","start":2.0,"limit":1.0}""", "2")]
    [InlineData("""{"ref":"w1e1","start":2,"limit":1}""", "2")]
    [InlineData("""{"ref":"w1e1","start":null,"limit":null}""", "01234")]
    public async Task ReadableNumbers_Work(string arguments, string expected) =>
        Assert.Equal(expected, (await Execute(Tools("01234"), arguments))["text"]!.ToString());

    [Theory] // AC-5: neither the length nor an error that depends on it
    [InlineData(null, null)]
    [InlineData(0, 1)]
    [InlineData(int.MaxValue, null)]
    public void APasswordField_SaysOnlyThatItIsProtected(int? start, int? limit)
    {
        var result = Json(Tools(new FakeElement { OnReadIsPassword = () => true }).GetText("w1e1", start, limit));

        Assert.Equal(["ok", "ref", "protected"], Fields(result));
    }

    [Theory] // AC-6
    [InlineData("TextPattern")]
    [InlineData("ValuePattern")]
    [InlineData("Name")]
    public void EverySource_IsCutTheSameWay(string source)
    {
        var text = Digits(10_001);
        var tools = Tools(source switch
        {
            "TextPattern" => new FakeElement { OnReadText = () => text },
            "ValuePattern" => new FakeElement { OnReadValue = () => text },
            _ => new FakeElement { HasValuePattern = false, Name = text }
        });

        Assert.Equal(Digits(10_000), Json(tools.GetText("w1e1"))["text"]!.ToString());
        Assert.Equal("0", Json(tools.GetText("w1e1", 10_000))["text"]!.ToString());
    }

    [Fact] // AC-7
    public async Task TheDirectTool_TheDispatcherAndAScenario_GiveTheSame()
    {
        var tools = Tools("0123456789");
        var direct = (await new Phase1Tools(tools).GetText("w1e1", 2, 3)).StructuredContent!.ToString()!;
        var dispatched = await Execute(tools, """{"ref":"w1e1","start":2,"limit":3}""");
        var (outcome, _) = await RunSteps(tools, "- get_text: { ref: w1e1, start: '${1 + 1}', limit: 3 }\n  save: { got: $.text }");

        Assert.Equal("234", dispatched["text"]!.ToString());
        Assert.True(JsonNode.DeepEquals(dispatched, JsonNode.Parse(direct)), direct);
        Assert.Null(outcome.ErrorCode);
        Assert.Equal("234", outcome.Vars["got"]!.ToString());
    }

    [Fact] // AC-4
    public async Task AScenario_WithAnUnreadableNumber_Fails() =>
        Assert.Equal(ErrorCodes.InvalidArgument, (await RunSteps(Tools("01234"), "- get_text: { ref: w1e1, start: '2' }")).Outcome.ErrorCode);

    private const string Secret = "Tr0ub4dor&3";

    [Theory] // AC-9: the text is "abcde", the secret and "vwxyz"
    [InlineData("limit: 9", "Tr0u")]
    [InlineData("start: 12, limit: 100", "or&3")]
    [InlineData("start: 7, limit: 5", "0ub4d")]
    [InlineData("start: 5, limit: 10", "Tr0ub4dor&")]
    public async Task APieceOfASecret_IsHidden(string part, string piece)
    {
        var (outcome, receipt) = await RunSteps(Tools("abcde" + Secret + "vwxyz"), "- get_text: { ref: w1e1, " + part + " }\n  save: { got: $.text }\n" +
            "- log: 'read ${got}'\n- checkpoint: 'go on with ${got}?'\n- set: { again: '${got}' }", Secret);

        Assert.Equal(ScenarioStatus.Passed, outcome.Status);
        // As JSON writes it too: the receipt has the ampersand as an escape.
        foreach (var shown in new[] { piece, JsonValue.Create(piece).ToJsonString()[1..^1] })
        {
            Assert.DoesNotContain(shown, receipt);
            Assert.DoesNotContain(shown, outcome.Vars.ToJsonString());
        }
        Assert.Contains("***", outcome.Vars["again"]!.ToString());
    }

    [Fact] // AC-9
    public async Task WithoutACut_NothingMoreIsHidden()
    {
        var (outcome, _) = await RunSteps(Tools("a Tr0"), "- get_text: { ref: w1e1, limit: 100 }\n  save: { got: $.text }", Secret);

        Assert.Equal("a Tr0", outcome.Vars["got"]!.ToString());
    }

    [Theory] // AC-9: each text has a piece of the secret at the side that was not cut
    [InlineData("4dor&3 and more", "limit: 10", "4dor&3 and")]
    [InlineData("and more Tr0ub", "start: 4", "more Tr0ub")]
    public async Task ASideThatWasNotCut_IsNotChecked(string text, string part, string expected)
    {
        var (outcome, _) = await RunSteps(Tools(text), "- get_text: { ref: w1e1, " + part + " }\n  save: { got: $.text }", Secret);

        Assert.Equal(expected, outcome.Vars["got"]!.ToString());
    }

    /// <summary>Says yes at a checkpoint. The receipt is the one after the last step, with that of the checkpoint before it.</summary>
    private static async Task<(RunOutcome Outcome, string Receipt)> RunSteps(ToolService tools, string steps, string? secret = null)
    {
        var dir = Directory.CreateTempSubdirectory("wingui-text-").FullName;
        try
        {
            var file = Path.Combine(dir, "read.scenario.yaml");
            await File.WriteAllTextAsync(file, "scenario: read\nparams:\n  password: { type: string, secret: true }\nsteps:\n" + steps + "\n");
            var engine = new ScenarioEngine([new WinGuiToolStepProvider(tools, new SnapshotSession(new SystemClock()), new WindowCapture())],
                new ScenarioEngineOptions { RunsDir = Path.Combine(dir, "runs") });
            var values = new Dictionary<string, JsonNode?>();
            if (secret is not null)
                values["password"] = secret;
            var outcome = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { Params = values }, CancellationToken.None);
            var receipt = outcome.ReceiptPath is null ? "" : await File.ReadAllTextAsync(outcome.ReceiptPath);
            if (outcome.ResumeToken is not null)
            {
                receipt += outcome.CheckpointMessage + outcome.Vars.ToJsonString();
                outcome = await engine.ResumeAsync(outcome.ResumeToken, true, values, CancellationToken.None);
                receipt += await File.ReadAllTextAsync(outcome.ReceiptPath!);
            }
            return (outcome, receipt);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
