using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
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
/// ADR-0005. Harmless when a check is missing: SendInput is replaced, every handle and ref is unknown, pointer tools get no
/// coordinates and launch_app no path.
/// </summary>
public sealed class ReadOnlyModeTests : IDisposable
{
    private const int NoWindow = 0x7FFFFF01;
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-ro-").FullName;
    private readonly UiaDispatcher _worker = new();
    private readonly FakeProvider _fake = new();
    private int _sent;

    public void Dispose()
    {
        _worker.Dispose();
        Directory.Delete(_dir, true);
    }

    private ToolService Tools(bool readOnly = true)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { Foreground = () => 0 };
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture(), _worker,
            options: new WinGuiCoreOptions { ReadOnly = readOnly });
    }

    private static IEnumerable<string> WriteTools => ToolCatalogRegistry.ToolNames.Where(ToolCatalogRegistry.IsWriteTool);

    public static TheoryData<string> EveryWriteTool => new(WriteTools);

    public static TheoryData<string> EveryReadingTool =>
        new(ToolCatalogRegistry.ToolNames.Where(n => !ToolCatalogRegistry.IsWriteTool(n) && n != "execute_tool"));

    /// <summary>Everything a tool may ask for, and nothing that exists.</summary>
    private static JsonObject UnknownTargets() => new()
    {
        ["handle"] = NoWindow, ["ref"] = "w9999e1", ["sourceRef"] = "w9999e1", ["targetRef"] = "w9999e2",
        ["text"] = "a", ["value"] = "a", ["keys"] = "ctrl+a", ["key"] = "a", ["state"] = "normal", ["direction"] = "down"
    };

    private static void AssertRefused(ToolException ex, string tool)
    {
        Assert.Equal(ErrorCodes.WritesNotAllowed, ex.Error.Code);
        Assert.Contains($"'{tool}' was not run", ex.Error.Message);
        Assert.Equal(true, ex.Error.Details!["readOnlyServer"]);
        Assert.Equal("WINGUI_READ_ONLY", ex.Error.Details["setting"]);
        Assert.False(ex.Error.Details.ContainsKey("outcomeUnknown"));
    }

    // ------------------------------------------------------------- the setting

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("0", false)]
    [InlineData("False", false)]
    [InlineData("OFF", false)]
    [InlineData("no", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("On", true)]
    [InlineData(" yes ", true)]
    [InlineData("ture", true, true)]
    [InlineData("2", true, true)]
    [InlineData("disabled", true, true)]
    public void TheSetting_IsOnUnlessItClearlySaysOff(string? value, bool on, bool warns = false)
    {
        Assert.Equal(on, ReadOnlyMode.IsOn(value));
        var warning = ReadOnlyMode.WarningFor(value);
        Assert.Equal(warns, warning is not null);
        if (warns)
            Assert.Contains($"WINGUI_READ_ONLY has the unknown value '{value}'", warning);
    }

    /// <summary>For a host that sets it in code.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOption_ReachesTheToolsAndTheEngine(bool readOnly)
    {
        using var services = new ServiceCollection().AddWinGuiCore(o => o.ReadOnly = readOnly).AddScenarioEngine().BuildServiceProvider();
        Assert.Equal(readOnly, services.GetRequiredService<ToolService>().ReadOnly);
        Assert.Equal(readOnly, services.GetRequiredService<ScenarioEngine>().Options.ReadOnly);
    }

    // ------------------------------------------------------------- the tools

    [Fact]
    public void TheWriteTools_AreThese() => Assert.Equal(
        ["click", "close_window", "collapse", "drag", "expand", "focus_window", "hotkey", "launch_app", "press_key", "scroll", "select",
            "set_value", "set_window_state", "toggle", "type_text"],
        WriteTools.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(EveryWriteTool))]
    public void ADirectCall_IsRefused(string tool)
    {
        AssertRefused(Assert.Throws<ToolException>(() => ToolCatalogRegistry.DispatchSync(Tools(), tool, UnknownTargets())), tool);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(EveryWriteTool))]
    public async Task ExecuteTool_IsRefused_UnderEveryNameAndWithAnyArguments(string tool)
    {
        var tools = Tools();
        var aliases = JsonSerializer.SerializeToNode(ToolCatalogRegistry.DescribeTool(tool))!["aliases"]!.AsArray().Select(a => a!.ToString());
        foreach (var name in new[] { tool, tool.ToUpperInvariant(), "wingui." + tool }.Concat(aliases))
            foreach (var arguments in new[] { null, new JsonObject(), UnknownTargets(), new JsonObject { ["hwnd"] = 1, ["handle"] = 2 } })
                foreach (var dryRun in new[] { false, true })
                {
                    var ex = await Assert.ThrowsAsync<ToolException>(() => ToolCatalogRegistry.ExecuteToolAsync(tools, name, arguments, dryRun));
                    Assert.True(ex.Error.Code == ErrorCodes.WritesNotAllowed, $"{name} {arguments?.ToJsonString()} {dryRun}: {ex.Error.Code}");
                    Assert.Equal(true, ex.Error.Details!["readOnlyServer"]);
                }
        Assert.Equal(0, _sent);
    }

    /// <summary>From the plugin manifests, which <c>describe_tool</c> does not list as aliases of the tool.</summary>
    [Theory]
    [InlineData("Button.Click", "click")]
    [InlineData("Edit.TypeText", "type_text")]
    public async Task ExecuteTool_IsRefused_UnderAPluginAlias(string alias, string tool)
    {
        Assert.Equal(tool, ToolCatalogRegistry.ResolveToolAndArguments(alias, null).ResolvedTool);
        AssertRefused(await Assert.ThrowsAsync<ToolException>(() => ToolCatalogRegistry.ExecuteToolAsync(Tools(), alias)), tool);
    }

    [Theory]
    [MemberData(nameof(EveryWriteTool))]
    public void WithTheModeOff_NothingIsRefusedForIt(string tool)
    {
        var ex = Assert.Throws<ToolException>(() => ToolCatalogRegistry.DispatchSync(Tools(readOnly: false), tool, UnknownTargets()));
        Assert.NotEqual(ErrorCodes.WritesNotAllowed, ex.Error.Code);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(EveryReadingTool))]
    public async Task AToolThatReads_GivesTheSameAsWithTheModeOff(string tool)
    {
        var arguments = UnknownTargets();
        arguments["condition"] = "element-exists";
        arguments["target"] = "nothing";
        arguments["timeoutMs"] = 0;
        arguments["query"] = "nothing-like-this";
        arguments["tool"] = "snapshot";
        arguments["by"] = "name";
        async Task<string> Outcome(bool readOnly)
        {
            try
            {
                await ToolCatalogRegistry.ExecuteToolAsync(Tools(readOnly), tool, arguments);
                return "ok";
            }
            catch (ToolException ex)
            {
                return ex.Error.Code;
            }
        }
        var outcome = await Outcome(readOnly: true);
        Assert.NotEqual(ErrorCodes.WritesNotAllowed, outcome);
        Assert.Equal(await Outcome(readOnly: false), outcome);
    }

    [Fact]
    public void TheCatalogAndTheMcpAnnotations_AgreeOnWhatReads()
    {
        var annotated = typeof(Phase1Tools).GetMethods().Select(m => m.GetCustomAttribute<McpServerToolAttribute>()).Where(a => a is not null)
            .ToDictionary(a => a!.Name!, a => a!.ReadOnly);
        Assert.Equal(ToolCatalogRegistry.ToolNames.Order(StringComparer.Ordinal), annotated.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, readOnly) in annotated)
            Assert.Equal(readOnly, JsonSerializer.SerializeToNode(ToolCatalogRegistry.DescribeTool(name))!["readOnly"]!.GetValue<bool>());
    }

    // ------------------------------------------------------------- what the agent sees

    [Theory]
    [InlineData("click")]
    [InlineData("type text into a window")]
    [InlineData("ValuePattern.Value")]
    [InlineData("text")]
    [InlineData("window")]
    public async Task SearchTools_NamesNoToolThatIsRefused(string query)
    {
        async Task<List<string>> Found(bool readOnly)
        {
            var result = JsonNode.Parse(ToolResponse.Serialize(await ToolCatalogRegistry.ExecuteToolAsync(Tools(readOnly), "search_tools",
                new JsonObject { ["query"] = query, ["limit"] = 50 })))!;
            return result["tools"]!.AsArray().Select(t => t!["name"]!.ToString())
                .Concat(result["fieldMatches"]!.AsArray().SelectMany(f => f!["supportedTools"]!.AsArray()).Select(t => t!.ToString())).ToList();
        }
        Assert.Contains(await Found(readOnly: false), ToolCatalogRegistry.IsWriteTool);
        var found = await Found(readOnly: true);
        Assert.Equal(query == "click", found.Count == 0); // nothing that reads fits that one
        Assert.DoesNotContain(found, ToolCatalogRegistry.IsWriteTool);
    }

    [Fact]
    public async Task DescribeTool_MarksOnlyAToolThatIsRefused()
    {
        async Task<JsonNode> Describe(string tool, bool readOnly) => JsonNode.Parse(ToolResponse.Serialize(
            await ToolCatalogRegistry.ExecuteToolAsync(Tools(readOnly), "describe_tool", new JsonObject { ["tool"] = tool })))!;

        var refused = (await Describe("InvokePattern.Invoke", readOnly: true)).AsObject();
        Assert.Equal("click", refused["name"]!.ToString());
        Assert.False(refused["available"]!.GetValue<bool>());
        refused.Remove("available");
        Assert.Equal((await Describe("InvokePattern.Invoke", readOnly: false)).ToJsonString(), refused.ToJsonString());
        foreach (var tool in new[] { "snapshot", "execute_tool" })
            Assert.Equal((await Describe(tool, readOnly: false)).ToJsonString(), (await Describe(tool, readOnly: true)).ToJsonString());
    }

    // ------------------------------------------------------------- scenarios

    private ScenarioEngine Engine(bool readOnly = true)
    {
        var options = new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs"), ReadOnly = readOnly };
        options.ScenarioRoots.Add(_dir);
        return new ScenarioEngine([_fake, new WinGuiToolStepProvider(Tools(readOnly), new SnapshotSession(new SystemClock()), new WindowCapture())], options);
    }

    private ScenarioDocument Write(string name, string body)
    {
        var path = Path.Combine(_dir, name + ".scenario.yaml");
        File.WriteAllText(path, $"scenario: {name}\n{body}");
        return ScenarioLoader.Load(path);
    }

    private static Task<RunOutcome> Run(ScenarioEngine engine, ScenarioDocument doc, bool allowWrites = false, bool dryRun = false) =>
        engine.RunAsync(doc, new ScenarioRunOptions { AllowWrites = allowWrites, DryRun = dryRun }, CancellationToken.None);

    [Theory]
    [InlineData("fake.write", "steps:\n  - fake.write: { value: 1 }\n")]
    [InlineData("fake.write", "steps:\n  - fake.write: { value: \"${vars.missing.deep}\" }\n")]
    [InlineData("fake.write", "steps:\n  - fake.write: { value: 1 }\n    retry: { attempts: 3, backoffMs: 1 }\n")]
    [InlineData("fake.write", "steps:\n  - wait_until: { do: { fake.write: { value: 1 } }, until: 'false', timeoutMs: 50, intervalMs: 1 }\n")]
    [InlineData("hotkey", "target: { processes: [no-such-app.exe] }\nsteps:\n  - hotkey: { keys: ctrl+a, handle: 2147483393 }\n")]
    [InlineData("type_text", "steps:\n  - type_text: {}\n")]
    public async Task AWriteStep_StopsTheRun(string step, string body)
    {
        var outcome = await Run(Engine(), Write("writes", body));
        Assert.Equal((ScenarioStatus.Blocked, 2, ScenarioErrorCodes.WritesNotAllowed), (outcome.Status, outcome.ExitCode, outcome.ErrorCode));
        Assert.Contains($"read-only, so '{step}' was not run", outcome.ErrorMessage);
        Assert.Empty(_fake.Calls);
        Assert.Equal(0, _sent);
        Assert.DoesNotContain("retries", File.ReadAllText(outcome.ReceiptPath!));
    }

    [Fact]
    public async Task ACalledScenario_IsStoppedToo()
    {
        Write("child", "steps:\n  - fake.write: { value: 1 }\n");
        Assert.Equal(ScenarioStatus.Blocked, (await Run(Engine(), Write("parent", "steps:\n  - call: { scenario: child }\n  - fake.read: {}\n"))).Status);
        Assert.Empty(_fake.Calls);

        var goesOn = await Run(Engine(), Write("parent2", "steps:\n  - call: { scenario: child }\n    continueOnError: true\n  - fake.read: {}\n"));
        Assert.Equal(ScenarioStatus.Passed, goesOn.Status);
        Assert.Equal("read", Assert.Single(_fake.Calls).Name);
    }

    [Fact]
    public async Task AScenarioThatOnlyReads_Runs()
    {
        Assert.Equal(ScenarioStatus.Passed, (await Run(Engine(), Write("reads", "steps:\n  - fake.read: {}\n"))).Status);
        Assert.Single(_fake.Calls);
    }

    [Fact]
    public async Task ARunWithAllowWrites_IsRefusedBeforeItLeavesAnything()
    {
        var doc = Write("reads", "steps:\n  - fake.read: {}\n");
        var ex = await Assert.ThrowsAsync<ScenarioException>(() => Run(Engine(), doc, allowWrites: true));
        Assert.Equal(ScenarioErrorCodes.WritesNotAllowed, ex.Code);
        Assert.Contains("run it without allowWrites", ex.Message);
        Assert.Equal(true, ex.Details!["readOnlyServer"]);
        Assert.Empty(_fake.Calls);
        Assert.False(Directory.Exists(Path.Combine(_dir, "runs")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADryRun_PassesForEveryStep(bool allowWrites)
    {
        var doc = Write("dry", "steps:\n  - fake.write: { value: 1 }\n  - hotkey: { keys: ctrl+a }\n");
        Assert.Equal(ScenarioStatus.Passed, (await Run(Engine(), doc, allowWrites, dryRun: true)).Status);
        Assert.True(Assert.Single(_fake.Calls).DryRun);
        Assert.Equal(0, _sent);
    }

    [Fact]
    public async Task APausedRunWithAllowWrites_WaitsForANormalServer()
    {
        var normal = Engine(readOnly: false);
        var paused = await Run(normal, Write("paused", "steps:\n  - checkpoint: go?\n  - fake.write: { value: 7 }\n"), allowWrites: true);

        var ex = await Assert.ThrowsAsync<ScenarioException>(() => Engine().ResumeAsync(paused.ResumeToken!, approve: true, null, CancellationToken.None));
        Assert.Equal(ScenarioErrorCodes.WritesNotAllowed, ex.Code);
        Assert.Contains("The token stays valid until " + DateTime.UtcNow.AddHours(12).ToString("yyyy-MM-dd"), ex.Message);
        Assert.Empty(_fake.Calls);

        Assert.Equal(ScenarioStatus.Passed, (await normal.ResumeAsync(paused.ResumeToken!, approve: true, null, CancellationToken.None)).Status);
        Assert.Equal(7, _fake.Value);
    }

    [Fact]
    public async Task APausedRunWithAllowWrites_CanBeRejected()
    {
        var paused = await Run(Engine(readOnly: false), Write("paused", "steps:\n  - checkpoint: go?\n  - fake.write: { value: 7 }\n"), allowWrites: true);
        Assert.Equal(ScenarioStatus.Aborted, (await Engine().ResumeAsync(paused.ResumeToken!, approve: false, null, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task APausedRunWithoutAllowWrites_GoesOn()
    {
        var engine = Engine();
        var paused = await Run(engine, Write("paused", "steps:\n  - checkpoint: go?\n  - fake.read: {}\n"));
        Assert.Equal(ScenarioStatus.Passed, (await engine.ResumeAsync(paused.ResumeToken!, approve: true, null, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task TheCommandLine_ReturnsTwo()
    {
        var doc = Write("cli", "steps:\n  - checkpoint: go?\n  - fake.write: { value: 7 }\n");
        var output = new StringWriter();
        Assert.Equal(2, await ScenarioCommands.RunCliAsync(Engine(), ["run", doc.SourcePath, "--allow-writes"], output, CancellationToken.None));

        var paused = await Run(Engine(readOnly: false), doc, allowWrites: true);
        Assert.Equal(2, await ScenarioCommands.RunCliAsync(Engine(), ["resume", paused.ResumeToken!], output, CancellationToken.None));
        Assert.Contains("WritesNotAllowed", output.ToString());
    }
}
