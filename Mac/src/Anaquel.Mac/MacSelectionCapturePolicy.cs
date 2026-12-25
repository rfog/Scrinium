namespace Anaquel.Mac;

internal static class MacSelectionCapturePolicy
{
    /// <summary>
    /// A newly copied selection can legitimately contain the same text already on the clipboard.
    /// Prefer the pasteboard generation to distinguish that case from stale clipboard contents.
    /// </summary>
    internal static bool HasNewText(string? previousText, string? selectedText, int beforeChangeCount, int afterChangeCount)
    {
        if (string.IsNullOrWhiteSpace(selectedText)) return false;
        return !string.Equals(previousText, selectedText, StringComparison.Ordinal) || beforeChangeCount != afterChangeCount;
    }
}
