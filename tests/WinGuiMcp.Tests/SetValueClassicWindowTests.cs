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

/// <summary>As <see cref="BuildServerFactAttribute"/>, with parameters.</summary>
public sealed class BuildServerTheoryAttribute : TheoryAttribute
{
    public BuildServerTheoryAttribute() => Skip = new BuildServerFactAttribute().Skip;
}

/// <summary>Whether a classic application notices what the server writes. Build server only: it types and takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class SetValueClassicWindowTests
{
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void Matrix(string host)
    {
        UiaWarmUp.Once();
        using var app = new ClassicApp(host);
        using var automation = new UIA3Automation();
        var executor = new PatternExecutor(new InputSimulator(), new WindowEnumerator());
        var report = new StringBuilder();
        RefEntry Entry(AutomationElement element) => new()
        {
            Ref = "w1e1", Hwnd = app.Window, Bbox = new Bbox(0, 0, 0, 0), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
            Element = element, Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Edit" }
        };
        void Row(string name, string way, Func<AutomationElement, string> act)
        {
            app.Reset(name);
            string outcome;
            var element = automation.FromHandle(app.Controls[name]);
            GetCursorPos(out var before);
            var front = GetForegroundWindow();
            var input = LastInput();
            try { outcome = act(element); }
            catch (Exception ex) { outcome = ex.GetType().Name + " " + ex.Message.Split('\n')[0].Trim(); }
            Thread.Sleep(300);
            GetCursorPos(out var after);
            report.AppendLine($"{name,-16} {way,-18} {outcome,-32} {app.State(name)}; pointer {(before.Equals(after) ? "same" : $"{before.X},{before.Y} to {after.X},{after.Y}")}, input {(LastInput() == input ? "none" : "SENT")}, front {(front == GetForegroundWindow() ? "same" : "changed")} {(GetForegroundWindow() == app.Window ? "app" : "other")}");
        }
        void Rows(string name)
        {
            if (host.StartsWith("pwsh"))
            {
                Row(name, "patterns", e => e.Properties.FrameworkId.ValueOrDefault + " " + e.ClassName + " " + string.Join("+", e.GetSupportedPatterns().Select(p => p.Name)));
                Row(name, "set_value beta", e => executor.SetValue(Entry(e), "beta").Method);
                Row(name, "set_value other", e => executor.SetValue(Entry(e), "other").Method);
            }
            Row(name, "invoke beta", e => Item(e, "beta", i => i.Patterns.Invoke.Pattern.Invoke()));
            Row(name, "invoke item 90", e => Item(e, "item 90", i => i.Patterns.Invoke.Pattern.Invoke()));
            Row(name, "select+invoke 90", e => Item(e, "item 90", i => { i.Patterns.SelectionItem.Pattern.Select(); i.Patterns.Invoke.Pattern.Invoke(); }));
            Row(name, "open and close", e =>
            {
                if (e.Patterns.ExpandCollapse.IsSupported)
                {
                    e.Patterns.ExpandCollapse.Pattern.Expand();
                    Thread.Sleep(300);
                    e.Patterns.ExpandCollapse.Pattern.Collapse();
                    return "collapsed";
                }
                var button = e.FindFirstDescendant(c => c.ByControlType(ControlType.Button));
                button.Patterns.Invoke.Pattern.Invoke();
                Thread.Sleep(300);
                button.Patterns.Invoke.Pattern.Invoke();
                return "same button";
            });
        }

        foreach (var name in app.Controls.Keys.Where(n => ClassicApp.IsCombo(n)))
            Rows(name);
        using (var other = new WpfTestWindow(dialog: true)) // topmost, over the application
        {
            new WindowEnumerator().FocusWindow(other.Handle);
            report.AppendLine("--- another window in front and over it");
            foreach (var name in app.Controls.Keys.Where(n => ClassicApp.IsCombo(n)))
            {
                Row(name, "invoke beta", e => Item(e, "beta", i => i.Patterns.Invoke.Pattern.Invoke()));
                new WindowEnumerator().FocusWindow(other.Handle);
            }
        }

        Assert.Fail("\n" + report);
    }

    private static uint LastInput()
    {
        var info = new LastInputInfo { Size = 8 };
        GetLastInputInfo(ref info);
        return info.Time;
    }

    private struct LastInputInfo { public uint Size, Time; }
    private record struct NativePoint(int X, int Y);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    private static string Open(AutomationElement combo)
    {
        if (combo.Patterns.ExpandCollapse.IsSupported)
        {
            combo.Patterns.ExpandCollapse.Pattern.Expand();
            return "expanded";
        }
        var button = combo.FindFirstDescendant(c => c.ByControlType(ControlType.Button));
        if (button is null)
            return "no button";
        button.Patterns.Invoke.Pattern.Invoke();
        return "button";
    }

    /// <summary>Opens the list and does something with the item "beta".</summary>
    private static string Item(AutomationElement combo, string name, Action<AutomationElement> act)
    {
        var how = Open(combo);
        Thread.Sleep(500);
        var items = combo.FindAllDescendants(c => c.ByControlType(ControlType.ListItem));
        var item = items.FirstOrDefault(i => i.Name == name);
        if (item is null)
            return $"{how}, {items.Length} items";
        try { act(item); }
        catch (Exception ex) { return $"{how}, {ex.GetType().Name}, item {string.Join("/", item.GetSupportedPatterns().Select(p => p.Name))}"; }
        return how + ", done";
    }

    /// <summary>
    /// A .NET Framework application in a process of its own, with plain Windows controls and Windows Forms controls. It
    /// writes down every notification that its window receives, and every event of the Windows Forms controls.
    /// </summary>
    private sealed class ClassicApp : IDisposable
    {
        private const string Script = """
            $code = @'
            using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Windows.Forms;
            public class ClassicForm : Form {
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr w, int m, IntPtr a, string l);
              Dictionary<IntPtr, string> names = new Dictionary<IntPtr, string>();
              int y = 5, id = 100;
              static object[] Items() { List<object> all = new List<object> { "alpha", "beta", "gamma" }; for (int i = 4; i <= 100; i++) all.Add("item " + i); return all.ToArray(); }
              static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }
              void Raw(string name, string type, uint style, int height) {
                IntPtr h = CreateWindowExW(0x200, type, "", 0x50010000 | style, 5, y, 200, height, Handle, (IntPtr)(++id), IntPtr.Zero, IntPtr.Zero);
                if (type == "COMBOBOX") foreach (object s in Items()) SendMessageW(h, 0x143, IntPtr.Zero, (string)s);
                names[h] = name; y += 45;
              }
              void Forms(string name, Control c) {
                c.SetBounds(5, y, 200, 25); Controls.Add(c); names[c.Handle] = name; y += 45;
                c.TextChanged += delegate { Say("ev " + name + " TextChanged"); };
                ComboBox box = c as ComboBox;
                if (box != null) {
                  box.Items.AddRange(Items());
                  box.SelectedIndexChanged += delegate { Say("ev " + name + " SelectedIndexChanged=" + box.SelectedIndex); };
                  box.SelectionChangeCommitted += delegate { Say("ev " + name + " SelectionChangeCommitted"); };
                }
              }
              protected override void OnShown(EventArgs e) {
                base.OnShown(e);
                Raw("raw edit", "EDIT", 0x80, 25);
                Raw("raw multiline", "EDIT", 0x44, 40);
                Raw("raw list", "COMBOBOX", 3, 200);
                Raw("raw combo", "COMBOBOX", 2, 200);
                Forms("forms edit", new TextBox());
                Forms("forms multiline", new TextBox { Multiline = true });
                Forms("forms list", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
                Forms("forms combo", new ComboBox());
                foreach (KeyValuePair<IntPtr, string> n in names) Say("control " + n.Value + "=" + n.Key);
                Say("ready " + Handle);
              }
              protected override void WndProc(ref Message m) {
                string name;
                if (m.Msg == 0x111 && names.TryGetValue(m.LParam, out name)) Say("ev " + name + " " + ((m.WParam.ToInt64() >> 16) & 0xffff));
                base.WndProc(ref m);
              }
            }
            '@
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            Add-Type -TypeDefinition $code -ReferencedAssemblies REFERENCES
            $form = New-Object ClassicForm -Property @{ Text = 'WinGuiMcp classic controls'; Width = 260; Height = 460; Left = 100; Top = 100; StartPosition = 'Manual'; TopMost = $true }
            [System.Windows.Forms.Application]::Run($form)
            """;

        private readonly Process _process;
        private readonly List<string> _events = [];

        public nint Window { get; private set; }
        public Dictionary<string, nint> Controls { get; } = [];

        public ClassicApp(string host)
        {
            _process = Process.Start(new ProcessStartInfo(host,
                ["-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script.Replace("REFERENCES", host == "pwsh.exe" ? "System.Windows.Forms, System.Windows.Forms.Primitives, System.Drawing, System.Drawing.Primitives, System.ComponentModel.Primitives, System.Collections, System.Console, System.Runtime, System.Runtime.InteropServices" : "System.Windows.Forms, System.Drawing")))])
            {
                RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            using var ready = new ManualResetEventSlim();
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data?.StartsWith("control ") is true)
                    Controls[e.Data[8..e.Data.IndexOf('=')]] = nint.Parse(e.Data[(e.Data.IndexOf('=') + 1)..]);
                else if (e.Data?.StartsWith("ready ") is true)
                {
                    Window = nint.Parse(e.Data[6..]);
                    ready.Set();
                }
                else if (e.Data?.StartsWith("ev ") is true)
                    lock (_events) _events.Add(e.Data[3..]);
            };
            _process.BeginOutputReadLine();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(40)), "The classic application did not start.");
        }

        public void Reset(string name)
        {
            var hwnd = Controls[name];
            if (IsCombo(name))
                SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, 0, null);
            else
                SendMessageW(hwnd, 0xC /* WM_SETTEXT */, 0, "start");
            SendMessageW(hwnd, 0x14F /* CB_SHOWDROPDOWN */, 0, null);
            Settle();
            lock (_events) _events.Clear();
        }

        public string SelectWithMessages(string name, int index)
        {
            var hwnd = Controls[name];
            SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, index, null);
            foreach (var code in new[] { 9 /* CBN_SELENDOK */, 1 /* CBN_SELCHANGE */ })
                SendNumber(GetParent(hwnd), 0x111 /* WM_COMMAND */, (code << 16) | GetDlgCtrlID(hwnd), hwnd);
            return "sent";
        }

        public string ReplaceWithMessages(string name, string text)
        {
            SendNumber(Controls[name], 0xB1 /* EM_SETSEL */, 0, -1);
            SendMessageW(Controls[name], 0xC2 /* EM_REPLACESEL */, 1, text);
            return "sent";
        }

        /// <summary>What the control shows, and what the application was told.</summary>
        public string State(string name)
        {
            Settle();
            var hwnd = Controls[name];
            var text = new StringBuilder(200);
            GetText(hwnd, 0xD /* WM_GETTEXT */, 200, text);
            var state = $"text '{text}'" + (IsCombo(name)
                ? $", item {SendMessageW(hwnd, 0x147 /* CB_GETCURSEL */, 0, null)}, open {SendMessageW(hwnd, 0x157 /* CB_GETDROPPEDSTATE */, 0, null)}"
                : $", modified {SendMessageW(hwnd, 0xB8 /* EM_GETMODIFY */, 0, null)}");
            lock (_events)
                return state + ", told: " + string.Join(" ", _events.Where(e => e.StartsWith(name + " ")).Select(e => Meaning(e[(name.Length + 1)..])));
        }

        public static bool IsCombo(string name) => name.Contains("combo") || name.Contains("list");

        private static string Meaning(string code) => code switch
        {
            "1" => "CBN_SELCHANGE", "3" or "4" or "256" or "512" => "(focus)", "5" => "CBN_EDITCHANGE", "6" => "CBN_EDITUPDATE", "7" => "CBN_DROPDOWN",
            "8" => "CBN_CLOSEUP", "9" => "CBN_SELENDOK", "10" => "CBN_SELENDCANCEL", "768" => "EN_CHANGE", "1024" => "EN_UPDATE", _ => code
        };

        /// <summary>Waits until the application has been quiet for a moment.</summary>
        private void Settle()
        {
            for (int count = -1, now; ; count = now)
            {
                lock (_events) now = _events.Count;
                if (now == count)
                    return;
                Thread.Sleep(300);
            }
        }

        public void Dispose()
        {
            _process.Kill();
            _process.WaitForExit(5000);
            _process.Dispose();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint SendMessageW(nint window, uint message, nint wParam, string? lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern nint SendNumber(nint window, uint message, nint wParam, nint lParam);

        [DllImport("user32.dll")]
        private static extern nint GetParent(nint window);

        [DllImport("user32.dll")]
        private static extern int GetDlgCtrlID(nint window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern nint GetText(nint window, uint message, nint size, StringBuilder text);
    }
}
