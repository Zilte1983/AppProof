using System.Runtime.InteropServices;
using System.Windows;

namespace AppProof.Services;

public static class ClipboardHelper
{
    private const int MaxAttempts = 5;
    private const int RetryDelayMs = 30;

    public static bool TrySetText(string text, out string? errorMessage)
    {
        errorMessage = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (COMException ex) when (attempt < MaxAttempts)
            {
                errorMessage = ex.Message;
                Thread.Sleep(RetryDelayMs);
            }
            catch (Exception ex)
            {
                errorMessage = Loc.Format("Clipboard_Locked", ex.Message);
                return false;
            }
        }

        errorMessage = Loc.Get("Clipboard_Busy");
        return false;
    }
}
