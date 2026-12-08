namespace AppProof.Models;

public enum ScheduleFrequency
{
    Off = 0,
    Daily = 1,
    Weekly = 2,
    Monthly = 3
}

public sealed class ScheduleConfig
{
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Off;
    public DayOfWeek WeeklyDay { get; set; } = DayOfWeek.Monday;
    public int MonthlyDay { get; set; } = 1;
    public int Hour { get; set; } = 10;
    public int Minute { get; set; } = 0;

    public string TimeFormatted => $"{Hour:00}:{Minute:00}";
}
