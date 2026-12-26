using System.Diagnostics;
using System.Runtime.InteropServices;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>Switching windows while one of the two applications does not respond. Build server only: it clicks and takes the focus.</summary>
[Collection("CursorOverlayWindow")]
public sealed class FocusHungWindowTests
{
    private const string Good = "focused; in front: the target; the healthy window always answered";

    /// <summary>After about 5 s without an answer Windows itself treats a window as hung, so both moments count.</summary>
    [BuildServerFact]
    public void WhenTheFrontWindowHasJustHung_AnotherOneStillComesToTheFront() => SwitchAwayFromAHungWindow(hungForMs: 0);

    [BuildServerFact]
    public void WhenTheFrontWindowHasHungForLong_AnotherOneStillComesToTheFront() => SwitchAwayFromAHungWindow(hungForMs: 7000);

    private static void SwitchAwayFromAHungWindow(int hungForMs)
    {
        using var hung = OtherProcess.ThatHangsOnClick();
        using var target = new WpfTestWindow(dialog: true);
        Hang(hung.Handles[0], target.Handle);
        Thread.Sleep(hungForMs);
        Assert.Equal(hung.Handles[0], GetForegroundWindow());

        Assert.Equal(Good, Focus(target.Handle, mustAnswer: target.Handle));
    }

    /// <summary>The healthy window in front must not get stuck with the one that hangs.</summary>
    [BuildServerFact]
    public void WhenTheTargetHangs_TheWindowInFrontStaysUsable()
    {
        using var hung = OtherProcess.ThatHangsOnClick();
        using var front = new WpfTestWindow(dialog: true);
        Hang(hung.Handles[0], front.Handle);
        Assert.True(SetForegroundWindow(front.Handle) || GetForegroundWindow() == front.Handle, "The healthy window did not come to the front.");
        Assert.True(SpinWait.SpinUntil(() => GetForegroundWindow() == front.Handle, 5000));

        Assert.EndsWith("the healthy window always answered", Focus(hung.Handles[0], mustAnswer: front.Handle));
    }

    /// <summary>Brings the application to the front and makes it hang there.</summary>
    private static void Hang(nint window, nint other)
    {
        SetWindowPos(other, 0, 500, 300, 0, 0, 0x0015 /* NOSIZE | NOZORDER | NOACTIVATE */);
        Assert.True(GetWindowRect(window, out var r));
        new InputSimulator().ClickAt((r.Left + r.Right) / 2, r.Top + (r.Bottom - r.Top) * 2 / 3, "left", 1);
        Assert.True(SpinWait.SpinUntil(() => !Answers(window, 300), 10000), "The application does not hang.");
        Assert.True(Answers(other, 1000), "The healthy window does not answer.");
    }

    /// <summary>What happens during and after the call, in words, so that a failure shows all of it.</summary>
    private static string Focus(nint handle, nint mustAnswer)
    {
        var outcome = "";
        var watch = Stopwatch.StartNew();
        var call = new Thread(() =>
        {
            try { new WindowEnumerator().FocusWindow(handle); outcome = "focused"; }
            catch (ToolException ex) { outcome = ex.Error.Code; }
            outcome += watch.ElapsedMilliseconds < 3000 ? "" : $" after {watch.ElapsedMilliseconds} ms";
        }) { IsBackground = true };
        call.Start();

        var silent = 0;
        while (!call.Join(50) && watch.ElapsedMilliseconds < 12000)
            silent += Answers(mustAnswer, 1000) ? 0 : 1;
        if (call.IsAlive)
            outcome = "no answer within 12 s";
        silent += Answers(mustAnswer, 1000) ? 0 : 1;

        var front = GetForegroundWindow();
        return $"{outcome}; in front: {(front == handle ? "the target" : front == mustAnswer ? "the other window" : WindowEnumerator.GetWindowTitle(front))}; "
            + (silent == 0 ? "the healthy window always answered" : $"the healthy window did not answer {silent} times");
    }

    private static bool Answers(nint window, uint timeoutMs) => SendMessageTimeoutW(window, 0, 0, 0, 0, timeoutMs, out _) != 0;

    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
}
