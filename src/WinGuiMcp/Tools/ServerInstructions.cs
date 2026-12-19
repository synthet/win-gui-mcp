using WinGuiMcp.Platform;

namespace WinGuiMcp.Tools;

/// <summary>
/// Usage guidance sent to MCP clients in the initialize result. Keep it short: clients usually put it in the model's
/// context. Tool names, parameters and conditions are in backticks so ServerInstructionsTests can check that they exist.
/// </summary>
internal static class ServerInstructions
{
    /// <summary>Added when the server protects no window, so the agent knows that nothing stops input to its own terminal.</summary>
    public const string NothingProtected = """
        Warning: the server found no window of the terminal or IDE that runs you, so it will not refuse input to that window. Always pass `handle` or `ref` to keyboard tools, check a point with `inspect_at` before clicking it, and never act on your own terminal or IDE. Tell the user that setting the environment variable WINGUI_PROTECTED_WINDOWS to that app's process name and restarting the server turns the protection on.
        """;

    public static string For(ProtectedWindows protectedWindows) =>
        protectedWindows.ProtectsNothing ? Text + "\n\n" + NothingProtected : Text;

    public const string Text = """
        WinGuiMcp drives Windows desktop apps through UI Automation. Work from refs, not pixels, when the app exposes them. If a tool named here is not in your tool list, call it through `execute_tool`.

        Loop: `list_windows` or `launch_app`, then `snapshot` or `find_element`, act by ref, then verify with `get_text`, `snapshot` or `screenshot`.

        Keyboard:
        - Pass `handle` to `type_text`, `hotkey` and `press_key`. The server focuses that window and checks it before sending.
        - Without `handle` or `ref`, keys go to whatever window is in front. Check `target` in the result.
        - Send one input action at a time and verify it.

        Windows:
        - `launch_app` returns `isNew`: false means the window already existed and may hold someone's work.
        - Use `get_active_modal` for dialogs. Context menus may be missing from `list_windows`.

        Refs come from the latest snapshot of a window. Take a new `snapshot` after the window moves, resizes, navigates or opens a dialog.

        Screenshots: `screenshot` returns an image block plus `origin` and `scale`. For image pixel (px, py): x = origin.x + round(px / scale), y = origin.y + round(py / scale). Use `scale` and the `regionX` / `regionY` / `regionWidth` / `regionHeight` crop to keep images small. Confirm a point with `inspect_at` before clicking it.

        `wait_for` conditions: `element-exists`, `element-enabled`, `text-visible`, `element-gone`, `element-hidden`, `value-equals`, `window-active`, `window-closed`, `process-exists`, `file-exists`, `file-stable`.

        Never open or actuate Windows Settings, Control Panel or other restricted system apps. Warn the user before a destructive action such as delete, send, overwrite or uninstall.
        """;
}
