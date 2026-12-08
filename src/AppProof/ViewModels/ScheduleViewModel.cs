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

    private ScheduleFrequency _selectedFrequency = ScheduleFrequency.Off;
    private DayOfWeek _selectedWeeklyDay = DayOfWeek.Monday;
    private int _selectedMonthlyDay = 1;
    private int _selectedHour = 10;
    private int _selectedMinute = 0;
    private bool _autoScanOnStartup;
    private bool _isBusy;
    private string _statusMessage = "Huidige taakstatus laden...";
    private string _currentTaskSummary = "Status wordt gecontroleerd...";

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

            CurrentTaskSummary = FormatSummary(current);
            StatusMessage = "Klaar om wijzigingen op te slaan.";
        }
        catch (Exception ex)
        {
            CurrentTaskSummary = "Kon huidige taakstatus niet lezen.";
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveAsync()
    {
        IsBusy = true;
        StatusMessage = "Planning opslaan...";
        try
        {
            _settings.AutoScanOnStartup = AutoScanOnStartup;
            _settingsService.SaveSettings(_settings);

            var config = new ScheduleConfig
            {
                Frequency = SelectedFrequency,
                WeeklyDay = SelectedWeeklyDay,
                MonthlyDay = SelectedMonthlyDay,
                Hour = SelectedHour,
                Minute = SelectedMinute
            };

            var result = await _taskSchedulerService.ApplyScheduleAsync(config);
            StatusMessage = result.Message;
            if (result.Succeeded)
            {
                CurrentTaskSummary = FormatSummary(config);
                SettingsSaved = true;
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
            CurrentTaskSummary = FormatSummary(new ScheduleConfig { Frequency = ScheduleFrequency.Off });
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

    private string FormatSummary(ScheduleConfig config)
    {
        return config.Frequency switch
        {
            ScheduleFrequency.Daily => $"Actief: Dagelijks om {config.TimeFormatted}",
            ScheduleFrequency.Weekly => $"Actief: Wekelijks op {DaysOfWeek.First(d => d.Day == config.WeeklyDay).Label.ToLowerInvariant()} om {config.TimeFormatted}",
            ScheduleFrequency.Monthly => $"Actief: Maandelijks op dag {config.MonthlyDay} om {config.TimeFormatted}",
            _ => "Actief: Uit (geen geplande achtergrondcontrole)"
        };
    }
}
