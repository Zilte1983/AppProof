using System.IO;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed record DayOfWeekOption(DayOfWeek Day, string Label);
public sealed record FrequencyOption(ScheduleFrequency Frequency, string Label);

public sealed class ScheduleViewModel : ViewModelBase
{
    private readonly TaskSchedulerService _taskSchedulerService;
    private readonly SettingsService _settingsService;
    private readonly CleanupService _cleanupService;
    private readonly AppSettings _settings;

    // Tab 1: Update check schedule
    private ScheduleFrequency _selectedFrequency = ScheduleFrequency.Off;
    private DayOfWeek _selectedWeeklyDay = DayOfWeek.Monday;
    private int _selectedMonthlyDay = 1;
    private int _selectedHour = 10;
    private int _selectedMinute = 0;
    private bool _autoScanOnStartup;
    private string _currentTaskSummary = "Status wordt gecontroleerd...";

    // Tab 2: Automatic backup schedule
    private ScheduleFrequency _selectedBackupFrequency = ScheduleFrequency.Off;
    private DayOfWeek _selectedBackupWeeklyDay = DayOfWeek.Sunday;
    private int _selectedBackupMonthlyDay = 1;
    private int _selectedBackupHour = 20;
    private int _selectedBackupMinute = 0;
    private string _autoBackupFolder = string.Empty;
    private bool _autoBackupIncludeVersions;
    private bool _autoBackupHideSystemComponents = true;
    private string _currentBackupTaskSummary = "Status wordt gecontroleerd...";

    private bool _isBusy;
    private string _statusMessage = "Huidige taakstatus laden...";

    public ScheduleViewModel(
        TaskSchedulerService taskSchedulerService,
        SettingsService settingsService,
        CleanupService cleanupService,
        AppSettings settings)
    {
        _taskSchedulerService = taskSchedulerService;
        _settingsService = settingsService;
        _cleanupService = cleanupService;
        _settings = settings;
        _autoScanOnStartup = settings.AutoScanOnStartup;
        _autoBackupFolder = settings.AutoBackupFolder;
        _autoBackupIncludeVersions = settings.AutoBackupIncludeVersions;
        _autoBackupHideSystemComponents = settings.AutoBackupHideSystemComponents;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CleanupCommand = new AsyncRelayCommand(CleanupAsync, () => !IsBusy);
    }

    public IReadOnlyList<FrequencyOption> Frequencies { get; } =
    [
        new(ScheduleFrequency.Off, "Uit (geen automatische controle)"),
        new(ScheduleFrequency.Daily, "Dagelijks"),
        new(ScheduleFrequency.Weekly, "Wekelijks"),
        new(ScheduleFrequency.Monthly, "Maandelijks")
    ];

    public IReadOnlyList<FrequencyOption> BackupFrequencies { get; } =
    [
        new(ScheduleFrequency.Off, "Uit (geen automatische back-up)"),
        new(ScheduleFrequency.Daily, "Dagelijks"),
        new(ScheduleFrequency.Weekly, "Wekelijks"),
        new(ScheduleFrequency.Monthly, "Maandelijks")
    ];

    public IReadOnlyList<DayOfWeekOption> DaysOfWeek { get; } =
    [
        new(DayOfWeek.Monday, "Maandag"),
        new(DayOfWeek.Tuesday, "Dinsdag"),
        new(DayOfWeek.Wednesday, "Woensdag"),
        new(DayOfWeek.Thursday, "Donderdag"),
        new(DayOfWeek.Friday, "Vrijdag"),
        new(DayOfWeek.Saturday, "Zaterdag"),
        new(DayOfWeek.Sunday, "Zondag")
    ];

    public IReadOnlyList<int> DaysOfMonth { get; } = Enumerable.Range(1, 28).ToList();
    public IReadOnlyList<int> Hours { get; } = Enumerable.Range(0, 24).ToList();
    public IReadOnlyList<int> Minutes { get; } = Enumerable.Range(0, 12).Select(i => i * 5).ToList();

    // Update check schedule properties
    public ScheduleFrequency SelectedFrequency
    {
        get => _selectedFrequency;
        set
        {
            if (SetProperty(ref _selectedFrequency, value))
            {
                OnPropertyChanged(nameof(IsTimeEnabled));
                OnPropertyChanged(nameof(IsWeeklyDayEnabled));
                OnPropertyChanged(nameof(IsMonthlyDayEnabled));
            }
        }
    }

    public DayOfWeek SelectedWeeklyDay
    {
        get => _selectedWeeklyDay;
        set => SetProperty(ref _selectedWeeklyDay, value);
    }

    public int SelectedMonthlyDay
    {
        get => _selectedMonthlyDay;
        set => SetProperty(ref _selectedMonthlyDay, value);
    }

    public int SelectedHour
    {
        get => _selectedHour;
        set => SetProperty(ref _selectedHour, value);
    }

    public int SelectedMinute
    {
        get => _selectedMinute;
        set => SetProperty(ref _selectedMinute, value);
    }

    public bool AutoScanOnStartup
    {
        get => _autoScanOnStartup;
        set => SetProperty(ref _autoScanOnStartup, value);
    }

    public bool IsTimeEnabled => SelectedFrequency != ScheduleFrequency.Off;
    public bool IsWeeklyDayEnabled => SelectedFrequency == ScheduleFrequency.Weekly;
    public bool IsMonthlyDayEnabled => SelectedFrequency == ScheduleFrequency.Monthly;

    // Automatic backup schedule properties
    public ScheduleFrequency SelectedBackupFrequency
    {
        get => _selectedBackupFrequency;
        set
        {
            if (SetProperty(ref _selectedBackupFrequency, value))
            {
                OnPropertyChanged(nameof(IsBackupTimeEnabled));
                OnPropertyChanged(nameof(IsBackupWeeklyDayEnabled));
                OnPropertyChanged(nameof(IsBackupMonthlyDayEnabled));
            }
        }
    }

    public DayOfWeek SelectedBackupWeeklyDay
    {
        get => _selectedBackupWeeklyDay;
        set => SetProperty(ref _selectedBackupWeeklyDay, value);
    }

    public int SelectedBackupMonthlyDay
    {
        get => _selectedBackupMonthlyDay;
        set => SetProperty(ref _selectedBackupMonthlyDay, value);
    }

    public int SelectedBackupHour
    {
        get => _selectedBackupHour;
        set => SetProperty(ref _selectedBackupHour, value);
    }

    public int SelectedBackupMinute
    {
        get => _selectedBackupMinute;
        set => SetProperty(ref _selectedBackupMinute, value);
    }

    public string AutoBackupFolder
    {
        get => _autoBackupFolder;
        set => SetProperty(ref _autoBackupFolder, value);
    }

    public bool AutoBackupIncludeVersions
    {
        get => _autoBackupIncludeVersions;
        set => SetProperty(ref _autoBackupIncludeVersions, value);
    }

    public bool AutoBackupHideSystemComponents
    {
        get => _autoBackupHideSystemComponents;
        set => SetProperty(ref _autoBackupHideSystemComponents, value);
    }

    public bool IsBackupTimeEnabled => SelectedBackupFrequency != ScheduleFrequency.Off;
    public bool IsBackupWeeklyDayEnabled => SelectedBackupFrequency == ScheduleFrequency.Weekly;
    public bool IsBackupMonthlyDayEnabled => SelectedBackupFrequency == ScheduleFrequency.Monthly;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                SaveCommand.RaiseCanExecuteChanged();
                CleanupCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string CurrentTaskSummary
    {
        get => _currentTaskSummary;
        private set => SetProperty(ref _currentTaskSummary, value);
    }

    public string CurrentBackupTaskSummary
    {
        get => _currentBackupTaskSummary;
        private set => SetProperty(ref _currentBackupTaskSummary, value);
    }

    public bool SettingsSaved { get; private set; }
    public bool CleanupExecuted { get; private set; }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand CleanupCommand { get; }

    public async Task LoadCurrentScheduleAsync()
    {
        IsBusy = true;
        try
        {
            var current = await _taskSchedulerService.QueryScheduleAsync();
            SelectedFrequency = current.Frequency;
            SelectedWeeklyDay = current.WeeklyDay;
            SelectedMonthlyDay = current.MonthlyDay;
            SelectedHour = current.Hour;
            SelectedMinute = (current.Minute / 5) * 5;
            CurrentTaskSummary = FormatSummary(current, "geen geplande updatecontrole");

            var backup = await _taskSchedulerService.QueryBackupScheduleAsync();
            SelectedBackupFrequency = backup.Frequency;
            SelectedBackupWeeklyDay = backup.WeeklyDay;
            SelectedBackupMonthlyDay = backup.MonthlyDay;
            SelectedBackupHour = backup.Frequency == ScheduleFrequency.Off ? 20 : backup.Hour;
            SelectedBackupMinute = (backup.Minute / 5) * 5;
            CurrentBackupTaskSummary = FormatSummary(backup, "geen geplande automatische back-up");

            StatusMessage = "Klaar om wijzigingen op te slaan.";
        }
        catch (Exception ex)
        {
            CurrentTaskSummary = "Kon huidige taakstatus niet lezen.";
            CurrentBackupTaskSummary = "Kon huidige back-uptaakstatus niet lezen.";
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveAsync()
    {
        var trimmedFolder = AutoBackupFolder?.Trim() ?? string.Empty;
        if (SelectedBackupFrequency != ScheduleFrequency.Off && string.IsNullOrWhiteSpace(trimmedFolder))
        {
            StatusMessage = "Kies eerst een vaste back-upmap voordat je automatische back-up inschakelt.";
            return;
        }

        if (SelectedBackupFrequency != ScheduleFrequency.Off)
        {
            try
            {
                Directory.CreateDirectory(trimmedFolder);
            }
            catch (Exception ex)
            {
                StatusMessage = $"De gekozen back-upmap is ongeldig of niet bereikbaar: {ex.Message}";
                return;
            }
        }

        IsBusy = true;
        StatusMessage = "Planning opslaan...";
        try
        {
            _settings.AutoScanOnStartup = AutoScanOnStartup;
            _settings.AutoBackupFolder = trimmedFolder;
            _settings.AutoBackupIncludeVersions = AutoBackupIncludeVersions;
            _settings.AutoBackupHideSystemComponents = AutoBackupHideSystemComponents;
            _settingsService.SaveSettings(_settings);

            var updateConfig = new ScheduleConfig
            {
                Frequency = SelectedFrequency,
                WeeklyDay = SelectedWeeklyDay,
                MonthlyDay = SelectedMonthlyDay,
                Hour = SelectedHour,
                Minute = SelectedMinute
            };

            var backupConfig = new ScheduleConfig
            {
                Frequency = SelectedBackupFrequency,
                WeeklyDay = SelectedBackupWeeklyDay,
                MonthlyDay = SelectedBackupMonthlyDay,
                Hour = SelectedBackupHour,
                Minute = SelectedBackupMinute
            };

            var updateResult = await _taskSchedulerService.ApplyScheduleAsync(updateConfig);
            var backupResult = await _taskSchedulerService.ApplyBackupScheduleAsync(backupConfig);

            if (updateResult.Succeeded)
            {
                CurrentTaskSummary = FormatSummary(updateConfig, "geen geplande updatecontrole");
            }

            if (backupResult.Succeeded)
            {
                CurrentBackupTaskSummary = FormatSummary(backupConfig, "geen geplande automatische back-up");
            }

            if (updateResult.Succeeded && backupResult.Succeeded)
            {
                SettingsSaved = true;
                StatusMessage = "Planning en instellingen opgeslagen in Windows Taakplanner.";
            }
            else if (!updateResult.Succeeded && !backupResult.Succeeded)
            {
                StatusMessage = $"Updatecontrole: {updateResult.Message} | Back-up: {backupResult.Message}";
            }
            else if (!updateResult.Succeeded)
            {
                StatusMessage = $"Updatecontrole: {updateResult.Message}";
            }
            else
            {
                StatusMessage = $"Automatische back-up: {backupResult.Message}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Fout bij opslaan: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CleanupAsync()
    {
        IsBusy = true;
        StatusMessage = "Taakplanner en app-gegevens opruimen...";
        try
        {
            var result = await _cleanupService.CleanupAsync(deleteSettings: true);
            SelectedFrequency = ScheduleFrequency.Off;
            SelectedBackupFrequency = ScheduleFrequency.Off;
            AutoBackupFolder = string.Empty;
            CurrentTaskSummary = FormatSummary(new ScheduleConfig { Frequency = ScheduleFrequency.Off }, "geen geplande updatecontrole");
            CurrentBackupTaskSummary = FormatSummary(new ScheduleConfig { Frequency = ScheduleFrequency.Off }, "geen geplande automatische back-up");
            StatusMessage = result.Summary.Replace(Environment.NewLine, " ");
            CleanupExecuted = true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Fout bij opruimen: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string FormatSummary(ScheduleConfig config, string offDescription)
    {
        return config.Frequency switch
        {
            ScheduleFrequency.Daily => $"Actief: Dagelijks om {config.TimeFormatted}",
            ScheduleFrequency.Weekly => $"Actief: Wekelijks op {DaysOfWeek.First(d => d.Day == config.WeeklyDay).Label.ToLowerInvariant()} om {config.TimeFormatted}",
            ScheduleFrequency.Monthly => $"Actief: Maandelijks op dag {config.MonthlyDay} om {config.TimeFormatted}",
            _ => $"Actief: Uit ({offDescription})"
        };
    }
}
