namespace AppProof.Models;

public sealed class AppSettings
{
    public bool HideBetaVersions { get; set; } = true;
    public bool AutoScanOnStartup { get; set; } = true;
    public string AutoBackupFolder { get; set; } = string.Empty;
    public bool AutoBackupIncludeVersions { get; set; }
    public bool AutoBackupHideSystemComponents { get; set; } = true;
    public bool AutoCheckAppUpdates { get; set; } = true;
    public DateTimeOffset? LastAppUpdateCheckUtc { get; set; }
    public AppLanguage Language { get; set; } = AppLanguage.Auto;
    public AppTheme Theme { get; set; } = AppTheme.OceanDark;
}
