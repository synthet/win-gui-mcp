namespace WinGuiMcp.Tools;

/// <summary>The part of a long text that one <c>get_text</c> call returns (ADR-0006). Positions count UTF-16 units.</summary>
internal static class TextPart
{
    public const int DefaultLimit = 10_000;

    /// <summary>
    /// Where the part begins and ends. It never splits a surrogate pair: it begins at the start of the pair that
    /// <paramref name="start"/> points into, and ends before one that does not fit, unless nothing would be left.
    /// </summary>
    /// <param name="start">0 to the length of the text.</param>
    /// <param name="limit">1 or more.</param>
    public static (int Start, int End) Of(string text, int start, int limit)
    {
        if (SplitsPair(text, start))
            start--;
        var end = (int)Math.Min((long)start + limit, text.Length);
        if (SplitsPair(text, end))
            end = end - 1 > start ? end - 1 : end + 1;
        return (start, end);
    }

    private static bool SplitsPair(string text, int at)
    {
        return at > 0 && at < text.Length && char.IsSurrogatePair(text[at - 1], text[at]);
    }
}
