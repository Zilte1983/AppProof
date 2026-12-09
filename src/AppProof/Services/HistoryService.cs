using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppProof.Models;

namespace AppProof.Services;

public sealed class HistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _fileLock = new();
    private readonly string _appDataDirectory;

    public HistoryService(string? baseDirectory = null)
    {
        _appDataDirectory = baseDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppProof");
    }

    public string AppDataDirectory => _appDataDirectory;
    public string HistoryFilePath => Path.Combine(_appDataDirectory, "history.json");

    public List<HistoryEntry> LoadHistory()
    {
        lock (_fileLock)
        {
            return LoadHistoryCore(backupCorruptFile: false);
        }
    }

    public void AppendEntry(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_fileLock)
        {
            var entries = LoadHistoryCore(backupCorruptFile: true);
            entries.Insert(0, entry);
            SaveEntriesCore(entries);
        }
    }

    public void ClearHistory()
    {
        lock (_fileLock)
        {
            SaveEntriesCore([]);
        }
    }

    public string EnsureLogDirectoryExists()
    {
        Directory.CreateDirectory(_appDataDirectory);
        return _appDataDirectory;
    }

    private List<HistoryEntry> LoadHistoryCore(bool backupCorruptFile)
    {
        if (!File.Exists(HistoryFilePath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(HistoryFilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            var items = JsonSerializer.Deserialize<List<HistoryEntry>>(json, JsonOptions);
            if (items is null)
            {
                return [];
            }

            return items
                .Where(e => e is not null)
                .OrderByDescending(e => e.Timestamp)
                .ToList();
        }
        catch
        {
            if (backupCorruptFile)
            {
                TryBackupCorruptHistoryFile();
            }

            return [];
        }
    }

    private void SaveEntriesCore(List<HistoryEntry> entries)
    {
        Directory.CreateDirectory(_appDataDirectory);
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        var tempPath = Path.Combine(_appDataDirectory, $"history-{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, HistoryFilePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore cleanup error for temp file.
            }
        }
    }

    private void TryBackupCorruptHistoryFile()
    {
        try
        {
            if (!File.Exists(HistoryFilePath))
            {
                return;
            }

            var backupPath = Path.Combine(_appDataDirectory, $"history.corrupt-{DateTime.Now:yyyyMMddHHmmss}.json");
            File.Copy(HistoryFilePath, backupPath, overwrite: true);
        }
        catch
        {
            // Best-effort backup only.
        }
    }
}
