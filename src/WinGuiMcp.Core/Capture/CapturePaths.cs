using WinGuiMcp.Common;

namespace WinGuiMcp.Capture;

/// <summary>
/// Where screenshots may be written to disk (ADR-0002, docs/security.md "File-writing tools").
/// </summary>
public static class CapturePaths
{
    /// <summary>The capture root: <c>WINGUI_CAPTURE_ROOT</c>, else <c>%LOCALAPPDATA%\WinGuiMcp\captures</c>.</summary>
    public static string DefaultRoot =>
        Environment.GetEnvironmentVariable("WINGUI_CAPTURE_ROOT") is { Length: > 0 } root
            ? root
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGuiMcp", "captures");

    /// <summary>
    /// Resolves a scenario <c>screenshot</c> step's <c>outputPath</c>. The file must end in <c>.png</c>. A relative path
    /// resolves in the run folder and must stay inside it after normalization; an absolute path must lie inside
    /// <paramref name="captureRoot"/>. Otherwise throws <see cref="ErrorCodes.InvalidArgument"/>, before anything is captured.
    /// </summary>
    public static string ResolveScenarioOutput(string outputPath, string runDir, string captureRoot) =>
        Resolve(outputPath, runDir, captureRoot, "outputPath escapes the run folder.", "use a path relative to the run folder");

    /// <summary>
    /// Resolves the <c>screenshot</c> tool's <c>outputPath</c>: as for scenarios, but a relative path resolves in
    /// <paramref name="captureRoot"/> too, so every file lies inside it.
    /// </summary>
    public static string ResolveToolOutput(string outputPath, string captureRoot) =>
        Resolve(outputPath, captureRoot, captureRoot, $"outputPath escapes the capture root ({Path.GetFullPath(captureRoot)}).", "use a relative path");

    private static string Resolve(string outputPath, string relativeBase, string captureRoot, string escapeMessage, string hint)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ToolException(ErrorCodes.InvalidArgument, "outputPath is required.");

        var relative = !Path.IsPathRooted(outputPath);
        var baseDir = relative ? relativeBase : captureRoot;
        string full;
        try
        {
            full = Path.GetFullPath(relative ? Path.Combine(relativeBase, outputPath) : outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ToolException(ErrorCodes.InvalidArgument, $"outputPath is not a valid path: {ex.Message}");
        }

        var name = Path.GetFileName(full);
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || name.Contains(':'))
            throw new ToolException(ErrorCodes.InvalidArgument, "outputPath must name a .png file.");
        if (!IsInside(full, baseDir))
            throw new ToolException(
                ErrorCodes.InvalidArgument,
                relative
                    ? escapeMessage
                    : $"outputPath must lie inside the capture root ({Path.GetFullPath(captureRoot)}); set WINGUI_CAPTURE_ROOT or {hint}.");
        return full;
    }

    private static bool IsInside(string fullPath, string dir)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
