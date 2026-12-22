using System.Text.RegularExpressions;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Session;

/// <summary>Thread-safe; a call that was reported as timed out can no longer change it.</summary>
public sealed class RefTable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, RefEntry> _entries = new(StringComparer.Ordinal);
    private readonly List<RefEntry> _orderedEntries = [];
    private int _invalidatedThrough;

    public void ClearForWindow(int windowIndex)
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            var prefix = $"w{windowIndex}e";
            var toRemove = _entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            foreach (var key in toRemove)
                _entries.Remove(key);

            _orderedEntries.RemoveAll(e => e.Ref.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            _entries.Clear();
            _orderedEntries.Clear();
        }
    }

    /// <summary>Drops every ref and reports those up to <paramref name="lastElementIndex"/> as stale from now on.</summary>
    public void Invalidate(int lastElementIndex)
    {
        lock (_gate)
        {
            _entries.Clear();
            _orderedEntries.Clear();
            _invalidatedThrough = lastElementIndex;
        }
    }

    public void Add(RefEntry entry)
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            _entries[entry.Ref] = entry;
            _orderedEntries.Add(entry);
        }
    }

    public RefEntry Resolve(string refValue, Guid? currentSnapshotId)
    {
        if (!RefFormat.IsValid(refValue))
            throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid ref format: {refValue}");

        RefEntry? entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(refValue, out entry))
            {
                throw RefFormat.Parse(refValue).ElementIndex <= _invalidatedThrough
                    ? new ToolException(ErrorCodes.ElementNotFound, $"Ref {refValue} is stale: it was taken before a UIA timeout. Take a new snapshot.",
                        new Dictionary<string, object?> { ["ref"] = refValue, ["stale"] = true })
                    : new ToolException(ErrorCodes.ElementNotFound, $"Ref {refValue} not found.", new Dictionary<string, object?> { ["ref"] = refValue });
            }
        }

        if (currentSnapshotId.HasValue && entry.SnapshotId != currentSnapshotId.Value)
        {
            throw new ToolException(
                ErrorCodes.ElementNotFound,
                $"Ref {refValue} is stale; take a new snapshot.",
                new Dictionary<string, object?>
                {
                    ["ref"] = refValue,
                    ["stale"] = true,
                    ["snapshotId"] = entry.SnapshotId.ToString()
                });
        }

        UiaCall.SetTarget(entry.Hwnd);
        return entry;
    }

    public UemNode GetProperties(string refValue, Guid? currentSnapshotId)
    {
        var entry = Resolve(refValue, currentSnapshotId);
        return entry.Node.CloneWithoutChildren();
    }

    public RefEntry FindElement(
        int windowIndex,
        Guid snapshotId,
        string by,
        string value,
        string match,
        int nth)
    {
        // Match outside the lock: a slow regex must not hold up the recovery from a timeout.
        RefEntry[] entries;
        lock (_gate) entries = [.. _orderedEntries];
        var all = entries
            .Where(e => e.SnapshotId == snapshotId && RefFormat.Parse(e.Ref).WindowIndex == windowIndex)
            .Where(e => Matches(e.Node, by, value, match))
            .ToList();

        if (all.Count == 0)
            throw new ToolException(ErrorCodes.ElementNotFound, "Locator matched no elements.");

        if (nth < 0 || nth >= all.Count)
            throw new ToolException(ErrorCodes.Ambiguous, $"Locator matched {all.Count} elements; narrow criteria or set nth.");

        return all[nth];
    }

    private static bool Matches(UemNode node, string by, string value, string matchMode)
    {
        var normalizedBy = WinGuiMcp.Tools.ToolCatalogRegistry.NormalizeLocatorBy(by);
        var fieldValue = normalizedBy switch
        {
            "name" => node.Name,
            "role" => node.Role,
            "automationId" => node.AutomationId,
            "className" => node.ClassName,
            "text" => node.Value ?? node.Name,
            _ => throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown locator by: {by}")
        };

        if (fieldValue is null)
            return false;

        return matchMode switch
        {
            "exact" => string.Equals(fieldValue, value, StringComparison.OrdinalIgnoreCase),
            "contains" => fieldValue.Contains(value, StringComparison.OrdinalIgnoreCase),
            "regex" => Regex.IsMatch(fieldValue, value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            _ => throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown match mode: {matchMode}")
        };
    }
}
