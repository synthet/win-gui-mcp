namespace WinGuiMcp.Action;

/// <summary>What a text field shows after typing into it.</summary>
internal enum TypedTextResult
{
    /// <summary>All typed characters are there, in order.</summary>
    Arrived,

    /// <summary>The field does not tell: nothing changed, or it holds only a small part of the text, as hidden input fields of some editors do.</summary>
    Unknown,

    /// <summary>Only the beginning of the text is there. The rest may still come, or go to the next field.</summary>
    Incomplete,

    /// <summary>The field changed, but typed characters are missing or others took their place.</summary>
    Mismatch
}

internal static class TypedText
{
    /// <summary>
    /// Compares a field before and after typing. The text may already have been in the field, so only what is new counts.
    /// Applications add characters of their own (completion, closing brackets, input masks) or change the case; that is not a
    /// mismatch. The caret and the selection are not known. <paramref name="cleared"/>: the old text should be gone.
    /// </summary>
    internal static TypedTextResult Compare(string before, string after, string typed, bool cleared = false)
    {
        (before, after, typed) = (Normalize(before), Normalize(after), Normalize(typed));
        if (cleared && after.Equals(typed, StringComparison.OrdinalIgnoreCase))
            return TypedTextResult.Arrived;
        if (after == before)
            return TypedTextResult.Unknown;

        var shorter = Math.Min(before.Length, after.Length);
        var prefix = 0;
        while (prefix < shorter && before[prefix] == after[prefix])
            prefix++;
        var suffix = 0;
        while (suffix < shorter && before[^(suffix + 1)] == after[^(suffix + 1)])
            suffix++;
        var oldTextIsThere = prefix + suffix >= before.Length;

        // Ctrl+A was lost, and the text stands somewhere in the old one.
        if (cleared && before.Length > 0 && after.Length == before.Length + typed.Length && StandsInOldText(before, after, typed, prefix, suffix))
            return TypedTextResult.Mismatch;

        // Everything was replaced, and the application completed the text or added only punctuation. The match has to reach
        // into what changed: a copy that was there before proves nothing.
        if (cleared || !oldTextIsThere)
            if ((after.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && typed.Length > prefix)
                || (HoldsInOrder(after, typed) && LettersAndDigits(after).Equals(LettersAndDigits(typed), StringComparison.OrdinalIgnoreCase)))
                return TypedTextResult.Arrived;

        if (cleared)
        {
            if (before.Length > 0 && oldTextIsThere)
                return TypedTextResult.Mismatch; // Ctrl+A was lost or arrived as a letter
            return Judge(after, typed);
        }

        if (StandsInOldText(before, after, typed, prefix, suffix))
            return TypedTextResult.Arrived;

        // Where the new part starts is ambiguous when its ends repeat what was there, so look from both sides.
        var fromLeft = Judge(after[prefix..Math.Max(prefix, after.Length - Math.Min(suffix, shorter - prefix))], typed);
        if (fromLeft == TypedTextResult.Arrived)
            return fromLeft;
        var start = Math.Min(prefix, shorter - suffix);
        var fromRight = Judge(after[start..Math.Max(start, after.Length - suffix)], typed);
        if (fromRight == TypedTextResult.Arrived)
            return fromRight;
        if (fromLeft == TypedTextResult.Incomplete || fromRight == TypedTextResult.Incomplete
            || (!oldTextIsThere && after.Length > 0 && typed.StartsWith(after, StringComparison.OrdinalIgnoreCase)))
            return TypedTextResult.Incomplete;
        return fromLeft;
    }

    /// <summary>
    /// Whether the text was inserted or took the place of a selection: around it stand the start and the end of the old text.
    /// </summary>
    private static bool StandsInOldText(string before, string after, string typed, int prefix, int suffix)
    {
        if (after.Length - typed.Length > before.Length)
            return false;
        for (var at = Math.Max(0, after.Length - typed.Length - suffix); at <= Math.Min(prefix, after.Length - typed.Length); at++)
            if (string.Compare(after, at, typed, 0, typed.Length, StringComparison.OrdinalIgnoreCase) == 0)
                return true;
        return false;
    }

    private static TypedTextResult Judge(string added, string typed)
    {
        if (HoldsInOrder(added, typed))
            return TypedTextResult.Arrived;
        if (added.Length > 0 && typed.StartsWith(added, StringComparison.OrdinalIgnoreCase))
            return TypedTextResult.Incomplete;
        return 2 * added.Length < typed.Length ? TypedTextResult.Unknown : TypedTextResult.Mismatch;
    }

    private static bool HoldsInOrder(string text, string typed)
    {
        var next = 0;
        foreach (var ch in text)
            if (next < typed.Length && char.ToUpperInvariant(ch) == char.ToUpperInvariant(typed[next]))
                next++;
        return next == typed.Length;
    }

    private static string LettersAndDigits(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    /// <summary>Some applications store a no-break space for a typed space, and line ends differ.</summary>
    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0xA0, ' ');
}
