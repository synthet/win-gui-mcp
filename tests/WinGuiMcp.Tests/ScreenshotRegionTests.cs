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
            """{"regionX":0,"regionY":0,"regionWidth":8,"regionHeight":null}""",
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
}
