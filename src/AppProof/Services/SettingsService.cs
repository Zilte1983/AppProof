using System.IO;
using System.Text.Json;
using AppProof.Models;

namespace AppProof.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _appDataDirectory;

    public SettingsService(string? baseDirectory = null)
    {
        _appDataDirectory = baseDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppProof");
    }

    public string AppDataDirectory => _appDataDirectory;
    public string SettingsFilePath => Path.Combine(_appDataDirectory, "settings.json");
    public string LastScanFilePath => Path.Combine(_appDataDirectory, "last-scan.json");

    public AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(_appDataDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }

    public ScanSnapshot? LoadLastScan()
    {
        try
        {
            if (!File.Exists(LastScanFilePath))
            {
                return null;
            }

            var json = File.ReadAllText(LastScanFilePath);
            return JsonSerializer.Deserialize<ScanSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveLastScan(ScanSnapshot snapshot)
    {
        Directory.CreateDirectory(_appDataDirectory);
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(LastScanFilePath, json);
    }

    public void DeleteAppDataDirectory()
    {
        if (Directory.Exists(_appDataDirectory))
        {
            Directory.Delete(_appDataDirectory, recursive: true);
        }
    }
}
