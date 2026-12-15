using AppProof.Services;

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
        PinType.Blocking => Loc.Get("AllPins_TypeBlocking"),
        PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => Loc.Format("AllPins_TypeGatingMasked", PinnedVersion),
        PinType.Gating => Loc.Get("AllPins_TypeGating"),
        PinType.Pinning => Loc.Get("AllPins_TypePinning"),
        _ => Loc.Get("AllPins_TypeNone")
    };
}
