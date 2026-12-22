using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class BackupViewModel : ViewModelBase
{
    private const int MaxLogLength = 250_000;
    private static readonly TimeSpan BackgroundLogFlushInterval = TimeSpan.FromMilliseconds(75);

    private readonly BackupService _backupService;
    private readonly HistoryService _historyService;
    private readonly DiagnosticLogService _diagnosticLogService;
    private readonly Action<string> _onLog;
    private readonly Func<bool> _canRunWinGetOperations;

    private readonly object _logLock = new();
    private readonly StringBuilder _logBuilder = new();
    private int _logFlushScheduled;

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
    private string _statusMessage = Loc.Get("Backup_InitialStatus");
    private string _sourceSummaryText = Loc.Get("Backup_InitialSource");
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
        _diagnosticLogService = new DiagnosticLogService(historyService.AppDataDirectory);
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

    public string WinGetTabHeader => Loc.Format("Backup_WinGetTabHeader", VisibleWinGetCount);
    public string ManualTabHeader => Loc.Format("Backup_ManualTabHeader", VisibleManualCount);
    public string FilterSummaryText => Loc.Format("Backup_FilterSummary", VisibleWinGetCount, VisibleManualCount);
    public string RestoreButtonText => Loc.Format("Backup_RestoreButton", SelectedWinGetCount);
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
            StatusMessage = Loc.Get("Backup_WaitMainOperation");
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ct = _operationCts.Token;

        IsScanning = true;
        StatusMessage = Loc.Get("Backup_ScanningPc");

        try
        {
            // Always capture versions during scan; IncludeVersions decides whether to export/pin them.
            var scanResult = await _backupService.ScanInstalledAppsAsync(
                includeVersions: true,
                onLog: AppendLog,
                cancellationToken: ct);

            ApplyBackupData(scanResult, sourceLabel: Loc.Get("Backup_SourceCurrentPc"));
            StatusMessage = Loc.Format("Backup_ScanCompleted", VisibleWinGetCount, VisibleManualCount);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Get("Backup_ScanCanceled");
        }
        catch (Exception ex)
        {
            AppendLog(Loc.Format("Backup_ScanFailedLog", ex.Message));
            StatusMessage = Loc.Format("Backup_ScanFailed", ex.Message);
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
        StatusMessage = Loc.Format("Backup_SavedStatus", fileName, packagesToSave.Count, manualToSave.Count);
        AppendLog(Loc.Format("Backup_SavedLog", filePath, packagesToSave.Count, manualToSave.Count, IncludeVersions ? Loc.Get("Backup_Yes") : Loc.Get("Backup_No")));
        return (packagesToSave.Count, manualToSave.Count);
    }

    public (int PackageCount, int ManualCount) LoadBackupFromFile(string filePath)
    {
        var parsed = BackupService.LoadBackupFile(filePath);
        IncludeVersions = parsed.WinGetPackages.Any(p => !string.IsNullOrWhiteSpace(p.Version));

        var fileName = Path.GetFileName(filePath);
        ApplyBackupData(parsed, sourceLabel: Loc.Format("Backup_SourceLoadedFile", fileName));
        StatusMessage = Loc.Format("Backup_LoadedStatus", fileName, VisibleWinGetCount, VisibleManualCount);
        AppendLog(Loc.Format("Backup_LoadedLog", filePath, parsed.WinGetPackages.Count, parsed.ManualApps.Count));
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
        StatusMessage = Loc.Format("Backup_ChecklistSaved", fileName, visibleManual.Count);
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
            StatusMessage = Loc.Get("Backup_WaitMainOperation");
            return;
        }

        var queue = GetCheckedVisiblePackages();
        if (queue.Count == 0)
        {
            StatusMessage = Loc.Get("Backup_NoAppsSelected");
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ct = _operationCts.Token;

        IsRestoring = true;
        foreach (var item in queue)
        {
            item.Status = Loc.Get("Status_Waiting");
            item.InstallPhaseText = Loc.Get("Status_Installing");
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
                    item.Status = Loc.Get("Status_Canceled");
                    item.RowVisualState = BackupRowVisualState.Idle;
                    continue;
                }

                item.Status = Loc.Get("Status_Installing");
                item.InstallPhaseText = Loc.Get("Status_Installing");
                item.RowVisualState = BackupRowVisualState.Installing;
                StatusMessage = Loc.Format("Backup_InstallingItem", i + 1, queue.Count, item.PackageIdentifier);

                using var logSession = _diagnosticLogService.StartOperationLog(
                    "restore",
                    item.PackageIdentifier,
                    item.PackageIdentifier,
                    "-",
                    IncludeVersions && !string.IsNullOrWhiteSpace(item.Version) ? item.Version : Loc.Get("Common_Latest"));

                BackupInstallOutcome outcome;
                try
                {
                    outcome = await _backupService.InstallPackageFromBackupAsync(
                        item,
                        useSavedVersion: IncludeVersions,
                        onLog: line =>
                        {
                            logSession.WriteLine(line);
                            AppendLog(line);
                            UpdateRowPhaseFromOutput(item, line);
                        },
                        cancellationToken: ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    logSession.WriteFooter(succeeded: false, exitCode: -1, errorSummary: Loc.Get("Status_Canceled"));
                    item.Status = Loc.Get("Status_Canceled");
                    item.RowVisualState = BackupRowVisualState.Idle;
                    continue;
                }
                catch (Exception ex)
                {
                    logSession.WriteLine($"[Exception] {ex}");
                    AppendLog(Loc.Format("Backup_InstallErrorLog", item.PackageIdentifier, ex.Message));
                    outcome = new BackupInstallOutcome(
                        ExitCode: -1,
                        StatusText: Loc.Get("Status_FailedBadge"),
                        Succeeded: false,
                        AlreadyInstalled: false,
                        RequiresReboot: false,
                        ErrorSummary: ex.Message);
                }

                logSession.WriteFooter(outcome.Succeeded || outcome.AlreadyInstalled, outcome.ExitCode, outcome.ErrorSummary);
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
                        ToVersion = IncludeVersions && !string.IsNullOrWhiteSpace(item.Version) ? item.Version : Loc.Get("Common_Latest"),
                        Success = true,
                        ExitCode = outcome.ExitCode,
                        RebootRequired = outcome.RequiresReboot,
                        LogFilePath = logSession.FilePath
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
                        ToVersion = IncludeVersions && !string.IsNullOrWhiteSpace(item.Version) ? item.Version : Loc.Get("Common_Latest"),
                        Success = false,
                        ExitCode = outcome.ExitCode,
                        RebootRequired = false,
                        ErrorSummary = outcome.ErrorSummary,
                        LogFilePath = logSession.FilePath
                    });
                }
            }

            if (cancelled)
            {
                StatusMessage = Loc.Format("Backup_RestoreCanceled", installedCount, alreadyPresentCount, failedCount);
            }
            else
            {
                var summaryParts = new List<string>
                {
                    Loc.Format("Backup_RestoreInstalledPart", installedCount)
                };

                if (alreadyPresentCount > 0)
                {
                    summaryParts.Add(Loc.Format("Backup_RestoreAlreadyPart", alreadyPresentCount));
                }

                if (rebootCount > 0)
                {
                    summaryParts.Add(Loc.Format("Backup_RestoreRebootPart", rebootCount));
                }

                if (failedCount > 0)
                {
                    summaryParts.Add(Loc.Format("Backup_RestoreFailedPart", failedCount));
                }

                StatusMessage = Loc.Format("Backup_RestoreCompleted", string.Join(", ", summaryParts));
            }
        }
        finally
        {
            FlushPendingLog();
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
                ? Loc.Get("Backup_CancelRestoring")
                : Loc.Get("Backup_CancelScanning");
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

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            string snapshot;
            lock (_logLock)
            {
                AppendToLogBuilderLocked(line);
                snapshot = _logBuilder.ToString();
            }

            LogText = snapshot;
            return;
        }

        lock (_logLock)
        {
            AppendToLogBuilderLocked(line);
        }

        ScheduleBackgroundLogFlush(dispatcher);
    }

    public void FlushPendingLog()
    {
        Interlocked.Exchange(ref _logFlushScheduled, 0);

        string snapshot;
        lock (_logLock)
        {
            snapshot = _logBuilder.ToString();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            LogText = snapshot;
        }
        else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, () => LogText = snapshot);
        }
    }

    private void AppendToLogBuilderLocked(string line)
    {
        _logBuilder.AppendLine(line);
        if (_logBuilder.Length > MaxLogLength)
        {
            _logBuilder.Remove(0, _logBuilder.Length - MaxLogLength);
        }
    }

    private void ScheduleBackgroundLogFlush(Dispatcher dispatcher)
    {
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (Interlocked.Exchange(ref _logFlushScheduled, 1) != 0)
        {
            return;
        }

        _ = Task.Delay(BackgroundLogFlushInterval).ContinueWith(
            _ =>
            {
                Interlocked.Exchange(ref _logFlushScheduled, 0);
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    return;
                }

                string snapshot;
                lock (_logLock)
                {
                    snapshot = _logBuilder.ToString();
                }

                try
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Background, () => LogText = snapshot);
                }
                catch
                {
                    // Ignore shutdown races.
                }
            },
            TaskScheduler.Default);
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

        SourceSummaryText = Loc.Format("Backup_SourceSummary", sourceLabel, WinGetPackages.Count, ManualApps.Count);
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
            StatusMessage = Loc.Get("Main_LogCopied");
        }
        else
        {
            StatusMessage = error ?? Loc.Get("Main_LogCopyFailed");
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
            StatusMessage = Loc.Get("Backup_NoManualToCopy");
            return;
        }

        var text = BackupService.BuildManualChecklistText(visibleManual, _lastDataTimestamp);
        if (ClipboardHelper.TrySetText(text, out var error))
        {
            StatusMessage = Loc.Format("Backup_ChecklistCopied", visibleManual.Count);
        }
        else
        {
            StatusMessage = error ?? Loc.Get("Backup_ClipboardFailed");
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
