namespace WinGuiMcp.Platform;

public sealed class LaunchResult
{
    public required int Handle { get; init; }
    public required string Title { get; init; }
    public required int Pid { get; init; }
    /// <summary>False when no new window appeared and an existing window of the expected process was returned (ADR-0002 B5).</summary>
    public bool IsNew { get; init; } = true;
}
