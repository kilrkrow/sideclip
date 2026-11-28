using Sideclip.History;

namespace Sideclip.Picker;

/// <summary>
/// Pin rules for the picker, kept free of any window so they can be unit tested.
/// Glyphs are written as escapes so this source stays ASCII.
/// </summary>
internal static class PickerPinRules
{
    // Segoe MDL2 Assets: Pin (outline) and Pinned.
    public const string UnpinnedGlyph = "\uE718";
    public const string PinnedGlyph = "\uE840";
    public const string GlyphFontFamily = "Segoe MDL2 Assets";

    public const string PinLine = "Pin: Ctrl+P or click the pin. Pinned clips stay on top and survive Clear.";
    public const string DeletePinnedPrompt = "Delete this pinned clip? It will be gone for good. Y = delete, Esc = keep.";

    /// <summary>Secrets and clips without a payload cannot be pinned.</summary>
    public static bool CanPin(ClipEntry entry) => !entry.IsSecret && entry.HasPayload;

    /// <summary>Only a pinned clip asks before it is deleted.</summary>
    public static bool NeedsDeleteConfirm(ClipEntry entry) => entry.IsPinned;

    public static string GlyphFor(ClipEntry entry) => entry.IsPinned ? PinnedGlyph : UnpinnedGlyph;

    public static string TipFor(ClipEntry entry) => entry.IsPinned ? "Unpin (Ctrl+P)" : "Pin (Ctrl+P)";

    /// <summary>
    /// Pinned clips first. Both groups keep the order the store gave
    /// (newest first); the sort is stable.
    /// </summary>
    public static IReadOnlyList<ClipEntry> Sort(IEnumerable<ClipEntry> entries) =>
        entries.Select((entry, index) => (entry, index))
            .OrderByDescending(pair => pair.entry.IsPinned)
            .ThenBy(pair => pair.index)
            .Select(pair => pair.entry)
            .ToList();
}
