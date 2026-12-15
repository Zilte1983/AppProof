using System.Diagnostics;
using System.IO;
using System.Text;
using AppProof.Models;

namespace AppProof.Services;

public sealed class AiAssistantService
{
    public const int MaxReleaseNotesLength = 3000;
    public static string TruncationSuffix => Loc.Get("Ai_TruncationSuffix");

    public const string GeminiUrl = "https://gemini.google.com/app";
    public const string ClaudeUrl = "https://claude.ai/new";
    public const string ChatGptUrl = "https://chatgpt.com/";

    private static readonly LocalAiCliTool[] KnownCliTools =
    [
        new(LocalAiCliKind.Claude, "claude"),
        new(LocalAiCliKind.Gemini, "gemini"),
        new(LocalAiCliKind.Codex, "codex")
    ];

    private readonly IProcessRunner _processRunner;
    private string _powerShellExecutable = "powershell.exe";

    public AiAssistantService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    public static string BuildWebPrompt(PackageUpdateItem package, PackageDetails? details)
    {
        ArgumentNullException.ThrowIfNull(package);

        var sb = new StringBuilder();
        sb.AppendLine(Loc.Get("Ai_PromptIntro"));
        sb.AppendLine();
        sb.AppendLine(Loc.Format("Ai_PromptAppName", package.Name));
        sb.AppendLine(Loc.Format("Ai_PromptPackageId", package.Id));
        sb.AppendLine(Loc.Format("Ai_PromptVersion", package.CurrentVersion, package.AvailableVersion));

        var matchingDetails = details is not null
            && string.Equals(details.Id, package.Id, StringComparison.OrdinalIgnoreCase)
            ? details
            : null;

        if (matchingDetails?.HasReleaseNotesUrl == true)
        {
            sb.AppendLine(Loc.Format("Ai_PromptChangelog", matchingDetails.ReleaseNotesUrl!.Trim()));
        }

        if (matchingDetails?.HasReleaseNotes == true)
        {
            var truncatedNotes = TruncateReleaseNotes(matchingDetails.ReleaseNotes!);
            sb.AppendLine();
            sb.AppendLine(Loc.Get("Ai_PromptReleaseNotes"));
            sb.AppendLine(truncatedNotes);
        }

        sb.AppendLine();
        sb.Append(Loc.Get("Ai_PromptQuestion"));

        return sb.ToString();
    }

    public static string BuildTerminalPrompt(PackageUpdateItem package, PackageDetails? details)
    {
        var basePrompt = BuildWebPrompt(package, details);
        return $"{basePrompt}{Environment.NewLine}{Environment.NewLine}{Loc.Get("Ai_PromptTerminalAddendum")}";
    }

    public static string TruncateReleaseNotes(string releaseNotes, int maxLength = MaxReleaseNotesLength)
    {
        var trimmed = releaseNotes.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        var separator = Environment.NewLine;
        var cutLimit = Math.Max(0, maxLength - TruncationSuffix.Length - separator.Length);
        var slice = trimmed[..cutLimit];

        // Prefer cutting cleanly on a newline or word boundary near the end.
        var lastBreak = Math.Max(slice.LastIndexOf('\n'), slice.LastIndexOf(' '));
        if (lastBreak > cutLimit - 120 && lastBreak > 0)
        {
            slice = slice[..lastBreak];
        }

        return slice.TrimEnd() + separator + TruncationSuffix;
    }

    public async Task<IReadOnlyList<LocalAiCliTool>> DetectInstalledCliToolsAsync(CancellationToken cancellationToken = default)
    {
        var pwshTask = IsCommandAvailableAsync("pwsh", cancellationToken);
        var cliTasks = KnownCliTools
            .Select(async tool => (Tool: tool, Available: await IsCommandAvailableAsync(tool.CommandName, cancellationToken).ConfigureAwait(false)))
            .ToArray();

        await Task.WhenAll(cliTasks.Append<Task>(pwshTask)).ConfigureAwait(false);

        if (pwshTask.Result)
        {
            _powerShellExecutable = "pwsh.exe";
        }

        return cliTasks
            .Where(t => t.Result.Available)
            .Select(t => t.Result.Tool)
            .ToList();
    }

    public static string BuildPowerShellCommand(LocalAiCliKind kind, string promptFilePath)
    {
        var escapedPath = promptFilePath.Replace("'", "''");
        var cliInvocation = kind switch
        {
            LocalAiCliKind.Claude => "claude --permission-mode plan $prompt",
            LocalAiCliKind.Gemini => "gemini --approval-mode=plan -i $prompt",
            LocalAiCliKind.Codex => "codex --sandbox read-only --ask-for-approval on-request $prompt",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, Loc.Get("Ai_UnknownCli"))
        };

        return $"[Console]::InputEncoding = [System.Text.Encoding]::UTF8; " +
               $"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
               $"$p = '{escapedPath}'; " +
               $"$prompt = Get-Content -LiteralPath $p -Raw -Encoding UTF8; " +
               $"Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue; " +
               $"{cliInvocation}";
    }

    public bool TryLaunchLocalCli(LocalAiCliKind kind, string prompt, out string statusMessage)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"appproof-ai-prompt-{Guid.NewGuid():N}.txt");
        try
        {
            // Emit UTF-8 BOM so both Windows PowerShell 5.1 and PowerShell 7 read diacritics cleanly.
            File.WriteAllText(tempFile, prompt, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var command = BuildPowerShellCommand(kind, tempFile);
            var escapedCommand = command.Replace("\"", "\\\"");

            var psi = new ProcessStartInfo
            {
                FileName = _powerShellExecutable,
                Arguments = $"-NoExit -Command \"{escapedCommand}\"",
                UseShellExecute = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                TryDeleteTempFile(tempFile);
                statusMessage = Loc.Get("Ai_PowerShellStartFailed");
                return false;
            }

            var displayName = kind switch
            {
                LocalAiCliKind.Claude => "Claude",
                LocalAiCliKind.Gemini => "Gemini CLI",
                LocalAiCliKind.Codex => "Codex",
                _ => kind.ToString()
            };

            statusMessage = Loc.Format("Ai_TerminalStarted", displayName);
            return true;
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempFile);
            statusMessage = Loc.Format("Ai_TerminalOpenFailed", ex.Message);
            return false;
        }
    }

    public static bool TryOpenWebAssistant(string providerName, string url, string prompt, out string statusMessage)
    {
        if (!ClipboardHelper.TrySetText(prompt, out var clipboardError))
        {
            statusMessage = clipboardError ?? Loc.Get("Ai_PromptCopyFailed");
            return false;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            statusMessage = Loc.Format("Ai_WebOpened", providerName);
            return true;
        }
        catch (Exception ex)
        {
            statusMessage = Loc.Format("Ai_WebOpenFailed", providerName, ex.Message);
            return false;
        }
    }

    private async Task<bool> IsCommandAvailableAsync(string commandName, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(
                "where.exe",
                [commandName],
                onOutputLine: null,
                killOnCancel: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure for temp file.
        }
    }
}
