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

/// <summary>Whether a classic application notices what the server writes. Build server only: it types and takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class SetValueClassicWindowTests
{
    [BuildServerFact]
    public void Matrix()
    {
        UiaWarmUp.Once();
        using var app = new ClassicApp();
        using var automation = new UIA3Automation();
        var executor = new PatternExecutor(new InputSimulator(), new WindowEnumerator());
        var report = new StringBuilder();
        foreach (var name in app.Controls.Keys)
        {
            var hwnd = app.Controls[name];
            var combo = name.Contains("combo") || name.Contains("list");
            void Row(string way, Func<AutomationElement, string> act)
            {
                app.Reset(name);
                string outcome;
                try { outcome = act(automation.FromHandle(hwnd)); }
                catch (ToolException ex) { outcome = ex.Error.Code + (ex.Error.Details?.ContainsKey("outcomeUnknown") is true ? "?" : ""); }
                catch (Exception ex) { outcome = ex.GetType().Name + " " + ex.Message.Split('\n')[0].Trim(); }
                report.AppendLine($"{name,-16} {way,-22} {outcome,-28} {app.State(name)}");
            }
            RefEntry Entry(AutomationElement element) => new()
            {
                Ref = "w1e1", Hwnd = app.Window, Bbox = new Bbox(0, 0, 0, 0), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
                Element = element, Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Edit" }
            };

            Row("keys", e => executor.TypeText(Entry(e), "b", clearFirst: false, submit: false, "keyboard").Method);
            Row("set_value beta", e => executor.SetValue(Entry(e), "beta").Method);
            Row("type_text auto beta", e => executor.TypeText(Entry(e), "beta", clearFirst: true, submit: false).Method);
            if (!combo)
                continue;
            Row("set_value other", e => executor.SetValue(Entry(e), "other").Method);
            Row("patterns", e => string.Join("+", e.GetSupportedPatterns().Select(p => p.Name)) + " children " + string.Join("+", e.FindAllChildren().Select(c => c.ControlType + ":" + string.Join("/", c.GetSupportedPatterns().Select(p => p.Name)))));
            Row("edit inside", e =>
            {
                var edit = e.FindFirstDescendant(c => c.ByControlType(ControlType.Edit));
                return edit is null ? "no edit" : executor.SetValue(Entry(edit), "beta").Method;
            });
            Row("edit inside, other", e =>
            {
                var edit = e.FindFirstDescendant(c => c.ByControlType(ControlType.Edit));
                return edit is null ? "no edit" : executor.SetValue(Entry(edit), "other").Method;
            });
            Row("select, stay open", e => Item(e, i => i.Patterns.SelectionItem.Pattern.Select()));
            Row("select, invoke button", e => Item(e, i => i.Patterns.SelectionItem.Pattern.Select()) + "; " + Open(e));
            Row("default action", e => Item(e, i => i.Patterns.LegacyIAccessible.Pattern.DoDefaultAction()));
            Row("invoke", e => Item(e, i => i.Patterns.Invoke.Pattern.Invoke()));
            Row("messages", e => app.SelectWithMessages(name, 1));
        }

        foreach (var name in app.Controls.Keys.Where(n => n.Contains("multiline")))
        {
            app.Reset(name);
            var element = automation.FromHandle(app.Controls[name]);
            string outcome;
            try { element.Patterns.LegacyIAccessible.Pattern.SetValue("beta"); outcome = "ok"; } catch (Exception ex) { outcome = ex.GetType().Name; }
            report.AppendLine($"{name,-16} legacy set value       {outcome,-28} {app.State(name)}");
            app.Reset(name);
            report.AppendLine($"{name,-16} messages               {app.ReplaceWithMessages(name, "beta"),-28} {app.State(name)}");
        }

        Assert.Fail("\n" + report);
    }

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
    private static string Item(AutomationElement combo, Action<AutomationElement> act)
    {
        var how = Open(combo);
        Thread.Sleep(500);
        var items = combo.FindAllDescendants(c => c.ByControlType(ControlType.ListItem));
        var item = items.FirstOrDefault(i => i.Name == "beta");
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
              static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }
              void Raw(string name, string type, uint style, int height) {
                IntPtr h = CreateWindowExW(0x200, type, "", 0x50010000 | style, 5, y, 200, height, Handle, (IntPtr)(++id), IntPtr.Zero, IntPtr.Zero);
                if (type == "COMBOBOX") foreach (string s in new[] { "alpha", "beta", "gamma" }) SendMessageW(h, 0x143, IntPtr.Zero, s);
                names[h] = name; y += 45;
              }
              void Forms(string name, Control c) {
                c.SetBounds(5, y, 200, 25); Controls.Add(c); names[c.Handle] = name; y += 45;
                c.TextChanged += delegate { Say("ev " + name + " TextChanged"); };
                ComboBox box = c as ComboBox;
                if (box != null) {
                  box.Items.AddRange(new object[] { "alpha", "beta", "gamma" });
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
            Add-Type -TypeDefinition $code -ReferencedAssemblies System.Windows.Forms, System.Drawing
            $form = New-Object ClassicForm -Property @{ Text = 'WinGuiMcp classic controls'; Width = 260; Height = 460; Left = 100; Top = 100; StartPosition = 'Manual'; TopMost = $true }
            [Windows.Forms.Application]::Run($form)
            """;

        private readonly Process _process;
        private readonly List<string> _events = [];

        public nint Window { get; private set; }
        public Dictionary<string, nint> Controls { get; } = [];

        public ClassicApp()
        {
            _process = Process.Start(new ProcessStartInfo("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))])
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

        private static bool IsCombo(string name) => name.Contains("combo") || name.Contains("list");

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
