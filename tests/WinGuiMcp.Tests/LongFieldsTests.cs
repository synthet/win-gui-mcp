using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// ADR-0007: results shorten long values and names, the search does not. The numbers are the criteria of the specification.
/// Headless: the elements are made up, and SendInput is replaced.
/// </summary>
public sealed class LongFieldsTests : IDisposable
{
    private const int Limit = 1_000;
    private const string Secret = "Tr0ub4dor&3";
    private static readonly int Window = (int)NativeMethods.GetDesktopWindow(); // always there; nothing of it is read
    private readonly UIA3Automation _automation = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-long-").FullName;
    private readonly SnapshotSession _session = new(new SystemClock());

    public LongFieldsTests() => UiaWarmUp.Once();

    public void Dispose()
    {
        _automation.Dispose();
        Directory.Delete(_dir, true);
    }

    private sealed record Field(string Name, string? Value = null, bool Password = false, params Field[] Children);

    private static string Digits(int length) => string.Concat(Enumerable.Range(0, length).Select(i => (char)('0' + i % 10)));

    private AutomationElement Element(Field field, Dictionary<string, Field> known)
    {
        const int ValuePattern = 10002;
        var id = known.Count.ToString();
        known[id] = field;
        var pattern = ComStub.Create<IUIAutomationValuePattern>((method, _) => throw new NotSupportedException(method));
        return new AutomationElement(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, args) => method switch
        {
            "GetCurrentPattern" or "GetCachedPattern" => (int)args[0]! == ValuePattern && field.Value is not null ? pattern : null,
            "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" or "GetCachedPropertyValueEx" => (int)args[0]! switch
            {
                30003 => 50004, // ControlType: Edit
                30005 => field.Name,
                30010 => true, // IsEnabled
                30011 => id, // AutomationId
                30019 => field.Password,
                30022 => false, // IsOffscreen
                30045 => field.Value!,
                _ => _automation.NotSupportedValue
            },
            _ => throw new NotSupportedException(method)
        })));
    }

    /// <summary>The root is w1e1, its first child w1e2.</summary>
    private ToolService Tools(params Field[] children)
    {
        var known = new Dictionary<string, Field>();
        var windows = new WindowEnumerator { IsDesktop = _ => false };
        var input = new InputSimulator(inputs => (uint)inputs.Length) { Foreground = () => Window };
        var snapshots = new UiaSnapshotBuilder
        {
            Attach = (_, _) => Element(new Field("root", null, false, children), known),
            ReadChildren = e => [.. known[e.AutomationId].Children.Select(child => Element(child, known))]
        };
        return new ToolService(_session, windows, snapshots, new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
        {
            Foreground = () => Window,
            Effects = new ActionEffects
            {
                Look = () => new DesktopView([Window], Window),
                Describe = all => all.Distinct().ToDictionary(w => w, w => new EffectWindow((int)w, "", "app")),
                CheckDesktop = () => { }
            }
        };
    }

    private static JsonObject Json(object result) => JsonNode.Parse(ToolResponse.Serialize(result))!.AsObject();

    private static JsonObject Snapshot(ToolService tools) => Json(tools.Snapshot(Window, "window", "control", includeOffscreen: false));

    private static JsonNode FirstChild(JsonNode snapshot) => snapshot["tree"]!["children"]![0]!;

    private static string[] Names(JsonNode node) => [.. node.AsObject().Select(p => p.Key)];

    [Theory] // AC-1, AC-4
    [InlineData(Limit)]
    [InlineData(Limit + 1)]
    [InlineData(500_000)]
    public void ASnapshot_ShortensValueAndName_AndSaysHowLongTheyAre(int length)
    {
        var node = FirstChild(Snapshot(Tools(new Field(Digits(length), "x" + Digits(length - 1)))));

        Assert.Equal(Digits(Limit), node["name"]!.ToString());
        Assert.Equal("x" + Digits(Limit - 1), node["value"]!.ToString());
        if (length == Limit)
            Assert.DoesNotContain("fullLength", Names(node));
        else
            Assert.Equal(new JsonObject { ["name"] = length, ["value"] = length }.ToJsonString(), node["fullLength"]!.ToJsonString());
    }

    [Fact] // AC-1
    public void OnlyTheLongField_IsNamed()
    {
        var tree = Snapshot(Tools(new Field("notes", Digits(Limit + 1)), new Field(Digits(Limit + 1), "short"), new Field("a", "b")))["tree"]!["children"]!;

        Assert.Equal("""{"value":1001}""", tree[0]!["fullLength"]!.ToJsonString());
        Assert.Equal("""{"name":1001}""", tree[1]!["fullLength"]!.ToJsonString());
        Assert.DoesNotContain("fullLength", Names(tree[2]!));
    }

    [Theory] // AC-1: an emoji is two units, and the cut never falls between them
    [InlineData(998, 1_000)]
    [InlineData(999, 999)]
    [InlineData(1_000, 1_000)]
    public void AnEmoji_IsNotSplit(int before, int kept)
    {
        var text = Digits(before) + char.ConvertFromUtf32(0x1F600) + "end";
        var node = FirstChild(Snapshot(Tools(new Field("field", text))));

        Assert.Equal(text[..kept], node["value"]!.ToString());
        Assert.Equal(text.Length, node["fullLength"]!["value"]!.GetValue<int>());
    }

    [Theory] // AC-1: the first element, those in the middle, the last one, and the one where the tree is cut
    [InlineData(3)]
    [InlineData(ToolService.MaxReturnedDepth + 5)]
    public void EveryLevel_IsShortened(int levels)
    {
        var field = new Field("last", Digits(Limit + 1));
        for (var i = 1; i < levels; i++)
            field = new Field("level", Digits(Limit + 1), false, field);
        var seen = 0;
        for (var node = FirstChild(Snapshot(Tools(field))); node is not null; node = node["children"]?[0], seen++)
        {
            Assert.Equal(Limit, node["value"]!.ToString().Length);
            Assert.Equal(Limit + 1, node["fullLength"]!["value"]!.GetValue<int>());
        }
        Assert.Equal(Math.Min(levels, ToolService.MaxReturnedDepth), seen);
    }

    [Fact] // AC-1
    public async Task ASnapshotAfterAnAction_IsShortenedToo()
    {
        var result = Json(await ToolCatalogRegistry.ExecuteToolAsync(Tools(new Field("field", Digits(Limit + 1))), "hotkey",
            new JsonObject { ["keys"] = "ctrl+a", ["includeSnapshot"] = true }));

        Assert.Equal(Limit, FirstChild(result["snapshotDelta"]!)["value"]!.ToString().Length);
        Assert.Equal(Limit + 1, FirstChild(result["snapshotDelta"]!)["fullLength"]!["value"]!.GetValue<int>());
    }

    [Theory] // AC-1, AC-4: it returns no value, so it says nothing about one
    [InlineData(Limit, false)]
    [InlineData(Limit + 1, true)]
    public void FindElement_ShortensTheName(int length, bool cut)
    {
        var found = Json(Tools(new Field(Digits(length), Digits(Limit + 1))).FindElement(Window, "role", "Edit", 0, "exact"));

        Assert.Equal(Digits(Limit), found["name"]!.ToString());
        Assert.Equal(cut ? ["ok", "ref", "role", "name", "fullLength", "matchCount"] : ["ok", "ref", "role", "name", "matchCount"], Names(found));
        if (cut)
            Assert.Equal("""{"name":1001}""", found["fullLength"]!.ToJsonString());
    }

    [Theory] // AC-2: the limit of get_text; the name stays whole, because this is the only way to read a long one
    [InlineData(10_000)]
    [InlineData(10_001)]
    public void GetProperties_ShortensTheValueAtTheLimitOfGetText(int length)
    {
        var tools = Tools(new Field(Digits(10_001), Digits(length)));
        var properties = Json(tools.GetProperties(FirstChild(Snapshot(tools))["ref"]!.ToString()));

        Assert.Equal(Digits(10_000), properties["value"]!.ToString());
        Assert.Equal(Digits(10_001), properties["name"]!.ToString());
        Assert.Equal(length > 10_000 ? """{"value":10001}""" : null, properties["fullLength"]?.ToJsonString());
    }

    [Fact] // AC-2: the way to the rest
    public void GetText_StillReadsTheRest()
    {
        var tools = Tools(new Field("field", Digits(Limit) + "the end"));
        Assert.Equal("the end", Json(tools.GetText(FirstChild(Snapshot(tools))["ref"]!.ToString(), Limit))["text"]!.ToString());
    }

    [Theory] // AC-3
    [InlineData("text", "contains", "needle")]
    [InlineData("text", "regex", "needle$")]
    [InlineData("name", "contains", "thread")]
    [InlineData("name", "exact", null)]
    public void TheSearch_ComparesTheWholeField(string by, string match, string? value)
    {
        var name = Digits(Limit) + "thread";
        var tools = Tools(new Field("other", "other"), new Field(name, Digits(Limit) + "needle"));
        var node = Snapshot(tools)["tree"]!["children"]![1]!;

        var found = Json(tools.FindElement(Window, by, value ?? name, 0, match));

        Assert.Equal(node["ref"]!.ToString(), found["ref"]!.ToString());
        Assert.Equal(1, found["matchCount"]!.GetValue<int>());
    }

    [Fact] // AC-4
    public void APasswordField_ShowsNeitherItsValueNorItsLength()
    {
        var tools = Tools(new Field("PIN", Digits(20_000), Password: true));
        var node = FirstChild(Snapshot(tools));
        var properties = Json(tools.GetProperties(node["ref"]!.ToString()));

        foreach (var shown in new[] { node, properties })
        {
            Assert.DoesNotContain("value", Names(shown));
            Assert.DoesNotContain("fullLength", Names(shown));
        }
    }

    public static TheoryData<string, string, int, bool> CutResults => new()
    {
        { "snapshot: { handle: HANDLE }", "$.tree", Limit, false },
        { "snapshot: { handle: HANDLE }", "$.tree", Limit, true },
        { "hotkey: { keys: ctrl+a, includeSnapshot: true }", "$.snapshotDelta", Limit, false },
        { "find_element: { handle: HANDLE, by: role, value: Edit, nth: 0 }", "$.name", Limit, true },
        { "get_properties: { ref: REF }", "$.value", 10_000, false }
    };

    [Theory] // AC-23: the cut leaves the first five characters of the secret
    [MemberData(nameof(CutResults))]
    public async Task APieceOfASecret_IsHidden(string step, string path, int limit, bool inName)
    {
        var text = new string('.', limit - 5) + Secret + " and more";
        var (vars, receipt) = await RunSteps(step, path, inName ? new Field(text, "v") : new Field("field", text));

        Assert.DoesNotContain("Tr0ub", receipt);
        Assert.DoesNotContain("Tr0ub", vars.ToJsonString());
        Assert.Contains("...***", vars["got"]!.ToJsonString());
        Assert.Contains("...***", vars["again"]!.ToString());
    }

    [Fact] // AC-23: a field that was not cut is not checked
    public async Task WithoutACut_NothingMoreIsHidden()
    {
        var (vars, _) = await RunSteps("snapshot: { handle: HANDLE }", "$.tree", new Field("field", "a Tr0ub"));
        Assert.Contains("a Tr0ub", vars["got"]!.ToJsonString());
    }

    /// <summary>Saves a result, puts it into the message of a checkpoint and into a text, and goes on after the checkpoint.</summary>
    private async Task<(JsonObject Vars, string Receipt)> RunSteps(string step, string path, Field field)
    {
        var tools = Tools(field);
        var known = FirstChild(Snapshot(tools))["ref"]!.ToString();
        var allowed = new WindowOwner(Window, 1, "allowed.exe", "Test", "Test");
        var provider = new WinGuiToolStepProvider(tools, _session, new WindowCapture()) { OwnerOf = _ => allowed, ForegroundOwner = () => allowed };
        var engine = new ScenarioEngine([provider], new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs") });
        var file = Path.Combine(_dir, "long.scenario.yaml");
        await File.WriteAllTextAsync(file, $$"""
            scenario: long
            target: { processes: [allowed.exe] }
            params:
              password: { type: string, secret: true }
            steps:
              - {{step.Replace("HANDLE", Window.ToString()).Replace("REF", known)}}
                save: { got: "{{path}}" }
              - log: "read ${got}"
              - checkpoint: { message: "go on with ${got}?" }
              - set: { again: "text ${got}" }
            """);
        var values = new Dictionary<string, JsonNode?> { ["password"] = Secret };
        var paused = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { Params = values, AllowWrites = true }, CancellationToken.None);
        Assert.True(paused.ResumeToken is not null, $"{paused.ErrorCode} {paused.ErrorMessage}");
        var receipt = await File.ReadAllTextAsync(paused.ReceiptPath!) + paused.CheckpointMessage + paused.Vars.ToJsonString();
        var outcome = await engine.ResumeAsync(paused.ResumeToken, true, values, CancellationToken.None);
        Assert.Equal(ScenarioStatus.Passed, outcome.Status);
        return (outcome.Vars, receipt + await File.ReadAllTextAsync(outcome.ReceiptPath!));
    }
}
