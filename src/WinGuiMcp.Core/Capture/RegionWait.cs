namespace WinGuiMcp.Capture;

/// <summary>One look at a window, or at a part of it, for <c>wait_for</c>.</summary>
/// <param name="Method">How it was captured: two methods can cut the same window at different edges.</param>
/// <param name="Occluded">Another window may be in the image, so it says nothing about this one.</param>
internal sealed record FrameLook(FrameHash Frame, int Width, int Height, string Method, bool Occluded)
{
    public bool IsUnchangedFrom(FrameLook other) =>
        Width == other.Width && Height == other.Height && Frame.IsUnchangedFrom(other.Frame);
}

/// <summary>
/// Decides <c>region-stable</c> and <c>region-changed</c> (ADR-0002) from looks at the window. All times are milliseconds
/// on the clock of the caller.
/// </summary>
internal sealed class RegionWait(bool stable, int settleMs)
{
    private const int FirstPauseMs = 50;
    private const int LongestPauseMs = 500;

    /// <summary>
    /// In the first part of a quiet time the pauses stay short. Longer ones could hit the same moment of something that
    /// blinks each time, and it would look quiet.
    /// </summary>
    private const int CloseLookMs = 1000;

    private readonly Dictionary<string, FrameLook> _atStart = [];
    private FrameLook? _runStart;
    private double _runSince;
    private int _pauseMs = FirstPauseMs;

    /// <summary>True when the condition holds. A look can show any moment between <paramref name="began"/> and <paramref name="ended"/>.</summary>
    public bool Observe(FrameLook look, double began, double ended)
    {
        if (look.Occluded)
        {
            _runStart = null;
            return false;
        }

        if (!stable)
            return !_atStart.TryAdd(look.Method, look) && !look.IsUnchangedFrom(_atStart[look.Method]);

        // Compared with the first look of the run and not with the previous one, or a slow fade would count as stable.
        if (_runStart is { } first && first.Method == look.Method && look.IsUnchangedFrom(first))
            return began - _runSince >= settleMs;

        _runStart = look;
        _runSince = ended;
        _pauseMs = FirstPauseMs; // look often again: with long pauses a change between two looks goes unseen
        return false;
    }

    /// <summary>How long to wait before the next look: longer each time, but not past the end of the quiet time.</summary>
    public int NextPause(double now)
    {
        var inRun = stable && _runStart is not null;
        var pause = _pauseMs;
        if (!inRun || now - _runSince >= CloseLookMs)
            _pauseMs = Math.Min(_pauseMs * 2, LongestPauseMs);
        return inRun ? (int)Math.Clamp(Math.Ceiling(_runSince + settleMs - now), 1, pause) : pause;
    }
}
