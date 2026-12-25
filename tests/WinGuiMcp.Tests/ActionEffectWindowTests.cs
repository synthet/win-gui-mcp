using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using Xunit.Abstractions;

namespace WinGuiMcp.Tests;

/// <summary>
/// ADR-0003 with real windows. No input is sent, because every action goes through a UIA pattern, but UIA can bring them to
/// the front for a moment. A run on a PC in use should leave this class out, like the other classes that open windows (wgui-g5koc).
/// Other tests open windows at the same time, so these look only at their own.
/// </summary>
public sealed class ActionEffectWindowTests(ITestOutputHelper output)
{
    private sealed class App : IDisposable
    {
        private readonly Thread _thread;
        private Dispatcher? _dispatcher;
        private Exception? _error;

        public nint Handle { get; private set; }
        public nint Dialog { get; private set; }

        public App()
        {
            UiaWarmUp.Once();
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                try
                {
                    var list = new ListBox { Height = 60 };
                    for (var i = 1; i <= 40; i++)
                    {
                        var item = new ListBoxItem { Content = $"item {i}" };
                        AutomationProperties.SetAutomationId(item, $"item{i}"); // the text in it has the same name
                        list.Items.Add(item);
                    }
                    var panel = new StackPanel();
                    var window = Open("WinGuiMcp effect main", panel);
                    Add("nothing", new Button { Content = "nothing" });
                    Add("open", new Button { Content = "open" }).Click += (_, _) => Dialog = HandleOf(Open("WinGuiMcp effect dialog", new TextBlock()));
                    Add("close", new Button { Content = "close" }).Click += (_, _) => window.Close();
                    Add("hide", new Button { Content = "hide" }).Click += (_, _) => window.Hide();
                    Add("box", new CheckBox { Content = "box" });
                    Add("text", new TextBox());
                    Add("list", list);
                    Add("closed", new Expander { Header = "closed" });
                    Add("opened", new Expander { Header = "opened", IsExpanded = true });
                    Handle = HandleOf(window);
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ready.Set);
                    Dispatcher.Run();

                    T Add<T>(string id, T control) where T : FrameworkElement
                    {
                        AutomationProperties.SetAutomationId(control, id);
                        panel.Children.Add(control);
                        return control;
                    }
                }
                catch (Exception ex)
                {
                    _error = ex;
                    ready.Set();
                }
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(20)), "The window did not open.");
            Assert.Null(_error);
        }

        private static Window Open(string title, object content)
        {
            var window = new Window { Title = title, Content = content, Width = 300, Height = 420, Left = 100, Top = 100, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            return window;
        }

        private static nint HandleOf(Window window) => new WindowInteropHelper(window).Handle;

        public void Minimise(bool minimised) => _dispatcher!.Invoke(() =>
            ((Window)HwndSource.FromHwnd(Handle)!.RootVisual).WindowState = minimised ? WindowState.Minimized : WindowState.Normal);

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(10));
        }
    }

    /// <param name="slow">Lets the watch take ten times as long, for a test that depends on what WPF does in that time.</param>
    private static ToolService Service(bool slow = false)
    {
        var clock = Stopwatch.StartNew();
        var windows = new WindowEnumerator();
        var input = new InputSimulator(_ => throw new InvalidOperationException("No input may be sent."));
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture())
        {
            Effects = slow ? new ActionEffects { NowMs = () => clock.ElapsedMilliseconds / 10 } : new ActionEffects()
        };
    }

    /// <summary>Runs a tool on the element with this automation id, through execute_tool.</summary>
    private static async Task<JsonNode> Act(ToolService service, nint window, string tool, string element, JsonObject? args = null)
    {
        var find = new JsonObject { ["handle"] = (int)window, ["by"] = "automationId", ["value"] = element, ["match"] = "exact" };
        args ??= [];
        args["ref"] = Result(await ToolCatalogRegistry.ExecuteToolAsync(service, "find_element", find))["ref"]!.DeepClone();
        return Result(await ToolCatalogRegistry.ExecuteToolAsync(service, tool, args));
    }

    /// <summary>execute_tool can wrap the result of the tool.</summary>
    private static JsonNode Result(object value)
    {
        var node = JsonNode.Parse(ToolResponse.Serialize(value))!;
        return node["result"] as JsonObject ?? node;
    }

    private static JsonNode? Entry(JsonNode effect, string list, nint window) =>
        effect[list]!.AsArray().SingleOrDefault(w => (int)w!["handle"]! == (int)window);

    [Fact]
    public async Task AClickThatOpensADialog_NamesIt()
    {
        using var app = new App();

        var effect = (await Act(Service(slow: true), app.Handle, "click", "open"))["effect"]!;

        output.WriteLine(effect.ToJsonString());
        Assert.Equal("changed", (string)effect["windows"]!);
        var dialog = Entry(effect, "opened", app.Dialog);
        Assert.NotNull(dialog);
        Assert.Equal("WinGuiMcp effect dialog", (string)dialog["title"]!);
        Assert.Equal(Process.GetCurrentProcess().ProcessName, (string)dialog["processName"]!);
        Assert.Null(Entry(effect, "opened", app.Handle));
        Assert.Null(Entry(effect, "closed", app.Handle));
    }

    [Theory]
    [InlineData("close", false)]
    [InlineData("close", true)]
    [InlineData("hide", false)]
    public async Task AClickThatClosesTheWindow_NamesIt(string button, bool includeSnapshot)
    {
        using var app = new App();
        var service = Service(slow: true);
        JsonNode effect;

        if (includeSnapshot)
        {
            var ex = await Assert.ThrowsAsync<ToolException>(() => Act(service, app.Handle, "click", button, new JsonObject { ["includeSnapshot"] = true }));
            Assert.Equal(ErrorCodes.WindowGone, ex.Error.Code);
            Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
            effect = JsonNode.Parse(ToolResponse.Serialize(ex.Error.Details["effect"]!))!;
        }
        else
        {
            effect = (await Act(service, app.Handle, "click", button))["effect"]!;
        }

        Assert.Equal("changed", (string)effect["windows"]!);
        Assert.Equal("WinGuiMcp effect main", (string)Entry(effect, "closed", app.Handle)!["title"]!);
    }

    [Theory]
    [InlineData("click", "nothing", null)]
    [InlineData("toggle", "box", null)]
    [InlineData("select", "item1", null)]
    [InlineData("expand", "closed", null)]
    [InlineData("collapse", "opened", null)]
    [InlineData("set_value", "text", """{ "value": "new" }""")]
    [InlineData("type_text", "text", """{ "text": "new", "method": "pattern" }""")]
    [InlineData("scroll", "list", """{ "direction": "down" }""")]
    public async Task ActionsWithARef_ReportTheirEffect(string tool, string element, string? args)
    {
        using var app = new App();

        var result = await Act(Service(), app.Handle, tool, element, args is null ? null : JsonNode.Parse(args)!.AsObject());

        output.WriteLine(result.ToJsonString());
        Assert.True((bool)result["ok"]!);
        var effect = result["effect"]!;
        Assert.NotEqual("unknown", (string)effect["windows"]!);
        Assert.Null(Entry(effect, "opened", app.Handle));
        Assert.Null(Entry(effect, "closed", app.Handle));
        // UIA brings the window to the front before it acts. That is not an effect of the action.
        if (effect["foreground"] is { } front && (int)front["handle"]! == (int)app.Handle)
            Assert.False((bool)front["changed"]!);
    }

    [Fact]
    public async Task AnApplicationThatHangsAfterTheClick_DoesNotHoldUpTheReport()
    {
        using var app = OtherProcess.ThatHangsOnClick();
        var service = Service();
        await ToolCatalogRegistry.ExecuteToolAsync(service, "snapshot", new JsonObject { ["handle"] = (int)app.Handles[0] }); // starting UI Automation takes time of its own
        var watch = Stopwatch.StartNew();
        var effect = (await Act(service, app.Handles[0], "click", "hang"))["effect"]!;

        var elapsed = watch.ElapsedMilliseconds;
        Assert.True(IsHungAppWindow(app.Handles[0]) || SendMessageTimeoutW(app.Handles[0], 0, 0, 0, 0, 500, out _) == 0, "The application does not hang.");
        Assert.True(elapsed < 5000, $"{elapsed} ms");
        Assert.NotEqual("unknown", (string)effect["windows"]!);
    }

    [Fact]
    public void AMinimisedWindow_StaysInTheList()
    {
        using var app = new App();

        Assert.Contains(app.Handle, ActionEffects.LookAtDesktop().Windows);
        app.Minimise(true);
        Assert.Contains(app.Handle, ActionEffects.LookAtDesktop().Windows);
        app.Minimise(false);
        Assert.Contains(app.Handle, ActionEffects.LookAtDesktop().Windows);
    }

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);

    /// <summary>ADR-0003 asks for the cost of one look. The windows belong to a process that never handles messages.</summary>
    [Fact]
    public void TheCostOfALook_WithThirtyMoreWindows()
    {
        using var other = new OtherProcess(windows: 30);
        var effects = new ActionEffects();
        effects.Start();

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            ActionEffects.LookAtDesktop();
        var look = watch.Elapsed.TotalMilliseconds / 20;
        watch.Restart();
        EffectBaseline? before = null;
        for (var i = 0; i < 20; i++)
            before = effects.Start();
        var start = watch.Elapsed.TotalMilliseconds / 20;
        watch.Restart();
        effects.Finish(before, 0);

        Assert.True(look < ActionEffects.PollMs, $"{look} ms");
        output.WriteLine($"{before!.View.Windows.Count} windows: one look {look:F2} ms, the first look with titles {start:F2} ms, the watch after the action {watch.ElapsedMilliseconds} ms");
        Assert.All(other.Handles, h => Assert.StartsWith("WinGuiMcp modal test", before.Windows[h].Title));
        Assert.All(other.Handles, h => Assert.Equal("powershell", before.Windows[h].ProcessName));
    }
}
