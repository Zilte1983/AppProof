namespace AppProof.Services;

public sealed record CleanupResult(bool Succeeded, string Summary);

public sealed class CleanupService
{
    private readonly TaskSchedulerService _taskSchedulerService;
    private readonly SettingsService _settingsService;

    public CleanupService(TaskSchedulerService taskSchedulerService, SettingsService settingsService)
    {
        _taskSchedulerService = taskSchedulerService;
        _settingsService = settingsService;
    }

    public async Task<CleanupResult> CleanupAsync(bool deleteSettings = true, CancellationToken cancellationToken = default)
    {
        var messages = new List<string>();
        var allOk = true;

        var taskResult = await _taskSchedulerService.DeleteScheduleAsync(cancellationToken).ConfigureAwait(false);
        messages.Add(taskResult.Message);
        if (!taskResult.Succeeded)
        {
            allOk = false;
        }

        var backupTaskResult = await _taskSchedulerService.DeleteBackupScheduleAsync(cancellationToken).ConfigureAwait(false);
        if (!backupTaskResult.Succeeded)
        {
            allOk = false;
            messages.Add(backupTaskResult.Message);
        }

        NotificationService.UninstallToastRegistration();
        messages.Add("Windows-meldingsregistratie opgeruimd.");

        if (deleteSettings)
        {
            try
            {
                _settingsService.DeleteAppDataDirectory();
                messages.Add("Instellingen en scancache verwijderd.");
            }
            catch (Exception ex)
            {
                allOk = false;
                messages.Add($"Kon instellingenmap niet volledig verwijderen: {ex.Message}");
            }
        }

        return new CleanupResult(allOk, string.Join(Environment.NewLine, messages));
    }
}
