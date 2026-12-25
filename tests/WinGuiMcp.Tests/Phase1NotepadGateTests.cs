using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

[Collection("Phase1Gate")]
public class Phase1NotepadGateTests
{
    [Fact]
    public void NotepadGate_LaunchTypeTextAndSnapshot()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchNew(tools.Service, launchedApp, "notepad.exe");
        GateTestHelpers.TryFocus(tools.Service, handle);

        var editor = GateTestHelpers.WaitForEmptyEditor(tools.Service, launchedApp, handle);
        GateTestHelpers.AssertResponseOk(
            tools.Service.TypeText("Hello WinGuiMcp", editor, clearFirst: false, submit: false, includeSnapshot: false));

        GateTestHelpers.AssertEditorText(tools.Service, handle, "Hello WinGuiMcp");
    }

    [Fact]
    public void NotepadGate_ScreenshotReturnsPng()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchNew(tools.Service, launchedApp, "notepad.exe");
        GateTestHelpers.TryFocus(tools.Service, handle);
        GateTestHelpers.WaitForEmptyEditor(tools.Service, launchedApp, handle);
        var screenshot = tools.Service.Screenshot(handle, null, scale: 1.0);
        var json = ToolResponse.Serialize(screenshot);

        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("image/png", doc.RootElement.GetProperty("mimeType").GetString());
        Assert.True(doc.RootElement.GetProperty("width").GetInt32() > 0);
        Assert.True(doc.RootElement.GetProperty("height").GetInt32() > 0);

        var base64 = doc.RootElement.GetProperty("imageBase64").GetString();
        Assert.False(string.IsNullOrWhiteSpace(base64));
        Assert.True(Convert.FromBase64String(base64!).Length > 100);
    }

    [Fact]
    public void NotepadGate_SaveDialogOpensOnCtrlShiftS()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var handle = GateTestHelpers.LaunchNew(tools.Service, launchedApp, "notepad.exe");
        GateTestHelpers.TryFocus(tools.Service, handle);

        GateTestHelpers.WaitForEmptyEditor(tools.Service, launchedApp, handle);
        GateTestHelpers.AssertResponseOk(
            tools.Service.TypeText("WinGuiMcp save gate", null, clearFirst: false, submit: false, includeSnapshot: false, handle: handle));
        var dialog = GateTestHelpers.OpenSaveDialog(tools.Service, launchedApp, handle); // straight after the text

        var snapshot = tools.Service.Snapshot(dialog, "window", "control", includeOffscreen: false);
        Assert.Equal("uia", snapshot.Tree.Source);
        GateTestHelpers.TryDismissSaveDialog(tools.Service, dialog);
        Assert.True(GateTestHelpers.WaitUntil(() => !NativeMethods.IsWindow(dialog)), "The Save dialog did not close.");
        GateTestHelpers.AssertEditorText(tools.Service, handle, "WinGuiMcp save gate");
    }

    [Fact]
    public void NotepadGate_SaveToFileOnDisk()
    {
        const string content = "WinGuiMcp save gate content";
        var tempDir = GateTestHelpers.CreateTempGateDirectory();
        var filePath = Path.Combine(tempDir, "gate-notepad.txt");

        try
        {
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var launchedApp = new LaunchedAppScope();

            var handle = GateTestHelpers.LaunchNew(tools.Service, launchedApp, "notepad.exe");
            GateTestHelpers.TryFocus(tools.Service, handle);

            var editor = GateTestHelpers.WaitForEmptyEditor(tools.Service, launchedApp, handle);
            GateTestHelpers.AssertResponseOk(tools.Service.TypeText(content, editor, clearFirst: false, submit: false, includeSnapshot: false));
            var dialog = GateTestHelpers.OpenSaveDialog(tools.Service, launchedApp, handle);

            // The dialog starts in the folder the user saved to last. Go to the test's own folder and save only once the dialog
            // shows it: if the dialog ignores the name, it saves under the name it suggests, in the folder it shows.
            GateTestHelpers.AssertResponseOk(tools.Service.Hotkey("ctrl+l", dialog, includeSnapshot: false));
            bool InAddressBar() => NativeMethods.GetForegroundWindow() == dialog &&
                GateTestHelpers.FocusedField() is { } field && field.Id != GateTestHelpers.FileNameFieldId;
            Assert.True(GateTestHelpers.WaitUntil(InAddressBar, 3000), "The address bar did not open.");
            GateTestHelpers.AssertResponseOk(tools.Service.TypeText(tempDir, null, clearFirst: true, submit: false, includeSnapshot: false, handle: dialog));
            // Enter only on the complete path in the address bar: in the file name field it could save into the user's folder.
            Assert.True(GateTestHelpers.WaitUntil(() => InAddressBar() &&
                string.Equals(GateTestHelpers.FocusedField()?.Text, tempDir, StringComparison.OrdinalIgnoreCase), 3000), "The folder is not in the address bar.");
            GateTestHelpers.AssertResponseOk(tools.Service.Hotkey("enter", dialog, includeSnapshot: false));
            GateTestHelpers.WaitFor(tools.Service, dialog, "name", "gate-marker", "contains", "ListItem");

            // Typed, not set_value: the dialog shows a name that was set, but saves under the one it suggested. No Enter after
            // the name: it would close the dialog before the button is clicked.
            var fileName = GateTestHelpers.FileNameField(tools.Service, dialog);
            GateTestHelpers.AssertResponseOk(tools.Service.TypeText(filePath, fileName.Ref, clearFirst: true, submit: false, includeSnapshot: false, method: "keyboard"));
            GateTestHelpers.TrySaveDebugScreenshot(tools.Service, dialog, "notepad-after-filename");
            Assert.Equal(filePath, GateTestHelpers.ReadText(tools.Service, GateTestHelpers.FileNameField(tools.Service, dialog).Ref));

            // "1" is the id of the default button (IDOK) in every language; files in the list can have the same id.
            var save = GateTestHelpers.WaitFor(tools.Service, dialog, "automationId", "1", role: "Button");
            GateTestHelpers.AssertResponseOk(tools.Service.Click(save.Ref, null, null, "left", 1, includeSnapshot: false));

            if (!GateTestHelpers.WaitUntil(() => !NativeMethods.IsWindow(dialog) && File.Exists(filePath) && new FileInfo(filePath).Length > 0))
                GateTestHelpers.Fail(tools.Service, NativeMethods.IsWindow(dialog) ? dialog : handle, "notepad-not-saved", "The dialog is still open or the file is missing or empty after 10 s.");
            Assert.Equal(content, File.ReadAllText(filePath).TrimEnd());
        }
        finally
        {
            GateTestHelpers.DeleteDirectoryIfExists(tempDir);
        }
    }
}
