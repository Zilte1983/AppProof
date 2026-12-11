namespace AppProof.Models;

public sealed class AppSettings
{
    public bool HideBetaVersions { get; set; } = true;
    public bool AutoScanOnStartup { get; set; } = true;
    public string AutoBackupFolder { get; set; } = string.Empty;
    public bool AutoBackupIncludeVersions { get; set; }
    public bool AutoBackupHideSystemComponents { get; set; } = true;
}
