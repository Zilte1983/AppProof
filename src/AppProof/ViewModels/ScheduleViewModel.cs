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
    private string _currentTaskSummary = Loc.Get("Schedule_CheckingStatus");

    // Tab 2: Automatic backup schedule
    private ScheduleFrequency _selectedBackupFrequency = ScheduleFrequency.Off;
    private DayOfWeek _selectedBackupWeeklyDay = DayOfWeek.Sunday;
    private int _selectedBackupMonthlyDay = 1;
    private int _selectedBackupHour = 20;
    private int _selectedBackupMinute = 0;
    private string _autoBackupFolder = string.Empty;
    private bool _autoBackupIncludeVersions;
    private bool _autoBackupHideSystemComponents = true;
    private string _currentBackupTaskSummary = Loc.Get("Schedule_CheckingStatus");

    private bool _isBusy;
    private string _statusMessage = Loc.Get("Schedule_LoadingStatus");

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

        Frequencies =
        [
            new(ScheduleFrequency.Off, Loc.Get("Schedule_FreqOffCheck")),
            new(ScheduleFrequency.Daily, Loc.Get("Schedule_FreqDaily")),
            new(ScheduleFrequency.Weekly, Loc.Get("Schedule_FreqWeekly")),
            new(ScheduleFrequency.Monthly, Loc.Get("Schedule_FreqMonthly"))
        ];

        BackupFrequencies =
        [
            new(ScheduleFrequency.Off, Loc.Get("Schedule_FreqOffBackup")),
            new(ScheduleFrequency.Daily, Loc.Get("Schedule_FreqDaily")),
            new(ScheduleFrequency.Weekly, Loc.Get("Schedule_FreqWeekly")),
            new(ScheduleFrequency.Monthly, Loc.Get("Schedule_FreqMonthly"))
        ];

        DaysOfWeek =
        [
            new(DayOfWeek.Monday, Loc.Get("Schedule_DayMonday")),
            new(DayOfWeek.Tuesday, Loc.Get("Schedule_DayTuesday")),
            new(DayOfWeek.Wednesday, Loc.Get("Schedule_DayWednesday")),
            new(DayOfWeek.Thursday, Loc.Get("Schedule_DayThursday")),
            new(DayOfWeek.Friday, Loc.Get("Schedule_DayFriday")),
            new(DayOfWeek.Saturday, Loc.Get("Schedule_DaySaturday")),
            new(DayOfWeek.Sunday, Loc.Get("Schedule_DaySunday"))
        ];

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CleanupCommand = new AsyncRelayCommand(CleanupAsync, () => !IsBusy);
    }

    public IReadOnlyList<FrequencyOption> Frequencies { get; }
    public IReadOnlyList<FrequencyOption> BackupFrequencies { get; }
    public IReadOnlyList<DayOfWeekOption> DaysOfWeek { get; }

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
            CurrentTaskSummary = FormatSummary(current, Loc.Get("Schedule_OffDescCheck"));

            var backup = await _taskSchedulerService.QueryBackupScheduleAsync();
            SelectedBackupFrequency = backup.Frequency;
            SelectedBackupWeeklyDay = backup.WeeklyDay;
            SelectedBackupMonthlyDay = backup.MonthlyDay;
            SelectedBackupHour = backup.Frequency == ScheduleFrequency.Off ? 20 : backup.Hour;
            SelectedBackupMinute = (backup.Minute / 5) * 5;
            CurrentBackupTaskSummary = FormatSummary(backup, Loc.Get("Schedule_OffDescBackup"));

            StatusMessage = Loc.Get("Schedule_ReadyToSave");
        }
        catch (Exception ex)
        {
            CurrentTaskSummary = Loc.Get("Schedule_ReadTaskFailed");
            CurrentBackupTaskSummary = Loc.Get("Schedule_ReadBackupTaskFailed");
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
            StatusMessage = Loc.Get("Schedule_ChooseBackupFolderFirst");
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
                StatusMessage = Loc.Format("Schedule_InvalidBackupFolder", ex.Message);
                return;
            }
        }

        IsBusy = true;
        StatusMessage = Loc.Get("Schedule_Saving");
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
                CurrentTaskSummary = FormatSummary(updateConfig, Loc.Get("Schedule_OffDescCheck"));
            }

            if (backupResult.Succeeded)
            {
                CurrentBackupTaskSummary = FormatSummary(backupConfig, Loc.Get("Schedule_OffDescBackup"));
            }

            if (updateResult.Succeeded && backupResult.Succeeded)
            {
                SettingsSaved = true;
                StatusMessage = Loc.Get("Schedule_Saved");
            }
            else if (!updateResult.Succeeded && !backupResult.Succeeded)
            {
                StatusMessage = Loc.Format("Schedule_SavePartialBoth", updateResult.Message, backupResult.Message);
            }
            else if (!updateResult.Succeeded)
            {
                StatusMessage = Loc.Format("Schedule_SavePartialUpdate", updateResult.Message);
            }
            else
            {
                StatusMessage = Loc.Format("Schedule_SavePartialBackup", backupResult.Message);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Schedule_SaveFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CleanupAsync()
    {
        IsBusy = true;
        StatusMessage = Loc.Get("Schedule_CleaningUp");
        try
        {
            var result = await _cleanupService.CleanupAsync(deleteSettings: true);
            SelectedFrequency = ScheduleFrequency.Off;
            SelectedBackupFrequency = ScheduleFrequency.Off;
            AutoBackupFolder = string.Empty;
            CurrentTaskSummary = FormatSummary(new ScheduleConfig { Frequency = ScheduleFrequency.Off }, Loc.Get("Schedule_OffDescCheck"));
            CurrentBackupTaskSummary = FormatSummary(new ScheduleConfig { Frequency = ScheduleFrequency.Off }, Loc.Get("Schedule_OffDescBackup"));
            StatusMessage = result.Summary.Replace(Environment.NewLine, " ");
            CleanupExecuted = true;
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Schedule_CleanupFailed", ex.Message);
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
            ScheduleFrequency.Daily => Loc.Format("Schedule_SummaryDaily", config.TimeFormatted),
            ScheduleFrequency.Weekly => Loc.Format(
                "Schedule_SummaryWeekly",
                LocalizationService.Instance.IsDutch
                    ? DaysOfWeek.First(d => d.Day == config.WeeklyDay).Label.ToLowerInvariant()
                    : DaysOfWeek.First(d => d.Day == config.WeeklyDay).Label,
                config.TimeFormatted),
            ScheduleFrequency.Monthly => Loc.Format("Schedule_SummaryMonthly", config.MonthlyDay, config.TimeFormatted),
            _ => Loc.Format("Schedule_SummaryOff", offDescription)
        };
    }
}
