using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class HistoryViewModel : ViewModelBase
{
    private readonly WinGetService _winGetService;
    private readonly HistoryService _historyService;
    private readonly DiagnosticLogService _diagnosticLogService;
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
        _diagnosticLogService = new DiagnosticLogService(historyService.AppDataDirectory);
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
        OpenSelectedLogFileCommand = new RelayCommand(OpenSelectedLogFile, () => HasSelectedLogFile);
        CopySelectedErrorCommand = new RelayCommand(CopySelectedError, () => HasSelectedFailure);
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
                OnPropertyChanged(nameof(HasSelectedFailure));
                OnPropertyChanged(nameof(HasSelectedLogFile));
                OnPropertyChanged(nameof(SelectedFailureDetailText));
                RollbackCommand.RaiseCanExecuteChanged();
                OpenSelectedLogFileCommand.RaiseCanExecuteChanged();
                CopySelectedErrorCommand.RaiseCanExecuteChanged();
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

    public bool HasSelectedFailure => SelectedEntry?.HasFailureDetails == true;

    public bool HasSelectedLogFile => SelectedEntry?.HasLogFile == true;

    public string SelectedFailureDetailText => SelectedEntry?.FailureDetailText ?? string.Empty;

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
    public RelayCommand OpenSelectedLogFileCommand { get; }
    public RelayCommand CopySelectedErrorCommand { get; }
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
        StatusText = Loc.Format("History_CheckingVersions", entry.AppName);
        try
        {
            var availableVersions = await _winGetService.GetAvailableVersionsAsync(entry.PackageId, _onLog);
            matchedVersion = WinGetOutputParser.MatchAvailableVersion(entry.FromVersion, availableVersions);
        }
        catch (Exception ex)
        {
            IsBusy = false;
            _onLog(Loc.Format("History_VersionsLogError", entry.PackageId, ex.Message));
            StatusText = Loc.Format("History_VersionsFetchFailedStatus", ex.Message);
            _infoDialog(
                Loc.Get("History_VersionCheckFailedTitle"),
                Loc.Format("History_VersionCheckFailedBody", entry.AppName, entry.PackageId, ex.Message),
                true);
            return;
        }

        IsBusy = false;

        if (string.IsNullOrWhiteSpace(matchedVersion))
        {
            StatusText = Loc.Format("History_VersionNotAvailableStatus", entry.FromVersion);
            _infoDialog(
                Loc.Get("History_VersionNotAvailableTitle"),
                Loc.Format("History_VersionNotAvailableBody", entry.FromVersion, entry.AppName, entry.PackageId),
                false);
            return;
        }

        // Step 2: Explicit warning & confirmation.
        var confirmMessage = Loc.Format(
            "History_ConfirmRollbackBody",
            entry.AppName,
            entry.PackageId,
            entry.ToVersion,
            matchedVersion);

        if (!_confirmDialog(Loc.Get("History_ConfirmRollbackTitle"), confirmMessage, true))
        {
            StatusText = Loc.Get("History_RollbackCanceled");
            return;
        }

        // Step 3: Two-step rollback (uninstall current -> install previous).
        IsBusy = true;
        StatusText = Loc.Format("History_RollingBackStatus", entry.AppName, entry.ToVersion, matchedVersion);
        _onLog(Loc.Format("History_RollbackLogStart", entry.AppName, entry.PackageId, entry.ToVersion, matchedVersion, DateTime.Now.ToString("HH:mm:ss", Loc.CurrentCulture)));

        using var logSession = _diagnosticLogService.StartOperationLog(
            "rollback",
            entry.PackageId,
            entry.AppName,
            entry.ToVersion,
            matchedVersion);

        RollbackOutcome outcome;
        try
        {
            outcome = await _winGetService.RollbackPackageAsync(
                entry.PackageId,
                matchedVersion,
                line =>
                {
                    logSession.WriteLine(line);
                    _onLog(line);
                });
        }
        catch (Exception ex)
        {
            logSession.WriteLine($"[Exception] {ex}");
            _onLog(Loc.Format("History_RollbackLogError", entry.PackageId, ex.Message));
            outcome = new RollbackOutcome(
                ExitCode: -1,
                StatusText: Loc.Format("Status_FailedParen", ex.Message),
                Succeeded: false,
                RequiresReboot: false,
                UninstallSucceeded: false,
                ErrorSummary: ex.Message);
        }

        logSession.WriteFooter(outcome.Succeeded, outcome.ExitCode, outcome.ErrorSummary);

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
                ErrorSummary = outcome.Succeeded ? null : outcome.ErrorSummary,
                LogFilePath = logSession.FilePath
            });
        }
        catch (Exception ex)
        {
            _onLog(Loc.Format("History_RollbackSaveWarning", ex.Message));
        }

        ReloadHistory();

        if (!outcome.Succeeded)
        {
            if (outcome.UninstallSucceeded)
            {
                NeedsMainRefresh = true;
            }

            IsBusy = false;
            StatusText = Loc.Format("History_RollbackFailedStatus", entry.AppName, outcome.StatusText);
            _infoDialog(
                Loc.Get("History_RollbackFailedTitle"),
                outcome.ErrorSummary ?? Loc.Format("History_RollbackFailedDefaultBody", entry.AppName, matchedVersion, outcome.ExitCode),
                true);
            return;
        }

        NeedsMainRefresh = true;
        IsBusy = false;
        StatusText = outcome.RequiresReboot
            ? Loc.Format("History_RollbackSucceededReboot", entry.AppName, matchedVersion)
            : Loc.Format("History_RollbackSucceeded", entry.AppName, matchedVersion);

        // Step 4: Offer immediate blocking pin so the newer version doesn't reappear right away.
        var pinPrompt = Loc.Format("History_PinOfferBody", entry.AppName);
        if (_confirmDialog(Loc.Get("History_PinOfferTitle"), pinPrompt, false))
        {
            IsBusy = true;
            StatusText = Loc.Format("History_PinningStatus", entry.AppName);
            try
            {
                var pinned = await _winGetService.AddPinAsync(
                    entry.PackageId,
                    blocking: true,
                    versionMask: null,
                    onLog: _onLog);

                if (pinned)
                {
                    StatusText = Loc.Format("History_RollbackAndPinned", entry.AppName, matchedVersion);
                }
                else
                {
                    StatusText = Loc.Format("History_RollbackPinFailed", entry.AppName, matchedVersion);
                }

                if (_onRefreshMainAsync is not null)
                {
                    StatusText = Loc.Get("History_RefreshingMain");
                    await _onRefreshMainAsync();
                    NeedsMainRefresh = false;
                    StatusText = pinned
                        ? Loc.Format("History_RollbackPinnedRefreshed", entry.AppName, matchedVersion)
                        : Loc.Format("History_RollbackRefreshedPinFailed", entry.AppName, matchedVersion);
                }
            }
            catch (Exception ex)
            {
                _onLog(Loc.Format("History_PinAfterRollbackErrorLog", entry.PackageId, ex.Message));
                StatusText = Loc.Format("History_RollbackPinErrorStatus", matchedVersion, ex.Message);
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

    private void OpenSelectedLogFile()
    {
        var path = SelectedEntry?.LogFilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            StatusText = Loc.Format("History_LogFileOpened", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("History_LogFileOpenFailed", ex.Message);
        }
    }

    private void CopySelectedError()
    {
        var entry = SelectedEntry;
        if (entry is null || entry.Success)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"App: {entry.AppName} ({entry.PackageId})");
        sb.AppendLine($"Version: {entry.FromVersion} -> {entry.ToVersion}");
        sb.AppendLine($"Error: {entry.FailureDetailText}");
        if (!string.IsNullOrWhiteSpace(entry.LogFilePath))
        {
            sb.AppendLine($"Log: {entry.LogFilePath}");
        }

        if (ClipboardHelper.TrySetText(sb.ToString().TrimEnd(), out var error))
        {
            StatusText = Loc.Get("History_ErrorCopied");
        }
        else
        {
            StatusText = error ?? Loc.Get("Main_LogCopyFailed");
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            var folder = _historyService.EnsureLogDirectoryExists();
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            StatusText = Loc.Format("History_LogFolderOpened", folder);
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("History_LogFolderOpenFailed", ex.Message);
            _infoDialog(Loc.Get("History_LogFolderOpenFailedTitle"), Loc.Format("History_LogFolderOpenFailedBody", ex.Message), true);
        }
    }

    private void ClearHistory()
    {
        if (IsBusy || Entries.Count == 0)
        {
            return;
        }

        if (!_confirmDialog(
                Loc.Get("History_ClearConfirmTitle"),
                Loc.Get("History_ClearConfirmBody"),
                true))
        {
            return;
        }

        try
        {
            _historyService.ClearHistory();
            ReloadHistory();
            StatusText = Loc.Get("History_ClearedStatus");
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("History_ClearFailedStatus", ex.Message);
            _infoDialog(Loc.Get("History_ClearFailedTitle"), Loc.Format("History_ClearFailedBody", ex.Message), true);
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
            StatusText = Loc.Get("History_Empty");
        }
        else if (visible == Entries.Count)
        {
            StatusText = Entries.Count == 1 ? Loc.Get("History_CountOne") : Loc.Format("History_CountMany", Entries.Count);
        }
        else
        {
            StatusText = Loc.Format("History_CountFiltered", visible, Entries.Count);
        }
    }
}
