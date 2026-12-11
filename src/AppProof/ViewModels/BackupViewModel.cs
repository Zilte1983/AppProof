using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class BackupViewModel : ViewModelBase
{
    private const int MaxLogLength = 250_000;

    private readonly BackupService _backupService;
    private readonly HistoryService _historyService;
    private readonly Action<string> _onLog;
    private readonly Func<bool> _canRunWinGetOperations;

    private readonly object _logLock = new();
    private readonly StringBuilder _logBuilder = new();

    private CancellationTokenSource? _operationCts;
    private string? _lastSourceArgument;
    private string? _lastSourceIdentifier;
    private string? _lastSourceType;
    private DateTimeOffset _lastDataTimestamp = DateTimeOffset.Now;

    private string _searchText = string.Empty;
    private bool _hideSystemComponents = true;
    private bool _includeVersions;
    private bool _hideDriverNoise = true;
    private bool _isScanning;
    private bool _isRestoring;
    private bool _isLogExpanded;
    private string _logText = string.Empty;
    private string _statusMessage = "Gereed. Klik op 'Scan deze pc' of laad een bestaand back-upbestand.";
    private string _sourceSummaryText = "Bron: Nog niet gescand";
    private int _selectedWinGetCount;
    private int _visibleWinGetCount;
    private int _visibleManualCount;

    public BackupViewModel(
        BackupService backupService,
        HistoryService historyService,
        Action<string> onLog,
        Func<bool> canRunWinGetOperations)
    {
        _backupService = backupService;
        _historyService = historyService;
        _onLog = onLog;
        _canRunWinGetOperations = canRunWinGetOperations;

        WinGetPackages = new ObservableCollection<BackupPackageItem>();
        FilteredWinGetPackages = CollectionViewSource.GetDefaultView(WinGetPackages);
        FilteredWinGetPackages.Filter = FilterWinGetPackage;

        ManualApps = new ObservableCollection<ManualAppEntry>();
        FilteredManualApps = CollectionViewSource.GetDefaultView(ManualApps);
        FilteredManualApps.Filter = FilterManualApp;

        ScanPcCommand = new AsyncRelayCommand(ScanPcAsync, () => IsNotBusy && _canRunWinGetOperations());
        ToggleSelectAllWinGetCommand = new RelayCommand(ToggleSelectAllWinGet, () => IsNotBusy && VisibleWinGetCount > 0);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => !string.IsNullOrEmpty(SearchText));
        CopyChecklistCommand = new RelayCommand(CopyChecklist, () => VisibleManualCount > 0);
        CancelOperationCommand = new RelayCommand(CancelActiveOperation, () => IsBusy);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdminAndReopenBackup, () => IsNotBusy && IsNotAdministrator);
        CopyLogCommand = new RelayCommand(CopyLog, () => !string.IsNullOrEmpty(LogText));
        ClearLogCommand = new RelayCommand(ClearLog, () => !string.IsNullOrEmpty(LogText));
    }

    public ObservableCollection<BackupPackageItem> WinGetPackages { get; }
    public ICollectionView FilteredWinGetPackages { get; }

    public ObservableCollection<ManualAppEntry> ManualApps { get; }
    public ICollectionView FilteredManualApps { get; }

    public AsyncRelayCommand ScanPcCommand { get; }
    public RelayCommand ToggleSelectAllWinGetCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand CopyChecklistCommand { get; }
    public RelayCommand CancelOperationCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }
    public RelayCommand CopyLogCommand { get; }
    public RelayCommand ClearLogCommand { get; }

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
                RefreshWinGetView();
                RefreshManualView();
            }
        }
    }

    public bool HideSystemComponents
    {
        get => _hideSystemComponents;
        set
        {
            if (SetProperty(ref _hideSystemComponents, value))
            {
                RefreshWinGetView();
            }
        }
    }

    public bool IncludeVersions
    {
        get => _includeVersions;
        set => SetProperty(ref _includeVersions, value);
    }

    public bool HideDriverNoise
    {
        get => _hideDriverNoise;
        set
        {
            if (SetProperty(ref _hideDriverNoise, value))
            {
                RefreshManualView();
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                RaiseBusyStateChanged();
            }
        }
    }

    public bool IsRestoring
    {
        get => _isRestoring;
        private set
        {
            if (SetProperty(ref _isRestoring, value))
            {
                RaiseBusyStateChanged();
            }
        }
    }

    public bool IsBusy => IsScanning || IsRestoring;
    public bool IsNotBusy => !IsBusy;

    public bool IsLogExpanded
    {
        get => _isLogExpanded;
        set => SetProperty(ref _isLogExpanded, value);
    }

    public string LogText
    {
        get => _logText;
        private set
        {
            if (SetProperty(ref _logText, value))
            {
                CopyLogCommand.RaiseCanExecuteChanged();
                ClearLogCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string SourceSummaryText
    {
        get => _sourceSummaryText;
        private set => SetProperty(ref _sourceSummaryText, value);
    }

    public int SelectedWinGetCount
    {
        get => _selectedWinGetCount;
        private set
        {
            if (SetProperty(ref _selectedWinGetCount, value))
            {
                OnPropertyChanged(nameof(RestoreButtonText));
                OnPropertyChanged(nameof(CanRestoreSelected));
                OnPropertyChanged(nameof(CanSaveBackup));
            }
        }
    }

    public int VisibleWinGetCount
    {
        get => _visibleWinGetCount;
        private set
        {
            if (SetProperty(ref _visibleWinGetCount, value))
            {
                OnPropertyChanged(nameof(WinGetTabHeader));
                OnPropertyChanged(nameof(FilterSummaryText));
                OnPropertyChanged(nameof(HasNoWinGetPackages));
                ToggleSelectAllWinGetCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int VisibleManualCount
    {
        get => _visibleManualCount;
        private set
        {
            if (SetProperty(ref _visibleManualCount, value))
            {
                OnPropertyChanged(nameof(ManualTabHeader));
                OnPropertyChanged(nameof(FilterSummaryText));
                OnPropertyChanged(nameof(HasNoManualApps));
                OnPropertyChanged(nameof(CanSaveChecklist));
                CopyChecklistCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string WinGetTabHeader => $"Automatisch (WinGet) — {VisibleWinGetCount}";
    public string ManualTabHeader => $"Handmatige checklist — {VisibleManualCount}";
    public string FilterSummaryText => $"{VisibleWinGetCount} WinGet • {VisibleManualCount} handmatig";
    public string RestoreButtonText => $"Installeer selectie ({SelectedWinGetCount})";
    public bool CanRestoreSelected => IsNotBusy && SelectedWinGetCount > 0 && _canRunWinGetOperations();
    public bool CanSaveBackup => IsNotBusy && GetPackagesToSave().Count > 0;
    public bool CanSaveChecklist => IsNotBusy && VisibleManualCount > 0;
    public bool HasNoWinGetPackages => !IsScanning && VisibleWinGetCount == 0;
    public bool HasNoManualApps => !IsScanning && VisibleManualCount == 0;

    public async Task ScanPcAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!_canRunWinGetOperations())
        {
            StatusMessage = "Wacht tot de lopende scan of update in het hoofdvenster klaar is.";
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ct = _operationCts.Token;

        IsScanning = true;
        StatusMessage = "Geïnstalleerde apps op deze pc worden gescand via WinGet...";

        try
        {
            // Always capture versions during scan; IncludeVersions decides whether to export/pin them.
            var scanResult = await _backupService.ScanInstalledAppsAsync(
                includeVersions: true,
                onLog: AppendLog,
                cancellationToken: ct);

            ApplyBackupData(scanResult, sourceLabel: "Huidige pc");
            StatusMessage = $"Scan voltooid: {VisibleWinGetCount} WinGet-apps en {VisibleManualCount} handmatige apps zichtbaar.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Scannen van geïnstalleerde apps geannuleerd.";
        }
        catch (Exception ex)
        {
            AppendLog($"[Fout] Back-upscan mislukt: {ex.Message}");
            StatusMessage = $"Scannen mislukt: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            _operationCts?.Dispose();
            _operationCts = null;
        }
    }

    public (int PackageCount, int ManualCount) SaveBackupToFile(string filePath)
    {
        var packagesToSave = GetPackagesToSave();
        var manualToSave = ManualApps.ToList();

        BackupService.SaveBackupFile(
            filePath,
            packagesToSave,
            manualToSave,
            includeVersions: IncludeVersions,
            sourceArgument: _lastSourceArgument,
            sourceIdentifier: _lastSourceIdentifier,
            sourceType: _lastSourceType);

        var fileName = Path.GetFileName(filePath);
        StatusMessage = $"Back-up opgeslagen naar {fileName} ({packagesToSave.Count} WinGet-apps, {manualToSave.Count} handmatige vermeldingen).";
        AppendLog($"[Back-up] Opgeslagen: {filePath} ({packagesToSave.Count} WinGet-apps, {manualToSave.Count} handmatig, versies={(IncludeVersions ? "ja" : "nee")}).");
        return (packagesToSave.Count, manualToSave.Count);
    }

    public (int PackageCount, int ManualCount) LoadBackupFromFile(string filePath)
    {
        var parsed = BackupService.LoadBackupFile(filePath);
        IncludeVersions = parsed.WinGetPackages.Any(p => !string.IsNullOrWhiteSpace(p.Version));

        var fileName = Path.GetFileName(filePath);
        ApplyBackupData(parsed, sourceLabel: $"Bestand ({fileName})");
        StatusMessage = $"Back-up geladen uit {fileName}: {VisibleWinGetCount} WinGet-apps en {VisibleManualCount} handmatige apps zichtbaar.";
        AppendLog($"[Back-up] Geladen: {filePath} ({parsed.WinGetPackages.Count} WinGet-apps, {parsed.ManualApps.Count} handmatig).");
        return (parsed.WinGetPackages.Count, parsed.ManualApps.Count);
    }

    public int SaveChecklistToFile(string filePath)
    {
        var visibleManual = GetVisibleManualApps();
        var content = BackupService.BuildManualChecklistText(visibleManual, _lastDataTimestamp);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(filePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var fileName = Path.GetFileName(filePath);
        StatusMessage = $"Handmatige checklist opgeslagen naar {fileName} ({visibleManual.Count} apps).";
        return visibleManual.Count;
    }

    public async Task RestoreSelectedAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!_canRunWinGetOperations())
        {
            StatusMessage = "Wacht tot de lopende scan of update in het hoofdvenster klaar is.";
            return;
        }

        var queue = GetCheckedVisiblePackages();
        if (queue.Count == 0)
        {
            StatusMessage = "Geen apps geselecteerd om te installeren.";
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ct = _operationCts.Token;

        IsRestoring = true;
        foreach (var item in queue)
        {
            item.Status = "Wachten...";
            item.InstallPhaseText = "Installeren...";
            item.RowVisualState = BackupRowVisualState.Queued;
            item.ErrorSummary = null;
        }

        var installedCount = 0;
        var alreadyPresentCount = 0;
        var rebootCount = 0;
        var failedCount = 0;
        var cancelled = false;

        try
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var item = queue[i];
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    item.Status = "Geannuleerd";
                    item.RowVisualState = BackupRowVisualState.Idle;
                    continue;
                }

                item.Status = "Installeren...";
                item.InstallPhaseText = "Installeren...";
                item.RowVisualState = BackupRowVisualState.Installing;
                StatusMessage = $"Installeren ({i + 1}/{queue.Count}): {item.PackageIdentifier}...";

                BackupInstallOutcome outcome;
                try
                {
                    outcome = await _backupService.InstallPackageFromBackupAsync(
                        item,
                        useSavedVersion: IncludeVersions,
                        onLog: line =>
                        {
                            AppendLog(line);
                            UpdateRowPhaseFromOutput(item, line);
                        },
                        cancellationToken: ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    item.Status = "Geannuleerd";
                    item.RowVisualState = BackupRowVisualState.Idle;
                    continue;
                }
                catch (Exception ex)
                {
                    AppendLog($"[Fout] Installeren van {item.PackageIdentifier} mislukt: {ex.Message}");
                    outcome = new BackupInstallOutcome(
                        ExitCode: -1,
                        StatusText: "Mislukt",
                        Succeeded: false,
                        AlreadyInstalled: false,
                        RequiresReboot: false,
                        ErrorSummary: ex.Message);
                }

                item.Status = outcome.StatusText;
                item.ErrorSummary = outcome.ErrorSummary;

                if (outcome.AlreadyInstalled)
                {
                    alreadyPresentCount++;
                    item.IsSelected = false;
                    item.RowVisualState = BackupRowVisualState.AlreadyInstalled;
                }
                else if (outcome.Succeeded)
                {
                    installedCount++;
                    if (outcome.RequiresReboot)
                    {
                        rebootCount++;
                    }

                    item.IsSelected = false;
                    item.RowVisualState = outcome.RequiresReboot
                        ? BackupRowVisualState.RebootRequired
                        : BackupRowVisualState.Succeeded;
                    NeedsMainRefresh = true;

                    _historyService.AppendEntry(new HistoryEntry
                    {
                        Timestamp = DateTimeOffset.Now,
                        Action = HistoryEntry.ActionRestore,
                        AppName = item.PackageIdentifier,
                        PackageId = item.PackageIdentifier,
                        FromVersion = "-",
                        ToVersion = IncludeVersions && !string.IsNullOrWhiteSpace(item.Version) ? item.Version : "Nieuwste",
                        Success = true,
                        ExitCode = outcome.ExitCode,
                        RebootRequired = outcome.RequiresReboot
                    });
                }
                else
                {
                    failedCount++;
                    item.RowVisualState = BackupRowVisualState.Failed;
                    _historyService.AppendEntry(new HistoryEntry
                    {
                        Timestamp = DateTimeOffset.Now,
                        Action = HistoryEntry.ActionRestore,
                        AppName = item.PackageIdentifier,
                        PackageId = item.PackageIdentifier,
                        FromVersion = "-",
                        ToVersion = IncludeVersions && !string.IsNullOrWhiteSpace(item.Version) ? item.Version : "Nieuwste",
                        Success = false,
                        ExitCode = outcome.ExitCode,
                        RebootRequired = false,
                        ErrorSummary = outcome.ErrorSummary
                    });
                }
            }

            if (cancelled)
            {
                StatusMessage = $"Installatie geannuleerd. {installedCount} geïnstalleerd, {alreadyPresentCount} al aanwezig, {failedCount} mislukt.";
            }
            else
            {
                var summaryParts = new List<string>
                {
                    $"{installedCount} geïnstalleerd"
                };

                if (alreadyPresentCount > 0)
                {
                    summaryParts.Add($"{alreadyPresentCount} al aanwezig");
                }

                if (rebootCount > 0)
                {
                    summaryParts.Add($"{rebootCount} herstart nodig");
                }

                if (failedCount > 0)
                {
                    summaryParts.Add($"{failedCount} mislukt");
                }

                StatusMessage = $"Installatie voltooid: {string.Join(", ", summaryParts)}.";
            }
        }
        finally
        {
            IsRestoring = false;
            _operationCts?.Dispose();
            _operationCts = null;
            UpdateCounters();
        }
    }

    public void CancelActiveOperation()
    {
        if (_operationCts is not null && !_operationCts.IsCancellationRequested)
        {
            StatusMessage = IsRestoring
                ? "Annuleren aangevraagd... huidige installatie wordt netjes afgerond."
                : "Scannen wordt geannuleerd...";
            _operationCts.Cancel();
        }
    }

    public void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        _onLog(line);

        string snapshot;
        lock (_logLock)
        {
            _logBuilder.AppendLine(line);
            if (_logBuilder.Length > MaxLogLength)
            {
                _logBuilder.Remove(0, _logBuilder.Length - MaxLogLength);
            }

            snapshot = _logBuilder.ToString();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            LogText = snapshot;
        }
        else
        {
            dispatcher.BeginInvoke(() => LogText = snapshot);
        }
    }

    public IReadOnlyList<BackupPackageItem> GetCheckedVisiblePackages()
        => FilteredWinGetPackages.Cast<BackupPackageItem>().Where(p => p.IsSelected).ToList();

    public IReadOnlyList<BackupPackageItem> GetPackagesToSave()
        => WinGetPackages.Where(p => p.IsSelected && (!HideSystemComponents || !p.IsSystemComponent)).ToList();

    public IReadOnlyList<ManualAppEntry> GetVisibleManualApps()
        => FilteredManualApps.Cast<ManualAppEntry>().ToList();

    public void ApplyBackupData(BackupScanResult data, string sourceLabel)
    {
        foreach (var existing in WinGetPackages)
        {
            existing.PropertyChanged -= PackageItem_PropertyChanged;
        }

        WinGetPackages.Clear();
        foreach (var pkg in data.WinGetPackages)
        {
            pkg.PropertyChanged += PackageItem_PropertyChanged;
            WinGetPackages.Add(pkg);
        }

        ManualApps.Clear();
        foreach (var manual in data.ManualApps)
        {
            ManualApps.Add(manual);
        }

        _lastSourceArgument = data.SourceArgument;
        _lastSourceIdentifier = data.SourceIdentifier;
        _lastSourceType = data.SourceType;
        _lastDataTimestamp = data.ScannedAt;

        RefreshWinGetView();
        RefreshManualView();

        SourceSummaryText = $"Bron: {sourceLabel} • {WinGetPackages.Count} WinGet-apps, {ManualApps.Count} niet-WinGet vermeldingen";
    }

    private static void UpdateRowPhaseFromOutput(BackupPackageItem item, string line)
    {
        var phase = MainViewModel.DetectUpdatePhaseLabel(line);
        if (phase is null)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (item.RowVisualState == BackupRowVisualState.Installing)
                {
                    item.InstallPhaseText = phase;
                }
            });
        }
        else if (item.RowVisualState == BackupRowVisualState.Installing)
        {
            item.InstallPhaseText = phase;
        }
    }

    private void RestartAsAdminAndReopenBackup()
    {
        if (IsBusy || IsAdministrator)
        {
            return;
        }

        if (ElevationService.TryRestartAsAdministrator(ElevationService.OpenBackupArgument))
        {
            Application.Current?.Shutdown();
        }
    }

    private void ClearLog()
    {
        lock (_logLock)
        {
            _logBuilder.Clear();
        }

        LogText = string.Empty;
    }

    private void CopyLog()
    {
        if (string.IsNullOrEmpty(LogText))
        {
            return;
        }

        if (ClipboardHelper.TrySetText(LogText, out var error))
        {
            StatusMessage = "WinGet-log gekopieerd naar klembord.";
        }
        else
        {
            StatusMessage = error ?? "Kon log niet naar het klembord kopiëren.";
        }
    }

    private void PackageItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupPackageItem.IsSelected))
        {
            UpdateCounters();
        }
    }

    private void ToggleSelectAllWinGet()
    {
        var visible = FilteredWinGetPackages.Cast<BackupPackageItem>().ToList();
        if (visible.Count == 0)
        {
            return;
        }

        var shouldSelect = visible.Any(p => !p.IsSelected);
        foreach (var item in visible)
        {
            item.IsSelected = shouldSelect;
        }

        UpdateCounters();
    }

    private void CopyChecklist()
    {
        var visibleManual = GetVisibleManualApps();
        if (visibleManual.Count == 0)
        {
            StatusMessage = "Geen handmatige apps om te kopiëren.";
            return;
        }

        var text = BackupService.BuildManualChecklistText(visibleManual, _lastDataTimestamp);
        if (ClipboardHelper.TrySetText(text, out var error))
        {
            StatusMessage = $"Checklist met {visibleManual.Count} apps gekopieerd naar het klembord.";
        }
        else
        {
            StatusMessage = error ?? "Kopiëren naar klembord is mislukt.";
        }
    }

    private bool FilterWinGetPackage(object obj)
    {
        if (obj is not BackupPackageItem item)
        {
            return false;
        }

        if (HideSystemComponents && item.IsSystemComponent)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var query = SearchText.Trim();
            if (!item.PackageIdentifier.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.VersionDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private bool FilterManualApp(object obj)
    {
        if (obj is not ManualAppEntry entry)
        {
            return false;
        }

        if (HideDriverNoise && entry.IsSystemOrDriverNoise)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var query = SearchText.Trim();
            if (!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.Reason.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void RefreshWinGetView()
    {
        FilteredWinGetPackages.Refresh();
        UpdateCounters();
    }

    private void RefreshManualView()
    {
        FilteredManualApps.Refresh();
        VisibleManualCount = FilteredManualApps.Cast<ManualAppEntry>().Count();
    }

    private void UpdateCounters()
    {
        var visible = FilteredWinGetPackages.Cast<BackupPackageItem>().ToList();
        VisibleWinGetCount = visible.Count;
        SelectedWinGetCount = visible.Count(p => p.IsSelected);
        OnPropertyChanged(nameof(CanSaveBackup));
        OnPropertyChanged(nameof(CanRestoreSelected));
    }

    private void RaiseBusyStateChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(CanRestoreSelected));
        OnPropertyChanged(nameof(CanSaveBackup));
        OnPropertyChanged(nameof(CanSaveChecklist));
        OnPropertyChanged(nameof(HasNoWinGetPackages));
        OnPropertyChanged(nameof(HasNoManualApps));
        ScanPcCommand.RaiseCanExecuteChanged();
        ToggleSelectAllWinGetCommand.RaiseCanExecuteChanged();
        CancelOperationCommand.RaiseCanExecuteChanged();
        RestartAsAdminCommand.RaiseCanExecuteChanged();
    }
}
