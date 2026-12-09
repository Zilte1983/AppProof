using System.Diagnostics;
using System.IO;
using System.Text;
using AppProof.Models;

namespace AppProof.Services;

public sealed class AiAssistantService
{
    public const int MaxReleaseNotesLength = 3000;
    public const string TruncationSuffix = "... [ingekort]";

    public const string GeminiUrl = "https://gemini.google.com/app";
    public const string ClaudeUrl = "https://claude.ai/new";
    public const string ChatGptUrl = "https://chatgpt.com/";

    private const string BaseQuestion =
        "Zijn er bij deze update bekende breaking changes, bugs of risico's (vooral voor ontwikkeltools, CLI-commando's, configuratie of afhankelijkheden)? Geef een kort advies: veilig updaten, even afwachten, of vastpinnen op de huidige hoofdversie.";

    private const string TerminalReadOnlyAddendum =
        "Voer uitsluitend alleen-lezen checks uit: pas niets aan op deze pc en installeer geen updates. Controleer of deze tool of een versiebeheerder (zoals nvm, fnm, pyenv of uv) actief is in mijn omgeving en of er conflicten of risico's zijn met lokale configuratie of projecten.";

    private static readonly LocalAiCliTool[] KnownCliTools =
    [
        new(LocalAiCliKind.Claude, "claude", "Check op deze pc met Claude (terminal)"),
        new(LocalAiCliKind.Gemini, "gemini", "Check op deze pc met Gemini CLI (terminal)"),
        new(LocalAiCliKind.Codex, "codex", "Check op deze pc met Codex (terminal)")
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
        sb.AppendLine("Beoordeel de risico's van deze Windows-app-update (WinGet):");
        sb.AppendLine();
        sb.AppendLine($"- Appnaam: {package.Name}");
        sb.AppendLine($"- Pakket-ID: {package.Id}");
        sb.AppendLine($"- Versie-overgang: {package.CurrentVersion} -> {package.AvailableVersion}");

        var matchingDetails = details is not null
            && string.Equals(details.Id, package.Id, StringComparison.OrdinalIgnoreCase)
            ? details
            : null;

        if (matchingDetails?.HasReleaseNotesUrl == true)
        {
            sb.AppendLine($"- Changelog-URL: {matchingDetails.ReleaseNotesUrl!.Trim()}");
        }

        if (matchingDetails?.HasReleaseNotes == true)
        {
            var truncatedNotes = TruncateReleaseNotes(matchingDetails.ReleaseNotes!);
            sb.AppendLine();
            sb.AppendLine("Release Notes:");
            sb.AppendLine(truncatedNotes);
        }

        sb.AppendLine();
        sb.Append(BaseQuestion);

        return sb.ToString();
    }

    public static string BuildTerminalPrompt(PackageUpdateItem package, PackageDetails? details)
    {
        var basePrompt = BuildWebPrompt(package, details);
        return $"{basePrompt}{Environment.NewLine}{Environment.NewLine}{TerminalReadOnlyAddendum}";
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
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Onbekende lokale AI CLI.")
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
                statusMessage = "Kon PowerShell-terminal niet starten.";
                return false;
            }

            var displayName = kind switch
            {
                LocalAiCliKind.Claude => "Claude",
                LocalAiCliKind.Gemini => "Gemini CLI",
                LocalAiCliKind.Codex => "Codex",
                _ => kind.ToString()
            };

            statusMessage = $"Alleen-lezen check gestart in terminal met {displayName}.";
            return true;
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempFile);
            statusMessage = $"Kon terminal niet openen ({ex.Message}).";
            return false;
        }
    }

    public static bool TryOpenWebAssistant(string providerName, string url, string prompt, out string statusMessage)
    {
        if (!ClipboardHelper.TrySetText(prompt, out var clipboardError))
        {
            statusMessage = clipboardError ?? "Kon prompt niet naar het klembord kopiëren.";
            return false;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            statusMessage = $"Prompt gekopieerd — plak met Ctrl+V in {providerName}";
            return true;
        }
        catch (Exception ex)
        {
            statusMessage = $"Prompt gekopieerd, maar kon {providerName} niet openen in de browser ({ex.Message}).";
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
