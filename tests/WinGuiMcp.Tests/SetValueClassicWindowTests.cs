using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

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

    /// <summary>
    /// UI Automation only highlights an item of an open list when it selects it: closing the list brings the old choice back, and
    /// the application hears of neither. Invoking the item does nothing in Windows Forms of today's .NET.
    /// </summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void AnItemOfAnOpenList_IsChosen(string host)
    {
        using var app = new ClassicApp(host);
        const string chosen = "SelectedIndexChanged SelectionChangeCommitted";
        var results = new List<string>();
        var expected = new List<string>();
        foreach (var (name, told) in new[] { ("raw list", "CBN_SELCHANGE"), ("renamed list", "CBN_SELCHANGE"), ("forms list", $"CBN_SELCHANGE {chosen}"), ("raw combo", "CBN_SELCHANGE"), ("forms combo", $"CBN_EDITCHANGE CBN_SELCHANGE {chosen} TextChanged") })
            foreach (var (item, number) in new[] { ("beta", 1), ("item 1", 3) })
                foreach (var tool in new[] { "select", "click" })
                {
                    results.Add(app.Pick(tool, name, number));
                    expected.Add($"{name}, {tool} {number}: WindowMessage; closed; shows {item}, number {number}; told {told}");
                }
        results.Add(app.Pick("select", "twin list", 2)); // the first one has the same name
        expected.Add($"twin list, select 2: WindowMessage; closed; shows twin, number 2; told CBN_SELCHANGE {chosen}");
        app.Set("set_value", "reloading list", "beta");
        results.Add(app.Pick("select", "reloading list", 3)); // gets one more item at the top when it closes
        expected.Add("reloading list, select 3: InvalidArgument, may have acted; closed; shows a new item, number 1; told nothing");
        Compare(results, expected);
    }

    /// <summary>The application answers the choice with a dialog or closes its window, and a dialog keeps the user from the lists.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void AnItem_WhenTheApplicationAnswersWithAWindow(string host)
    {
        const string told = "told CBN_SELCHANGE SelectedIndexChanged SelectionChangeCommitted";
        using (var asking = new ClassicApp(host))
            Assert.Equal($"asking list, select 1: WindowMessage; closed; shows beta, number 1; {told}", asking.Pick("select", "asking list", 1));
        using (var committing = new ClassicApp(host))
        {
            Assert.Equal($"committing list, click 1: WindowMessage; closed; shows beta, number 1; {told}", committing.Pick("click", "committing list", 1));
            Assert.False(IsWindowEnabled(committing.Window)); // the dialog is open
            Assert.Equal("raw list, select 1: ElementNotEnabled; open; shows alpha, number 0; told nothing", committing.Pick("select", "raw list", 1));
        }
        using var closing = new ClassicApp(host);
        Assert.StartsWith("closing list, select 1: WindowMessage; closed; shows , number 0; told SelectionChangeCommitted", closing.Pick("select", "closing list", 1));
    }

    /// <summary>The open list is a window of its own, so the check has to ask about the window of the box.</summary>
    [BuildServerFact]
    public void TheListOfAProtectedWindow_IsProtectedToo()
    {
        using var app = new ClassicApp("powershell.exe");
        var (windows, input, session) = (new WindowEnumerator(), new InputSimulator(), new SnapshotSession(new SystemClock()));
        var guard = new ProtectedWindows(new Dictionary<nint, string> { [app.Window] = ProtectedWindows.ReasonConfigured }, [], root: h => NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT), processName: _ => "");
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), protectedWindows: guard);
        var snapshot = tools.Snapshot((int)app.Open("raw list"), "window", "control", includeOffscreen: true);
        var item = snapshot.Tree.Children!.Single(n => n.Name == "beta");

        Assert.Equal(ErrorCodes.TargetNotAllowed, Assert.Throws<ToolException>(() => tools.Select(item.Ref, includeSnapshot: false)).Error.Code);
        Assert.Equal(ErrorCodes.TargetNotAllowed, Assert.Throws<ToolException>(() => tools.Click(item.Ref, null, null, "left", 1, includeSnapshot: false)).Error.Code);
        Assert.Equal("alpha", ClassicApp.Shown(app.Controls["raw list"]));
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
    internal sealed class ClassicApp : IDisposable
    {
        private const string Script = """
            $code = @'
            using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Windows.Forms;
            public class Country { public string Code { get; set; } public string Name { get; set; } }
            public class ClassicForm : Form {
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr w, int m, IntPtr a, string l);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetClassInfoW(IntPtr i, string c, out WindowClass info);
              [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WindowClass info);
              struct WindowClass { public uint Style; public IntPtr Procedure; public int A, B; public IntPtr Instance, Icon, Cursor, Background, Menu, Name; }
              static string[] items = { "alpha", "beta", "item 10", "item 1" };
              Dictionary<IntPtr, string> names = new Dictionary<IntPtr, string>();
              int x = 5, y = 5, id = 100, reloads = 0;
              static void Say(string line) { Console.Out.WriteLine(line); Console.Out.Flush(); }
              void Add(string name, IntPtr handle) { names[handle] = name; Say("control " + name + "=" + handle); y += 45; }
              void Raw(string name, string type, uint style, int height) {
                IntPtr h = CreateWindowExW(0x200, type, "", 0x50010000 | style, x, y, 200, height, Handle, (IntPtr)(++id), IntPtr.Zero, IntPtr.Zero);
                if (type != "EDIT") foreach (string s in items) SendMessageW(h, 0x143, IntPtr.Zero, s);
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
                // A box of Windows itself under another name, as VB6 and Delphi have them.
                WindowClass info; GetClassInfoW(IntPtr.Zero, "COMBOBOX", out info);
                info.Name = Marshal.StringToHGlobalUni("RenamedBox"); info.Style |= 0x4000; RegisterClassW(ref info);
                Raw("renamed list", "RenamedBox", 3, 200);
                Raw("reloading list", "COMBOBOX", 3, 200); Raw("fixed multiline", "EDIT", 4, 40);
                Box("committing list", ComboBoxStyle.DropDownList).SelectionChangeCommitted += delegate { new Form().ShowDialog(); };
                Box("closing list", ComboBoxStyle.DropDownList).SelectionChangeCommitted += delegate { Close(); };
                ComboBox twin = Box("twin list", ComboBoxStyle.DropDownList); twin.Items.Clear(); twin.Items.AddRange(new object[] { "alpha", "twin", "twin" });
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
            $form = New-Object ClassicForm -Property @{ Text = 'TITLE'; Width = 480; Height = 540; Left = 100; Top = 60; StartPosition = 'Manual'; TopMost = $true }
            [System.Windows.Forms.Application]::Run($form)
            """;

        private readonly Process _process;
        private readonly UIA3Automation _automation = new();
        private readonly List<(string Control, string Event)> _told = [];

        public nint Window => Controls["window"];
        public Dictionary<string, nint> Controls { get; } = [];
        public PatternExecutor Executor { get; } = new(new InputSimulator(), new WindowEnumerator());

        public ClassicApp(string host, string title = "WinGuiMcp classic controls")
        {
            UiaWarmUp.Once();
            var references = "System.Windows.Forms, System.Drawing" + (host == "pwsh.exe"
                ? ", System.Windows.Forms.Primitives, System.Drawing.Primitives, System.ComponentModel.Primitives, System.Collections, System.Console, System.Runtime, System.Runtime.InteropServices" : "");
            _process = Process.Start(new ProcessStartInfo(host,
                ["-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script.Replace("REFERENCES", references).Replace("TITLE", title)))])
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

        public RefEntry Entry(AutomationElement element) => new()
        {
            Ref = "w1e1", Hwnd = Window, Bbox = new Bbox(0, 0, 0, 0), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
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

            var outcome = Outcome(() =>
            {
                var element = Element(control);
                if (inside)
                    element = element.FindFirstDescendant(c => c.ByControlType(ControlType.Edit))!;
                return tool == "set_value" ? Executor.SetValue(Entry(element), value) : Executor.TypeText(Entry(element), value, clearFirst: true, submit: false);
            });
            if (open)
                SendMessageW(hwnd, 0x14F, 0, 0);
            Settle();

            return $"{control}, {value}{(open ? ", open" : "")}{(inside ? ", inside" : "")}: {outcome}; shows {Shown(hwnd)}; told {Told(control)}"
                .Replace('\r', '|').Replace('\n', '|');
        }

        /// <summary>Opens the list with the first item chosen, then uses the tool on the item with this number, from 0.</summary>
        public string Pick(string tool, string control, int number)
        {
            var hwnd = Controls[control];
            var item = _automation.FromHandle(Open(control)).FindAllChildren(c => c.ByControlType(ControlType.ListItem))[number];
            var outcome = Outcome(() => tool == "select" ? Executor.Select(Entry(item)) : Executor.Click(Entry(item), "left", 1));
            Settle();
            var open = SendMessageW(hwnd, 0x157 /* CB_GETDROPPEDSTATE */, 0, 0) != 0;
            SendMessageW(hwnd, 0x14F, 0, 0);
            Settle();
            return $"{control}, {tool} {number}: {outcome}; {(open ? "open" : "closed")}; shows {Shown(hwnd)}, number {SendMessageW(hwnd, 0x147 /* CB_GETCURSEL */, 0, 0)}; told {Told(control, count: true)}";
        }

        /// <summary>Opens the list with the first item chosen.</summary>
        /// <returns>The window of the list.</returns>
        public nint Open(string control)
        {
            var hwnd = Controls[control];
            SendMessageW(hwnd, 0x14E /* CB_SETCURSEL */, 0, 0);
            SendMessageW(hwnd, 0x14F /* CB_SHOWDROPDOWN */, 1, 0);
            Settle();
            lock (_told) _told.Clear();
            var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
            Assert.True(GetComboBoxInfo(hwnd, ref info));
            return info.List;
        }

        public void Close(string control)
        {
            SendMessageW(Controls[control], 0x14F, 0, 0);
            Settle();
        }

        private static string Outcome(Func<ActionResult> act)
        {
            try { return act().Method; }
            catch (ToolException ex) { return ex.Error.Code + (ex.Error.Details?.ContainsKey("outcomeUnknown") is true ? ", may have acted" : ""); }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        public static string Shown(nint control)
        {
            var text = new StringBuilder(200);
            GetText(control, 0xD /* WM_GETTEXT */, 200, text);
            return text.ToString();
        }

        /// <param name="count">Says how often each notification of a choice came, when it was more than once.</param>
        private string Told(string control, bool count = false)
        {
            lock (_told)
            {
                var told = _told.Where(t => t.Control == control).Select(t => Meaning(t.Event)).Where(e => e.Length > 0).GroupBy(e => e)
                    .Select(e => count && e.Count() > 1 && e.Key.Contains("Sel", StringComparison.OrdinalIgnoreCase) ? $"{e.Key} x{e.Count()}" : e.Key).Order(StringComparer.Ordinal).ToArray();
                return told.Length == 0 ? "nothing" : string.Join(" ", told);
            }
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
