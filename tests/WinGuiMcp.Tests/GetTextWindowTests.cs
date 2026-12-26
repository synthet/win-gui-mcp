using System.Text;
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

/// <summary>AC-6 of ADR-0006 with a real text box, which UI Automation reads through its TextPattern. The window never takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class GetTextWindowTests
{
    [Fact]
    public async Task ALongTextBox_IsReadInParts()
    {
        var text = string.Concat(Enumerable.Range(1, 2_500).Select(i => $"line {i}\r\n"));
        using var worker = new UiaDispatcher();
        using var app = new WpfTestWindow(dialog: true);
        app.InMain(main =>
        {
            main.Content = new TextBox { Text = text, AcceptsReturn = true };
            main.UpdateLayout();
        });
        var windows = new WindowEnumerator();
        var input = new InputSimulator(inputs => (uint)inputs.Length);
        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), worker);
        async Task<JsonNode> Call(string tool, JsonObject arguments) =>
            JsonNode.Parse(ToolResponse.Serialize(await ToolCatalogRegistry.ExecuteToolAsync(tools, tool, arguments)))!;
        var box = (await Call("find_element", new JsonObject { ["handle"] = (int)app.Handle, ["by"] = "role", ["value"] = "Edit" }))["ref"]!.ToString();
        Assert.Contains("\"Text\"", (await Call("get_properties", new JsonObject { ["ref"] = box })).ToJsonString());

        var read = new StringBuilder();
        var parts = 0;
        for (int? start = 0; start is not null; parts++)
        {
            var part = await Call("get_text", new JsonObject { ["ref"] = box, ["start"] = start });
            Assert.Equal(text.Length, part["total"]!.GetValue<int>());
            read.Append(part["text"]!.ToString());
            start = part["nextStart"]?.GetValue<int>();
        }

        Assert.Equal(text, read.ToString());
        Assert.Equal((text.Length + 9_999) / 10_000, parts);
    }
}
