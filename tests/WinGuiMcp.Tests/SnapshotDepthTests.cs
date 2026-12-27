using System.Text.Json;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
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
/// JSON readers and writers stop at 64 levels, and every level of the tree takes two. A window that is nested deeper must
/// still give a snapshot, and an action must not fail because of the tree in its result.
/// Headless: the window is made up of 40 elements, each inside the one before, and SendInput is replaced.
/// </summary>
public sealed class SnapshotDepthTests : IDisposable
{
    private const int Levels = 40;
    private static readonly int Window = (int)NativeMethods.GetDesktopWindow(); // always there; nothing of it is read
    private readonly UIA3Automation _automation = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-depth-").FullName;
    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly ToolService _tools;
    private readonly UiaSnapshotBuilder _snapshots;
    private int _sent;

    public SnapshotDepthTests()
    {
        UiaWarmUp.Once();
        var windows = new WindowEnumerator { IsDesktop = _ => false };
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { Foreground = () => Window };
        var snapshots = _snapshots = new UiaSnapshotBuilder
        {
            Attach = (_, _) => Level(0),
            ReadChildren = e => int.Parse(e.Name) is var level && level + 1 < Levels ? [Level(level + 1)] : []
        };
        _tools = new ToolService(_session, windows, snapshots, new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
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

    public void Dispose()
    {
        _automation.Dispose();
        Directory.Delete(_dir, true);
    }

    /// <summary>A slider, because its patternValues are what nests deepest in a node. Its name is its level.</summary>
    private AutomationElement Level(int level)
    {
        const int RangeValuePattern = 10003;
        var range = ComStub.Create<IUIAutomationRangeValuePattern>((method, _) => throw new NotSupportedException(method));
        var native = ComStub.Create<IUIAutomationElement>((method, args) => method switch
        {
            "GetCurrentPattern" or "GetCachedPattern" => (int)args[0]! == RangeValuePattern ? range : null,
            "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" or "GetCachedPropertyValueEx" => (int)args[0]! switch
            {
                30003 => 50015, // ControlType: Slider
                30005 => level.ToString(), // Name
                30010 => true, // IsEnabled
                30019 or 30022 or 30048 => false, // IsPassword, IsOffscreen, RangeValue.IsReadOnly
                30047 or 30049 or 30050 or 30051 or 30052 => 1d, // RangeValue: value, minimum, maximum, large and small change
                _ => _automation.NotSupportedValue
            },
            _ => throw new NotSupportedException(method)
        });
        return new AutomationElement(new UIA3FrameworkAutomationElement(_automation, native));
    }

    /// <summary>The whole message, as the server sends it and a client with the usual limit reads it.</summary>
    private static JsonNode Send(CallToolResult result)
    {
        Assert.False(result.IsError, result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
        var response = new JsonRpcResponse { Id = new RequestId(1), Result = JsonSerializer.SerializeToNode(result, McpJsonUtilities.DefaultOptions) };
        return JsonNode.Parse(JsonSerializer.Serialize<JsonRpcMessage>(response, McpJsonUtilities.DefaultOptions))!["result"]!["structuredContent"]!;
    }

    /// <summary>The marks of the last element: a ref that leads on, and no mark when nothing was left out.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void OnlyAnElementWhoseChildrenAreLeftOut_IsMarked(int levels, bool marked)
    {
        UemNode Node(int left) => new() { Ref = $"w1e{4 - left}", Source = "uia", Role = "Pane", States = ["focused"], Children = left == 0 ? null : [Node(left - 1)] };
        var whole = Node(3);

        var cut = whole.CutAt(levels);

        while (cut.Children is { } children)
            cut = children[0];
        Assert.Equal($"w1e{levels + 1}", cut.Ref);
        Assert.Equal(marked ? ["focused", "truncated"] : ["focused"], cut.States);
        Assert.Equal(["focused"], whole.Children![0].Children![0].States!); // the ref table keeps the original
    }

    private static List<JsonNode> Path(JsonNode tree)
    {
        var path = new List<JsonNode> { tree };
        while (path[^1]["children"] is { } children)
            path.Add(children[0]!);
        return path;
    }

    private static void AssertCut(JsonNode tree)
    {
        var path = Path(tree);
        Assert.Equal(ToolService.MaxReturnedDepth + 1, path.Count);
        Assert.Contains("truncated", path[^1]["states"]!.AsArray().Select(s => (string)s!));
        Assert.DoesNotContain(path[..^1], node => node["states"] is not null);
        Assert.Equal(1, (double)path[^1]["patternValues"]!["rangeValue"]!["value"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeepWindow_GivesASnapshotThatSaysWhereItWasCut(bool throughExecuteTool)
    {
        var tools = new Phase1Tools(_tools);

        var first = Send(throughExecuteTool
            ? await tools.ExecuteTool("snapshot", new JsonObject { ["handle"] = Window })
            : await tools.Snapshot(Window));

        AssertCut(first["tree"]!);
    }

    /// <summary>The way to the rest that the documentation gives.</summary>
    [Fact]
    public async Task TheRest_ComesWithRootRef()
    {
        var tools = new Phase1Tools(_tools);
        var last = Path(Send(await tools.Snapshot(Window))["tree"]!)[^1];

        var rest = Path(Send(await tools.Snapshot(Window, rootRef: (string)last["ref"]!))["tree"]!);

        Assert.Equal((string)last["name"]!, (string)rest[0]["name"]!);
        Assert.Equal((Levels - 1).ToString(), (string)rest[^1]["name"]!);
        Assert.Null(rest[^1]["states"]);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(100, ToolService.MaxReturnedDepth)]
    public async Task MaxDepth_CanOnlyMakeTheTreeSmaller(int asked, int given) =>
        Assert.Equal(given + 1, Path(Send(await new Phase1Tools(_tools).Snapshot(Window, maxDepth: asked))["tree"]!).Count);

    [Fact]
    public async Task AnActionOnADeepWindow_StillReportsThatItWasDone()
    {
        var result = Send(await new Phase1Tools(_tools).Hotkey("ctrl+a", includeSnapshot: true));

        Assert.True((bool)result["ok"]!);
        AssertCut(result["snapshotDelta"]!["tree"]!);
    }

    /// <summary>The deepest place for a tree: a step that saves its whole result, through a checkpoint and the receipt.</summary>
    [Fact]
    public async Task AScenario_CanSaveTheResultOfAnActionOnADeepWindow()
    {
        var allowed = new WindowOwner(Window, 1, "allowed.exe", "Test", "Test");
        var provider = new WinGuiToolStepProvider(_tools, _session, new WindowCapture()) { OwnerOf = _ => allowed, ForegroundOwner = () => allowed };
        var engine = new ScenarioEngine([provider], new ScenarioEngineOptions { RunsDir = System.IO.Path.Combine(_dir, "runs") });
        var file = System.IO.Path.Combine(_dir, "deep.scenario.yaml");
        File.WriteAllText(file, """
            scenario: deep
            target: { processes: [allowed.exe] }
            steps:
              - hotkey: { keys: ctrl+a, includeSnapshot: true }
                id: press
                save: { all: "$" }
              - checkpoint: { message: "Go on?" }
              - set: { done: true }
            """);

        var paused = Send(McpResults.Create(await ScenarioCommands.RunAsync(engine, file, null, dryRun: false, allowWrites: true, CancellationToken.None)));
        AssertCut(paused["vars"]!["all"]!["snapshotDelta"]!["tree"]!);

        var finished = Send(McpResults.Create(await ScenarioCommands.ResumeAsync(engine, (string)paused["resumeToken"]!, approve: true, null, CancellationToken.None)));
        AssertCut(finished["vars"]!["all"]!["snapshotDelta"]!["tree"]!);
        Assert.NotNull(JsonNode.Parse(File.ReadAllText((string)finished["receipt"]!)));
    }

    /// <summary>It searches the latest snapshot, which holds more than the result showed, or takes one itself.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FindElement_StillFindsWhatTheResultLeavesOut(bool afterSnapshot)
    {
        if (afterSnapshot)
            _tools.Snapshot(Window, "window", "control", includeOffscreen: false);

        var found = JsonSerializer.SerializeToNode(_tools.FindElement(Window, "name", (ToolService.MaxReturnedDepth + 5).ToString(), 0, "exact"))!;

        Assert.Equal("32", (string)found["name"]!);
        Assert.Equal(1, (int)found["matchCount"]!);
    }

    /// <summary>As wait_for does with the element it found: that must neither count twice nor stand in for a snapshot.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FindElement_CountsWhatTheSnapshotHolds_AfterAWait(bool afterSnapshot)
    {
        if (afterSnapshot)
            _tools.Snapshot(Window, "window", "control", includeOffscreen: false);
        var waited = _snapshots.RegisterElement(_session, Window, Level(5)).Ref;

        var found = JsonNode.Parse(ToolResponse.Serialize(_tools.FindElement(Window, "role", "Slider", 0, "exact")))!;
        Assert.Equal(33, (int)found["matchCount"]!); // the root and 32 levels below it, the default depth
        Assert.NotEqual(waited, (string)found["ref"]!);
    }

    /// <summary>The default is the first match, so the result says that there are more. nth goes up to that number.</summary>
    [Fact]
    public void FindElement_SaysHowManyMatched()
    {
        JsonNode Find(int nth) => JsonNode.Parse(ToolResponse.Serialize(_tools.FindElement(Window, "name", "1", nth, "contains")))!;

        var count = (int)Find(0)["matchCount"]!;

        Assert.True(count > 1);
        Assert.Equal(count, (int)Find(count - 1)["matchCount"]!);
        Assert.NotEqual((string)Find(0)["ref"]!, (string)Find(count - 1)["ref"]!);
        Assert.Equal(ErrorCodes.Ambiguous, Assert.Throws<ToolException>(() => Find(count)).Error.Code);
    }
}
