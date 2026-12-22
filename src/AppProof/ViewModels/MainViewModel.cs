using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    private const int MaxLogLength = 160_000;
    private static readonly TimeSpan BackgroundLogFlushInterval = TimeSpan.FromMilliseconds(75);

    private readonly WinGetService _winGetService;
    private readonly SettingsService _settingsService;
    private readonly TaskSchedulerService _taskSchedulerService;
    private readonly CleanupService _cleanupService;
    private readonly HistoryService _historyService;
    private readonly AiAssistantService _aiAssistantService;
    private readonly BackupService _backupService;
    private readonly AppUpdateService _appUpdateService;
    private readonly DiagnosticLogService _diagnosticLogService;
    private readonly AppSettings _settings;
    private readonly StringBuilder _logBuilder = new();
    private readonly object _logLock = new();

    private CancellationTokenSource? _detailsCts;
    private CancellationTokenSource? _updateCts;
    private CancellationTokenSource? _statusHighlightCts;
    private int _cliDetectionStarted;
    private int _logFlushScheduled;

    private List<PackagePinInfo> _allPins = [];
    private IReadOnlyList<LocalAiCliTool> _availableLocalAiTools = [];
    private string _searchText = string.Empty;
    private bool _hideBetaVersions;
    private bool _showPinnedApps = true;
    private bool _isScanning;
    private bool _isUpdating;
    private bool _isPinOperationRunning;
    private bool _isLoadingDetails;
    private bool _isLogExpanded;
    private bool _isStatusHighlighted;
    private double _progressValue;
    private double _progressMaximum = 1;
    private bool _isProgressIndeterminate;
    private string _statusMessage = Loc.Get("Main_InitialStatus");
    private string _logText = string.Empty;
    private PackageUpdateItem? _selectedPackage;
    private PackageDetails? _selectedDetails;
    private string _detailsErrorMessage = string.Empty;

    public MainViewModel(
        WinGetService winGetService,
        SettingsService settingsService,
        TaskSchedulerService taskSchedulerService,
        CleanupService cleanupService,
        HistoryService? historyService = null,
        AiAssistantService? aiAssistantService = null,
        BackupService? backupService = null,
        AppUpdateService? appUpdateService = null,
        DiagnosticLogService? diagnosticLogService = null)
    {
        _winGetService = winGetService;
        _settingsService = settingsService;
        _taskSchedulerService = taskSchedulerService;
        _cleanupService = cleanupService;
        _historyService = historyService ?? new HistoryService(settingsService.AppDataDirectory);
        _aiAssistantService = aiAssistantService ?? new AiAssistantService();
        _backupService = backupService ?? new BackupService();
        _appUpdateService = appUpdateService ?? new AppUpdateService();
        _diagnosticLogService = diagnosticLogService ?? new DiagnosticLogService(settingsService.AppDataDirectory);

        _settings = _settingsService.LoadSettings();
        _hideBetaVersions = _settings.HideBetaVersions;

        Updates = new ObservableCollection<PackageUpdateItem>();
        FilteredUpdates = CollectionViewSource.GetDefaultView(Updates);
        FilteredUpdates.Filter = FilterPackage;

        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning && !IsUpdating);
        ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll, () => !IsScanning && !IsUpdating && Updates.Count > 0);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => !string.IsNullOrEmpty(SearchText));
        UpdateSelectedCommand = new AsyncRelayCommand(UpdateSelectedAsync, () => !IsScanning && !IsUpdating && SelectedCount > 0);
        UpdateSinglePackageCommand = new AsyncRelayCommand(
            p => UpdateSinglePackageAsync(p as PackageUpdateItem),
            p => CanStartSingleUpdate && p is PackageUpdateItem { IsUpdateBlockedByPin: false, IsUpdated: false, IsBusy: false });
        CancelUpdateCommand = new RelayCommand(CancelUpdate, () => IsUpdating);
        ToggleStandardPinCommand = new AsyncRelayCommand(p => ToggleStandardPinAsync(p as PackageUpdateItem), p => !IsUpdating && !IsPinOperationRunning && p is PackageUpdateItem { IsUpdated: false });
        PinStandardCommand = new AsyncRelayCommand(p => PinStandardAsync(p as PackageUpdateItem), p => !IsUpdating && !IsPinOperationRunning && p is PackageUpdateItem { IsUpdated: false });
        PinBlockingCommand = new AsyncRelayCommand(p => PinBlockingAsync(p as PackageUpdateItem), p => !IsUpdating && !IsPinOperationRunning && p is PackageUpdateItem { IsUpdated: false });
        PinMajorVersionCommand = new AsyncRelayCommand(p => PinMajorVersionAsync(p as PackageUpdateItem), p => !IsUpdating && !IsPinOperationRunning && p is PackageUpdateItem { IsUpdated: false, CanPinMajorVersion: true });
        RemovePinCommand = new AsyncRelayCommand(p => RemovePinAsync(p as PackageUpdateItem), p => !IsUpdating && !IsPinOperationRunning && p is PackageUpdateItem { IsUpdated: false, IsPinned: true });
        OpenChangelogCommand = new RelayCommand(() => OpenUrl(SelectedDetails?.ReleaseNotesUrl), () => SelectedDetails?.HasReleaseNotesUrl == true);
        OpenWebsiteCommand = new RelayCommand(() => OpenUrl(SelectedDetails?.Homepage), () => SelectedDetails?.HasHomepage == true);
        ClearLogCommand = new RelayCommand(ClearLog);
        CopyLogCommand = new RelayCommand(CopyLog, () => !string.IsNullOrEmpty(LogText));
        InspectFailureCommand = new RelayCommand(p => InspectFailure(p as PackageUpdateItem), p => p is PackageUpdateItem { RowVisualState: PackageRowVisualState.Failed });
        OpenSelectedFailureLogCommand = new RelayCommand(OpenSelectedFailureLog, () => HasSelectedFailure);
        CopySelectedFailureCommand = new RelayCommand(CopySelectedFailure, () => HasSelectedFailure);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, () => !IsUpdating && !IsPinOperationRunning && IsNotAdministrator);
        InitializeAppUpdateCommands();
        LocalizationService.Instance.LanguageChanged += OnLocalizationLanguageChanged;
    }

    public ObservableCollection<PackageUpdateItem> Updates { get; }
    public ICollectionView FilteredUpdates { get; }

    public IReadOnlyList<PackagePinInfo> AllPins => _allPins;
    public IReadOnlyList<LocalAiCliTool> AvailableLocalAiTools => _availableLocalAiTools;
    public AppSettings Settings => _settings;
    public WinGetService WinGetService => _winGetService;
    public SettingsService SettingsService => _settingsService;
    public TaskSchedulerService TaskSchedulerService => _taskSchedulerService;
    public CleanupService CleanupService => _cleanupService;
    public HistoryService HistoryService => _historyService;
    public AiAssistantService AiAssistantService => _aiAssistantService;
    public BackupService BackupService => _backupService;
    public DiagnosticLogService DiagnosticLogService => _diagnosticLogService;

    public bool IsAdministrator => ElevationService.IsRunningAsAdministrator();
    public bool IsNotAdministrator => !IsAdministrator;
    public bool AutoScanOnStartup => _settings.AutoScanOnStartup;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ClearSearchCommand.RaiseCanExecuteChanged();
                RefreshFilterAndCounters();
            }
        }
    }

    public bool HideBetaVersions
    {
        get => _hideBetaVersions;
        set
        {
            if (SetProperty(ref _hideBetaVersions, value))
            {
                _settings.HideBetaVersions = value;
                _settingsService.SaveSettings(_settings);
                RefreshFilterAndCounters();
            }
        }
    }

    public bool ShowPinnedApps
    {
        get => _showPinnedApps;
        set
        {
            if (SetProperty(ref _showPinnedApps, value))
            {
                RefreshFilterAndCounters();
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
                OnPropertyChanged(nameof(IsProgressVisible));
                OnPropertyChanged(nameof(CanStartSingleUpdate));
                OnPropertyChanged(nameof(IsSingleSelectionMode));
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsUpdating
    {
        get => _isUpdating;
        private set
        {
            if (SetProperty(ref _isUpdating, value))
            {
                OnPropertyChanged(nameof(IsProgressVisible));
                OnPropertyChanged(nameof(CanStartSingleUpdate));
                OnPropertyChanged(nameof(IsSingleSelectionMode));
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsProgressVisible => IsScanning || IsUpdating;

    public bool IsPinOperationRunning
    {
        get => _isPinOperationRunning;
        private set
        {
            if (SetProperty(ref _isPinOperationRunning, value))
            {
                OnPropertyChanged(nameof(CanStartSingleUpdate));
                OnPropertyChanged(nameof(IsSingleSelectionMode));
                RaiseAllCommandStates();
            }
        }
    }

    public bool CanStartSingleUpdate => !IsScanning && !IsUpdating && !IsPinOperationRunning;

    public bool IsSingleSelectionMode => SelectedCount == 1 && CanStartSingleUpdate;

    public bool IsLoadingDetails
    {
        get => _isLoadingDetails;
        private set
        {
            if (SetProperty(ref _isLoadingDetails, value))
            {
                OnPropertyChanged(nameof(ReleaseNotesDisplayText));
                OnPropertyChanged(nameof(ReleaseDateDisplayText));
            }
        }
    }

    public bool IsLogExpanded
    {
        get => _isLogExpanded;
        set => SetProperty(ref _isLogExpanded, value);
    }

    public bool IsStatusHighlighted
    {
        get => _isStatusHighlighted;
        private set => SetProperty(ref _isStatusHighlighted, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public double ProgressMaximum
    {
        get => _progressMaximum;
        private set => SetProperty(ref _progressMaximum, value);
    }

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => SetProperty(ref _isProgressIndeterminate, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string LogText
    {
        get => _logText;
        private set
        {
            if (SetProperty(ref _logText, value))
            {
                CopyLogCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PackageUpdateItem? SelectedPackage
    {
        get => _selectedPackage;
        set
        {
            if (SetProperty(ref _selectedPackage, value))
            {
                OnPropertyChanged(nameof(HasSelectedPackage));
                OnPropertyChanged(nameof(SelectedVersionTransition));
                NotifySelectedFailureChanged();
                _ = LoadDetailsForSelectedPackageAsync(value);
            }
        }
    }

    public bool HasSelectedPackage => SelectedPackage is not null;

    public bool HasSelectedFailure => SelectedPackage?.RowVisualState == PackageRowVisualState.Failed;

    public string SelectedFailureDetailText => SelectedPackage?.FailureDetailText ?? string.Empty;

    public bool SelectedHasFailureLogFile => SelectedPackage?.HasLogFile == true;

    public string SelectedVersionTransition => SelectedPackage is null
        ? string.Empty
        : $"{SelectedPackage.CurrentVersion}  ->  {SelectedPackage.AvailableVersion}";

    public PackageDetails? SelectedDetails
    {
        get => _selectedDetails;
        private set
        {
            if (SetProperty(ref _selectedDetails, value))
            {
                OnPropertyChanged(nameof(ReleaseDateDisplayText));
                OnPropertyChanged(nameof(ReleaseNotesDisplayText));
                OpenChangelogCommand.RaiseCanExecuteChanged();
                OpenWebsiteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string DetailsErrorMessage
    {
        get => _detailsErrorMessage;
        private set
        {
            if (SetProperty(ref _detailsErrorMessage, value))
            {
                OnPropertyChanged(nameof(ReleaseNotesDisplayText));
            }
        }
    }

    public string ReleaseDateDisplayText
    {
        get
        {
            if (SelectedPackage is null)
            {
                return "-";
            }

            if (IsLoadingDetails)
            {
                return Loc.Get("Common_Loading");
            }

            return string.IsNullOrWhiteSpace(SelectedDetails?.ReleaseDate)
                ? Loc.Get("Common_Unknown")
                : SelectedDetails.ReleaseDate;
        }
    }

    public string ReleaseNotesDisplayText
    {
        get
        {
            if (SelectedPackage is null)
            {
                return Loc.Get("Main_ReleaseNotesSelectPrompt");
            }

            if (IsLoadingDetails)
            {
                return Loc.Get("Main_ReleaseNotesLoading");
            }

            if (!string.IsNullOrWhiteSpace(DetailsErrorMessage))
            {
                return DetailsErrorMessage;
            }

            return SelectedDetails?.HasReleaseNotes == true
                ? SelectedDetails.ReleaseNotes!
                : Loc.Get("Main_ReleaseNotesUnavailable");
        }
    }

    public int SelectedCount => FilteredUpdates.Cast<PackageUpdateItem>().Count(i => i.IsSelected && !i.IsUpdateBlockedByPin);

    public string UpdateButtonText => Loc.Format("Main_UpdateSelectedButton", SelectedCount);

    public string FilterSummaryText
    {
        get
        {
            var visibleCount = FilteredUpdates.Cast<PackageUpdateItem>().Count();
            var hiddenBetaCount = HideBetaVersions
                ? Updates.Count(i => BetaVersionFilter.IsPreRelease(i.Id, i.AvailableVersion))
                : 0;

            var parts = new List<string>
            {
                visibleCount == 1
                    ? Loc.Format("Main_FilterOneApp", visibleCount)
                    : Loc.Format("Main_FilterManyApps", visibleCount)
            };

            if (hiddenBetaCount > 0)
            {
                parts.Add(hiddenBetaCount == 1
                    ? Loc.Format("Main_FilterOneBeta", hiddenBetaCount)
                    : Loc.Format("Main_FilterManyBetas", hiddenBetaCount));
            }

            if (_allPins.Count > 0)
            {
                parts.Add(_allPins.Count == 1
                    ? Loc.Format("Main_FilterOnePin", _allPins.Count)
                    : Loc.Format("Main_FilterManyPins", _allPins.Count));
            }

            return string.Join("  |  ", parts);
        }
    }

    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand ToggleSelectAllCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public AsyncRelayCommand UpdateSelectedCommand { get; }
    public AsyncRelayCommand UpdateSinglePackageCommand { get; }
    public RelayCommand CancelUpdateCommand { get; }
    public AsyncRelayCommand ToggleStandardPinCommand { get; }
    public AsyncRelayCommand PinStandardCommand { get; }
    public AsyncRelayCommand PinBlockingCommand { get; }
    public AsyncRelayCommand PinMajorVersionCommand { get; }
    public AsyncRelayCommand RemovePinCommand { get; }
    public RelayCommand OpenChangelogCommand { get; }
    public RelayCommand OpenWebsiteCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand CopyLogCommand { get; }
    public RelayCommand InspectFailureCommand { get; }
    public RelayCommand OpenSelectedFailureLogCommand { get; }
    public RelayCommand CopySelectedFailureCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }

    public async Task InitializeAsync(bool openedFromToast, bool skipAutoScanForHistory = false)
    {
        _ = DetectLocalAiToolsOnceAsync();
        _ = CheckForAppUpdatesSilentlyAsync();

        if (openedFromToast || skipAutoScanForHistory)
        {
            var snapshot = _settingsService.LoadLastScan();
            if (snapshot is not null && snapshot.Items.Count > 0)
            {
                LoadSnapshot(snapshot);
                return;
            }

            if (skipAutoScanForHistory)
            {
                StatusMessage = IsAdministrator
                    ? Loc.Get("Main_AdminRestartStatus")
                    : Loc.Get("Main_InitialStatus");
                return;
            }
        }

        if (_settings.AutoScanOnStartup)
        {
            await ScanAsync();
        }
    }

    private async Task DetectLocalAiToolsOnceAsync()
    {
        if (Interlocked.Exchange(ref _cliDetectionStarted, 1) != 0)
        {
            return;
        }

        try
        {
            var detected = await _aiAssistantService.DetectInstalledCliToolsAsync().ConfigureAwait(false);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                _availableLocalAiTools = detected;
                OnPropertyChanged(nameof(AvailableLocalAiTools));
            }
            else
            {
                await dispatcher.InvokeAsync(() =>
                {
                    _availableLocalAiTools = detected;
                    OnPropertyChanged(nameof(AvailableLocalAiTools));
                });
            }
        }
        catch
        {
            // Local CLI detection is optional and must never disturb startup.
        }
    }

    public void AskWebAi(string providerName, string url)
    {
        if (SelectedPackage is null)
        {
            return;
        }

        var prompt = AiAssistantService.BuildWebPrompt(SelectedPackage, SelectedDetails);
        var opened = AiAssistantService.TryOpenWebAssistant(providerName, url, prompt, out var message);
        StatusMessage = message;
        TriggerStatusHighlight();

        if (opened && Application.Current is not null)
        {
            NotificationService.ShowAiPromptCopiedToast(providerName);
        }
    }

    public void CopyAiPrompt()
    {
        if (SelectedPackage is null)
        {
            return;
        }

        var prompt = AiAssistantService.BuildWebPrompt(SelectedPackage, SelectedDetails);
        if (ClipboardHelper.TrySetText(prompt, out var error))
        {
            StatusMessage = Loc.Get("Ai_PromptCopied");
            TriggerStatusHighlight();
        }
        else
        {
            StatusMessage = error ?? Loc.Get("Ai_PromptCopyFailed");
        }
    }

    public void AskLocalAiCli(LocalAiCliTool tool)
    {
        if (SelectedPackage is null)
        {
            return;
        }

        var prompt = AiAssistantService.BuildTerminalPrompt(SelectedPackage, SelectedDetails);
        _aiAssistantService.TryLaunchLocalCli(tool.Kind, prompt, out var message);
        StatusMessage = message;
        TriggerStatusHighlight();
        AppendLog($"[{Loc.Get("Main_AskAi")}] {message}");
    }

    public void LoadSnapshot(ScanSnapshot snapshot)
    {
        ReplaceItems(
            snapshot.Items.Select(s =>
            {
                var item = new PackageUpdateItem
                {
                    Name = s.Name,
                    Id = s.Id,
                    CurrentVersion = s.CurrentVersion,
                    AvailableVersion = s.AvailableVersion,
                    Source = s.Source,
                    PinType = s.PinType,
                    PinnedVersion = s.PinnedVersion,
                    IsPinned = s.IsPinned
                };
                item.Status = item.IsUpdateBlockedByPin
                    ? Loc.Format("Status_PinnedFormat", item.PinSummary)
                    : Loc.Get("Status_Available");
                return item;
            }).ToList(),
            snapshot.Pins);

        var timeText = snapshot.ScannedAt.ToLocalTime().ToString("HH:mm", Loc.CurrentCulture);
        StatusMessage = Loc.Format("Main_SnapshotLoaded", timeText);
    }

    public async Task ScanAsync()
    {
        IsScanning = true;
        IsStatusHighlighted = false;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMaximum = 1;
        StatusMessage = Loc.Get("Main_ScanningStatus");
        AppendLog(Loc.Format("Main_ScanLogStart", DateTime.Now.ToString("HH:mm:ss", Loc.CurrentCulture)));

        try
        {
            var result = await _winGetService.ScanAsync(AppendLog);

            ReplaceItems(result.Updates, result.Pins);
            SaveCurrentSnapshot(result.Updates, result.Pins);

            var actionableCount = Updates.Count(i => !i.IsUpdateBlockedByPin && (!HideBetaVersions || !BetaVersionFilter.IsPreRelease(i.Id, i.AvailableVersion)));
            StatusMessage = actionableCount switch
            {
                0 => Loc.Get("Main_ScanUpToDate"),
                1 => Loc.Get("Main_ScanOneUpdate"),
                _ => Loc.Format("Main_ScanManyUpdates", actionableCount)
            };
        }
        catch (Exception ex)
        {
            AppendLog(Loc.Format("Main_ScanLogError", ex.Message));
            StatusMessage = Loc.Format("Main_ScanFailed", ex.Message);
        }
        finally
        {
            FlushPendingLog();
            IsProgressIndeterminate = false;
            IsScanning = false;
        }
    }

    public void ApplyUpdatedPins(IReadOnlyList<PackagePinInfo> updatedPins)
    {
        _allPins = updatedPins.ToList();
        WinGetService.ApplyPinsToUpdates(Updates, _allPins);
        RefreshFilterAndCounters();
        SaveCurrentSnapshot(Updates, _allPins);
    }

    private void ReplaceItems(List<PackageUpdateItem> newItems, List<PackagePinInfo> newPins)
    {
        foreach (var existing in Updates)
        {
            existing.PropertyChanged -= OnUpdateItemPropertyChanged;
        }

        Updates.Clear();
        _allPins = newPins;

        foreach (var item in newItems)
        {
            item.PropertyChanged += OnUpdateItemPropertyChanged;
            Updates.Add(item);
        }

        RefreshFilterAndCounters();
    }

    private void SaveCurrentSnapshot(IReadOnlyList<PackageUpdateItem> updates, IReadOnlyList<PackagePinInfo> pins)
    {
        try
        {
            var snapshot = new ScanSnapshot
            {
                ScannedAt = DateTimeOffset.Now,
                Items = updates.Select(u => new ScanSnapshotItem
                {
                    Name = u.Name,
                    Id = u.Id,
                    CurrentVersion = u.CurrentVersion,
                    AvailableVersion = u.AvailableVersion,
                    Source = u.Source,
                    IsPinned = u.IsPinned,
                    PinType = u.PinType,
                    PinnedVersion = u.PinnedVersion
                }).ToList(),
                Pins = pins.ToList()
            };

            _settingsService.SaveLastScan(snapshot);
        }
        catch
        {
            // Snapshot saving is best-effort.
        }
    }

    private bool FilterPackage(object obj)
    {
        if (obj is not PackageUpdateItem item)
        {
            return false;
        }

        if (!ShowPinnedApps && item.IsPinned)
        {
            return false;
        }

        if (HideBetaVersions && BetaVersionFilter.IsPreRelease(item.Id, item.AvailableVersion))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var term = SearchText.Trim();
            if (!item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !item.Id.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void ToggleSelectAll()
    {
        var selectable = FilteredUpdates
            .Cast<PackageUpdateItem>()
            .Where(i => !i.IsUpdateBlockedByPin && !i.IsBusy && !i.IsUpdated)
            .ToList();

        if (selectable.Count == 0)
        {
            return;
        }

        var allSelected = selectable.All(i => i.IsSelected);
        foreach (var item in selectable)
        {
            item.IsSelected = !allSelected;
        }

        NotifySelectionChanged();
    }

    private async Task ToggleStandardPinAsync(PackageUpdateItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsPinned)
        {
            await RemovePinAsync(item);
        }
        else
        {
            await PinStandardAsync(item);
        }
    }

    private async Task PinStandardAsync(PackageUpdateItem? item)
    {
        if (item is null)
        {
            return;
        }

        await ExecutePinActionAsync(
            item,
            () => _winGetService.AddPinAsync(item.Id, blocking: false, versionMask: null, AppendLog),
            PinType.Pinning,
            pinnedVersion: string.Empty,
            Loc.Format("Pin_ActionStandard", item.Name));
    }

    private async Task PinBlockingAsync(PackageUpdateItem? item)
    {
        if (item is null)
        {
            return;
        }

        await ExecutePinActionAsync(
            item,
            () => _winGetService.AddPinAsync(item.Id, blocking: true, versionMask: null, AppendLog),
            PinType.Blocking,
            pinnedVersion: string.Empty,
            Loc.Format("Pin_ActionBlocking", item.Name));
    }

    private async Task PinMajorVersionAsync(PackageUpdateItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.MajorVersionMask))
        {
            return;
        }

        var mask = item.MajorVersionMask;
        await ExecutePinActionAsync(
            item,
            () => _winGetService.AddPinAsync(item.Id, blocking: false, versionMask: mask, AppendLog),
            PinType.Gating,
            pinnedVersion: mask,
            Loc.Format("Pin_ActionMajor", item.Name, mask));
    }

    private async Task RemovePinAsync(PackageUpdateItem? item)
    {
        if (item is null)
        {
            return;
        }

        await ExecutePinActionAsync(
            item,
            () => _winGetService.RemovePinAsync(item.Id, AppendLog),
            PinType.None,
            pinnedVersion: string.Empty,
            Loc.Format("Pin_ActionRemove", item.Name));
    }

    private async Task ExecutePinActionAsync(
        PackageUpdateItem item,
        Func<Task<bool>> action,
        PinType targetPinType,
        string pinnedVersion,
        string busyMessage)
    {
        IsPinOperationRunning = true;
        item.IsBusy = true;
        StatusMessage = busyMessage;

        try
        {
            var succeeded = await action();
            if (succeeded)
            {
                var updatedPins = _allPins
                    .Where(p => !string.Equals(p.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (targetPinType != PinType.None)
                {
                    updatedPins.Add(new PackagePinInfo
                    {
                        Name = item.Name,
                        Id = item.Id,
                        Version = item.CurrentVersion,
                        Source = item.Source,
                        PinType = targetPinType,
                        PinnedVersion = pinnedVersion
                    });
                }

                ApplyUpdatedPins(updatedPins);
                StatusMessage = Loc.Format("Pin_ActionUpdated", item.Name);
            }
            else
            {
                StatusMessage = Loc.Format("Pin_ActionFailed", item.Name);
            }
        }
        catch (Exception ex)
        {
            AppendLog(Loc.Format("Pin_ActionLogError", item.Id, ex.Message));
            StatusMessage = Loc.Format("Pin_ActionError", ex.Message);
        }
        finally
        {
            item.IsBusy = false;
            IsPinOperationRunning = false;
        }
    }

    private async Task LoadDetailsForSelectedPackageAsync(PackageUpdateItem? item)
    {
        _detailsCts?.Cancel();
        _detailsCts?.Dispose();
        _detailsCts = null;

        SelectedDetails = null;
        DetailsErrorMessage = string.Empty;

        if (item is null)
        {
            IsLoadingDetails = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _detailsCts = cts;
        IsLoadingDetails = true;

        try
        {
            var details = await _winGetService.GetPackageDetailsAsync(item.Id, item.AvailableVersion, AppendLog, cts.Token);
            if (!cts.IsCancellationRequested && ReferenceEquals(SelectedPackage, item))
            {
                SelectedDetails = details;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when user quickly clicks another row.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(SelectedPackage, item))
            {
                DetailsErrorMessage = Loc.Format("Main_DetailsFetchFailed", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_detailsCts, cts))
            {
                IsLoadingDetails = false;
            }
        }
    }

    private async Task UpdateSelectedAsync()
    {
        var queue = FilteredUpdates
            .Cast<PackageUpdateItem>()
            .Where(i => i.IsSelected && !i.IsUpdateBlockedByPin && !i.IsUpdated)
            .ToList();

        await RunUpdateQueueAsync(queue);
    }

    private async Task UpdateSinglePackageAsync(PackageUpdateItem? item)
    {
        if (item is null || !CanStartSingleUpdate || item.IsUpdateBlockedByPin || item.IsUpdated || item.IsBusy)
        {
            return;
        }

        await RunUpdateQueueAsync([item]);
    }

    private async Task RunUpdateQueueAsync(List<PackageUpdateItem> queue)
    {
        if (queue.Count == 0)
        {
            return;
        }

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        IsUpdating = true;
        IsStatusHighlighted = false;
        IsProgressIndeterminate = queue.Count == 1;
        ProgressMaximum = queue.Count;
        ProgressValue = 0;

        foreach (var item in queue)
        {
            item.Status = Loc.Get("Status_Waiting");
            item.ErrorSummary = null;
            item.LastLogFilePath = null;
            item.LastExitCode = null;
            item.RowVisualState = PackageRowVisualState.Queued;
        }

        var updatedCount = 0;
        var failedCount = 0;
        var rebootNeeded = false;

        AppendLog(Loc.Format("Main_UpdateQueueLogStart", queue.Count, DateTime.Now.ToString("HH:mm:ss", Loc.CurrentCulture)));

        try
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var item = queue[i];
                if (ct.IsCancellationRequested)
                {
                    item.Status = Loc.Get("Status_Canceled");
                    item.RowVisualState = PackageRowVisualState.Idle;
                    continue;
                }

                var previousVersion = item.CurrentVersion;
                var targetVersion = item.AvailableVersion;

                item.IsBusy = true;
                item.UpdatePhaseText = Loc.Get("Status_Updating");
                item.Status = Loc.Get("Status_Updating");
                item.RowVisualState = PackageRowVisualState.Updating;
                StatusMessage = queue.Count == 1
                    ? Loc.Format("Main_UpdatingSingle", item.Name)
                    : Loc.Format("Main_UpdatingBatch", i + 1, queue.Count, item.Name);
                if (queue.Count > 1)
                {
                    ProgressValue = i + 0.15;
                }

                using var logSession = _diagnosticLogService.StartOperationLog(
                    "update",
                    item.Id,
                    item.Name,
                    previousVersion,
                    targetVersion);
                item.LastLogFilePath = logSession.FilePath;

                try
                {
                    var itemIndex = i;
                    string? lastReportedPhase = null;
                    double lastReportedProgress = itemIndex + 0.15;

                    var outcome = await _winGetService.UpgradePackageAsync(
                        item.Id,
                        line =>
                        {
                            logSession.WriteLine(line);
                            AppendLog(line);
                            UpdateRowPhaseFromOutput(item, line, ref lastReportedPhase);
                            if (queue.Count > 1)
                            {
                                UpdateMultiAppPhaseProgress(itemIndex, line, ref lastReportedProgress);
                            }
                        },
                        ct);
                    item.Status = outcome.StatusText;
                    item.LastExitCode = outcome.ExitCode;
                    logSession.WriteFooter(outcome.Succeeded, outcome.ExitCode, outcome.ErrorSummary);

                    RecordUpdateHistory(
                        item.Name,
                        item.Id,
                        previousVersion,
                        targetVersion,
                        outcome.Succeeded,
                        outcome.ExitCode,
                        outcome.RequiresReboot,
                        outcome.ErrorSummary,
                        logSession.FilePath);

                    if (outcome.Succeeded)
                    {
                        updatedCount++;
                        item.CurrentVersion = item.AvailableVersion;
                        item.IsUpdated = true;
                        item.IsSelected = false;
                        item.RowVisualState = outcome.RequiresReboot
                            ? PackageRowVisualState.RebootRequired
                            : PackageRowVisualState.Succeeded;
                        if (ReferenceEquals(SelectedPackage, item))
                        {
                            OnPropertyChanged(nameof(SelectedVersionTransition));
                            NotifySelectedFailureChanged();
                        }

                        if (outcome.RequiresReboot)
                        {
                            rebootNeeded = true;
                        }
                    }
                    else
                    {
                        failedCount++;
                        item.ErrorSummary = outcome.ErrorSummary;
                        item.RowVisualState = PackageRowVisualState.Failed;
                        if (!string.IsNullOrWhiteSpace(logSession.FilePath))
                        {
                            AppendLog(Loc.Format("Main_FailureLogSaved", item.Name, logSession.FilePath));
                        }

                        if (ReferenceEquals(SelectedPackage, item))
                        {
                            NotifySelectedFailureChanged();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    logSession.WriteFooter(succeeded: false, exitCode: -1, errorSummary: Loc.Get("Status_Canceled"));
                    item.Status = Loc.Get("Status_Canceled");
                    item.RowVisualState = PackageRowVisualState.Idle;
                }
                catch (Exception ex)
                {
                    failedCount++;
                    item.Status = Loc.Format("Status_FailedParen", ex.Message);
                    item.ErrorSummary = ex.Message;
                    item.LastExitCode = -1;
                    item.RowVisualState = PackageRowVisualState.Failed;
                    logSession.WriteLine($"[Exception] {ex}");
                    logSession.WriteFooter(succeeded: false, exitCode: -1, errorSummary: ex.Message);
                    AppendLog(Loc.Format("Main_UpdateLogError", item.Id, ex.Message));
                    RecordUpdateHistory(
                        item.Name,
                        item.Id,
                        previousVersion,
                        targetVersion,
                        success: false,
                        exitCode: -1,
                        rebootRequired: false,
                        errorSummary: ex.Message,
                        logFilePath: logSession.FilePath);
                    if (ReferenceEquals(SelectedPackage, item))
                    {
                        NotifySelectedFailureChanged();
                    }
                }
                finally
                {
                    item.IsBusy = false;
                    ProgressValue = i + 1;
                    FlushPendingLog();
                }
            }

            if (ct.IsCancellationRequested)
            {
                StatusMessage = Loc.Format("Main_UpdateCanceledSummary", updatedCount, failedCount);
            }
            else if (rebootNeeded)
            {
                StatusMessage = Loc.Format("Main_UpdateDoneRebootSummary", updatedCount, failedCount);
            }
            else
            {
                StatusMessage = Loc.Format("Main_UpdateDoneSummary", updatedCount, failedCount);
            }

            TriggerStatusHighlight();
        }
        finally
        {
            FlushPendingLog();
            IsProgressIndeterminate = false;
            IsUpdating = false;
            ProgressValue = 0;
            NotifySelectionChanged();
        }
    }

    private void RecordUpdateHistory(
        string appName,
        string packageId,
        string fromVersion,
        string toVersion,
        bool success,
        int exitCode,
        bool rebootRequired,
        string? errorSummary,
        string? logFilePath = null)
    {
        try
        {
            _historyService.AppendEntry(new HistoryEntry
            {
                Timestamp = DateTimeOffset.Now,
                Action = HistoryEntry.ActionUpdate,
                AppName = appName,
                PackageId = packageId,
                FromVersion = fromVersion,
                ToVersion = toVersion,
                Success = success,
                ExitCode = exitCode,
                RebootRequired = rebootRequired,
                ErrorSummary = success ? null : errorSummary,
                LogFilePath = logFilePath
            });
        }
        catch (Exception ex)
        {
            AppendLog(Loc.Format("Main_HistoryLogWarning", ex.Message));
        }
    }

    internal enum UpdatePhaseKind
    {
        Downloading,
        Verifying,
        Installing
    }

    internal static UpdatePhaseKind? DetectUpdatePhaseKind(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        if (line.Contains("verified", StringComparison.OrdinalIgnoreCase)
            || line.Contains("geverifieerd", StringComparison.OrdinalIgnoreCase))
        {
            return UpdatePhaseKind.Verifying;
        }

        if (line.Contains("Starting package install", StringComparison.OrdinalIgnoreCase)
            || line.Contains("pakketinstallatie", StringComparison.OrdinalIgnoreCase)
            || line.Contains("installatie starten", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Installeren", StringComparison.OrdinalIgnoreCase))
        {
            return UpdatePhaseKind.Installing;
        }

        if (line.Contains("Downloading", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Downloaden", StringComparison.OrdinalIgnoreCase))
        {
            return UpdatePhaseKind.Downloading;
        }

        return null;
    }

    internal static string? DetectUpdatePhaseLabel(string line)
    {
        return DetectUpdatePhaseKind(line) switch
        {
            UpdatePhaseKind.Downloading => Loc.Get("Status_Downloading"),
            UpdatePhaseKind.Verifying => Loc.Get("Status_Verifying"),
            UpdatePhaseKind.Installing => Loc.Get("Status_Installing"),
            _ => null
        };
    }

    private static void UpdateRowPhaseFromOutput(PackageUpdateItem item, string line, ref string? lastReportedPhase)
    {
        var phase = DetectUpdatePhaseLabel(line);
        if (phase is null || string.Equals(phase, lastReportedPhase, StringComparison.Ordinal))
        {
            return;
        }

        lastReportedPhase = phase;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (item.RowVisualState == PackageRowVisualState.Updating)
                {
                    item.UpdatePhaseText = phase;
                }
            });
        }
        else if (item.RowVisualState == PackageRowVisualState.Updating)
        {
            item.UpdatePhaseText = phase;
        }
    }

    private void UpdateMultiAppPhaseProgress(int itemIndex, string line, ref double lastReportedProgress)
    {
        double? nextProgress = DetectUpdatePhaseKind(line) switch
        {
            UpdatePhaseKind.Downloading => itemIndex + 0.30,
            UpdatePhaseKind.Verifying => itemIndex + 0.50,
            UpdatePhaseKind.Installing => itemIndex + 0.70,
            _ => null
        };
        if (nextProgress is double target && target > lastReportedProgress)
        {
            lastReportedProgress = target;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (IsUpdating && target > ProgressValue)
                    {
                        ProgressValue = target;
                    }
                });
            }
            else if (IsUpdating && target > ProgressValue)
            {
                ProgressValue = target;
            }
        }
    }

    private void TriggerStatusHighlight()
    {
        _statusHighlightCts?.Cancel();
        _statusHighlightCts?.Dispose();
        var cts = new CancellationTokenSource();
        _statusHighlightCts = cts;

        IsStatusHighlighted = true;
        _ = ClearStatusHighlightAfterDelayAsync(cts);
    }

    private async Task ClearStatusHighlightAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cts.Token).ConfigureAwait(false);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                if (ReferenceEquals(_statusHighlightCts, cts))
                {
                    IsStatusHighlighted = false;
                }
            }
            else
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_statusHighlightCts, cts))
                    {
                        IsStatusHighlighted = false;
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer status highlight.
        }
    }

    private void CancelUpdate()
    {
        if (_updateCts is not null && !_updateCts.IsCancellationRequested)
        {
            _updateCts.Cancel();
            StatusMessage = Loc.Get("Main_CancelRequestedStatus");
            AppendLog(Loc.Get("Main_CancelRequestedLog"));
        }
    }

    private void OnLocalizationLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var item in Updates)
        {
            item.NotifyLanguageChanged();
        }

        if (!IsScanning && !IsUpdating)
        {
            if (StatusMessage is "Gereed. Klik op Scannen om beschikbare updates op te halen."
                or "Ready. Click Scan to check for available updates.")
            {
                StatusMessage = Loc.Get("Main_InitialStatus");
            }
            else if (StatusMessage is "Herstart als Administrator voltooid. Klik op Scannen om updates op te halen."
                or "Restarted as Administrator. Click Scan to check for updates.")
            {
                StatusMessage = Loc.Get("Main_AdminRestartStatus");
            }
        }

        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(FilterSummaryText));
        OnPropertyChanged(nameof(ReleaseDateDisplayText));
        OnPropertyChanged(nameof(ReleaseNotesDisplayText));
        OnPropertyChanged(nameof(AppUpdateBannerTitle));
        OnPropertyChanged(nameof(AppUpdateBannerDetail));
        OnPropertyChanged(nameof(AppUpdatePrimaryButtonText));
        OnPropertyChanged(nameof(AvailableLocalAiTools));
        OnPropertyChanged(nameof(SelectedFailureDetailText));
    }

    private void OnUpdateItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PackageUpdateItem.IsSelected) or nameof(PackageUpdateItem.IsPinned) or nameof(PackageUpdateItem.IsUpdateBlockedByPin))
        {
            NotifySelectionChanged();
        }

        if (ReferenceEquals(sender, SelectedPackage)
            && e.PropertyName is nameof(PackageUpdateItem.RowVisualState)
                or nameof(PackageUpdateItem.ErrorSummary)
                or nameof(PackageUpdateItem.LastLogFilePath)
                or nameof(PackageUpdateItem.LastExitCode))
        {
            NotifySelectedFailureChanged();
        }
    }

    private void NotifySelectedFailureChanged()
    {
        OnPropertyChanged(nameof(HasSelectedFailure));
        OnPropertyChanged(nameof(SelectedFailureDetailText));
        OnPropertyChanged(nameof(SelectedHasFailureLogFile));
        OpenSelectedFailureLogCommand.RaiseCanExecuteChanged();
        CopySelectedFailureCommand.RaiseCanExecuteChanged();
        InspectFailureCommand.RaiseCanExecuteChanged();
    }

    private void RefreshFilterAndCounters()
    {
        FilteredUpdates.Refresh();
        NotifySelectionChanged();
        OnPropertyChanged(nameof(FilterSummaryText));
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(IsSingleSelectionMode));
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(FilterSummaryText));
        RaiseAllCommandStates();
    }

    private void RaiseAllCommandStates()
    {
        ScanCommand.RaiseCanExecuteChanged();
        ToggleSelectAllCommand.RaiseCanExecuteChanged();
        UpdateSelectedCommand.RaiseCanExecuteChanged();
        UpdateSinglePackageCommand.RaiseCanExecuteChanged();
        CancelUpdateCommand.RaiseCanExecuteChanged();
        ToggleStandardPinCommand.RaiseCanExecuteChanged();
        PinStandardCommand.RaiseCanExecuteChanged();
        PinBlockingCommand.RaiseCanExecuteChanged();
        PinMajorVersionCommand.RaiseCanExecuteChanged();
        RemovePinCommand.RaiseCanExecuteChanged();
        RestartAsAdminCommand.RaiseCanExecuteChanged();
        RaiseAppUpdateCommandStates();
    }

    public void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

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

    private void InspectFailure(PackageUpdateItem? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedPackage = item;
        IsLogExpanded = true;
        FlushPendingLog();
    }

    private void OpenSelectedFailureLog()
    {
        var item = SelectedPackage;
        if (item is null)
        {
            return;
        }

        if (item.HasLogFile && !string.IsNullOrWhiteSpace(item.LastLogFilePath))
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(item.LastLogFilePath) { UseShellExecute = true });
                StatusMessage = Loc.Format("Main_FailureLogOpened", Path.GetFileName(item.LastLogFilePath));
                TriggerStatusHighlight();
                return;
            }
            catch (Exception ex)
            {
                StatusMessage = Loc.Format("Main_FailureLogOpenFailed", ex.Message);
            }
        }

        IsLogExpanded = true;
        FlushPendingLog();
    }

    private void CopySelectedFailure()
    {
        var item = SelectedPackage;
        if (item is null || item.RowVisualState != PackageRowVisualState.Failed)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"App: {item.Name} ({item.Id})");
        sb.AppendLine($"Version: {item.CurrentVersion} -> {item.AvailableVersion}");
        sb.AppendLine($"Error: {item.FailureDetailText}");
        if (!string.IsNullOrWhiteSpace(item.LastLogFilePath))
        {
            sb.AppendLine($"Log: {item.LastLogFilePath}");
        }

        if (ClipboardHelper.TrySetText(sb.ToString().TrimEnd(), out var error))
        {
            StatusMessage = Loc.Get("Main_FailureCopied");
            TriggerStatusHighlight();
        }
        else
        {
            StatusMessage = error ?? Loc.Get("Main_LogCopyFailed");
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
            TriggerStatusHighlight();
        }
        else
        {
            StatusMessage = error ?? Loc.Get("Main_LogCopyFailed");
        }
    }

    private void OpenUrl(string? url)
    {
        if (!PackageDetails.IsValidWebUrl(url))
        {
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url!.Trim()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Main_OpenLinkFailed", ex.Message);
        }
    }

    private void RestartAsAdmin()
    {
        if (ElevationService.TryRestartAsAdministrator())
        {
            Application.Current?.Shutdown();
        }
    }
}
