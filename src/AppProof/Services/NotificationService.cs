using AppProof.Models;
using Microsoft.Toolkit.Uwp.Notifications;

namespace AppProof.Services;

public static class NotificationService
{
    public const string ActionKey = "action";
    public const string OpenUpdatesAction = "open-updates";

    public static void ShowUpdatesAvailableToast(IReadOnlyList<PackageUpdateItem> updates)
    {
        if (updates.Count == 0)
        {
            return;
        }

        var title = updates.Count == 1
            ? "1 app-update beschikbaar"
            : $"{updates.Count} app-updates beschikbaar";

        var previewNames = updates.Take(3).Select(u => u.Name).ToList();
        var body = string.Join(", ", previewNames);
        if (updates.Count > 3)
        {
            body += ", ...";
        }

        new ToastContentBuilder()
            .AddArgument(ActionKey, OpenUpdatesAction)
            .AddText(title)
            .AddText(body)
            .Show();
    }

    public static void UninstallToastRegistration()
    {
        try
        {
            ToastNotificationManagerCompat.Uninstall();
        }
        catch
        {
            // Ignore cleanup errors if no toast registration exists.
        }
    }
}
