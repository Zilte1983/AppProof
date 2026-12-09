using AppProof.Models;
using Microsoft.Toolkit.Uwp.Notifications;

namespace AppProof.Services;

public static class NotificationService
{
    public const string ActionKey = "action";
    public const string OpenUpdatesAction = "open-updates";
    public const string ClipboardNoticeAction = "ai-clipboard-notice";

    private const string ClipboardToastTag = "ai-clipboard";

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

    public static void ShowAiPromptCopiedToast(string providerName)
    {
        try
        {
            new ToastContentBuilder()
                .AddArgument(ActionKey, ClipboardNoticeAction)
                .AddAudio(null, silent: true)
                .AddText($"Prompt gekopieerd voor {providerName}")
                .AddText($"Plak met Ctrl+V in {providerName}.")
                .Show(toast =>
                {
                    toast.Tag = ClipboardToastTag;
                    toast.Group = ClipboardToastTag;
                    toast.ExpirationTime = DateTimeOffset.Now.AddSeconds(7);
                });

            _ = RemoveToastAfterDelayAsync(ClipboardToastTag, TimeSpan.FromSeconds(7));
        }
        catch
        {
            // Toast notifications are optional; status bar still confirms clipboard copy.
        }
    }

    public static bool IsClipboardNoticeToastArgument(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return false;
        }

        try
        {
            var parsed = ToastArguments.Parse(argument);
            return parsed.TryGetValue(ActionKey, out var action)
                && string.Equals(action, ClipboardNoticeAction, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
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

    private static async Task RemoveToastAfterDelayAsync(string tag, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay).ConfigureAwait(false);
            ToastNotificationManagerCompat.History.Remove(tag, tag);
        }
        catch
        {
            // Ignore cleanup failures if already dismissed or unavailable.
        }
    }
}
