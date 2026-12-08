using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using AppProof.Models;

namespace AppProof.Services;

public sealed record TaskOperationResult(bool Succeeded, string Message);

public sealed class TaskSchedulerService
{
    public const string TaskName = "AppProofCheck";
    private static readonly XNamespace TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private readonly IProcessRunner _processRunner;

    public TaskSchedulerService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    public async Task<ScheduleConfig> QueryScheduleAsync(CancellationToken cancellationToken = default)
    {
        var result = await _processRunner.RunAsync(
            "schtasks.exe",
            ["/Query", "/TN", TaskName, "/XML"],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return new ScheduleConfig { Frequency = ScheduleFrequency.Off };
        }

        return ParseTaskXml(result.StandardOutput);
    }

    public async Task<TaskOperationResult> ApplyScheduleAsync(
        ScheduleConfig config,
        string? processPathOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (config.Frequency == ScheduleFrequency.Off)
        {
            return await DeleteScheduleAsync(cancellationToken).ConfigureAwait(false);
        }

        var exePath = processPathOverride ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return new TaskOperationResult(false, "Kan het pad naar AppProof.exe niet bepalen.");
        }

        var currentUser = WindowsIdentity.GetCurrent().Name;
        var xml = BuildTaskXml(config, exePath, currentUser);
        var tempXmlPath = Path.Combine(Path.GetTempPath(), $"appproof-task-{Guid.NewGuid():N}.xml");

        try
        {
            // Task Scheduler expects UTF-16 XML encoding.
            await File.WriteAllTextAsync(tempXmlPath, xml, Encoding.Unicode, cancellationToken).ConfigureAwait(false);

            var result = await _processRunner.RunAsync(
                "schtasks.exe",
                ["/Create", "/TN", TaskName, "/XML", tempXmlPath, "/F"],
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result.ExitCode == 0)
            {
                return new TaskOperationResult(true, "Planning opgeslagen in Windows Taakplanner.");
            }

            var errorDetail = string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardOutput.Trim()
                : result.StandardError.Trim();

            return new TaskOperationResult(false, $"Kon taak niet aanmaken (code {result.ExitCode}): {errorDetail}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempXmlPath))
                {
                    File.Delete(tempXmlPath);
                }
            }
            catch
            {
                // Ignore temp file deletion errors.
            }
        }
    }

    public async Task<TaskOperationResult> DeleteScheduleAsync(CancellationToken cancellationToken = default)
    {
        var result = await _processRunner.RunAsync(
            "schtasks.exe",
            ["/Delete", "/TN", TaskName, "/F"],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.ExitCode == 0)
        {
            return new TaskOperationResult(true, "Achtergrondtaak verwijderd uit Windows Taakplanner.");
        }

        // If task does not exist anymore, treat as already cleanly removed.
        var query = await _processRunner.RunAsync(
            "schtasks.exe",
            ["/Query", "/TN", TaskName],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (query.ExitCode != 0)
        {
            return new TaskOperationResult(true, "Achtergrondtaak staat uit.");
        }

        var errorDetail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput.Trim()
            : result.StandardError.Trim();

        return new TaskOperationResult(false, $"Kon taak niet verwijderen (code {result.ExitCode}): {errorDetail}");
    }

    public static string BuildTaskXml(ScheduleConfig config, string executablePath, string userId)
    {
        var hour = Math.Clamp(config.Hour, 0, 23);
        var minute = Math.Clamp(config.Minute, 0, 59);
        var monthlyDay = Math.Clamp(config.MonthlyDay, 1, 28);

        var startDate = DateTime.Today;
        var startBoundary = new DateTime(startDate.Year, startDate.Month, startDate.Day, hour, minute, 0)
            .ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        XElement scheduleElement = config.Frequency switch
        {
            ScheduleFrequency.Weekly => new XElement(TaskNs + "ScheduleByWeek",
                new XElement(TaskNs + "DaysOfWeek",
                    new XElement(TaskNs + MapDayOfWeekToXmlElement(config.WeeklyDay))),
                new XElement(TaskNs + "WeeksInterval", 1)),

            ScheduleFrequency.Monthly => new XElement(TaskNs + "ScheduleByMonth",
                new XElement(TaskNs + "DaysOfMonth",
                    new XElement(TaskNs + "Day", monthlyDay)),
                new XElement(TaskNs + "Months",
                    new XElement(TaskNs + "January"),
                    new XElement(TaskNs + "February"),
                    new XElement(TaskNs + "March"),
                    new XElement(TaskNs + "April"),
                    new XElement(TaskNs + "May"),
                    new XElement(TaskNs + "June"),
                    new XElement(TaskNs + "July"),
                    new XElement(TaskNs + "August"),
                    new XElement(TaskNs + "September"),
                    new XElement(TaskNs + "October"),
                    new XElement(TaskNs + "November"),
                    new XElement(TaskNs + "December"))),

            _ => new XElement(TaskNs + "ScheduleByDay",
                new XElement(TaskNs + "DaysInterval", 1))
        };

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(TaskNs + "Task",
                new XAttribute("version", "1.2"),
                new XElement(TaskNs + "RegistrationInfo",
                    new XElement(TaskNs + "Description", "Stille updatecontrole voor AppProof via WinGet.")),
                new XElement(TaskNs + "Triggers",
                    new XElement(TaskNs + "CalendarTrigger",
                        new XElement(TaskNs + "StartBoundary", startBoundary),
                        new XElement(TaskNs + "Enabled", "true"),
                        scheduleElement)),
                new XElement(TaskNs + "Principals",
                    new XElement(TaskNs + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(TaskNs + "UserId", userId),
                        new XElement(TaskNs + "LogonType", "InteractiveToken"),
                        new XElement(TaskNs + "RunLevel", "LeastPrivilege"))),
                new XElement(TaskNs + "Settings",
                    new XElement(TaskNs + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(TaskNs + "DisallowStartIfOnBatteries", "false"),
                    new XElement(TaskNs + "StopIfGoingOnBatteries", "false"),
                    new XElement(TaskNs + "AllowHardTerminate", "true"),
                    new XElement(TaskNs + "StartWhenAvailable", "true"),
                    new XElement(TaskNs + "RunOnlyIfNetworkAvailable", "true"),
                    new XElement(TaskNs + "AllowStartOnDemand", "true"),
                    new XElement(TaskNs + "Enabled", "true"),
                    new XElement(TaskNs + "Hidden", "true"),
                    new XElement(TaskNs + "ExecutionTimeLimit", "PT15M")),
                new XElement(TaskNs + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(TaskNs + "Exec",
                        new XElement(TaskNs + "Command", executablePath),
                        new XElement(TaskNs + "Arguments", "--check-only")))));

        return doc.Declaration + Environment.NewLine + doc.ToString();
    }

    public static ScheduleConfig ParseTaskXml(string xmlContent)
    {
        var config = new ScheduleConfig { Frequency = ScheduleFrequency.Off };
        try
        {
            var doc = XDocument.Parse(xmlContent);
            var trigger = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CalendarTrigger");
            if (trigger is null)
            {
                return config;
            }

            var startBoundary = trigger.Elements().FirstOrDefault(e => e.Name.LocalName == "StartBoundary")?.Value;
            if (!string.IsNullOrWhiteSpace(startBoundary)
                && DateTime.TryParse(startBoundary, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            {
                config.Hour = dt.Hour;
                config.Minute = dt.Minute;
            }

            if (trigger.Elements().Any(e => e.Name.LocalName == "ScheduleByDay"))
            {
                config.Frequency = ScheduleFrequency.Daily;
            }
            else if (trigger.Elements().FirstOrDefault(e => e.Name.LocalName == "ScheduleByWeek") is { } weekly)
            {
                config.Frequency = ScheduleFrequency.Weekly;
                var dayElement = weekly.Descendants().FirstOrDefault(e => e.Name.LocalName == "DaysOfWeek")?.Elements().FirstOrDefault();
                if (dayElement is not null && TryMapXmlElementToDayOfWeek(dayElement.Name.LocalName, out var dow))
                {
                    config.WeeklyDay = dow;
                }
            }
            else if (trigger.Elements().FirstOrDefault(e => e.Name.LocalName == "ScheduleByMonth") is { } monthly)
            {
                config.Frequency = ScheduleFrequency.Monthly;
                var dayText = monthly.Descendants().FirstOrDefault(e => e.Name.LocalName == "Day")?.Value;
                if (int.TryParse(dayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day))
                {
                    config.MonthlyDay = Math.Clamp(day, 1, 28);
                }
            }
        }
        catch
        {
            return new ScheduleConfig { Frequency = ScheduleFrequency.Off };
        }

        return config;
    }

    private static string MapDayOfWeekToXmlElement(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Monday",
        DayOfWeek.Tuesday => "Tuesday",
        DayOfWeek.Wednesday => "Wednesday",
        DayOfWeek.Thursday => "Thursday",
        DayOfWeek.Friday => "Friday",
        DayOfWeek.Saturday => "Saturday",
        DayOfWeek.Sunday => "Sunday",
        _ => "Monday"
    };

    private static bool TryMapXmlElementToDayOfWeek(string elementName, out DayOfWeek day)
        => Enum.TryParse(elementName, ignoreCase: true, out day);
}
