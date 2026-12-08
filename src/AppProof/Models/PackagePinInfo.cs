namespace AppProof.Models;

public sealed class PackagePinInfo
{
    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public PinType PinType { get; set; } = PinType.Pinning;
    public string PinnedVersion { get; set; } = string.Empty;

    public string PinTypeDisplay => PinType switch
    {
        PinType.Blocking => "Blocking (geblokkeerd)",
        PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => $"Gating ({PinnedVersion})",
        PinType.Gating => "Gating (versie-pin)",
        PinType.Pinning => "Pinning (standaard)",
        _ => "Geen"
    };
}
