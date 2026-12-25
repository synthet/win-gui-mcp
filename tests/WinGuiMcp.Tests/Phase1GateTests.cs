using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

[CollectionDefinition("Phase1Gate", DisableParallelization = true)]
public sealed class Phase1GateCollection : ICollectionFixture<Phase1GateCollection>;

[Collection("Phase1Gate")]
public class Phase1GateTests
{
    [Fact]
    public void CalculatorGate_LaunchSnapshotAndListWindows()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchCalculator(tools.Service, launchedApp);
        var snapshot = tools.Service.Snapshot(handle, "window", "control", false);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.SnapshotId));
        Assert.NotNull(snapshot.Tree);
        Assert.Equal("uia", snapshot.Tree.Source);

        var windows = tools.Service.ListWindows(null, includeMinimized: true);
        var windowsJson = JsonSerializer.Serialize(windows);
        using var windowsDoc = JsonDocument.Parse(windowsJson);
        Assert.True(windowsDoc.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void CalculatorGate_ArithmeticFlow2Plus3Equals5()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchCalculator(tools.Service, launchedApp);
        GateTestHelpers.TryFocus(tools.Service, handle);

        foreach (var button in new[] { "num2Button", "plusButton", "num3Button", "equalButton" })
        {
            var found = GateTestHelpers.WaitFor(tools.Service, handle, "automationId", button);
            GateTestHelpers.AssertResponseOk(tools.Service.Click(found.Ref, null, null, "left", 1, includeSnapshot: false));
        }

        // The display itself: a "5" anywhere in the window would also be the button.
        var display = "";
        if (!GateTestHelpers.WaitUntil(() => GateTestHelpers.ShowsNumber(
                display = GateTestHelpers.FindNow(tools.Service, handle, "automationId", "CalculatorResults")?.Name ?? "", "5"), 3000))
            GateTestHelpers.Fail(tools.Service, handle, "calculator-wrong-result", $"The display should show 5; its name is '{display}'.");
    }

    [Fact]
    public void CalculatorGate_SnapshotTokenBudget()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchCalculator(tools.Service, launchedApp);
        GateTestHelpers.TryFocus(tools.Service, handle);
        var snapshot = tools.Service.Snapshot(handle, "window", "control", includeOffscreen: false);
        var treeJson = ToolResponse.Serialize(snapshot.Tree);

        // Informational Phase 1 metric from docs/phases.md (< 8k tokens ~ 32k chars heuristic).
        Assert.True(treeJson.Length < 64_000, $"Calculator tree JSON length {treeJson.Length} exceeds budget heuristic.");
    }
}

public sealed class DisposableToolService : IDisposable
{
    public ToolService Service { get; }
    private readonly UiaSnapshotBuilder _snapshotBuilder;

    public DisposableToolService(ToolService service, UiaSnapshotBuilder snapshotBuilder)
    {
        Service = service;
        _snapshotBuilder = snapshotBuilder;
    }

    public void Dispose() => _snapshotBuilder.Dispose();
}

public static class TestServiceFactoryExtensions
{
    public static DisposableToolService CreateDisposable()
    {
        var snapshotBuilder = new UiaSnapshotBuilder();
        var windowEnumerator = new Platform.WindowEnumerator();
        var service = new ToolService(
            new Session.SnapshotSession(new Platform.SystemClock()),
            windowEnumerator,
            snapshotBuilder,
            new Action.PatternExecutor(new Action.InputSimulator(), windowEnumerator),
            new Action.InputSimulator(),
            new Capture.WindowCapture());

        return new DisposableToolService(service, snapshotBuilder);
    }
}
