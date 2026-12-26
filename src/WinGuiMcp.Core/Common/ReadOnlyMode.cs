using System.Globalization;
using WinGuiMcp.Scenarios;

namespace WinGuiMcp.Common;

/// <summary>
/// ADR-0005: a server that reads windows but never changes them. It is checked in <c>execute_tool</c>, in the scenario engine
/// and in <see cref="Tools.ToolService"/>, because none of these sees every call.
/// </summary>
public static class ReadOnlyMode
{
    public const string EnvironmentVariable = "WINGUI_READ_ONLY";

    /// <summary>What the environment asks for. Read it once, at the start.</summary>
    public static bool FromEnvironment() => IsOn(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>On for every value that does not clearly mean off, so a typing mistake never gives a server that can write.</summary>
    internal static bool IsOn(string? value) => Normalize(value) is not ("" or "0" or "false" or "off" or "no");

    /// <summary>Null when the value is one of the documented ones.</summary>
    internal static string? WarningFor(string? value) =>
        !IsOn(value) || Normalize(value) is "1" or "true" or "on" or "yes"
            ? null
            : $"{EnvironmentVariable} has the unknown value '{value}', so the server is read-only. Use 1 for on or 0 for off.";

    private static string Normalize(string? value) => value?.Trim().ToLowerInvariant() ?? "";

    /// <summary>It must not make an agent try again with another argument.</summary>
    internal static string Message(string tool) =>
        $"This server is read-only, so '{tool}' was not run and nothing was changed. No argument changes that, also not allowWrites or allowSelf. " +
        "Do not retry; tell the user, who can turn the mode off in the server's configuration.";

    internal static ToolException Refused(string tool) => new(ErrorCodes.WritesNotAllowed, Message(tool), Details());

    /// <summary>For a new run with <c>allowWrites</c>: it could pause and then not be resumed, even when it only reads.</summary>
    internal static ScenarioException RunRefused() => new(ScenarioErrorCodes.WritesNotAllowed,
        "This server is read-only, so the scenario was not started with allowWrites and nothing was changed. If it only reads, run it without allowWrites. " +
        "Otherwise do not retry; tell the user, who can turn the mode off in the server's configuration.", Details());

    internal static ScenarioException ResumeRefused(DateTimeOffset expires) => new(ScenarioErrorCodes.WritesNotAllowed,
        "This server is read-only, and this run was started with allowWrites, so it was not resumed. The token stays valid until " +
        $"{expires.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC. The user can turn the mode off and resume the run then.", Details());

    private static Dictionary<string, object?> Details() => new() { ["readOnlyServer"] = true, ["setting"] = EnvironmentVariable };
}
