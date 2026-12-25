using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

[Collection("Phase1Gate")]
public class Phase1ExplorerGateTests
{
    [Fact]
    public void ExplorerGate_LaunchFolderAndSnapshot()
    {
        var folder = GateTestHelpers.CreateTempGateDirectory();
        try
        {
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var launchedApp = new LaunchedAppScope();

            var handle = GateTestHelpers.OpenFolder(tools.Service, launchedApp, folder);

            GateTestHelpers.TryFocus(tools.Service, handle);
            GateTestHelpers.WaitFor(tools.Service, handle, "name", "gate-marker", "contains", "ListItem");
            var snapshot = tools.Service.Snapshot(handle, "window", "control", includeOffscreen: false);

            Assert.False(string.IsNullOrWhiteSpace(snapshot.SnapshotId));
            Assert.Equal("uia", snapshot.Tree.Source);

            var treeJson = ToolResponse.Serialize(snapshot.Tree);
            Assert.True(treeJson.Length > 50, "Explorer snapshot should return a UIA tree.");
        }
        finally
        {
            GateTestHelpers.DeleteDirectoryIfExists(folder);
        }
    }

    [Fact]
    public void ExplorerGate_OpenFolderAndRenameFileViaHotkey()
    {
        const string originalName = "gate-rename-me.txt";
        const string renamedName = "gate-renamed.txt";
        const string innerName = "gate-folder";
        var root = GateTestHelpers.CreateTempGateDirectory();
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, innerName)).FullName;
            File.WriteAllText(Path.Combine(folder, originalName), "WinGuiMcp rename gate");
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var launchedApp = new LaunchedAppScope();

            var handle = GateTestHelpers.OpenFolder(tools.Service, launchedApp, root);

            GateTestHelpers.TryFocus(tools.Service, handle);
            var inner = GateTestHelpers.WaitFor(tools.Service, handle, "name", innerName, role: "ListItem");
            GateTestHelpers.AssertResponseOk(tools.Service.Click(inner.Ref, null, null, "left", 1, includeSnapshot: false));

            var originalBase = Path.GetFileNameWithoutExtension(originalName);
            var renamedBase = Path.GetFileNameWithoutExtension(renamedName);
            var file = GateTestHelpers.WaitFor(tools.Service, handle, "name", originalBase, "contains", "ListItem");

            // Not click: its first choice is InvokePattern, and the default action of a file is to open it.
            GateTestHelpers.AssertResponseOk(tools.Service.Select(file.Ref, includeSnapshot: false));
            GateTestHelpers.AssertResponseOk(tools.Service.Hotkey("f2", handle, includeSnapshot: false));

            // Without this check the name could go into the search box, or open the file.
            if (!GateTestHelpers.WaitUntil(() => GateTestHelpers.FocusedField()?.Text.StartsWith(originalBase, StringComparison.OrdinalIgnoreCase) == true, 5000))
                GateTestHelpers.Fail(tools.Service, handle, "explorer-not-renaming", "F2 did not start renaming the file.");
            GateTestHelpers.AssertResponseOk(tools.Service.TypeText(
                GateTestHelpers.NameToType(file.Name, originalName, renamedName), null, clearFirst: true, submit: true, includeSnapshot: false, handle: handle));

            if (!GateTestHelpers.WaitUntil(() => File.Exists(Path.Combine(folder, renamedName))))
                GateTestHelpers.Fail(tools.Service, handle, "explorer-not-renamed",
                    $"The folder holds: {string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName))}.");
            Assert.False(File.Exists(Path.Combine(folder, originalName)));
            GateTestHelpers.WaitFor(tools.Service, handle, "name", renamedBase, "contains", "ListItem");
        }
        finally
        {
            GateTestHelpers.DeleteDirectoryIfExists(root);
        }
    }
}
