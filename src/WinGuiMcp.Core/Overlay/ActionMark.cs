using WinGuiMcp.Capture;

namespace WinGuiMcp.Overlay;

/// <summary>Where an action happens, in physical screen pixels.</summary>
/// <param name="Area">The element or window acted on; null for a bare point.</param>
/// <param name="Point">Where the cursor points; null for keyboard input to a window.</param>
/// <param name="End">Where a drag ends.</param>
public sealed record ActionMark(ScreenRect? Area, ScreenPoint? Point, ScreenPoint? End = null);

/// <summary>Shows the user what the server acts on. <see cref="Show"/> must return at once.</summary>
public interface IActionIndicator
{
    void Show(ActionMark mark);
}
