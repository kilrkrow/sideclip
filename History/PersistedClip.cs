namespace Sideclip.History;

internal sealed class PersistedClip
{
    public string? Text { get; set; }
    public string? ImageFile { get; set; }
    public string? Owner { get; set; }
    public DateTime CopiedAt { get; set; }
    // Absent in history.json files written before pinning: loads as false.
    public bool Pinned { get; set; }
}
