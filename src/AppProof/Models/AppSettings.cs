namespace AppProof.Models;

public sealed class AppSettings
{
    public bool HideBetaVersions { get; set; } = true;
    public bool AutoScanOnStartup { get; set; } = true;
}
