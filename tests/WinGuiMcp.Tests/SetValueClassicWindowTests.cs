using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tests;

/// <summary>set_value on the drop-down lists of a classic application. Build server only: it takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class SetValueClassicWindowTests
{
    /// <summary>Windows PowerShell shows the controls of .NET Framework, PowerShell 7 those of today's .NET.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void AListThatTakesNoItemOrAnotherOne_IsNotReportedAsASuccess(string host)
    {
        UiaWarmUp.Once();
        using var app = new ClassicApp(host);
        using var automation = new UIA3Automation();
        var executor = new PatternExecutor(new InputSimulator(), new WindowEnumerator());

        string Set(string control, string value, int selected = 0)
        {
            var hwnd = app.Controls[control];
            SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, selected, 0);
            string outcome;
            try { outcome = executor.SetValue(Entry(app.Window, automation.FromHandle(hwnd)), value).Method; }
            catch (ToolException ex) { outcome = ex.Error.Code + (ex.Error.Details?.ContainsKey("outcomeUnknown") is true ? ", may have acted" : ""); }
            return $"{control}, {value}: {outcome}; shows {Shown(control)}";
        }

        string Shown(string control)
        {
            var text = new StringBuilder(200);
            GetText(app.Controls[control], 0xD /* WM_GETTEXT */, 200, text);
            return text.ToString();
        }

        var results = new[] { "raw list", "forms list", "raw combo", "forms combo" }
            .SelectMany(control => new[] { "beta", "BETA", "other", "item 1" }.Select(value => Set(control, value))).ToList();

        Assert.Equal(new[] { "raw list", "forms list" }.SelectMany(list => new[]
        {
            $"{list}, beta: ValuePattern; shows beta",
            $"{list}, BETA: ValuePattern; shows beta",
            $"{list}, other: InvalidArgument; shows alpha",
            $"{list}, item 1: InvalidArgument, may have acted; shows item 10" // Windows takes the first item that begins with the value
        }).Concat(new[] { "raw combo", "forms combo" }.SelectMany(combo => new[] { "beta", "BETA", "other", "item 1" }
            .Select(value => $"{combo}, {value}: ValuePattern; shows {value}"))), results);

        var report = new StringBuilder();
        string Focused()
        {
            var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
            GetGUIThreadInfo(GetWindowThreadProcessId(app.Window, out _), ref info);
            return (GetForegroundWindow() == app.Window ? "front" : "behind") + "/" + (info.Focus == 0 ? "none" : app.Controls.FirstOrDefault(c => c.Value == info.Focus).Key ?? "other");
        }
        foreach (var list in new[] { "raw list", "forms list", "raw list", "forms list" })
        {
            Set(list, "item 1", selected: 2);
            var line = $"{list}: after set {Focused()}";
            new WindowEnumerator().FocusWindow(app.Window);
            line += $", after focus_window {Focused()}";
            new InputSimulator().SendHotkey("down");
            Thread.Sleep(500);
            line += $", down: {Shown(list)}";

            Set(list, "item 1", selected: 2);
            var element = automation.FromHandle(app.Controls[list]);
            if (element.Patterns.ExpandCollapse.IsSupported) element.Patterns.ExpandCollapse.Pattern.Expand();
            else element.FindFirstDescendant(c => c.ByControlType(ControlType.Button))!.Patterns.Invoke.Pattern.Invoke();
            Thread.Sleep(300);
            line += $"; opened {Focused()}";
            new InputSimulator().SendHotkey("down");
            new InputSimulator().SendHotkey("enter");
            Thread.Sleep(500);
            line += $", down+enter: {Shown(list)}";

            Set(list, "item 1", selected: 2);
            element.Focus();
            Thread.Sleep(300);
            line += $"; element.Focus {Focused()}";
            new InputSimulator().SendHotkey("down");
            Thread.Sleep(500);
            report.AppendLine(line + $", down: {Shown(list)}");
        }
        Assert.Fail("\n" + report);

        if (host != "pwsh.exe")
            return;
        var cell = automation.FromHandle(app.Controls["grid"]).FindFirstDescendant(c => c.ByControlType(ControlType.ComboBox))!;
        Assert.Equal("Germany", cell.Patterns.Value.Pattern.Value.Value);
        Assert.Equal("ValuePattern", executor.SetValue(Entry(app.Window, cell), "US").Method); // the cell takes the code and shows the name
        Assert.Equal("United States", cell.Patterns.Value.Pattern.Value.Value);
    }

    private static RefEntry Entry(nint window, AutomationElement element) => new()
    {
        Ref = "w1e1", Hwnd = window, Bbox = new Bbox(0, 0, 0, 0), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
        Element = element, Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "ComboBox" }
    };

    /// <summary>An application in a process of its own, with lists of Windows itself and of Windows Forms. "combo" also takes text of your own.</summary>
    private sealed class ClassicApp : IDisposable
    {
        private const string Script = """
            $code = @'
            using System; using System.Runtime.InteropServices; using System.Windows.Forms;
            public class Country { public string Code { get; set; } public string Name { get; set; } }
            public class ClassicForm : Form {
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr w, int m, IntPtr a, string l);
              static string[] items = { "alpha", "beta", "item 10", "item 1" };
              int y = 5;
              void Say(string name, IntPtr handle) { Console.Out.WriteLine(name + "=" + handle); Console.Out.Flush(); y += 45; }
              void Raw(string name, uint style) {
                IntPtr h = CreateWindowExW(0x200, "COMBOBOX", "", 0x50010000 | style, 5, y, 200, 200, Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                foreach (string s in items) SendMessageW(h, 0x143, IntPtr.Zero, s);
                Say(name, h);
              }
              void Forms(string name, ComboBoxStyle style) {
                ComboBox box = new ComboBox(); box.DropDownStyle = style;
                box.SetBounds(5, y, 200, 25); Controls.Add(box); box.Items.AddRange(items);
                Say(name, box.Handle);
              }
              protected override void OnShown(EventArgs e) {
                base.OnShown(e);
                Raw("raw list", 3); Raw("raw combo", 2);
                Forms("forms list", ComboBoxStyle.DropDownList); Forms("forms combo", ComboBoxStyle.DropDown);
                DataGridView grid = new DataGridView(); grid.SetBounds(5, y, 200, 80); grid.AllowUserToAddRows = false; Controls.Add(grid);
                DataGridViewComboBoxColumn column = new DataGridViewComboBoxColumn(); column.ValueMember = "Code"; column.DisplayMember = "Name";
                column.DataSource = new[] { new Country { Code = "DE", Name = "Germany" }, new Country { Code = "US", Name = "United States" } };
                grid.Columns.Add(column); grid.Rows.Add("DE");
                Say("grid", grid.Handle);
                Say("window", Handle);
              }
            }
            '@
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            Add-Type -TypeDefinition $code -ReferencedAssemblies REFERENCES
            $form = New-Object ClassicForm -Property @{ Text = 'WinGuiMcp classic lists'; Width = 260; Height = 340; Left = 100; Top = 100; StartPosition = 'Manual'; TopMost = $true }
            [System.Windows.Forms.Application]::Run($form)
            """;

        private readonly Process _process;

        public nint Window => Controls["window"];
        public Dictionary<string, nint> Controls { get; } = [];

        public ClassicApp(string host)
        {
            var references = "System.Windows.Forms, System.Drawing" + (host == "pwsh.exe"
                ? ", System.Windows.Forms.Primitives, System.Drawing.Primitives, System.ComponentModel.Primitives, System.Collections, System.Console, System.Runtime, System.Runtime.InteropServices" : "");
            _process = Process.Start(new ProcessStartInfo(host,
                ["-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script.Replace("REFERENCES", references)))])
            {
                RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            var ready = Task.Run(() =>
            {
                while (!Controls.ContainsKey("window") && _process.StandardOutput.ReadLine() is { } line)
                    if (line.Split('=') is [var name, var handle])
                        Controls[name] = nint.Parse(handle);
                return Controls.ContainsKey("window");
            });
            if (ready.Wait(TimeSpan.FromSeconds(60)) && ready.Result)
                return;
            Dispose();
            Assert.Fail("The classic application did not start.");
        }

        public void Dispose()
        {
            _process.Kill();
            _process.WaitForExit(5000);
            _process.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo { public int Size, Flags; public nint Active, Focus, Capture, Menu, MoveSize, Caret; public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern nint GetText(nint window, uint message, nint size, StringBuilder text);
}

/// <summary>As <see cref="BuildServerFactAttribute"/>, with parameters.</summary>
public sealed class BuildServerTheoryAttribute : TheoryAttribute
{
    public BuildServerTheoryAttribute() => Skip = new BuildServerFactAttribute().Skip;
}
