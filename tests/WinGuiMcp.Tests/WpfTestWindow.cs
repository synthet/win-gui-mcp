using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WinGuiMcp.Tests;

/// <summary>
/// A small WPF window with another window over its centre: its open drop-down list, or a dialog that looks the same. Both
/// are topmost, but never take the focus. WPF shows the list in a window of its own, while UI Automation lists the items
/// under the main window.
/// </summary>
internal sealed class WpfTestWindow : IDisposable
{
    private readonly Thread _thread;
    private Dispatcher? _dispatcher;
    private Exception? _error;

    public nint Handle { get; private set; }

    /// <summary>The dialog; 0 with a drop-down list.</summary>
    public nint Dialog { get; private set; }

    public WpfTestWindow(bool dialog = false, bool listOverTheBox = false)
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            try
            {
                var list = new ComboBox { VerticalAlignment = VerticalAlignment.Top };
                for (var i = 1; i <= 6; i++)
                    list.Items.Add(new ComboBoxItem { Content = $"item {i}", Height = 35, HorizontalContentAlignment = HorizontalAlignment.Center });
                // As wide as the list and not as high, with its centre on the text of the first item.
                var panel = new UserControl { Content = list, Height = 81, VerticalAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(panel, "panel");
                var window = Open("WinGuiMcp main", dialog ? new Button { Content = "OK" } : panel, owner: null);
                Handle = new WindowInteropHelper(window).Handle;
                if (dialog)
                    Dialog = new WindowInteropHelper(Open("WinGuiMcp dialog", new Button { Content = "OK" }, window)).Handle;
                else
                {
                    if (listOverTheBox)
                        ((Popup)list.Template.FindName("PART_Popup", list)).VerticalOffset = -28;
                    list.IsDropDownOpen = true;
                }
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

    /// <summary>Runs on the thread of the window, for example to change what it shows.</summary>
    public void InMain(Action<Window> change) =>
        _dispatcher!.Invoke(() => change((Window)HwndSource.FromHwnd(Handle)!.RootVisual));

    private static Window Open(string title, object content, Window? owner)
    {
        var window = new Window
        {
            Title = title, Content = content, Owner = owner, Width = 300, Height = 300, Left = 100, Top = 100,
            WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    public void Dispose()
    {
        _dispatcher?.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}
