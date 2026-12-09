using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Data;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class MainViewModel : ViewModelBase
{
    private const int MaxLogLength = 160_000;

    private readonly WinGetService _winGetService;
    private readonly SettingsService _settingsService;
    private readonly TaskSchedulerService _taskSchedulerService;
    private readonly CleanupService _cleanupService;
    private readonly HistoryService _historyService;
    private readonly AiAssistantService _aiAssistantService;
    private readonly AppSettings _settings;
    private readonly StringBuilder _logBuilder = new();
    private readonly object _logLock = new();

    private CancellationTokenSource? _detailsCts;
    private CancellationTokenSource? _updateCts;
    private int _cliDetectionStarted;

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
    private double _progressValue;
    private double _progressMaximum = 1;
    private bool _isProgressIndeterminate;
    private string _statusMessage = "Gereed. Klik op Scannen om beschikbare updates op te halen.";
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
        AiAssistantService? aiAssistantService = null)
    {
        _winGetService = winGetService;
        _settingsService = settingsService;
        _taskSchedulerService = taskSchedulerService;
        _cleanupService = cleanupService;
        _historyService = historyService ?? new HistoryService(settingsService.AppDataDirectory);
        _aiAssistantService = aiAssistantService ?? new AiAssistantService();

        _settings = _settingsService.LoadSettings();
        _hideBetaVersions = _settings.HideBetaVersions;

        Updates = new ObservableCollection<PackageUpdateItem>();
        FilteredUpdates = CollectionViewSource.GetDefaultView(Updates);
        FilteredUpdates.Filter = FilterPackage;

        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning && !IsUpdating);
        ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll, () => !IsScanning && !IsUpdating && Updates.Count > 0);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => !string.IsNullOrEmpty(SearchText));
        UpdateSelectedCommand = new AsyncRelayCommand(UpdateSelectedAsync, () => !IsScanning && !IsUpdating && SelectedCount > 0);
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
        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, () => IsNotAdministrator);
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

    public bool IsNotAdministrator => !ElevationService.IsRunningAsAdministrator();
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
                RaiseAllCommandStates();
            }
        }
    }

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
                _ = LoadDetailsForSelectedPackageAsync(value);
            }
        }
    }

    public bool HasSelectedPackage => SelectedPackage is not null;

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
                return "Laden...";
            }

            return string.IsNullOrWhiteSpace(SelectedDetails?.ReleaseDate)
                ? "Onbekend"
                : SelectedDetails.ReleaseDate;
        }
    }

    public string ReleaseNotesDisplayText
    {
        get
        {
            if (SelectedPackage is null)
            {
                return "Selecteer een app in de lijst om de release notes, releasedatum en links te bekijken.";
            }

            if (IsLoadingDetails)
            {
                return "Details ophalen via winget show...";
            }

            if (!string.IsNullOrWhiteSpace(DetailsErrorMessage))
            {
                return DetailsErrorMessage;
            }

            return SelectedDetails?.HasReleaseNotes == true
                ? SelectedDetails.ReleaseNotes!
                : "Geen release notes beschikbaar voor deze versie.";
        }
    }

    public int SelectedCount => FilteredUpdates.Cast<PackageUpdateItem>().Count(i => i.IsSelected && !i.IsPinned);

    public string UpdateButtonText => $"Update geselecteerde ({SelectedCount})";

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
                visibleCount == 1 ? "1 app zichtbaar" : $"{visibleCount} apps zichtbaar"
            };

            if (hiddenBetaCount > 0)
            {
                parts.Add(hiddenBetaCount == 1 ? "1 bèta verborgen" : $"{hiddenBetaCount} bèta's verborgen");
            }

            if (_allPins.Count > 0)
            {
                parts.Add(_allPins.Count == 1 ? "1 pin actief" : $"{_allPins.Count} pins actief");
            }

            return string.Join("  |  ", parts);
        }
    }

    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand ToggleSelectAllCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public AsyncRelayCommand UpdateSelectedCommand { get; }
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
    public RelayCommand RestartAsAdminCommand { get; }

    public async Task InitializeAsync(bool openedFromToast)
    {
        _ = DetectLocalAiToolsOnceAsync();

        if (openedFromToast)
        {
            var snapshot = _settingsService.LoadLastScan();
            if (snapshot is not null && snapshot.Items.Count > 0)
            {
                LoadSnapshot(snapshot);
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
        AiAssistantService.TryOpenWebAssistant(providerName, url, prompt, out var message);
        StatusMessage = message;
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
            StatusMessage = "Prompt gekopieerd naar klembord";
        }
        else
        {
            StatusMessage = error ?? "Kon prompt niet naar het klembord kopiëren.";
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
        AppendLog($"[Vraag AI] {message}");
    }

    public void LoadSnapshot(ScanSnapshot snapshot)
    {
        ReplaceItems(
            snapshot.Items.Select(s => new PackageUpdateItem
            {
                Name = s.Name,
                Id = s.Id,
                CurrentVersion = s.CurrentVersion,
                AvailableVersion = s.AvailableVersion,
                Source = s.Source,
                PinType = s.PinType,
                PinnedVersion = s.PinnedVersion,
                IsPinned = s.IsPinned,
                Status = s.IsPinned ? $"Vastgepind ({s.PinType})" : "Beschikbaar"
            }).ToList(),
            snapshot.Pins);

        var timeText = snapshot.ScannedAt.ToLocalTime().ToString("HH:mm");
        StatusMessage = $"Achtergrondscan van {timeText} geladen. Klik op Scannen om te verversen.";
    }

    public async Task ScanAsync()
    {
        IsScanning = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMaximum = 1;
        StatusMessage = "Scannen op updates en actieve pins via WinGet...";
        AppendLog($"=== Scan gestart ({DateTime.Now:HH:mm:ss}) ===");

        try
        {
            var result = await _winGetService.ScanAsync(AppendLog);

            ReplaceItems(result.Updates, result.Pins);
            SaveCurrentSnapshot(result.Updates, result.Pins);

            var actionableCount = Updates.Count(i => !i.IsPinned && (!HideBetaVersions || !BetaVersionFilter.IsPreRelease(i.Id, i.AvailableVersion)));
            StatusMessage = actionableCount switch
            {
                0 => "Alle niet-vastgepinde apps zijn up-to-date.",
                1 => "Scan voltooid: 1 update beschikbaar.",
                _ => $"Scan voltooid: {actionableCount} updates beschikbaar."
            };
        }
        catch (Exception ex)
        {
            AppendLog($"Fout tijdens scannen: {ex.Message}");
            StatusMessage = $"Scannen mislukt: {ex.Message}";
        }
        finally
        {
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
            .Where(i => !i.IsPinned && !i.IsBusy && !i.IsUpdated)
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
            $"Standaard vastpinnen van {item.Name}...");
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
            $"Alle updates blokkeren voor {item.Name}...");
    }

    private async Task PinMajorVersionAsync(PackageUpdateItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.MajorVersionMask))
        {
            return;
        }

        await ExecutePinActionAsync(
            item,
            () => _winGetService.AddPinAsync(item.Id, blocking: false, versionMask: item.MajorVersionMask, AppendLog),
            $"Vastpinnen van {item.Name} op {item.MajorVersionMask}...");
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
            $"Pin verwijderen voor {item.Name}...");
    }

    private async Task ExecutePinActionAsync(PackageUpdateItem item, Func<Task<bool>> action, string busyMessage)
    {
        IsPinOperationRunning = true;
        item.IsBusy = true;
        StatusMessage = busyMessage;

        try
        {
            var succeeded = await action();
            var freshPins = await _winGetService.GetPinsAsync(AppendLog);
            ApplyUpdatedPins(freshPins);

            StatusMessage = succeeded
                ? $"Pin-status bijgewerkt voor {item.Name}."
                : $"Pin-actie mislukt voor {item.Name}. Zie het logvenster voor details.";
        }
        catch (Exception ex)
        {
            AppendLog($"Fout bij pin-actie ({item.Id}): {ex.Message}");
            StatusMessage = $"Pin-actie mislukt: {ex.Message}";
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
                DetailsErrorMessage = $"Kon details niet ophalen: {ex.Message}";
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
            .Where(i => i.IsSelected && !i.IsPinned && !i.IsUpdated)
            .ToList();

        if (queue.Count == 0)
        {
            return;
        }

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        IsUpdating = true;
        IsProgressIndeterminate = queue.Count == 1;
        ProgressMaximum = queue.Count;
        ProgressValue = 0;

        foreach (var item in queue)
        {
            item.Status = "Wachten...";
        }

        var updatedCount = 0;
        var failedCount = 0;
        var rebootNeeded = false;

        AppendLog($"=== Update gestart voor {queue.Count} app(s) ({DateTime.Now:HH:mm:ss}) ===");

        try
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var item = queue[i];
                if (ct.IsCancellationRequested)
                {
                    item.Status = "Geannuleerd";
                    continue;
                }

                var previousVersion = item.CurrentVersion;
                var targetVersion = item.AvailableVersion;

                item.IsBusy = true;
                item.Status = "Bijwerken...";
                StatusMessage = $"Bijwerken ({i + 1}/{queue.Count}): {item.Name}...";
                if (queue.Count > 1)
                {
                    ProgressValue = i + 0.15;
                }

                try
                {
                    var itemIndex = i;
                    var outcome = await _winGetService.UpgradePackageAsync(
                        item.Id,
                        line =>
                        {
                            AppendLog(line);
                            if (queue.Count > 1)
                            {
                                UpdateMultiAppPhaseProgress(itemIndex, line);
                            }
                        },
                        ct);
                    item.Status = outcome.StatusText;

                    RecordUpdateHistory(
                        item.Name,
                        item.Id,
                        previousVersion,
                        targetVersion,
                        outcome.Succeeded,
                        outcome.ExitCode,
                        outcome.RequiresReboot,
                        outcome.ErrorSummary);

                    if (outcome.Succeeded)
                    {
                        updatedCount++;
                        item.CurrentVersion = item.AvailableVersion;
                        item.IsUpdated = true;
                        item.IsSelected = false;
                        if (ReferenceEquals(SelectedPackage, item))
                        {
                            OnPropertyChanged(nameof(SelectedVersionTransition));
                        }

                        if (outcome.RequiresReboot)
                        {
                            rebootNeeded = true;
                        }
                    }
                    else
                    {
                        failedCount++;
                    }
                }
                catch (OperationCanceledException)
                {
                    item.Status = "Geannuleerd";
                }
                catch (Exception ex)
                {
                    failedCount++;
                    item.Status = $"Mislukt ({ex.Message})";
                    AppendLog($"Fout bij bijwerken {item.Id}: {ex.Message}");
                    RecordUpdateHistory(
                        item.Name,
                        item.Id,
                        previousVersion,
                        targetVersion,
                        success: false,
                        exitCode: -1,
                        rebootRequired: false,
                        errorSummary: ex.Message);
                }
                finally
                {
                    item.IsBusy = false;
                    ProgressValue = i + 1;
                }
            }

            if (ct.IsCancellationRequested)
            {
                StatusMessage = $"Update geannuleerd. {updatedCount} bijgewerkt, {failedCount} mislukt.";
            }
            else if (rebootNeeded)
            {
                StatusMessage = $"Klaar: {updatedCount} bijgewerkt, {failedCount} mislukt. Herstart de pc later om wijzigingen af te ronden.";
            }
            else
            {
                StatusMessage = $"Klaar: {updatedCount} bijgewerkt, {failedCount} mislukt.";
            }
        }
        finally
        {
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
        string? errorSummary)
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
                ErrorSummary = success ? null : errorSummary
            });
        }
        catch (Exception ex)
        {
            AppendLog($"Waarschuwing: kon update niet vastleggen in history.json ({ex.Message}).");
        }
    }

    private void UpdateMultiAppPhaseProgress(int itemIndex, string line)
    {
        double? nextProgress = null;
        if (line.Contains("Starting package install", StringComparison.OrdinalIgnoreCase)
            || line.Contains("installatie", StringComparison.OrdinalIgnoreCase))
        {
            nextProgress = itemIndex + 0.70;
        }
        else if (line.Contains("verified", StringComparison.OrdinalIgnoreCase)
            || line.Contains("geverifieerd", StringComparison.OrdinalIgnoreCase))
        {
            nextProgress = itemIndex + 0.50;
        }
        else if (line.Contains("Downloading", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Downloaden", StringComparison.OrdinalIgnoreCase))
        {
            nextProgress = itemIndex + 0.30;
        }

        if (nextProgress is double target)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() =>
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

    private void CancelUpdate()
    {
        if (_updateCts is not null && !_updateCts.IsCancellationRequested)
        {
            _updateCts.Cancel();
            StatusMessage = "Annuleren aangevraagd... lopende installatie wordt netjes afgerond.";
            AppendLog("Annuleren aangevraagd door gebruiker.");
        }
    }

    private void OnUpdateItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PackageUpdateItem.IsSelected) or nameof(PackageUpdateItem.IsPinned))
        {
            NotifySelectionChanged();
        }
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
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(FilterSummaryText));
        RaiseAllCommandStates();
    }

    private void RaiseAllCommandStates()
    {
        ScanCommand.RaiseCanExecuteChanged();
        ToggleSelectAllCommand.RaiseCanExecuteChanged();
        UpdateSelectedCommand.RaiseCanExecuteChanged();
        CancelUpdateCommand.RaiseCanExecuteChanged();
        ToggleStandardPinCommand.RaiseCanExecuteChanged();
        PinStandardCommand.RaiseCanExecuteChanged();
        PinBlockingCommand.RaiseCanExecuteChanged();
        PinMajorVersionCommand.RaiseCanExecuteChanged();
        RemovePinCommand.RaiseCanExecuteChanged();
    }

    public void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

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
            StatusMessage = $"Kon link niet openen: {ex.Message}";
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
