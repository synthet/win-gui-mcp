using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-sl5an on a real desktop. A launched Notepad stands in for the host window, so even with the guard
/// missing no input can reach the terminal that runs the tests.
/// </summary>
[Collection("Phase1Gate")]
public class ProtectedWindowsGateTests
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint h, out Rect r);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Pt p);

    /// <summary>Point rows click and scroll for real: only ever where the test Notepad is the top window.</summary>
    private static void AssertNotepadUnderPoint(int handle, int x, int y) =>
        Assert.Equal((nint)handle, Platform.NativeMethods.GetAncestor(WindowFromPoint(new Pt { X = x, Y = y }), Platform.NativeMethods.GA_ROOT));

    public static TheoryData<string> Calls() => new()
    {
        "click_ref", "click_point", "type_text_ref", "type_text_handle", "type_text_foreground", "set_value",
        "hotkey_handle", "hotkey_foreground", "press_key_handle", "press_key_foreground",
        "scroll_ref", "scroll_point", "drag_ref", "toggle", "select", "expand", "collapse",
        "close_window", "set_window_state", "execute_tool_click"
    };

    private sealed record Ctx(ToolService Tools, int Handle, string EditorRef, int CenterX, int CenterY);

    private static object Invoke(Ctx c, string call, bool allowSelf) => call switch
    {
        "click_ref" => c.Tools.Click(c.EditorRef, null, null, "left", 1, false, allowSelf),
        "click_point" => c.Tools.Click(null, c.CenterX, c.CenterY, "left", 1, false, allowSelf),
        "type_text_ref" => c.Tools.TypeText("x", c.EditorRef, false, false, false, "auto", allowSelf),
        "type_text_handle" => c.Tools.TypeText("x", null, false, false, false, "keyboard", allowSelf, handle: c.Handle),
        "type_text_foreground" => c.Tools.TypeText("x", null, false, false, false, "keyboard", allowSelf),
        "set_value" => c.Tools.SetValue(c.EditorRef, "changed", false, allowSelf),
        "hotkey_handle" => c.Tools.Hotkey("ctrl+End", c.Handle, false, allowSelf),
        "hotkey_foreground" => c.Tools.Hotkey("ctrl+End", null, false, allowSelf),
        "press_key_handle" => c.Tools.PressKey("End", c.Handle, 1, false, allowSelf),
        "press_key_foreground" => c.Tools.PressKey("End", null, 1, false, allowSelf),
        "scroll_ref" => c.Tools.Scroll(c.EditorRef, null, null, "down", 1, false, allowSelf),
        "scroll_point" => c.Tools.Scroll(null, c.CenterX, c.CenterY, "down", 1, false, allowSelf),
        "drag_ref" => c.Tools.Drag(c.EditorRef, null, null, c.EditorRef, null, null, "left", false, allowSelf),
        "toggle" => c.Tools.Toggle(c.EditorRef, false, allowSelf),
        "select" => c.Tools.Select(c.EditorRef, false, allowSelf),
        "expand" => c.Tools.Expand(c.EditorRef, false, allowSelf),
        "collapse" => c.Tools.Collapse(c.EditorRef, false, allowSelf),
        "close_window" => c.Tools.CloseWindow(c.Handle, allowSelf),
        "set_window_state" => c.Tools.SetWindowState(c.Handle, "minimize", allowSelf: allowSelf),
        "execute_tool_click" => ToolCatalogRegistry.ExecuteToolAsync(c.Tools, "click",
            new JsonObject { ["ref"] = c.EditorRef, ["allowSelf"] = allowSelf }, false, CancellationToken.None).GetAwaiter().GetResult(),
        _ => throw new ArgumentOutOfRangeException(nameof(call))
    };

    private static string? ErrorCode(Func<object> action)
    {
        try { action(); return null; }
        catch (ToolException ex) { return ex.Error.Code; }
    }

    private static string EditorText(ToolService tools, string editorRef)
    {
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.GetText(editorRef)));
        return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : doc.RootElement.ToString();
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public void ProtectedWindow_IsRefusedUnlessAllowSelf(string call)
    {
        var snapshotBuilder = new UiaSnapshotBuilder();
        var windows = new WindowEnumerator();
        using var launched = new LaunchedAppScope();
        var plain = new ToolService(new SnapshotSession(new SystemClock()), windows, snapshotBuilder,
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture());
        var launch = plain.LaunchApp("notepad.exe", null, null, 15000);
        launched.Track(launch);
        var handle = GateTestHelpers.ReadHandle(launch);

        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, snapshotBuilder,
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(),
            protectedWindows: new ProtectedWindows(new Dictionary<nint, string> { [handle] = ProtectedWindows.ReasonHostWindow }, [],
                root: h => Platform.NativeMethods.GetAncestor(h, Platform.NativeMethods.GA_ROOT), processName: _ => ""));

        GateTestHelpers.TryFocus(tools, handle);
        tools.Snapshot(handle, "window", "control", includeOffscreen: false);
        string editorRef = "";
        foreach (var role in new[] { "Document", "Edit", "Text" })
            if (GateTestHelpers.TryFindElementRef(tools, handle, "role", role, "exact", out editorRef))
                break;
        Assert.False(string.IsNullOrEmpty(editorRef), "Notepad editor not found");
        Assert.True(GetWindowRect(handle, out var rect));
        var ctx = new Ctx(tools, handle, editorRef, (rect.L + rect.R) / 2, (rect.T + rect.B) / 2);

        if (call.EndsWith("_foreground", StringComparison.Ordinal))
        {
            GateTestHelpers.TryFocus(tools, handle);
            // Keys without a target go to the foreground: never send them anywhere but the test Notepad.
            Assert.Equal((nint)handle, GetForegroundWindow());
        }

        var pointRow = call.EndsWith("_point", StringComparison.Ordinal);
        if (pointRow)
        {
            GateTestHelpers.TryFocus(tools, handle);
            AssertNotepadUnderPoint(handle, ctx.CenterX, ctx.CenterY);
        }

        var textBefore = EditorText(tools, editorRef);
        Assert.Equal(ErrorCodes.TargetNotAllowed, ErrorCode(() => Invoke(ctx, call, allowSelf: false)));
        Assert.True(IsWindow(handle));
        Assert.False(IsIconic(handle));
        Assert.True(GetWindowRect(handle, out var after));
        Assert.Equal((rect.L, rect.T, rect.R, rect.B), (after.L, after.T, after.R, after.B));
        Assert.Equal(textBefore, EditorText(tools, editorRef));

        if (call.EndsWith("_foreground", StringComparison.Ordinal))
            Assert.Equal((nint)handle, GetForegroundWindow());
        if (pointRow)
            AssertNotepadUnderPoint(handle, ctx.CenterX, ctx.CenterY);
        Assert.NotEqual(ErrorCodes.TargetNotAllowed, ErrorCode(() => Invoke(ctx, call, allowSelf: true)));
        snapshotBuilder.Dispose();
    }
}
