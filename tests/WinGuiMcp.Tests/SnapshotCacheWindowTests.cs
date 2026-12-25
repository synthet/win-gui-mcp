using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tests;

/// <summary>A snapshot of a real window is the same with and without the cache. The window never takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class SnapshotCacheWindowTests
{
    public SnapshotCacheWindowTests() => UiaWarmUp.Once();

    [Theory]
    [InlineData("control", false)]
    [InlineData("control", true)]
    [InlineData("content", true)]
    public void TheCache_ChangesNothingInTheResult(string detail, bool includeOffscreen)
    {
        using var window = new FormWindow();
        // The first read makes WPF build its automation tree.
        Read(window.Handle, false, detail, includeOffscreen);

        var live = Read(window.Handle, false, detail, includeOffscreen);
        var cached = Read(window.Handle, true, detail, includeOffscreen);

        Assert.Equal(live, cached);
        foreach (var expected in new[] { "typed text", "Toggle", "rangeValue", "\"selected\":true", "Expanded", "\"enabled\":false" })
            Assert.Contains(expected, cached);
        Assert.DoesNotContain("hunter2", cached);
    }

    private static string Read(nint handle, bool cache, string detail, bool includeOffscreen)
    {
        using var builder = new UiaSnapshotBuilder { UseCache = cache };
        var tree = builder.Build(new SnapshotSession(new SystemClock()), handle, "window", detail, includeOffscreen).Tree;
        return Regex.Replace(JsonSerializer.Serialize(tree, new JsonSerializerOptions(JsonSerializerDefaults.Web)), "\"ref\":\"[^\"]*\"", "");
    }

    private sealed class FormWindow : IDisposable
    {
        private readonly Thread _thread;
        private Dispatcher? _dispatcher;
        private Exception? _error;

        public nint Handle { get; private set; }

        public FormWindow()
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                try
                {
                    var list = new ListBox { Height = 60 };
                    for (var i = 1; i <= 12; i++)
                        list.Items.Add($"item {i}"); // the last ones are offscreen
                    list.SelectedIndex = 1;
                    var panel = new StackPanel();
                    foreach (var control in new UIElement[]
                    {
                        new TextBox { Text = "typed text" }, new PasswordBox { Password = "hunter2" }, new CheckBox { Content = "check", IsChecked = true },
                        new Slider { Maximum = 10, Value = 4 }, new ProgressBar { Value = 30, Height = 10 }, new Button { Content = "off", IsEnabled = false },
                        new Expander { Header = "more", IsExpanded = true, Content = new TextBlock { Text = "inside" } }, list,
                        new TabControl { Items = { new TabItem { Header = "one", Content = new RadioButton { Content = "radio" } }, new TabItem { Header = "two" } } }
                    })
                        panel.Children.Add(control);
                    AutomationProperties.SetName(panel.Children[0], "text");
                    var window = new Window
                    {
                        Title = "WinGuiMcp snapshot test", Content = panel, Width = 300, Height = 420, Left = 100, Top = 100,
                        WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false
                    };
                    window.Show();
                    Handle = new WindowInteropHelper(window).Handle;
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ready.Set);
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    _error = ex;
                    ready.Set();
                }
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(20)), "The WPF window did not open.");
            Assert.Null(_error);
        }

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
