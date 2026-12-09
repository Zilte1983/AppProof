using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class HistoryViewModel : ViewModelBase
{
    private readonly WinGetService _winGetService;
    private readonly HistoryService _historyService;
    private readonly Action<string> _onLog;
    private readonly Func<bool> _canRunWinGetOperations;
    private readonly Func<string, string, bool, bool> _confirmDialog;
    private readonly Action<string, string, bool> _infoDialog;
    private readonly Func<Task>? _onRefreshMainAsync;

    private string _searchText = string.Empty;
    private HistoryEntry? _selectedEntry;
    private bool _isBusy;
    private string _statusText = string.Empty;

    public HistoryViewModel(
        WinGetService winGetService,
        HistoryService historyService,
        Action<string> onLog,
        Func<bool>? canRunWinGetOperations = null,
        Func<string, string, bool, bool>? confirmDialog = null,
        Action<string, string, bool>? infoDialog = null,
        Func<Task>? onRefreshMainAsync = null)
    {
        _winGetService = winGetService;
        _historyService = historyService;
        _onLog = onLog;
        _canRunWinGetOperations = canRunWinGetOperations ?? (() => true);
        _confirmDialog = confirmDialog ?? ((_, _, _) => false);
        _infoDialog = infoDialog ?? ((_, _, _) => { });
        _onRefreshMainAsync = onRefreshMainAsync;

        Entries = new ObservableCollection<HistoryEntry>();
        FilteredEntries = CollectionViewSource.GetDefaultView(Entries);
        FilteredEntries.Filter = FilterEntry;

        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => !string.IsNullOrEmpty(SearchText));
        RollbackCommand = new AsyncRelayCommand(RollbackSelectedAsync, () => CanRollbackSelected);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ClearHistoryCommand = new RelayCommand(ClearHistory, () => !IsBusy && Entries.Count > 0);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdminAndReopenHistory, () => !IsBusy && IsNotAdministrator);

        ReloadHistory();
    }

    public ObservableCollection<HistoryEntry> Entries { get; }
    public ICollectionView FilteredEntries { get; }

    public bool NeedsMainRefresh { get; private set; }
    public bool IsAdministrator => ElevationService.IsRunningAsAdministrator();
    public bool IsNotAdministrator => !IsAdministrator;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ClearSearchCommand.RaiseCanExecuteChanged();
                FilteredEntries.Refresh();
                OnPropertyChanged(nameof(HasNoSearchResults));
                UpdateStatusCount();
            }
        }
    }

    public HistoryEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value))
            {
                OnPropertyChanged(nameof(CanRollbackSelected));
                RollbackCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                OnPropertyChanged(nameof(CanRollbackSelected));
                RollbackCommand.RaiseCanExecuteChanged();
                ClearHistoryCommand.RaiseCanExecuteChanged();
                RestartAsAdminCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public bool CanRollbackSelected =>
        !IsBusy
        && SelectedEntry?.CanRollback == true
        && _canRunWinGetOperations();

    public bool HasNoEntries => Entries.Count == 0;

    public bool HasNoSearchResults => Entries.Count > 0 && !FilteredEntries.Cast<HistoryEntry>().Any();

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public RelayCommand ClearSearchCommand { get; }
    public AsyncRelayCommand RollbackCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }

    public void ReloadHistory()
    {
        var loaded = _historyService.LoadHistory();
        Entries.Clear();
        foreach (var entry in loaded)
        {
            Entries.Add(entry);
        }

        FilteredEntries.Refresh();
        OnPropertyChanged(nameof(HasNoEntries));
        OnPropertyChanged(nameof(HasNoSearchResults));
        OnPropertyChanged(nameof(CanRollbackSelected));
        RollbackCommand.RaiseCanExecuteChanged();
        ClearHistoryCommand.RaiseCanExecuteChanged();
        UpdateStatusCount();
    }

    public async Task RollbackSelectedAsync()
    {
        var entry = SelectedEntry;
        if (entry is null || !entry.CanRollback || !_canRunWinGetOperations())
        {
            return;
        }

        string? matchedVersion;

        // Step 1: Check available versions in WinGet.
        IsBusy = true;
        StatusText = $"Beschikbare versies van {entry.AppName} controleren via WinGet...";
        try
        {
            var availableVersions = await _winGetService.GetAvailableVersionsAsync(entry.PackageId, _onLog);
            matchedVersion = WinGetOutputParser.MatchAvailableVersion(entry.FromVersion, availableVersions);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            _onLog($"Fout bij controleren van beschikbare versies ({entry.PackageId}): {ex.Message}");
            StatusText = $"Kon beschikbare versies niet ophalen: {ex.Message}";
            _infoDialog(
                "Versiecheck mislukt",
                $"Kon de beschikbare versies voor {entry.AppName} ({entry.PackageId}) niet ophalen via WinGet.\n\nDetails: {ex.Message}",
                true);
            return;
        }

        IsBusy = false;

        if (string.IsNullOrWhiteSpace(matchedVersion))
        {
            StatusText = $"Terugzetten niet mogelijk: versie {entry.FromVersion} wordt niet meer aangeboden door WinGet.";
            _infoDialog(
                "Vorige versie niet beschikbaar",
                $"Versie {entry.FromVersion} van {entry.AppName} ({entry.PackageId}) wordt niet meer aangeboden door WinGet.\n\nTerugzetten naar deze versie is daarom niet mogelijk.",
                false);
            return;
        }

        // Step 2: Explicit warning & confirmation.
        var confirmMessage =
            $"Weet je zeker dat je {entry.AppName} wilt terugzetten naar de vorige versie?\n\n" +
            $"Pakket-ID: {entry.PackageId}\n" +
            $"Versiesprong: {entry.ToVersion} -> {matchedVersion}\n\n" +
            $"Waarschuwing: de huidige versie ({entry.ToVersion}) wordt eerst volledig verwijderd voordat versie {matchedVersion} wordt geïnstalleerd. " +
            $"Bij sommige apps kan dit lokale instellingen of nieuwere bestandsformaten beïnvloeden.";

        if (!_confirmDialog("Vorige versie terugzetten", confirmMessage, true))
        {
            StatusText = "Terugzetten geannuleerd.";
            return;
        }

        // Step 3: Two-step rollback (uninstall current -> install previous).
        IsBusy = true;
        StatusText = $"Terugzetten van {entry.AppName} ({entry.ToVersion} -> {matchedVersion})...";
        _onLog($"=== Rollback gestart: {entry.AppName} ({entry.PackageId}) {entry.ToVersion} -> {matchedVersion} ({DateTime.Now:HH:mm:ss}) ===");

        RollbackOutcome outcome;
        try
        {
            outcome = await _winGetService.RollbackPackageAsync(entry.PackageId, matchedVersion, _onLog);
        }
        catch (Exception ex)
        {
            _onLog($"Fout tijdens rollback van {entry.PackageId}: {ex.Message}");
            outcome = new RollbackOutcome(
                ExitCode: -1,
                StatusText: $"Mislukt ({ex.Message})",
                Succeeded: false,
                RequiresReboot: false,
                UninstallSucceeded: false,
                ErrorSummary: ex.Message);
        }

        // Record rollback in history.json.
        try
        {
            _historyService.AppendEntry(new HistoryEntry
            {
                Timestamp = DateTimeOffset.Now,
                Action = HistoryEntry.ActionRollback,
                AppName = entry.AppName,
                PackageId = entry.PackageId,
                FromVersion = entry.ToVersion,
                ToVersion = matchedVersion,
                Success = outcome.Succeeded,
                ExitCode = outcome.ExitCode,
                RebootRequired = outcome.RequiresReboot,
                ErrorSummary = outcome.Succeeded ? null : outcome.ErrorSummary
            });
        }
        catch (Exception ex)
        {
            _onLog($"Waarschuwing: kon rollback niet opslaan in history.json ({ex.Message}).");
        }

        ReloadHistory();

        if (!outcome.Succeeded)
        {
            if (outcome.UninstallSucceeded)
            {
                NeedsMainRefresh = true;
            }

            IsBusy = false;
            StatusText = $"Terugzetten van {entry.AppName} mislukt: {outcome.StatusText}";
            _infoDialog(
                "Terugzetten mislukt",
                outcome.ErrorSummary ?? $"Het terugzetten van {entry.AppName} naar versie {matchedVersion} is mislukt (code {outcome.ExitCode}).",
                true);
            return;
        }

        NeedsMainRefresh = true;
        IsBusy = false;
        StatusText = outcome.RequiresReboot
            ? $"{entry.AppName} teruggezet naar {matchedVersion} (herstart vereist)."
            : $"{entry.AppName} succesvol teruggezet naar {matchedVersion}.";

        // Step 4: Offer immediate blocking pin so the newer version doesn't reappear right away.
        var pinPrompt = $"Wil je {entry.AppName} nu direct vastpinnen zodat de nieuwere versie niet meteen weer als update verschijnt?";
        if (_confirmDialog("App direct vastpinnen?", pinPrompt, false))
        {
            IsBusy = true;
            StatusText = $"Vastpinnen van {entry.AppName} (alle updates blokkeren)...";
            try
            {
                var pinned = await _winGetService.AddPinAsync(
                    entry.PackageId,
                    blocking: true,
                    versionMask: null,
                    onLog: _onLog);

                if (pinned)
                {
                    StatusText = $"{entry.AppName} teruggezet naar {matchedVersion} en vastgepind.";
                }
                else
                {
                    StatusText = $"{entry.AppName} teruggezet naar {matchedVersion}, maar vastpinnen is mislukt. Zie het logvenster.";
                }

                if (_onRefreshMainAsync is not null)
                {
                    StatusText = "Hoofdlijst van AppProof verversen...";
                    await _onRefreshMainAsync();
                    NeedsMainRefresh = false;
                    StatusText = pinned
                        ? $"{entry.AppName} teruggezet naar {matchedVersion}, vastgepind en hoofdlijst ververst."
                        : $"{entry.AppName} teruggezet naar {matchedVersion} en hoofdlijst ververst (vastpinnen mislukt).";
                }
            }
            catch (Exception ex)
            {
                _onLog($"Fout bij vastpinnen na rollback ({entry.PackageId}): {ex.Message}");
                StatusText = $"Teruggezet naar {matchedVersion}, maar fout bij vastpinnen: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    private void RestartAsAdminAndReopenHistory()
    {
        if (IsBusy || IsAdministrator)
        {
            return;
        }

        if (ElevationService.TryRestartAsAdministrator(ElevationService.OpenHistoryArgument))
        {
            Application.Current?.Shutdown();
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            var folder = _historyService.EnsureLogDirectoryExists();
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            StatusText = $"Logmap geopend: {folder}";
        }
        catch (Exception ex)
        {
            StatusText = $"Kon logmap niet openen: {ex.Message}";
            _infoDialog("Logmap openen mislukt", $"Kon de map met logbestanden niet openen.\n\nDetails: {ex.Message}", true);
        }
    }

    private void ClearHistory()
    {
        if (IsBusy || Entries.Count == 0)
        {
            return;
        }

        if (!_confirmDialog(
                "Geschiedenis wissen",
                "Weet je zeker dat je de volledige updategeschiedenis wilt wissen? Dit kan niet ongedaan worden gemaakt.",
                true))
        {
            return;
        }

        try
        {
            _historyService.ClearHistory();
            ReloadHistory();
            StatusText = "Updategeschiedenis gewist.";
        }
        catch (Exception ex)
        {
            StatusText = $"Kon geschiedenis niet wissen: {ex.Message}";
            _infoDialog("Geschiedenis wissen mislukt", $"Kon history.json niet wissen.\n\nDetails: {ex.Message}", true);
        }
    }

    private bool FilterEntry(object obj)
    {
        if (obj is not HistoryEntry entry)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
        {
            return true;
        }

        var term = SearchText.Trim();
        return entry.AppName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || entry.PackageId.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateStatusCount()
    {
        var visible = FilteredEntries.Cast<HistoryEntry>().Count();
        if (Entries.Count == 0)
        {
            StatusText = "Nog geen updates of rollbacks vastgelegd.";
        }
        else if (visible == Entries.Count)
        {
            StatusText = Entries.Count == 1 ? "1 logregel gevonden." : $"{Entries.Count} logregels gevonden.";
        }
        else
        {
            StatusText = $"{visible} van {Entries.Count} logregels zichtbaar.";
        }
    }
}
