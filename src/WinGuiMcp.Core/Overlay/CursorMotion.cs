using WinGuiMcp.Capture;

namespace WinGuiMcp.Overlay;

/// <summary>What the overlay shows at one moment.</summary>
/// <param name="Position">The arrow's tip; null when there is no arrow.</param>
internal readonly record struct CursorPose(ScreenPoint? Position, byte Alpha, bool Done);

/// <summary>
/// The timing of one mark: the arrow glides from <paramref name="from"/> (where it was last, if anywhere) to the point,
/// follows a drag to its end, stays for a while and fades out.
/// </summary>
internal sealed class CursorMotion(ScreenPoint? from, ActionMark mark)
{
    internal const int GlideMs = 200, DragMs = 350, HoldMs = 1200, FadeMs = 400;

    private readonly int _glide = from is not null && mark.Point is not null && from != mark.Point ? GlideMs : 0;
    private readonly int _drag = mark.Point is not null && mark.End is not null ? DragMs : 0;

    public CursorPose At(long ms)
    {
        var fading = ms - _glide - _drag - HoldMs;
        var alpha = fading <= 0 ? 255 : 255 - (int)Math.Min(255, 255 * fading / FadeMs);
        return new CursorPose(PositionAt(ms), (byte)alpha, fading >= FadeMs);
    }

    private ScreenPoint? PositionAt(long ms)
    {
        if (mark.Point is null)
            return null;
        if (ms < _glide)
            return Between(from!, mark.Point, (double)ms / _glide);
        if (ms < _glide + _drag)
            return Between(mark.Point, mark.End!, (double)(ms - _glide) / _drag);
        return _drag > 0 ? mark.End : mark.Point;
    }

    /// <summary>Slows down towards the end.</summary>
    private static ScreenPoint Between(ScreenPoint a, ScreenPoint b, double t)
    {
        var eased = 1 - (1 - t) * (1 - t);
        return new ScreenPoint((int)Math.Round(a.X + (b.X - a.X) * eased), (int)Math.Round(a.Y + (b.Y - a.Y) * eased));
    }
}
