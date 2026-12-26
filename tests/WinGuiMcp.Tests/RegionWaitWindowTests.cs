using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>region-stable and region-changed on a real window. It never takes the focus, and no input is sent.</summary>
[Collection("CursorOverlayWindow")]
public sealed class RegionWaitWindowTests
{
    private const int SwShowMinNoActive = 7;

    [Fact]
    public void TheHashOfALook_IsTheOneOfAScreenshot() => Run(app =>
    {
        var region = new CaptureRegion { X = 20, Y = 40, Width = 200, Height = 150 };
        foreach (var part in new[] { null, region })
        {
            // The window may still redraw itself after it opened. Only a screenshot between two equal looks can be compared.
            FrameLook look = null!;
            CaptureResult shot = null!;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                look = new WindowCapture().Look(app.Handle, part);
                shot = new WindowCapture().Capture(app.Handle, part, 1.0);
                return new WindowCapture().Look(app.Handle, part).Frame.Hash == look.Frame.Hash;
            }, TimeSpan.FromSeconds(10)), "The window never came to rest.");

            Assert.Equal(shot.CaptureMethod, look.Method);
            Assert.Equal((shot.Width, shot.Height), (look.Width, look.Height));
            Assert.Equal(shot.FrameHash, look.Frame.Hash);
        }
    });

    [Fact]
    public void AQuietWindow_IsStable() => Run(app =>
    {
        var result = ToolResponse.Serialize(Wait(app, "region-stable", 10000));
        Assert.Contains("\"frameHash\"", result);
    });

    [Fact]
    public void AWindowThatKeepsChanging_IsNotStable_AndIsChanged() => Run(app =>
    {
        app.InMain(window =>
        {
            var panel = new Border { Background = Brushes.White };
            window.Content = panel;
            Brush[] colours = [Brushes.Navy, Brushes.White, Brushes.Red, Brushes.Yellow, Brushes.Green]; // hard to hit the same one each time
            var next = 0;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Render,
                (_, _) => panel.Background = colours[next++ % colours.Length], window.Dispatcher);
            timer.Start();
        });

        Assert.Equal(ErrorCodes.Timeout, Assert.Throws<ToolException>(() => Wait(app, "region-stable", 3000, settleMs: 1000)).Error.Code);
        Wait(app, "region-changed", 10000);
    });

    [Fact]
    public void AMinimizedWindow_HasNoImage() => Run(app =>
    {
        ShowWindow(app.Handle, SwShowMinNoActive);
        Assert.True(SpinWait.SpinUntil(() => IsIconic(app.Handle), TimeSpan.FromSeconds(5)));

        Assert.Equal(ErrorCodes.CaptureFailed, Assert.Throws<ToolException>(() => Wait(app, "region-stable", 5000)).Error.Code);
    });

    [Fact]
    public void AWindowThatClosesDuringACapture_IsGone() => Run(app =>
    {
        var service = TestServiceFactory.Create(look: (_, _) =>
        {
            app.Dispose();
            throw new ToolException(ErrorCodes.CaptureFailed, "Could not read window bounds.");
        });

        var error = Assert.Throws<ToolException>(() =>
            service.WaitForAsync((int)app.Handle, "region-changed", null, 5000).GetAwaiter().GetResult());
        Assert.Equal(ErrorCodes.WindowGone, error.Error.Code);
    });

    [Fact]
    public void ARegionOutsideTheWindow_IsRefused() => Run(app =>
        Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<ToolException>(() =>
            Wait(app, "region-stable", 5000, region: new CaptureRegion { X = 5000, Y = 0, Width = 10, Height = 10 })).Error.Code));

    private static object Wait(WpfTestWindow app, string condition, int timeoutMs, int settleMs = 200, CaptureRegion? region = null) =>
        TestServiceFactory.Create().WaitForAsync((int)app.Handle, condition, null, timeoutMs, settleMs, region: region).GetAwaiter().GetResult();

    private static void Run(Action<WpfTestWindow> test)
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var app = new WpfTestWindow(dialog: true);
            test(app);
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
