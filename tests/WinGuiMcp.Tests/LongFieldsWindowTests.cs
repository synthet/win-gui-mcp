using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Windows.Controls;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>ADR-0007 with a real text box: only results are shortened, not what the search and the waits compare. The window never takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class LongFieldsWindowTests
{
    [Fact]
    public async Task ALongTextBox_IsShortened_ButFoundByItsWholeText()
    {
        var text = new string('x', 12_000) + "the end";
        var name = new string('n', 1_500) + "last";
        using var worker = new UiaDispatcher();
        using var app = new WpfTestWindow(dialog: true);
        app.InMain(main =>
        {
            var box = new TextBox { Text = text };
            AutomationProperties.SetName(box, name);
            main.Content = box;
            AutomationProperties.SetName(main, "main"); // otherwise WPF takes the text of the box as the name of the window
            main.UpdateLayout();
        });
        var windows = new WindowEnumerator();
        var input = new InputSimulator(inputs => (uint)inputs.Length);
        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), worker);
        async Task<JsonNode> Call(string tool, JsonObject arguments) =>
            JsonNode.Parse(ToolResponse.Serialize(await ToolCatalogRegistry.ExecuteToolAsync(tools, tool, arguments)))!;
        JsonObject Wait(string condition, string target) =>
            new() { ["handle"] = (int)app.Handle, ["condition"] = condition, ["target"] = target, ["timeoutMs"] = 5_000 };

        var box = (await Call("snapshot", new JsonObject { ["handle"] = (int)app.Handle }))["tree"]!["children"]!.AsArray().Single(n => (string)n!["role"]! == "Edit")!;
        Assert.Equal(text[..1_000], (string)box["value"]!);
        Assert.Equal(name[..1_000], (string)box["name"]!);
        Assert.Equal(text.Length, (int)box["fullLength"]!["value"]!);
        Assert.Equal(name.Length, (int)box["fullLength"]!["name"]!);

        var byRef = new JsonObject { ["ref"] = (string)box["ref"]! };
        Assert.Equal(text[..10_000], (string)(await Call("get_properties", byRef.DeepClone().AsObject()))["value"]!);
        Assert.Equal(name, (string)(await Call("get_properties", byRef))["name"]!);

        Assert.True((bool)(await Call("wait_for", Wait("value-equals", text)))["ok"]!);
        Assert.True((bool)(await Call("wait_for", Wait("element-exists", name)))["ok"]!);
        var found = await Call("find_element", new JsonObject { ["handle"] = (int)app.Handle, ["by"] = "text", ["value"] = "the end" });
        Assert.Equal(1, (int)found["matchCount"]!);
        Assert.Equal("the end", (string)(await Call("get_text", new JsonObject { ["ref"] = (string)found["ref"]!, ["start"] = 12_000 }))["text"]!);
    }
}
