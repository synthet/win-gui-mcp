using System.Text.Json.Nodes;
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
    [Fact]
    public async Task AReadOnlyServer_ReadsAWindow_AndSavesAScreenshot()
    {
        var dir = Directory.CreateTempSubdirectory("wingui-ro-window-").FullName;
        try
        {
            using var worker = new UiaDispatcher();
            using var app = new WpfTestWindow(dialog: true);
            var windows = new WindowEnumerator();
            var input = new InputSimulator(_ => 1);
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
