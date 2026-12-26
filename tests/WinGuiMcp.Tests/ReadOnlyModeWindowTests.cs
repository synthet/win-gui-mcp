using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>ADR-0005 with a real window: a read-only server can still look at everything. The window never takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class ReadOnlyModeWindowTests
{
    /// <summary>AC-2 of the specification: every tool that reads gives the same as with the mode off, not only the same outcome.</summary>
    [Fact]
    public async Task EveryToolThatReads_GivesTheSameContentAsWithTheModeOff()
    {
        using var app = new WpfTestWindow(dialog: true);
        app.InMain(main =>
        {
            ((Button)main.Content).Content = "Other";
            main.Left = 500; // from behind the dialog
            main.UpdateLayout();
        });

        var normal = await ReadAll(app.Dialog, "WinGuiMcp dialog", "OK", readOnly: false);
        var readOnly = await ReadAll(app.Dialog, "WinGuiMcp dialog", "OK", readOnly: true);
        var otherWindow = await ReadAll(app.Handle, "WinGuiMcp main", "Other", readOnly: true);

        // These two leave out the refused tools on purpose.
        Assert.Equal(ToolCatalogRegistry.ToolNames.Where(t => !ToolCatalogRegistry.IsWriteTool(t)).Except(["execute_tool", "search_tools", "describe_tool"]).Order(StringComparer.Ordinal),
            normal.Keys.Order(StringComparer.Ordinal));
        foreach (var (tool, result) in normal)
        {
            Assert.True(result == readOnly[tool], $"{tool}: {result}\nread-only: {readOnly[tool]}");
            Assert.True(result != otherWindow[tool], $"{tool} says the same about another window, so this test would not see a difference: {result}");
        }
    }

    /// <summary>The result of each tool that reads, without what differs between any two calls.</summary>
    private static async Task<Dictionary<string, string>> ReadAll(nint window, string title, string button, bool readOnly)
    {
        using var worker = new UiaDispatcher();
        var windows = new WindowEnumerator();
        var input = new InputSimulator(inputs => (uint)inputs.Length);
        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input,
            new WindowCapture(), worker, options: new WinGuiCoreOptions { ReadOnly = readOnly });
        var results = new Dictionary<string, string>();
        async Task<JsonNode> Read(string tool, JsonObject arguments)
        {
            var result = JsonNode.Parse(ToolResponse.Serialize(await ToolCatalogRegistry.ExecuteToolAsync(tools, tool, arguments)))!;
            var kept = result.DeepClone().AsObject();
            foreach (var name in new[] { "snapshotId", "timestamp", "elapsedMs" })
                kept.Remove(name);
            results[tool] = kept.ToJsonString();
            return result;
        }

        var handle = (int)window;
        await Read("list_windows", new JsonObject { ["filter"] = title });
        await Read("get_active_modal", new JsonObject { ["handle"] = handle });
        await Read("snapshot", new JsonObject { ["handle"] = handle });
        var target = (await Read("find_element", new JsonObject { ["handle"] = handle, ["by"] = "name", ["value"] = button }))["ref"]!.ToString();
        await Read("get_properties", new JsonObject { ["ref"] = target });
        await Read("get_text", new JsonObject { ["ref"] = target });
        Assert.True(GetWindowRect(window, out var r));
        await Read("inspect_at", new JsonObject { ["x"] = (r.Left + r.Right) / 2, ["y"] = (r.Top + r.Bottom) / 2 });
        await Read("screenshot", new JsonObject { ["handle"] = handle });
        await Read("wait_for", new JsonObject { ["handle"] = handle, ["condition"] = "element-exists", ["target"] = button, ["timeoutMs"] = 5000 });
        return results;
    }

    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [Fact]
    public async Task AReadOnlyServer_ReadsAWindow_AndSavesAScreenshot()
    {
        var dir = Directory.CreateTempSubdirectory("wingui-ro-window-").FullName;
        try
        {
            using var worker = new UiaDispatcher();
            using var app = new WpfTestWindow(dialog: true);
            var windows = new WindowEnumerator();
            var input = new InputSimulator(inputs => (uint)inputs.Length);
            var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input,
                new WindowCapture(), worker, options: new WinGuiCoreOptions { ReadOnly = true }) { CaptureRoot = dir };
            async Task<JsonNode> Call(string tool, JsonObject arguments) =>
                JsonNode.Parse(ToolResponse.Serialize(await ToolCatalogRegistry.ExecuteToolAsync(tools, tool, arguments)))!;

            var window = (int)app.Dialog;
            Assert.Contains("OK", (await Call("snapshot", new JsonObject { ["handle"] = window })).ToJsonString());
            var found = await Call("find_element", new JsonObject { ["handle"] = window, ["by"] = "name", ["value"] = "OK" });
            var target = found["ref"]?.ToString() ?? found["element"]!["ref"]!.ToString();
            Assert.Contains("OK", (await Call("get_text", new JsonObject { ["ref"] = target })).ToJsonString());

            await Call("screenshot", new JsonObject { ["handle"] = window, ["outputPath"] = "look.png" });
            Assert.True(new FileInfo(Path.Combine(dir, "look.png")).Length > 0);
            Assert.NotEqual(window, ForegroundInfo.Get().Item1); // reading did not bring it to the front
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
