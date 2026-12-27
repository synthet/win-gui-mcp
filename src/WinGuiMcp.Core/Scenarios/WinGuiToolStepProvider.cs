using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Scenarios;

/// <summary>
/// Exposes every win-gui tool (tools.md) as a scenario step under its own name, dispatched through
/// <see cref="ToolCatalogRegistry.ExecuteToolAsync"/> so aliases and argument normalisation match execute_tool.
/// Actuating steps pass <see cref="TargetGuard"/> first. <c>screenshot</c> with <c>outputPath</c> writes a PNG
/// instead of returning base64, confined by <see cref="CapturePaths.ResolveScenarioOutput"/>: relative paths stay in the
/// run directory, absolute paths must lie inside <see cref="CaptureRoot"/>.
/// </summary>
public sealed class WinGuiToolStepProvider : IScenarioStepProvider
{
    private static readonly HashSet<string> NotSteps = new(StringComparer.Ordinal) { "search_tools", "describe_tool", "execute_tool" };

    private readonly ToolService _tools;
    private readonly SnapshotSession _session;
    private readonly WindowCapture _capture;

    public WinGuiToolStepProvider(ToolService tools, SnapshotSession session, WindowCapture capture)
    {
        _tools = tools;
        _session = session;
        _capture = capture;
    }

    /// <summary>Absolute scenario screenshot paths must lie inside this folder.</summary>
    public string CaptureRoot { get; init; } = CapturePaths.DefaultRoot;

    // Replaced by tests, which must not depend on the windows of the desktop.
    internal Func<nint, WindowOwner> OwnerOf { get; init; } = WindowOwnership.Describe;
    internal Func<int, int, WindowOwner> OwnerAtPoint { get; init; } = WindowOwnership.AtPoint;
    internal Func<WindowOwner> ForegroundOwner { get; init; } = WindowOwnership.Foreground;
    internal Func<nint, nint> TopLevel { get; init; } = window => NativeMethods.GetAncestor(window, NativeMethods.GA_ROOT) is var root and not 0 ? root : window;

    public string Namespace => "";

    public StepDescriptor? Describe(string name)
    {
        if (NotSteps.Contains(name))
            return null;
        try
        {
            var d = ToolResponse.Serialize(ToolCatalogRegistry.DescribeTool(name));
            var node = JsonNode.Parse(d)!;
            return node["name"]?.ToString() is { } canonical && !NotSteps.Contains(canonical)
                ? new StepDescriptor(name, node["description"]?.ToString() ?? "", node["readOnly"]?.GetValue<bool>() ?? false)
                : null;
        }
        catch (ToolException)
        {
            return null;
        }
    }

    public IEnumerable<StepDescriptor> List()
    {
        foreach (var n in ToolCatalogRegistry.ToolNames)
            if (Describe(n) is { } d)
                yield return d;
    }

    public async Task<StepResult> ExecuteAsync(StepInvocation step, CancellationToken ct)
    {
        var descriptor = Describe(step.Name)!;
        var passed = new HashSet<nint>();
        var outer = new Dictionary<nint, WindowOwner>();
        try
        {
            if (!descriptor.ReadOnly && !step.DryRun)
                Guard(step);

            if (ToolCatalogRegistry.ResolveToolAndArguments(step.Name, null).ResolvedTool == "screenshot" && step.Args["outputPath"]?.ToString() is { } outputPath)
                return StepResult.Success(await _tools.Dispatcher.InvokeAsync(() => CaptureToFile(step, outputPath), ct).ConfigureAwait(false));

            var result = await ToolCatalogRegistry.ExecuteToolAsync(_tools, step.Name, step.Args, step.DryRun, ct, scenarioStep: true,
                checkTarget: descriptor.ReadOnly || step.DryRun ? null : CheckAtInput).ConfigureAwait(false);
            return StepResult.Success(JsonNode.Parse(ToolResponse.Serialize(result)));
        }
        catch (ToolException ex)
        {
            // From the check of the target or of protected windows. These are never retried.
            return StepResult.Failure(ex.Error.Code, ex.Error.Message, ex.Error.Details is null ? null : JsonNode.Parse(ToolResponse.Serialize(ex.Error.Details)),
                guard: ex.Error.Code == ErrorCodes.TargetNotAllowed);
        }
        catch (ScenarioException ex)
        {
            return StepResult.Failure(ex.Code, ex.Message, guard: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return StepResult.Failure(ErrorCodes.InternalError, $"{ex.GetType().Name}: {ex.Message}");
        }

        // A tool error, so that the tool adds what it had sent before.
        void CheckAtInput(nint window)
        {
            if (passed.Contains(window))
                return;
            var checkedWindow = WindowOwnership.BoxOrSelf(window);
            var root = TopLevel(checkedWindow);
            try
            {
                var owner = OwnerOf(checkedWindow);
                // As it was at first: the input of this step may have changed its title since.
                if (!outer.TryGetValue(root, out var topLevel))
                    outer[root] = topLevel = OrWindowOfPopup(root == checkedWindow ? owner : OwnerOf(root), step.Target);
                TargetGuard.EnsureWindowAllowed(step.Target, owner, topLevel, step.Name);
                passed.Add(window);
            }
            catch (ScenarioException ex)
            {
                throw new ToolException(ex.Code, ex.Message, new Dictionary<string, object?> { ["handle"] = (int)window });
            }
        }
    }

    /// <summary>
    /// Stops a step before it starts. <see cref="ExecuteAsync"/> checks again at the input, because the step may wait for its
    /// turn and another window can come to the front meanwhile.
    /// </summary>
    private void Guard(StepInvocation step)
    {
        // What the dispatcher will act on: any other reading of the step would leave an alias unchecked.
        var (tool, a) = ToolCatalogRegistry.ResolveToolAndArguments(step.Name, step.Args);
        if (tool.Equals("launch_app", StringComparison.OrdinalIgnoreCase))
        {
            TargetGuard.EnsureLaunchAllowed(step.Target, a["path"]?.ToString(), a["appUserModelId"]?.ToString(), step.Name);
            return;
        }

        // Each window with the one around it. A point and the foreground already give the outer one.
        var owners = new List<(WindowOwner Window, WindowOwner TopLevel)>();
        if (ScenarioExpression.TryNum(a["handle"], out var h))
            owners.Add(WithTopLevel((nint)(long)h, step.Target));
        foreach (var key in new[] { "ref", "sourceRef", "targetRef" })
            if (a[key]?.ToString() is { Length: > 0 } r)
                owners.Add(WithTopLevel(_session.TryGetHandle(RefFormat.Parse(r).WindowIndex) ?? throw new ScenarioException(ScenarioErrorCodes.TargetNotAllowed,
                    $"{step.Name}: the window of ref {r} is no longer open or was never read; take a new snapshot."), step.Target));
        foreach (var (xk, yk) in new[] { ("x", "y"), ("startX", "startY"), ("endX", "endY") })
            if (ScenarioExpression.TryNum(a[xk], out var x) && ScenarioExpression.TryNum(a[yk], out var y))
                owners.Add(Alone(OwnerAtPoint((int)x, (int)y)));
        if (owners.Count == 0 || SendsKeysToForeground(tool, a))
            owners.Add(Alone(ForegroundOwner()));

        foreach (var (window, topLevel) in owners)
            TargetGuard.EnsureWindowAllowed(step.Target, window, topLevel, step.Name);

        (WindowOwner, WindowOwner) Alone(WindowOwner owner) => (owner, OrWindowOfPopup(owner, step.Target));
    }

    private (WindowOwner Window, WindowOwner TopLevel) WithTopLevel(nint window, ScenarioTarget? target)
    {
        window = WindowOwnership.BoxOrSelf(window);
        var root = TopLevel(window);
        var owner = OwnerOf(window);
        return (owner, OrWindowOfPopup(root == window ? owner : OwnerOf(root), target));
    }

    /// <summary>
    /// A menu, a drop-down list or a tooltip has no title that a target with only a titlePattern could be compared with. It
    /// counts as the window that it belongs to, unless it is of a restricted system app itself.
    /// </summary>
    private WindowOwner OrWindowOfPopup(WindowOwner topLevel, ScenarioTarget? target)
    {
        if (target is not { Processes.Count: 0, TitlePattern: { } pattern } || topLevel is not { Pid: not 0, Title.Length: 0 } || TargetGuard.IsRestricted(topLevel))
            return topLevel;
        var window = WindowOwnership.WindowOfPopup(topLevel.Hwnd, new Regex(pattern, RegexOptions.IgnoreCase).IsMatch);
        return window == 0 ? topLevel : OwnerOf(window);
    }

    /// <summary>
    /// Whether a keyboard tool was given none of the window arguments that it reads. The step may still name a window in
    /// an argument that the tool ignores, and that window does not get the keys.
    /// </summary>
    private static bool SendsKeysToForeground(string tool, JsonObject args)
    {
        var typesText = tool.Equals("type_text", StringComparison.OrdinalIgnoreCase);
        if (!typesText && !tool.Equals("hotkey", StringComparison.OrdinalIgnoreCase) && !tool.Equals("press_key", StringComparison.OrdinalIgnoreCase))
            return false;
        return !ScenarioExpression.TryNum(args["handle"], out _) && !(typesText && args["ref"]?.ToString() is { Length: > 0 });
    }

    private JsonNode CaptureToFile(StepInvocation step, string outputPath)
    {
        var a = ToolCatalogRegistry.ResolveToolAndArguments(step.Name, step.Args).NormalizedArguments; // hwnd and the like mean handle
        var path = CapturePaths.ResolveScenarioOutput(outputPath, step.RunDir, CaptureRoot);
        if (step.DryRun)
        {
            ToolCatalogRegistry.ValidateScreenshot(a, scenarioDryRun: true);
            return new JsonObject { ["ok"] = true, ["dryRun"] = true, ["path"] = path };
        }

        nint? handle = ToolCatalogRegistry.ReadScreenshotHandle(a);
        var region = ToolCatalogRegistry.ReadRegion(a);
        var scale = ScenarioExpression.TryNum(a["scale"], out var s) ? s : 1.0;
        var r = _capture.CaptureToFile(handle, region, scale, path);
        return new JsonObject { ["ok"] = true, ["path"] = r.Path, ["width"] = r.Width, ["height"] = r.Height, ["sha256"] = r.Sha256, ["frameHash"] = r.FrameHash };
    }
}
