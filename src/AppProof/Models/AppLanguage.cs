using System.Text.Json.Serialization;

namespace AppProof.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppLanguage
{
    Auto = 0,
    Dutch = 1,
    English = 2
}
