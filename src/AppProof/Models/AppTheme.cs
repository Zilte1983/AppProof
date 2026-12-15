using System.Text.Json.Serialization;

namespace AppProof.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppTheme
{
    OceanDark = 0,
    OceanGlass = 1,
    MidnightObsidian = 2,
    CrystalLight = 3
}
