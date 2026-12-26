using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

// wgui-11fl1, wgui-hapkw: an incomplete or unreadable region, or an unreadable handle, must fail. Dropping it captures
// more than the caller asked for.
public sealed class ScreenshotRegionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wgui-11fl1-" + Guid.NewGuid().ToString("N"));

    public ScreenshotRegionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private ToolService Service()
    {
        var windows = new WindowEnumerator();
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture()) { CaptureRoot = _root };
    }

    private static JsonObject Args(string region, bool toFile)
    {
        var args = JsonNode.Parse(region)!.AsObject();
        if (toFile)
            args["outputPath"] = "shot.png";
        return args;
    }

    private Task<StepResult> Step(JsonObject args, bool dryRun) =>
        new WinGuiToolStepProvider(Service(), new SnapshotSession(new SystemClock()), new WindowCapture()) { CaptureRoot = _root }
            .ExecuteAsync(new StepInvocation("screenshot", args, dryRun, null, _root), CancellationToken.None);

    private string[] Files() => Directory.GetFiles(_root, "*", SearchOption.AllDirectories);

    public static TheoryData<string, bool, bool> BadRegions()
    {
        var regions = new List<string>
        {
            """{"regionX":0,"regionY":0,"regionWidth":8,"regionHeight":"8"}""",
            """{"regionX":0,"regionY":0,"regionWidth":true,"regionHeight":8}""",
            """{"regionX":"0","regionY":"0","regionWidth":"8","regionHeight":"8"}""",
            """{"regionX":{},"regionY":0,"regionWidth":8,"regionHeight":8}"""
        };
        // Every non-empty proper subset of the four parameters.
        string[] names = ["regionX", "regionY", "regionWidth", "regionHeight"];
        for (var mask = 1; mask < 15; mask++)
            regions.Add("{" + string.Join(",", names.Where((_, i) => (mask >> i & 1) == 1).Select(n => $"\"{n}\":8")) + "}");

        var data = new TheoryData<string, bool, bool>();
        foreach (var region in regions)
        foreach (var toFile in new[] { false, true })
        foreach (var dryRun in new[] { false, true })
            data.Add(region, toFile, dryRun);
        return data;
    }

    [Theory]
    [MemberData(nameof(BadRegions))]
    public async Task Execute_tool_refuses_a_bad_region(string region, bool toFile, bool dryRun)
    {
        var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", Args(region, toFile), dryRun);
        Assert.True(result.IsError);
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString());
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
        Assert.Empty(Files());
    }

    [Theory]
    [MemberData(nameof(BadRegions))]
    public async Task A_scenario_step_refuses_a_bad_region(string region, bool toFile, bool dryRun)
    {
        var result = await Step(Args(region, toFile), dryRun);
        Assert.False(result.Ok);
        Assert.Equal(ErrorCodes.InvalidArgument, result.ErrorCode);
        Assert.Empty(Files());
    }

    public static TheoryData<string, bool> GoodRegions() => new()
    {
        { "int", false }, { "int", true }, { "long", false }, { "long", true },
        { "double", false }, { "double", true }, { "decimal", false }, { "decimal", true }
    };

    [Theory]
    [MemberData(nameof(GoodRegions))]
    public async Task A_complete_region_of_any_number_type_is_used(string type, bool toFile)
    {
        JsonNode N(int n) => type switch
        {
            "int" => JsonValue.Create(n), "long" => JsonValue.Create((long)n),
            "double" => JsonValue.Create((double)n), _ => JsonValue.Create((decimal)n)
        };
        var args = new JsonObject { ["regionX"] = N(0), ["regionY"] = N(0), ["regionWidth"] = N(8), ["regionHeight"] = N(6) };
        if (toFile)
            args["outputPath"] = "shot.png";

        var step = await Step((JsonObject)args.DeepClone(), dryRun: false);
        Assert.True(step.Ok, step.ErrorMessage);
        Assert.Equal((8, 6), ((int)step.Output!["width"]!, (int)step.Output["height"]!));

        var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", args);
        var json = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.False(result.IsError, json.GetRawText());
        Assert.Equal((8, 6), (json.GetProperty("width").GetInt32(), json.GetProperty("height").GetInt32()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"regionX":null,"regionY":null,"regionWidth":null,"regionHeight":null}""")]
    public async Task No_region_is_still_allowed(string region)
    {
        var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", Args(region, toFile: false), dryRun: true);
        Assert.False(result.IsError);
        Assert.True((await Step(Args(region, toFile: true), dryRun: true)).Ok);
    }

    public static TheoryData<string, string, bool, bool> BadHandles()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var name in new[] { "handle", "hwnd", "windowHandle" })
        foreach (var value in new[] { "\"123\"", "\"\"", "\"0x1A\"", "true", "{}", "[1]" })
        foreach (var toFile in new[] { false, true })
        foreach (var dryRun in new[] { false, true })
            data.Add(name, value, toFile, dryRun);
        return data;
    }

    [Theory]
    [MemberData(nameof(BadHandles))]
    public async Task Execute_tool_refuses_an_unreadable_handle(string name, string value, bool toFile, bool dryRun)
    {
        var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", HandleArgs(name, value, toFile), dryRun);
        Assert.True(result.IsError);
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString());
        Assert.Empty(result.Content.OfType<ImageContentBlock>());
        Assert.Empty(Files());
    }

    [Theory]
    [MemberData(nameof(BadHandles))]
    public async Task A_scenario_step_refuses_an_unreadable_handle(string name, string value, bool toFile, bool dryRun)
    {
        var result = await Step(HandleArgs(name, value, toFile), dryRun);
        Assert.False(result.Ok);
        Assert.Equal(ErrorCodes.InvalidArgument, result.ErrorCode);
        Assert.Empty(Files());
    }

    /// <summary>No window has handle 1, so WindowGone proves that the handle was used and not dropped.</summary>
    [Theory]
    [InlineData("handle", "int")]
    [InlineData("handle", "long")]
    [InlineData("handle", "double")]
    [InlineData("handle", "decimal")]
    [InlineData("hwnd", "int")]
    [InlineData("windowHandle", "int")]
    [InlineData("window_handle", "int")]
    public async Task A_numeric_handle_is_used_under_every_name(string name, string type)
    {
        JsonNode value = type switch
        {
            "int" => JsonValue.Create(1), "long" => JsonValue.Create(1L), "double" => JsonValue.Create(1.0), _ => JsonValue.Create(1m)
        };
        foreach (var toFile in new[] { false, true })
        {
            var args = Args("{}", toFile);
            args[name] = value.DeepClone();
            Assert.Equal(ErrorCodes.WindowGone, (await Step((JsonObject)args.DeepClone(), dryRun: false)).ErrorCode);
            var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", args);
            Assert.Equal(ErrorCodes.WindowGone, Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString());
            Assert.Empty(Files());
        }
    }

    private static JsonObject HandleArgs(string name, string value, bool toFile)
    {
        var args = Args("{}", toFile);
        args[name] = JsonNode.Parse(value);
        return args;
    }

    private const string NullRegion = """{"regionX":0,"regionY":0,"regionWidth":8,"regionHeight":null}""";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_null_region_value_counts_as_missing(bool toFile, bool dryRun)
    {
        var result = await new Phase1Tools(Service()).ExecuteTool("screenshot", Args(NullRegion, toFile), dryRun);
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString());

        // In a scenario dry run, null can also be a value that only the real run knows.
        var step = await Step(Args(NullRegion, toFile), dryRun);
        Assert.Equal(dryRun, step.Ok);
        Assert.Equal(dryRun ? null : ErrorCodes.InvalidArgument, step.ErrorCode);
        Assert.Empty(Files());
    }

    /// <summary>Dry-runs a scenario in the real engine: the first step saves values, the second takes a screenshot with them.</summary>
    private Task<RunOutcome> DryRunScenario(string screenshotArgs) => DryRunStep($"screenshot: {{ {screenshotArgs} }}");

    private async Task<RunOutcome> DryRunStep(string step)
    {
        var dir = Directory.CreateTempSubdirectory("wgui-hapkw-").FullName;
        try
        {
            var options = new ScenarioEngineOptions { RunsDir = Path.Combine(dir, "runs") };
            options.ScenarioRoots.Add(dir);
            var provider = new WinGuiToolStepProvider(Service(), new SnapshotSession(new SystemClock()), new WindowCapture()) { CaptureRoot = _root };
            var path = Path.Combine(dir, "shot.scenario.yaml");
            File.WriteAllText(path, $$"""
                scenario: shot
                version: 1
                steps:
                  - id: list
                    list_windows: {}
                    save: { hwnd: "$.windows[0].handle", n: "$.windows[0].pid", win: "$.windows[0]" }
                  - {{step}}
                """);
            var outcome = await new ScenarioEngine([provider], options).RunAsync(
                ScenarioLoader.Load(path), new ScenarioRunOptions { DryRun = true, Params = new() }, CancellationToken.None);
            Assert.Empty(Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories));
            return outcome;
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("""handle: "${hwnd}" """)]
    [InlineData("""handle: "${hwnd}", outputPath: shot.png""")]
    [InlineData("""hwnd: "${hwnd}" """)]
    [InlineData("""windowHandle: "${hwnd}", outputPath: shot.png""")]
    [InlineData("""handle: "${win.handle}", outputPath: shot.png""")]
    [InlineData("""handle: "${steps.list.output.windows[0].handle}" """)]
    [InlineData("""regionX: "${n}", regionY: "${n}", regionWidth: "${n}", regionHeight: "${n}" """)]
    [InlineData("""regionX: "${n}", regionY: 0, regionWidth: 8, regionHeight: 8, outputPath: shot.png""")]
    [InlineData("""regionX: "${win.x}", regionY: 0, regionWidth: 8, regionHeight: 8""")]
    [InlineData("""regionX: "${n + 10}", regionY: "${10 + n}", regionWidth: 8, regionHeight: 8""")]
    [InlineData("""regionX: "${win.x + 10}", regionY: "${10 + win.y}", regionWidth: 8, regionHeight: 8, outputPath: shot.png""")]
    [InlineData("""regionX: "${win.x}", regionY: 0, regionWidth: 8, regionHeight: 8, outputPath: shot.png""")]
    public async Task A_scenario_dry_run_accepts_values_that_only_the_real_run_knows(string args)
    {
        var outcome = await DryRunScenario(args);
        Assert.True(outcome.Status == ScenarioStatus.Passed, $"{outcome.Status}: {outcome.ErrorCode} {outcome.ErrorMessage}");
    }

    [Theory]
    [InlineData("handle: abc")]
    [InlineData("""hwnd: "123", outputPath: shot.png""")]
    [InlineData("""regionX: "${n}" """)]
    [InlineData("""regionX: "${n}", regionY: 0, regionWidth: 8, outputPath: shot.png""")]
    [InlineData("""regionX: "${n}", regionY: 0, regionWidth: 8, regionHeight: wide""")]
    public async Task A_scenario_dry_run_still_refuses_a_mistake_in_the_scenario(string args)
    {
        var outcome = await DryRunScenario(args);
        Assert.Equal(ScenarioStatus.Failed, outcome.Status);
        Assert.Equal(ErrorCodes.InvalidArgument, outcome.ErrorCode);
    }

    /// <summary>wgui-2x3n5: the region of wait_for is read in the same way.</summary>
    [Theory]
    [InlineData("""regionX: "${win.x}", regionY: 0, regionWidth: 8, regionHeight: 8""", true)]
    [InlineData("""regionX: "${win.x}", regionY: 0, regionWidth: 8""", false)]
    [InlineData("""regionX: "${win.x}", regionY: 0, regionWidth: 8, regionHeight: wide""", false)]
    public async Task A_scenario_dry_run_checks_the_region_of_wait_for(string region, bool valid)
    {
        var outcome = await DryRunStep($"wait_for: {{ handle: \"${{hwnd}}\", condition: region-stable, {region} }}");
        Assert.Equal(valid ? ScenarioStatus.Passed : ScenarioStatus.Failed, outcome.Status);
        Assert.Equal(valid ? null : ErrorCodes.InvalidArgument, outcome.ErrorCode);
    }

    [Theory]
    [InlineData("""{"handle":"<dry-run:hwnd>"}""")]
    [InlineData("""{"regionX":"<dry-run:n>","regionY":0,"regionWidth":8,"regionHeight":8}""")]
    public async Task A_placeholder_is_refused_outside_a_scenario_dry_run(string json)
    {
        foreach (var toFile in new[] { false, true })
        {
            Assert.Equal(ErrorCodes.InvalidArgument, (await Step(Args(json, toFile), dryRun: false)).ErrorCode);
            foreach (var dryRun in new[] { false, true })
                Assert.True((await new Phase1Tools(Service()).ExecuteTool("screenshot", Args(json, toFile), dryRun)).IsError);
        }
        Assert.Empty(Files());
    }
}
