using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

internal static class GateTestHelpers
{
    public static int ReadHandle(object launchResult)
    {
        var json = ToolResponse.Serialize(launchResult);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var handle = doc.RootElement.GetProperty("handle").GetInt32();
        Assert.NotEqual(0, handle);
        return handle;
    }

    public static string ReadRef(object findResult)
    {
        var json = ToolResponse.Serialize(findResult);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var @ref = doc.RootElement.GetProperty("ref").GetString();
        Assert.False(string.IsNullOrWhiteSpace(@ref));
        return @ref!;
    }

    public static void AssertResponseOk(object response)
    {
        var json = ToolResponse.Serialize(response);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), json);
    }

    /// <summary>An element as find_element reports it.</summary>
    public sealed record Found(string Ref, string Role, string Name);

    public static bool WaitUntil(Func<bool> ready, int timeoutMs = 10_000)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.ElapsedMilliseconds >= timeoutMs)
                return false;
            Thread.Sleep(150);
        }

        return true;
    }

    /// <summary>Fails the test and keeps a screenshot. A step that cannot be done is a failure, never a silent pass.</summary>
    [DoesNotReturn]
    public static void Fail(ToolService tools, int handle, string step, string message)
    {
        var shot = TrySaveDebugScreenshot(tools, handle, step);
        Assert.Fail(shot is null ? message : $"{message} Screenshot: {shot}");
        throw new InvalidOperationException(); // not reached
    }

    /// <summary>Takes a new snapshot, because find_element searches the last one, and an application may still be loading in that.</summary>
    public static Found? FindNow(ToolService tools, int handle, string by, string value, string match = "exact", string? role = null)
    {
        try
        {
            tools.Snapshot(handle, "window", "control", includeOffscreen: false);
            for (var nth = 0; ; nth++)
            {
                using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.FindElement(handle, by, value, nth, match)));
                var root = doc.RootElement;
                var found = new Found(root.GetProperty("ref").GetString()!, root.GetProperty("role").GetString() ?? "",
                    root.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "");
                if (role is null || found.Role == role)
                    return found;
            }
        }
        catch (ToolException ex) when (ex.Error.Code is ErrorCodes.ElementNotFound or ErrorCodes.Ambiguous)
        {
            // Ambiguous: nth went past the last match, and none had the role.
            return null;
        }
    }

    public static Found WaitFor(ToolService tools, int handle, string by, string value, string match = "exact", string? role = null, int timeoutMs = 10_000)
    {
        Found? found = null;
        if (!WaitUntil(() => (found = FindNow(tools, handle, by, value, match, role)) is not null, timeoutMs))
            Fail(tools, handle, "not-found-" + value, $"No {role ?? "element"} with {by} '{value}' within {timeoutMs} ms.");
        return found!;
    }

    public static string ReadText(ToolService tools, string @ref)
    {
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.GetText(@ref)));
        return doc.RootElement.GetProperty("text").GetString() ?? "";
    }

    /// <summary>Launches an application and fails if launch_app returns a window that was already open: it may hold someone's work.</summary>
    public static int LaunchNew(ToolService tools, LaunchedAppScope scope, string path)
    {
        var launch = tools.LaunchApp(path, null, null, 15000);
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(launch));
        Assert.True(doc.RootElement.GetProperty("isNew").GetBoolean(), $"{path} was already open. Close it before the gate run.");
        var handle = ReadHandle(launch);
        scope.TrackHandle(handle); // not its process: that ends only if the window does not close
        return handle;
    }

    /// <summary>
    /// launch_app can return Calculator's frame before the app is inside it. Returns the frame once the app shows its buttons;
    /// Calculator's own window can start as a top-level window and then move into the frame.
    /// </summary>
    public static int LaunchCalculator(ToolService tools, LaunchedAppScope scope)
    {
        var handle = LaunchNew(tools, scope, "calc.exe");
        var frame = handle;
        var ready = WaitUntil(() => (frame = (int)NativeMethods.GetAncestor(handle, NativeMethods.GA_ROOT)) != 0 &&
            FindNow(tools, frame, "automationId", "num2Button") is not null, 15_000);
        scope.TrackHandle(frame);
        if (!ready)
            Fail(tools, frame, "calculator-not-ready", "Calculator showed no digit buttons within 15 s. Is it in a mode without them, such as date calculation?");
        return frame;
    }

    /// <summary>Opens a folder in Explorer. Fails, and leaves the window open, if Explorer shows it in a window that was already there.</summary>
    public static int OpenFolder(ToolService tools, LaunchedAppScope scope, string folder)
    {
        var before = WindowEnumerator.TopLevelHandles();
        tools.LaunchApp("explorer.exe", null, $"\"{folder}\"", 15000);
        var handle = WaitForWindow(tools, Path.GetFileName(folder), TimeSpan.FromSeconds(10));
        Assert.False(before.Contains(handle), "Explorer opened the folder in a window that was already open. Close it before the gate run.");
        scope.TrackHandle(handle);
        return handle;
    }

    /// <summary>The display's name is a sentence in the language of the user, such as "Display is 5".</summary>
    public static bool ShowsNumber(string displayName, string number) =>
        Regex.Matches(displayName, @"\d+(?:[.,]\d+)*").Select(m => m.Value).SequenceEqual([number]);

    /// <summary>
    /// The editor of a Notepad window that was just opened. Notepad can restore text of the user a moment later, so it must stay
    /// empty for a second. A window with text in it is left open.
    /// </summary>
    public static string WaitForEmptyEditor(ToolService tools, LaunchedAppScope scope, int handle)
    {
        Found? editor = null;
        if (!WaitUntil(() => (editor = FindEditor(tools, handle)) is not null))
            Fail(tools, handle, "notepad-no-editor", "Notepad showed no text editor within 10 s.");
        // Look for the editor again each time: a restored tab can bring its own.
        var hasText = WaitUntil(() => (editor = FindEditor(tools, handle)) is not null && ReadText(tools, editor.Ref).Trim('\r', '\n').Length > 0, 1000);
        if (hasText || editor is null)
        {
            scope.Release(handle);
            Assert.Fail("Notepad opened with text in it, or its editor changed. Save your text and close its tabs before the gate run.");
        }

        return editor!.Ref;
    }

    public static void AssertEditorText(ToolService tools, int handle, string expected)
    {
        var text = "";
        if (!WaitUntil(() => (text = FindEditor(tools, handle) is { } editor ? ReadText(tools, editor.Ref).TrimEnd('\r', '\n') : "") == expected, 3000))
            Fail(tools, handle, "notepad-wrong-text", $"Expected '{expected}' in Notepad, found '{text}'.");
    }

    private static Found? FindEditor(ToolService tools, int handle) =>
        FindNow(tools, handle, "role", "Document") ?? FindNow(tools, handle, "role", "Edit");

    /// <summary>
    /// Presses the shortcut and waits for a new dialog of the same process, whatever its title is in the user's language,
    /// and for its file name field.
    /// </summary>
    public static int OpenSaveDialog(ToolService tools, LaunchedAppScope scope, int handle)
    {
        var windows = new WindowEnumerator();
        var pid = windows.ListWindows(null, includeMinimized: true).Single(w => w.Handle == handle).Pid;
        var before = WindowEnumerator.TopLevelHandles();
        AssertResponseOk(tools.Hotkey("ctrl+shift+s", handle, includeSnapshot: false));

        var dialog = 0;
        if (!WaitUntil(() => (dialog = windows.ListWindows(null, includeMinimized: false)
                .FirstOrDefault(w => w.Pid == pid && !before.Contains(w.Handle) && WindowEnumerator.GetWindowClassName(w.Handle) == "#32770")?.Handle ?? 0) != 0))
            Fail(tools, handle, "notepad-no-save-dialog", "No Save dialog within 10 s.");
        scope.TrackHandle(dialog);
        FileNameField(tools, dialog);
        return dialog;
    }

    /// <summary>The text field itself, not the box around it (FileNameControlHost). The address bar has the same id.</summary>
    public static Found FileNameField(ToolService tools, int dialog) => WaitFor(tools, dialog, "automationId", FileNameFieldId, role: "Edit");

    public const string FileNameFieldId = "1001";

    /// <summary>What to type for <paramref name="newName"/>: without the extension when Explorer hides it, or the file would get it twice.</summary>
    public static string NameToType(string shownName, string originalName, string newName) =>
        shownName.EndsWith(Path.GetExtension(originalName), StringComparison.OrdinalIgnoreCase) ? newName : Path.GetFileNameWithoutExtension(newName);

    /// <summary>The text field that has the keyboard, such as the name of a file being renamed; null when it is another element.</summary>
    public static (string Id, string Text)? FocusedField()
    {
        using var automation = new UIA3Automation();
        var focused = automation.FocusedElement();
        return focused?.Properties.ControlType.ValueOrDefault == ControlType.Edit
            ? (focused.Properties.AutomationId.ValueOrDefault ?? "", focused.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? "")
            : null;
    }

    public static void TryFocus(ToolService tools, int handle)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                tools.FocusWindow(handle);
                return;
            }
            catch (ToolException ex) when (ex.Error.Code == ErrorCodes.FocusFailed)
            {
                Thread.Sleep(300);
            }
        }
    }

    public static string GateDebugDirectory =>
        Path.Combine(Path.GetTempPath(), "WinGuiMcpGateDebug");

    /// <summary>
    /// Saves a window screenshot for gate debugging. Returns the PNG path or null on failure.
    /// </summary>
    public static string? TrySaveDebugScreenshot(ToolService tools, int? handle, string stepLabel)
    {
        try
        {
            var safeLabel = string.Concat(stepLabel.Select(ch =>
                char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-'));
            Directory.CreateDirectory(GateDebugDirectory);
            var path = Path.Combine(
                GateDebugDirectory,
                $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{safeLabel}.png");

            var screenshot = tools.Screenshot(handle, null, scale: 1.0);
            var json = ToolResponse.Serialize(screenshot);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.GetProperty("ok").GetBoolean())
                return null;

            var base64 = doc.RootElement.GetProperty("imageBase64").GetString();
            if (string.IsNullOrWhiteSpace(base64))
                return null;

            File.WriteAllBytes(path, Convert.FromBase64String(base64));
            return path;
        }
        catch
        {
            return null;
        }
    }

    public static bool TryFindElementRef(
        ToolService tools,
        int handle,
        string by,
        string value,
        string match,
        out string @ref)
    {
        @ref = string.Empty;
        try
        {
            @ref = ReadRef(tools.FindElement(handle, by, value, nth: 0, match: match));
            return true;
        }
        catch (ToolException)
        {
            return false;
        }
    }

    public static void TryDismissSaveDialog(ToolService tools, int dialogHandle)
    {
        TryFocus(tools, dialogHandle);
        try
        {
            AssertResponseOk(tools.Hotkey("escape", dialogHandle, includeSnapshot: false));
        }
        catch (ToolException)
        {
            // Best-effort dismiss.
        }
    }

    public static string CreateTempGateDirectoryWithFile(string fileName = "gate-rename-me.txt")
    {
        var path = CreateTempGateDirectory();
        File.WriteAllText(Path.Combine(path, fileName), "WinGuiMcp rename gate");
        return path;
    }

    public static int WaitForWindow(ToolService tools, string titleFragment, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            var handle = TryFindWindowHandle(tools, titleFragment);
            if (handle != 0)
                return handle;

            Thread.Sleep(200);
        }

        throw new InvalidOperationException($"Window '{titleFragment}' did not appear within {timeout.TotalSeconds:0}s.");
    }

    public static int TryFindWindowHandle(ToolService tools, string titleFragment)
    {
        var windows = tools.ListWindows(titleFragment, includeMinimized: false);
        var json = ToolResponse.Serialize(windows);
        using var doc = JsonDocument.Parse(json);
        var match = doc.RootElement.GetProperty("windows").EnumerateArray()
            .FirstOrDefault(w => w.GetProperty("title").GetString()?.Contains(titleFragment, StringComparison.OrdinalIgnoreCase) == true);

        return match.ValueKind == JsonValueKind.Undefined ? 0 : match.GetProperty("handle").GetInt32();
    }

    public static string CreateTempGateDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "WinGuiMcpGate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "gate-marker.txt"), "WinGuiMcp gate folder");
        return path;
    }

    public static void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for test hygiene.
        }
    }
}
