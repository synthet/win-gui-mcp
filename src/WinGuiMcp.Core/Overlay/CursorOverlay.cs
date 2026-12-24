using System.Drawing;
using Microsoft.Extensions.Logging;
using WinGuiMcp.Capture;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Overlay;

/// <summary>
/// The virtual cursor (docs/tools.md): an arrow and an outline on the screen where the server acts. It draws on a thread
/// of its own, so no action waits for it. Its windows start with the first mark. If they cannot be shown, it logs why
/// and stays off.
/// </summary>
public sealed class CursorOverlay(ILogger<CursorOverlay>? logger = null) : IActionIndicator, IDisposable
{
    public const string EnvironmentVariable = "WINGUI_SHOW_CURSOR";

    /// <summary>Tells the overlay's windows from all others, also those of another running server.</summary>
    internal const string WindowClass = "WinGuiMcpCursor";

    private const int FrameMs = 15;

    // Replaced by tests, which open no window.
    internal Func<LayeredWindow> CreateWindow { get; init; } = () => new LayeredWindow();

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private ActionMark? _next;
    private bool _stopped;

    internal static bool IsSwitchedOn(string? value) => value?.Trim().ToLowerInvariant() is "1" or "true" or "on" or "yes";

    /// <summary>Whether a window is part of a virtual cursor, which no tool may report or count as covering another window.</summary>
    internal static bool Owns(nint hwnd) => WindowEnumerator.GetWindowClassName(hwnd) == WindowClass;

    /// <summary>Shows the mark in place of the one before.</summary>
    public void Show(ActionMark mark)
    {
        lock (_gate)
        {
            if (_stopped)
                return;
            _next = mark;
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "WinGuiMcp.Cursor" };
                _thread.Start();
            }
            _wake.Set();
        }
    }

    private void Run()
    {
        try
        {
            LayeredWindow.UsePhysicalPixels();
            using var outline = CreateWindow();
            using var arrow = CreateWindow();
            Animate(outline, arrow);
        }
        catch (Exception ex)
        {
            logger?.LogWarning("The virtual cursor is not shown: {Reason}", ex.Message);
        }
        finally
        {
            lock (_gate)
                _stopped = true;
        }
    }

    private void Animate(LayeredWindow outline, LayeredWindow arrow)
    {
        var scale = LayeredWindow.SystemScale;
        using (var image = CursorArt.Arrow(scale, out var tip))
        {
            arrow.SetImage(image);
            CursorMotion? motion = null;
            CursorPose? drawn = null;
            ScreenPoint? last = null;
            var bounds = Rectangle.Empty;
            long started = 0;

            while (true)
            {
                LayeredWindow.WaitAndPump(_wake, motion is null ? Timeout.Infinite : FrameMs);
                ActionMark? next;
                lock (_gate)
                {
                    if (_stopped)
                        return;
                    (next, _next) = (_next, null);
                }

                if (next is not null)
                {
                    last = motion?.At(Environment.TickCount64 - started).Position ?? last;
                    motion = new CursorMotion(last, next);
                    started = Environment.TickCount64;
                    drawn = null;
                    using var frame = next.Area is { } a
                        ? CursorArt.Outline(new Rectangle(a.X, a.Y, a.Width, a.Height), LayeredWindow.Screen, scale, inside: next.Point is null, out bounds)
                        : null;
                    outline.SetImage(frame);
                    if (frame is null)
                        outline.Hide();
                    if (next.Point is null)
                        arrow.Hide();
                }
                if (motion is null)
                    continue;

                var pose = motion.At(Environment.TickCount64 - started);
                if (pose == drawn)
                    continue;
                if (pose.Done)
                {
                    outline.Hide();
                    outline.SetImage(null); // up to the size of the screen
                    arrow.Hide();
                    last = pose.Position ?? last;
                    motion = null;
                    continue;
                }

                if (drawn?.Alpha != pose.Alpha)
                    outline.Draw(bounds.X, bounds.Y, pose.Alpha);
                if (pose.Position is { } p)
                    arrow.Draw(p.X - tip, p.Y - tip, pose.Alpha);
                if (drawn is null)
                {
                    if (next!.Area is not null && bounds.Width > 0 && bounds.Height > 0)
                        outline.Show();
                    if (pose.Position is not null)
                        arrow.Show();
                }
                drawn = pose;
            }
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            _stopped = true;
            thread = _thread;
            _wake.Set();
        }
        thread?.Join(TimeSpan.FromSeconds(1));
    }
}
