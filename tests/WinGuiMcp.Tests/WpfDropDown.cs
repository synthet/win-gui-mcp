using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WinGuiMcp.Tests;

/// <summary>
/// A small WPF window whose drop-down list is open and covers its centre. It is topmost, but never takes the focus.
/// WPF shows the list in a window of its own, while UI Automation lists the items under the main window.
/// </summary>
internal sealed class WpfDropDown : IDisposable
{
    private readonly Thread _thread;
    private Dispatcher? _dispatcher;
    private Exception? _error;

    public nint Handle { get; private set; }

    public WpfDropDown()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            try
            {
                var list = new ComboBox { VerticalAlignment = VerticalAlignment.Top };
                for (var i = 1; i <= 6; i++)
                    list.Items.Add(new ComboBoxItem { Content = $"item {i}", Height = 35 });
                var window = new Window
                {
                    Title = "WinGuiMcp drop-down", Content = list, Width = 300, Height = 300, Left = 100, Top = 100,
                    WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true, ShowActivated = false, ShowInTaskbar = false
                };
                window.Show();
                list.IsDropDownOpen = true;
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
