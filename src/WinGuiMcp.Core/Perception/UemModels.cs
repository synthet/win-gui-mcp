using System.Text.Json.Serialization;
using WinGuiMcp.Capture;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Perception;

public sealed class UemNode
{
    [JsonPropertyName("patternValues")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? PatternValues { get; init; }

    [JsonPropertyName("ref")]
    public required string Ref { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("automationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutomationId { get; init; }

    [JsonPropertyName("className")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClassName { get; init; }

    [JsonPropertyName("value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value { get; init; }

    /// <summary>For a result that shortens long texts (ADR-0007): how long each shortened field really is, by its name in JSON.</summary>
    [JsonPropertyName("fullLength")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? FullLength { get; init; }

    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    [JsonPropertyName("states")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? States { get; init; }

    [JsonPropertyName("patterns")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Patterns { get; init; }

    [JsonPropertyName("children")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<UemNode>? Children { get; init; }

    public UemNode CloneWithoutChildren() => Copy(States is null ? null : new List<string>(States), null);

    /// <summary>The tree down to so many levels below this node. A node whose children are left out is marked <c>truncated</c>.</summary>
    public UemNode CutAt(int levels) =>
        Children is null ? this
        : levels > 0 ? Copy(States, Children.Select(child => child.CutAt(levels - 1)).ToList())
        : Copy([.. States ?? [], "truncated"], null);

    /// <summary>The tree with the first part of every longer name and value (ADR-0007). This one stays whole, for the search.</summary>
    internal UemNode Shorten(int longestName, int longestValue) =>
        Copy(States, Children?.Select(child => child.Shorten(longestName, longestValue)).ToList(), longestName, longestValue);

    private UemNode Copy(List<string>? states, List<UemNode>? children, int longestName = int.MaxValue, int longestValue = int.MaxValue)
    {
        var fullLength = FullLength is null ? [] : new Dictionary<string, int>(FullLength);
        string? Part(string field, string? text, int longest)
        {
            if (text is null || text.Length <= longest)
                return text;
            fullLength[field] = text.Length;
            return text[..TextPart.Of(text, 0, longest).End];
        }

        return new()
        {
            PatternValues = PatternValues is null ? null : new(PatternValues),
            Ref = Ref,
            Source = Source,
            Role = Role,
            Name = Part("name", Name, longestName),
            AutomationId = AutomationId,
            ClassName = ClassName,
            Value = Part("value", Value, longestValue),
            FullLength = fullLength.Count > 0 ? fullLength : null,
            Enabled = Enabled,
            States = states,
            Patterns = Patterns is null ? null : new List<string>(Patterns),
            Children = children
        };
    }
}

public sealed class GetPropertiesEnvelope
{
    [JsonPropertyName("patternValues")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? PatternValues { get; init; }

    [JsonPropertyName("ok")]
    public bool Ok { get; init; } = true;

    [JsonPropertyName("ref")]
    public required string Ref { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonPropertyName("automationId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AutomationId { get; init; }

    [JsonPropertyName("className")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClassName { get; init; }

    [JsonPropertyName("value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value { get; init; }

    /// <inheritdoc cref="UemNode.FullLength"/>
    [JsonPropertyName("fullLength")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? FullLength { get; init; }

    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    [JsonPropertyName("states")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? States { get; init; }

    [JsonPropertyName("patterns")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Patterns { get; init; }

    public static GetPropertiesEnvelope From(UemNode node) => new()
    {
        PatternValues = node.PatternValues is null ? null : new(node.PatternValues),
        Ref = node.Ref,
        Source = node.Source,
        Role = node.Role,
        Name = node.Name,
        AutomationId = node.AutomationId,
        ClassName = node.ClassName,
        Value = node.Value,
        FullLength = node.FullLength is null ? null : new(node.FullLength),
        Enabled = node.Enabled,
        States = node.States is null ? null : new List<string>(node.States),
        Patterns = node.Patterns is null ? null : new List<string>(node.Patterns)
    };
}

public sealed class SnapshotEnvelope
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; } = true;

    [JsonPropertyName("snapshotId")]
    public required string SnapshotId { get; init; }

    [JsonPropertyName("handle")]
    public required int Handle { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("processName")]
    public required string ProcessName { get; init; }

    [JsonPropertyName("timestamp")]
    public required string Timestamp { get; init; }

    [JsonPropertyName("tree")]
    public required UemNode Tree { get; init; }

    public SnapshotEnvelope With(UemNode tree) => new()
    {
        Ok = Ok,
        SnapshotId = SnapshotId,
        Handle = Handle,
        Title = Title,
        ProcessName = ProcessName,
        Timestamp = Timestamp,
        Tree = tree
    };
}

public sealed class WindowInfo
{
    public required int Handle { get; init; }
    public required string Title { get; init; }
    public required string ProcessName { get; init; }
    public required int Pid { get; init; }
    public required bool IsForeground { get; init; }
    public required bool IsMinimized { get; init; }
    public required ScreenRect Rect { get; init; }
    /// <summary>Device name of the monitor that holds most of the window, e.g. <c>\\.\DISPLAY1</c>.</summary>
    public required string Monitor { get; init; }
    /// <summary>The window's own DPI; 96 for an app that is not DPI aware, whatever the monitor's scaling.</summary>
    public required int Dpi { get; init; }
    public required bool IsCloaked { get; init; }
}
