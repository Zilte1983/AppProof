namespace AppProof.Models;

public sealed class ScanSnapshot
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.Now;
    public List<ScanSnapshotItem> Items { get; set; } = [];
    public List<PackagePinInfo> Pins { get; set; } = [];
}

public sealed class ScanSnapshotItem
{
    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = string.Empty;
    public string AvailableVersion { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public bool IsPinned { get; set; }
    public PinType PinType { get; set; }
    public string PinnedVersion { get; set; } = string.Empty;
}
