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
    // Entry n - 1 is the window index that element number n was issued for. Never shortened, so an old ref stays known.
    private readonly List<int> _issuedTo = [];

    /// <summary>Gives out the next element number. A ref with it that is no longer in the table is stale, not unknown.</summary>
    public int Issue(int windowIndex)
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            _issuedTo.Add(windowIndex);
            return _issuedTo.Count;
        }
    }

    private bool WasIssued(string refValue)
    {
        var (window, element) = RefFormat.Parse(refValue);
        return element > 0 && element <= _issuedTo.Count && _issuedTo[element - 1] == window;
    }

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

    /// <summary><see cref="Clear"/> after a provider timeout, when the calling thread may be the abandoned one.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _entries.Clear();
            _orderedEntries.Clear();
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
                throw WasIssued(refValue)
                    ? new ToolException(ErrorCodes.ElementNotFound, $"Ref {refValue} is stale; take a new snapshot.",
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

    /// <summary>False as well when only single elements have a ref with this id, as after <c>wait_for</c>.</summary>
    public bool HasSnapshot(Guid snapshotId)
    {
        lock (_gate)
            return _orderedEntries.Exists(e => e.InSnapshot && e.SnapshotId == snapshotId);
    }

    public RefEntry FindElement(
        int windowIndex,
        Guid snapshotId,
        string by,
        string value,
        string match,
        int nth,
        out int matchCount)
    {
        // Match outside the lock: a slow regex must not hold up the recovery from a timeout.
        RefEntry[] entries;
        lock (_gate) entries = [.. _orderedEntries];
        var all = entries
            .Where(e => e.InSnapshot && e.SnapshotId == snapshotId && RefFormat.Parse(e.Ref).WindowIndex == windowIndex)
            .Where(e => Matches(e.Node, by, value, match))
            .ToList();
        matchCount = all.Count;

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
