namespace BadVault.Services;

/// <summary>
/// The smallest single replacement that turns one text into another (common prefix and suffix trimmed).
/// Write mode hands back the whole note; applying just the changed span keeps AvalonEdit's undo,
/// caret, folds and markers sensible.
/// </summary>
public readonly record struct TextPatch(int Offset, int RemoveLength, string Insert)
{
    public bool IsEmpty => RemoveLength == 0 && Insert.Length == 0;

    public static TextPatch Between(string before, string after)
    {
        int max = Math.Min(before.Length, after.Length);
        int start = 0;
        while (start < max && before[start] == after[start]) start++;
        // Don't split a surrogate pair or a CRLF.
        if (start > 0 && start < before.Length && (char.IsLowSurrogate(before[start]) || (before[start] == '\n' && before[start - 1] == '\r'))) start--;

        int endA = before.Length, endB = after.Length;
        while (endA > start && endB > start && before[endA - 1] == after[endB - 1]) { endA--; endB--; }
        if (endA < before.Length && endA > start && (char.IsHighSurrogate(before[endA - 1]) || (before[endA - 1] == '\r' && before[endA] == '\n'))) { endA++; endB++; }

        return new TextPatch(start, endA - start, after[start..endB]);
    }

    public string ApplyTo(string text) => string.Concat(text.AsSpan(0, Offset), Insert, text.AsSpan(Offset + RemoveLength));
}
