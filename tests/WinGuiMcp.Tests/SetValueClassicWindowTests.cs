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

/// <summary>set_value and type_text on the controls of a classic application, and what the application hears of it. Build server only: it takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class SetValueClassicWindowTests
{
    private static readonly string[] Lists = ["raw list", "forms list"], Combos = ["raw combo", "forms combo"], Fields = ["raw multiline", "forms multiline"];

    /// <summary>Windows PowerShell shows the controls of .NET Framework, PowerShell 7 those of today's .NET.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe", "set_value")]
    [InlineData("powershell.exe", "type_text")]
    [InlineData("pwsh.exe", "set_value")]
    [InlineData("pwsh.exe", "type_text")]
    public void TheApplication_HearsOfTheChange(string host, string tool)
    {
        using var app = new ClassicApp(host);
        var results = new List<string>();
        foreach (var name in Lists)
            results.AddRange([app.Set(tool, name, "beta"), app.Set(tool, name, "BETA"), app.Set(tool, name, "item 1"), app.Set(tool, name, "other"), app.Set(tool, name, "beta", open: true)]);
        foreach (var name in Combos)
            results.AddRange([app.Set(tool, name, "beta"), app.Set(tool, name, "item 1"), app.Set(tool, name, "other"), app.Set(tool, name, "other", inside: true), app.Set(tool, name, "beta", open: true)]);
        foreach (var name in Fields)
            results.Add(app.Set(tool, name, "one\ntwo"));

        const string chosen = "SelectedIndexChanged SelectionChangeCommitted";
        var expected = new List<string>();
        foreach (var (name, forms) in new[] { ("raw list", ""), ("forms list", " " + chosen) })
            expected.AddRange([
                $"{name}, beta: WindowMessage; shows beta; told CBN_SELCHANGE{forms}", $"{name}, BETA: WindowMessage; shows beta; told CBN_SELCHANGE{forms}",
                $"{name}, item 1: WindowMessage; shows item 1; told CBN_SELCHANGE{forms}", $"{name}, other: InvalidArgument; shows alpha; told nothing",
                $"{name}, beta, open: WindowMessage; shows beta; told CBN_SELCHANGE{forms}"]);
        foreach (var (name, listed, text) in new[] { ("raw combo", "CBN_SELCHANGE", "CBN_EDITCHANGE"), ("forms combo", $"CBN_EDITCHANGE CBN_SELCHANGE {chosen} TextChanged", "CBN_EDITCHANGE TextChanged") })
            expected.AddRange([
                $"{name}, beta: WindowMessage; shows beta; told {listed}", $"{name}, item 1: WindowMessage; shows item 1; told {listed}",
                $"{name}, other: WindowMessage; shows other; told {text}", $"{name}, other, inside: WindowMessage; shows other; told {text}",
                $"{name}, beta, open: WindowMessage; shows beta; told {listed}"]);
        expected.AddRange(["raw multiline, one|two: WindowMessage; shows one||two; told EN_CHANGE", "forms multiline, one|two: WindowMessage; shows one||two; told EN_CHANGE TextChanged"]);
        Compare(results, expected);
    }

    private static void Compare(IReadOnlyCollection<string> results, IReadOnlyCollection<string> expected)
    {
        var wrong = results.Zip(expected).Where(r => r.First != r.Second).Select(r => $"got      {r.First}\nexpected {r.Second}").ToList();
        Assert.True(wrong.Count == 0 && results.Count == expected.Count, $"{wrong.Count} of {results.Count} are wrong.\n" + string.Join("\n", wrong));
    }

    /// <summary>Lists that change while the tool works, fields without scrolling, and names that Windows does not search for.</summary>
    [BuildServerTheory]
    [InlineData("set_value")]
    [InlineData("type_text")]
    public void HardCases(string tool)
    {
        using var app = new ClassicApp("powershell.exe");
        const string longText = "a text that is much too wide for this field and does not scroll";
        string[] results = [app.Set(tool, "reloading list", "beta"), app.Set(tool, "reloading list", "beta", open: true), app.Set(tool, "fixed multiline", "1\n2\n3\n4\n5\n6"),
            app.Set(tool, "raw combo", longText), app.Set(tool, "odd list", ""), app.Set(tool, "odd list", "gap")];
        string[] expected = [
            "reloading list, beta: WindowMessage; shows beta; told CBN_SELCHANGE", "reloading list, beta, open: WindowMessage; shows beta; told CBN_SELCHANGE",
            "fixed multiline, 1|2|3|4|5|6: WindowMessage; shows 1||2||3||4||5||6; told EN_CHANGE", $"raw combo, {longText}: WindowMessage; shows {longText}; told CBN_EDITCHANGE",
            "odd list, : WindowMessage; shows ; told CBN_SELCHANGE SelectedIndexChanged SelectionChangeCommitted",
            "odd list, gap: WindowMessage; shows  gap ; told CBN_SELCHANGE SelectedIndexChanged SelectionChangeCommitted"];
        Compare(results, expected);
    }

    /// <summary>Temporary measurement.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void Measure_ItemsOfAnOpenList(string host)
    {
        using var app = new ClassicApp(host);
        var lines = new List<string>();
        foreach (var name in Lists.Concat(Combos))
            foreach (var tool in new[] { "select", "click" })
                foreach (var item in new[] { "beta", "item 1" })
                    lines.Add("measured " + app.Pick(tool, name, item));
        foreach (var name in Lists.Concat(Combos))
            lines.AddRange(app.Dump(name).Select(l => $"measured {name}: {l}"));
        Assert.Fail("\n" + string.Join("\n", lines));
    }

    /// <summary>What must stay as it was.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void OtherControls_KeepTheirWay(string host)
    {
        using var app = new ClassicApp(host);
        Assert.Equal("raw edit, new: ValuePattern; shows new; told EN_CHANGE", app.Set("set_value", "raw edit", "new"));

        var field = app.Controls["raw multiline"];
        SendMessageW(field, 0xC5 /* EM_LIMITTEXT */, 5, 0);
        Assert.StartsWith("raw multiline, 1234567: ValuePattern; shows 1234567;", app.Set("set_value", "raw multiline", "1234567")); // not cut off
        SendMessageW(field, 0xC5, 30000, 0);
        SendMessageW(field, 0xCF /* EM_SETREADONLY */, 1, 0);
        Assert.Equal("raw multiline, new: PatternNotSupported; shows start; told nothing", app.Set("set_value", "raw multiline", "new"));
        SendMessageW(field, 0xCF, 0, 0);
        EnableWindow(field, false);
        Assert.Contains("shows start", app.Set("set_value", "raw multiline", "new"));
        EnableWindow(field, true);

        if (host == "pwsh.exe")
        {
            var cell = app.Element("grid").FindFirstDescendant(c => c.ByControlType(ControlType.ComboBox))!;
            Assert.Equal("Germany", cell.Patterns.Value.Pattern.Value.Value);
            Assert.Equal("ValuePattern", app.Executor.SetValue(app.Entry(cell), "US").Method); // the cell takes the code and shows the name
            Assert.Equal("United States", cell.Patterns.Value.Pattern.Value.Value);
        }
    }

    /// <summary>The application answers the change with a dialog, so it does not return from the notification. That is not an error.</summary>
    [BuildServerFact]
    public void AnApplicationThatOpensADialog_DoesNotHoldUpTheCall()
    {
        using var app = new ClassicApp("powershell.exe");
        Assert.Equal("asking list, beta: WindowMessage; shows beta; told CBN_SELCHANGE SelectedIndexChanged SelectionChangeCommitted", app.Set("set_value", "asking list", "beta"));
        Assert.False(IsWindowEnabled(app.Window)); // the dialog is open
    }

    /// <summary>As above, on the first of the two notifications: the application still gets the second one.</summary>
    [BuildServerFact]
    public void ADialogOnTheFirstNotification_DoesNotKeepTheSecondOneBack()
    {
        using var app = new ClassicApp("powershell.exe");
        Assert.Equal("committing list, beta: WindowMessage; shows beta; told CBN_SELCHANGE SelectedIndexChanged SelectionChangeCommitted", app.Set("set_value", "committing list", "beta"));
        Assert.False(IsWindowEnabled(app.Window));
    }

    /// <summary>A dialog with a list to pick from closes with the choice, before it gets the second notification.</summary>
    [BuildServerFact]
    public void AnApplicationThatClosesTheWindow_IsNoError()
    {
        using var app = new ClassicApp("powershell.exe");
        Assert.Equal("closing list, beta: WindowMessage; shows ; told SelectionChangeCommitted", app.Set("set_value", "closing list", "beta"));
    }

    [BuildServerFact]
    public void AnApplicationThatHangsOnTheChange_IsATimeout()
    {
        using var app = new ClassicApp("powershell.exe");
        var watch = Stopwatch.StartNew();
        var ex = Record.Exception(() => app.Executor.SetValue(app.Entry(app.Element("asking list")), "item 10"));
        Assert.True(UiaCall.IsTimeout(ex), ex?.ToString() ?? "no error");
        Assert.InRange(watch.ElapsedMilliseconds, 0, 12000);
    }

    /// <summary>
    /// An application in a process of its own, with controls of Windows itself ("raw") and of Windows Forms. A "combo" also
    /// takes text of your own. It writes down the notifications that its window receives, and the events of Windows Forms.
    /// </summary>
    private sealed class ClassicApp : IDisposable
    {
        private const string Script = """
            $code = @'
            using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Windows.Forms;
            public class Country { public string Code { get; set; } public string Name { get; set; } }
            public class ClassicForm : Form {
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr w, int m, IntPtr a, string l);
              static string[] items = { "alpha", "beta", "item 10", "item 1" };
              Dictionary<IntPtr, string> names = new Dictionary<IntPtr, string>();
              int x = 5, y = 5, id = 100, reloads = 0;
              static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }
              void Add(string name, IntPtr handle) { names[handle] = name; Say("control " + name + "=" + handle); y += 45; }
              void Raw(string name, string type, uint style, int height) {
                IntPtr h = CreateWindowExW(0x200, type, "", 0x50010000 | style, x, y, 200, height, Handle, (IntPtr)(++id), IntPtr.Zero, IntPtr.Zero);
                if (type == "COMBOBOX") foreach (string s in items) SendMessageW(h, 0x143, IntPtr.Zero, s);
                Add(name, h);
              }
              ComboBox Box(string name, ComboBoxStyle style) {
                ComboBox box = new ComboBox(); box.DropDownStyle = style; box.SetBounds(x, y, 200, 25); Controls.Add(box); box.Items.AddRange(items);
                box.TextChanged += delegate { Say("told " + name + "=TextChanged"); };
                box.SelectedIndexChanged += delegate { Say("told " + name + "=SelectedIndexChanged"); };
                box.SelectionChangeCommitted += delegate { Say("told " + name + "=SelectionChangeCommitted"); };
                Add(name, box.Handle);
                return box;
              }
              protected override void OnShown(EventArgs e) {
                base.OnShown(e);
                Raw("raw list", "COMBOBOX", 3, 200); Raw("raw combo", "COMBOBOX", 2, 200); Raw("raw edit", "EDIT", 0x80, 25); Raw("raw multiline", "EDIT", 0x44, 40);
                Box("forms list", ComboBoxStyle.DropDownList); Box("forms combo", ComboBoxStyle.DropDown);
                TextBox field = new TextBox(); field.Multiline = true; field.SetBounds(5, y, 200, 40); Controls.Add(field);
                field.TextChanged += delegate { Say("told forms multiline=TextChanged"); };
                Add("forms multiline", field.Handle);
                ComboBox asking = Box("asking list", ComboBoxStyle.DropDownList);
                asking.SelectedIndexChanged += delegate {
                  if (asking.SelectedIndex == 1) new Form().ShowDialog();
                  if (asking.SelectedIndex == 2) { int end = Environment.TickCount + 30000; while (Environment.TickCount < end) { } }
                };
                DataGridView grid = new DataGridView(); grid.SetBounds(5, y, 200, 80); grid.AllowUserToAddRows = false; Controls.Add(grid);
                DataGridViewComboBoxColumn column = new DataGridViewComboBoxColumn(); column.ValueMember = "Code"; column.DisplayMember = "Name";
                column.DataSource = new[] { new Country { Code = "DE", Name = "Germany" }, new Country { Code = "US", Name = "United States" } };
                grid.Columns.Add(column); grid.Rows.Add("DE");
                Add("grid", grid.Handle);
                x = 230; y = 5;
                Raw("reloading list", "COMBOBOX", 3, 200); Raw("fixed multiline", "EDIT", 4, 40);
                Box("committing list", ComboBoxStyle.DropDownList).SelectionChangeCommitted += delegate { new Form().ShowDialog(); };
                Box("closing list", ComboBoxStyle.DropDownList).SelectionChangeCommitted += delegate { Close(); };
                ComboBox odd = Box("odd list", ComboBoxStyle.DropDownList); odd.Items.Clear(); odd.Items.AddRange(new object[] { "alpha", "", " gap " });
                Add("window", Handle);
              }
              protected override void WndProc(ref Message m) {
                string name;
                if (m.Msg == 0x111 && names.TryGetValue(m.LParam, out name)) Say("told " + name + "=" + ((m.WParam.ToInt64() >> 16) & 0xffff));
                // Puts one more item at the top when it gets the focus, and another one when the list closes.
                if (m.Msg == 0x111 && names.TryGetValue(m.LParam, out name) && name == "reloading list" && ((m.WParam.ToInt64() >> 16) & 0xffff) == (reloads == 0 ? 3 : 8) && reloads < 2)
                  { reloads++; SendMessageW(m.LParam, 0x14A, IntPtr.Zero, "a new item"); }
                base.WndProc(ref m);
              }
            }
            '@
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            Add-Type -TypeDefinition $code -ReferencedAssemblies REFERENCES
            $form = New-Object ClassicForm -Property @{ Text = 'WinGuiMcp classic controls'; Width = 480; Height = 540; Left = 100; Top = 60; StartPosition = 'Manual'; TopMost = $true }
            [System.Windows.Forms.Application]::Run($form)
            """;

        private readonly Process _process;
        private readonly UIA3Automation _automation = new();
        private readonly List<(string Control, string Event)> _told = [];

        public nint Window => Controls["window"];
        public Dictionary<string, nint> Controls { get; } = [];
        public PatternExecutor Executor { get; } = new(new InputSimulator(), new WindowEnumerator());

        public ClassicApp(string host)
        {
            UiaWarmUp.Once();
            var references = "System.Windows.Forms, System.Drawing" + (host == "pwsh.exe"
                ? ", System.Windows.Forms.Primitives, System.Drawing.Primitives, System.ComponentModel.Primitives, System.Collections, System.Console, System.Runtime, System.Runtime.InteropServices" : "");
            _process = Process.Start(new ProcessStartInfo(host,
                ["-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script.Replace("REFERENCES", references)))])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            })!;
            var ready = new ManualResetEventSlim();
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data?.Split(' ', 2) is not [var kind, var rest] || rest.Split('=') is not [var name, var value])
                    return;
                if (kind == "told")
                    lock (_told) _told.Add((name, value));
                else if (kind == "control")
                {
                    Controls[name] = nint.Parse(value);
                    if (name == "window")
                        ready.Set();
                }
            };
            var errors = new StringBuilder();
            _process.ErrorDataReceived += (_, e) => { lock (errors) errors.AppendLine(e.Data); };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            if (ready.Wait(TimeSpan.FromSeconds(60)))
                return;
            Dispose();
            Assert.Fail("The classic application did not start. " + errors.ToString()[..Math.Min(errors.Length, 1500)]);
        }

        public AutomationElement Element(string control) => _automation.FromHandle(Controls[control]);

        public RefEntry Entry(AutomationElement element, Bbox? bbox = null) => new()
        {
            Ref = "w1e1", Hwnd = Window, Bbox = bbox ?? new Bbox(0, 0, 0, 0), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
            Element = element, Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "ComboBox" }
        };

        /// <summary>Starts from "alpha" or "start". What the tool returns, what the control shows and what the application was told, in words.</summary>
        /// <param name="open">With the list open, which is closed afterwards.</param>
        /// <param name="inside">Through the text field inside the combo box.</param>
        public string Set(string tool, string control, string value, bool open = false, bool inside = false)
        {
            var hwnd = Controls[control];
            var box = !control.Contains("edit") && !control.Contains("multiline");
            if (box)
                SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, 0, 0);
            else
                SetText(hwnd, 0xC /* WM_SETTEXT */, 0, "start");
            if (open)
                SendMessageW(hwnd, 0x14F /* CB_SHOWDROPDOWN */, 1, 0);
            Settle();
            lock (_told) _told.Clear();

            string outcome;
            try
            {
                var element = Element(control);
                if (inside)
                    element = element.FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!;
                outcome = (tool == "set_value" ? Executor.SetValue(Entry(element), value) : Executor.TypeText(Entry(element), value, clearFirst: true, submit: false)).Method;
            }
            catch (ToolException ex) { outcome = ex.Error.Code + (ex.Error.Details?.ContainsKey("outcomeUnknown") is true ? ", may have acted" : ""); }
            catch (Exception ex) { outcome = ex.GetType().Name; }
            if (open)
                SendMessageW(hwnd, 0x14F, 0, 0);
            Settle();

            var text = new StringBuilder(200);
            GetText(hwnd, 0xD /* WM_GETTEXT */, 200, text);
            string[] told;
            lock (_told)
                told = _told.Where(t => t.Control == control).Select(t => Meaning(t.Event)).Where(e => e.Length > 0).Distinct().Order(StringComparer.Ordinal).ToArray();
            return $"{control}, {value}{(open ? ", open" : "")}{(inside ? ", inside" : "")}: {outcome}; shows {text}; told {(told.Length == 0 ? "nothing" : string.Join(" ", told))}"
                .Replace('\r', '|').Replace('\n', '|');
        }

        public List<string> Dump(string control)
        {
            var box = Element(control);
            box.Patterns.ExpandCollapse.Pattern.Expand();
            Settle();
            var lines = new List<string>();
            void Walk(AutomationElement element, int depth, int max)
            {
                var p = element.Properties;
                lines.Add(new string('-', depth) + $" {p.ControlType.ValueOrDefault} '{p.Name.ValueOrDefault}' class {p.ClassName.ValueOrDefault} {p.FrameworkId.ValueOrDefault} hwnd {p.NativeWindowHandle.ValueOrDefault} at {p.BoundingRectangle.ValueOrDefault} {string.Join("+", element.GetSupportedPatterns().Select(x => x.Name))}");
                if (depth < max)
                    foreach (var child in element.FindAllChildren().Take(6))
                        Walk(child, depth + 1, max);
            }
            Walk(box, 0, 3);
            var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
            lines.Add($"GetComboBoxInfo {GetComboBoxInfo(Controls[control], ref info)}, box {Controls[control]}, list {info.List}, owner {GetWindow(info.List, 4)}, parent {GetAncestor(info.List, 1)}, visible {IsWindowVisible(info.List)}");
            if (info.List != 0)
                Walk(_automation.FromHandle(info.List), 0, 1);
            foreach (var window in new[] { Window, info.List })
            {
                var windows = new WindowEnumerator();
                var input = new InputSimulator();
                using var worker = new UiaDispatcher();
                var tools = new WinGuiMcp.Tools.Phase1Tools(new WinGuiMcp.Tools.ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WinGuiMcp.Capture.WindowCapture(), worker));
                var text = tools.Snapshot((int)window).GetAwaiter().GetResult().StructuredContent?.ToString() ?? "null";
                var at = text.IndexOf("item 10", StringComparison.Ordinal);
                lines.Add($"snapshot of {(window == Window ? "window" : "list")}: item 10 at {at} of {text.Length}: {text[Math.Max(0, at - 250)..Math.Min(text.Length, Math.Max(0, at - 250) + 420)].ReplaceLineEndings(" ")}");
            }
            SendMessageW(Controls[control], 0x14F, 0, 0);
            Settle();
            return lines;
        }

        public string Pick(string tool, string control, string item)
        {
            var hwnd = Controls[control];
            SendMessageW(hwnd, 0x14F, 0, 0);
            SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, 0, 0);
            var box = Element(control);
            box.Patterns.ExpandCollapse.Pattern.Expand();
            Settle();
            lock (_told) _told.Clear();
            string outcome, tree = "";
            try
            {
                var found = box.FindAllDescendants(c => c.ByControlType(ControlType.ListItem));
                var one = found.First(e => e.Name == item);
                tree = $"{found.Length} items, list {one.Parent.ClassName} {one.Parent.Properties.NativeWindowHandle.ValueOrDefault != 0}, box {one.Parent.Parent.ClassName}, {string.Join("+", one.GetSupportedPatterns().Select(p => p.Name))}";
                var r = one.BoundingRectangle;
                var entry = Entry(one, new Bbox(r.X, r.Y, r.Width, r.Height));
                outcome = (tool == "select" ? Executor.Select(entry) : Executor.Click(entry, "left", 1)).Method;
            }
            catch (ToolException ex) { outcome = ex.Error.Code + " " + ex.Message; }
            catch (Exception ex) { outcome = ex.GetType().Name + " " + ex.Message; }
            Settle();
            var open = SendMessageW(hwnd, 0x157, 0, 0) != 0;
            string Shown() { var text = new StringBuilder(200); GetText(hwnd, 0xD, 200, text); return text.ToString(); }
            string Told() { lock (_told) return string.Join(" ", _told.Where(t => t.Control == control).Select(t => t.Event)); }
            var first = $"shows {Shown()}, index {SendMessageW(hwnd, 0x147, 0, 0)}, told {Told()}, open {open}";
            SendMessageW(hwnd, 0x14F, 0, 0);
            Settle();
            return $"{control}, {tool} {item}: {outcome}; {first}; closed: shows {Shown()}, told {Told()} | {tree}";
        }

        private static string Meaning(string code) => code switch
        {
            "1" => "CBN_SELCHANGE", "5" => "CBN_EDITCHANGE", "768" => "EN_CHANGE", _ => char.IsDigit(code[0]) ? "" : code
        };

        /// <summary>Waits until the application has been quiet for a moment.</summary>
        private void Settle()
        {
            for (int count = -1, now; ; count = now)
            {
                lock (_told) now = _told.Count;
                if (now == count)
                    return;
                Thread.Sleep(200);
            }
        }

        public void Dispose()
        {
            _process.Kill();
            _process.WaitForExit(5000);
            _process.Dispose();
            _automation.Dispose();
        }
    }

    private struct ComboInfo { public int Size, L1, T1, R1, B1, L2, T2, R2, B2, State; public nint Combo, Edit, List; }
    [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(nint box, ref ComboInfo info);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint which);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(nint window, bool enable);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern nint SetText(nint window, uint message, nint wParam, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern nint GetText(nint window, uint message, nint size, StringBuilder text);
}

/// <summary>As <see cref="BuildServerFactAttribute"/>, with parameters.</summary>
public sealed class BuildServerTheoryAttribute : TheoryAttribute
{
    public BuildServerTheoryAttribute() => Skip = new BuildServerFactAttribute().Skip;
}
