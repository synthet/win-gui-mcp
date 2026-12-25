namespace WinGuiMcp.Action;

/// <summary>What a text field shows after typing into it.</summary>
internal enum TypedTextResult
{
    /// <summary>All typed characters are there, in order.</summary>
    Arrived,

    /// <summary>The field does not tell: nothing changed, or it holds only a small part of the text, as hidden input fields of some editors do.</summary>
    Unknown,

    /// <summary>The field changed, but typed characters are missing or others took their place.</summary>
    Mismatch
}

internal static class TypedText
{
    /// <summary>
    /// Compares a field before and after typing. Applications add characters of their own (completion, closing brackets, input
    /// masks) or change the case; that is not a mismatch. The caret and the selection are not known.
    /// </summary>
    internal static TypedTextResult Compare(string before, string after, string typed)
    {
        (before, after, typed) = (Normalize(before), Normalize(after), Normalize(typed));
        if (after == before)
            return TypedTextResult.Unknown;

        var shorter = Math.Min(before.Length, after.Length);
        var prefix = 0;
        while (prefix < shorter && before[prefix] == after[prefix])
            prefix++;
        var suffix = 0;
        while (suffix < shorter && before[^(suffix + 1)] == after[^(suffix + 1)])
            suffix++;

        // The text was added in one piece. Where it starts is ambiguous when its ends repeat what was there.
        if (after.Length == before.Length + typed.Length)
            for (var at = Math.Max(0, after.Length - typed.Length - suffix); at <= prefix; at++)
                if (string.CompareOrdinal(after, at, typed, 0, typed.Length) == 0)
                    return TypedTextResult.Arrived;

        var changed = after.AsSpan(prefix, Math.Max(0, after.Length - prefix - Math.Min(suffix, shorter - prefix)));
        if (HoldsInOrder(changed, typed))
            return TypedTextResult.Arrived;

        // A selection was replaced, so the unchanged ends may belong to the typed text.
        var replaced = after.Length < before.Length + typed.Length;
        if (replaced && (after.Contains(typed, StringComparison.OrdinalIgnoreCase) || (after.Length <= 2 * typed.Length && HoldsInOrder(after, typed))))
            return TypedTextResult.Arrived;

        return 2 * (replaced ? after.Length : changed.Length) < typed.Length ? TypedTextResult.Unknown : TypedTextResult.Mismatch;
    }

    private static bool HoldsInOrder(ReadOnlySpan<char> text, string typed)
    {
        var next = 0;
        foreach (var ch in text)
            if (next < typed.Length && char.ToUpperInvariant(ch) == char.ToUpperInvariant(typed[next]))
                next++;
        return next == typed.Length;
    }

    /// <summary>Some applications store a no-break space for a typed space, and line ends differ.</summary>
    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0xA0, ' ');
}
