using AppProof.Models;
using AppProof.Services;
using Xunit;

namespace AppProof.Tests;

public class TaskSchedulerXmlTests
{
    [Fact]
    public void BuildAndParseTaskXml_Daily_PreservesSettingsAndRequiredFlags()
    {
        var config = new ScheduleConfig
        {
            Frequency = ScheduleFrequency.Daily,
            Hour = 9,
            Minute = 30
        };

        var xml = TaskSchedulerService.BuildTaskXml(config, @"C:\Tools\AppProof.exe", @"PC\User");

        Assert.Contains("<StartWhenAvailable>true</StartWhenAvailable>", xml);
        Assert.Contains("<RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml);
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
        Assert.Contains("<Arguments>--check-only</Arguments>", xml);
        Assert.Contains(@"<Command>C:\Tools\AppProof.exe</Command>", xml);

        var parsed = TaskSchedulerService.ParseTaskXml(xml);
        Assert.Equal(ScheduleFrequency.Daily, parsed.Frequency);
        Assert.Equal(9, parsed.Hour);
        Assert.Equal(30, parsed.Minute);
    }

    [Fact]
    public void BuildAndParseTaskXml_Weekly_RoundTripsDayAndTime()
    {
        var config = new ScheduleConfig
        {
            Frequency = ScheduleFrequency.Weekly,
            WeeklyDay = DayOfWeek.Wednesday,
            Hour = 14,
            Minute = 15
        };

        var xml = TaskSchedulerService.BuildTaskXml(config, @"C:\Tools\AppProof.exe", @"PC\User");
        var parsed = TaskSchedulerService.ParseTaskXml(xml);

        Assert.Equal(ScheduleFrequency.Weekly, parsed.Frequency);
        Assert.Equal(DayOfWeek.Wednesday, parsed.WeeklyDay);
        Assert.Equal(14, parsed.Hour);
        Assert.Equal(15, parsed.Minute);
    }

    [Fact]
    public void BuildAndParseTaskXml_Monthly_RoundTripsDayAndTime()
    {
        var config = new ScheduleConfig
        {
            Frequency = ScheduleFrequency.Monthly,
            MonthlyDay = 15,
            Hour = 18,
            Minute = 0
        };

        var xml = TaskSchedulerService.BuildTaskXml(config, @"C:\Tools\AppProof.exe", @"PC\User");
        var parsed = TaskSchedulerService.ParseTaskXml(xml);

        Assert.Equal(ScheduleFrequency.Monthly, parsed.Frequency);
        Assert.Equal(15, parsed.MonthlyDay);
        Assert.Equal(18, parsed.Hour);
        Assert.Equal(0, parsed.Minute);
    }
}
