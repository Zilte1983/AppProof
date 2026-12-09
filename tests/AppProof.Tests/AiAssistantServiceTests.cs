using AppProof.Models;
using AppProof.Services;
using Xunit;

namespace AppProof.Tests;

public class AiAssistantServiceTests
{
    private sealed class FakeWhereRunner : IProcessRunner
    {
        private readonly HashSet<string> _available;

        public FakeWhereRunner(params string[] availableCommands)
        {
            _available = new HashSet<string>(availableCommands, StringComparer.OrdinalIgnoreCase);
        }

        public List<(string FileName, IReadOnlyList<string> Args)> Invocations { get; } = [];

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add((fileName, arguments.ToList()));
            if (string.Equals(fileName, "where.exe", StringComparison.OrdinalIgnoreCase)
                && arguments.Count == 1
                && _available.Contains(arguments[0]))
            {
                return Task.FromResult(new ProcessResult(0, $@"C:\Tools\{arguments[0]}.exe", ""));
            }

            return Task.FromResult(new ProcessResult(1, "", "INFO: Could not find files for the given pattern(s)."));
        }
    }

    [Fact]
    public void BuildWebPrompt_IncludesMetadataChangelogReleaseNotesAndQuestion()
    {
        var package = new PackageUpdateItem
        {
            Name = "Git",
            Id = "Git.Git",
            CurrentVersion = "2.55.0",
            AvailableVersion = "2.56.1"
        };
        var details = new PackageDetails
        {
            Id = "Git.Git",
            Version = "2.56.1",
            ReleaseNotesUrl = "https://github.com/git-for-windows/git/releases/tag/v2.56.1",
            ReleaseNotes = "Updated OpenSSL and fixed submodule edge case."
        };

        var prompt = AiAssistantService.BuildWebPrompt(package, details);

        Assert.Contains("Git", prompt);
        Assert.Contains("Git.Git", prompt);
        Assert.Contains("2.55.0 -> 2.56.1", prompt);
        Assert.Contains("https://github.com/git-for-windows/git/releases/tag/v2.56.1", prompt);
        Assert.Contains("Updated OpenSSL and fixed submodule edge case.", prompt);
        Assert.Contains("breaking changes, bugs of risico's", prompt);
        Assert.Contains("veilig updaten, even afwachten, of vastpinnen op de huidige hoofdversie", prompt);
    }

    [Fact]
    public void BuildWebPrompt_OmitsDetailsWhenMissingOrMismatched()
    {
        var package = new PackageUpdateItem
        {
            Name = "Node.js",
            Id = "OpenJS.NodeJS",
            CurrentVersion = "22.11.0",
            AvailableVersion = "22.12.0"
        };
        var wrongDetails = new PackageDetails
        {
            Id = "Other.Package",
            ReleaseNotesUrl = "https://wrong.example.com",
            ReleaseNotes = "Wrong notes"
        };

        var prompt = AiAssistantService.BuildWebPrompt(package, wrongDetails);

        Assert.DoesNotContain("Changelog-URL", prompt);
        Assert.DoesNotContain("Release Notes:", prompt);
        Assert.DoesNotContain("Wrong notes", prompt);
    }

    [Fact]
    public void TruncateReleaseNotes_Respects3000CharacterLimitWithCleanSuffix()
    {
        var shortNotes = new string('a', 3000);
        Assert.Equal(shortNotes, AiAssistantService.TruncateReleaseNotes(shortNotes));

        var longNotes = string.Join(" ", Enumerable.Repeat("changelog-entry", 400));
        var truncated = AiAssistantService.TruncateReleaseNotes(longNotes);

        Assert.True(truncated.Length <= AiAssistantService.MaxReleaseNotesLength);
        Assert.EndsWith(AiAssistantService.TruncationSuffix, truncated);
    }

    [Fact]
    public void BuildTerminalPrompt_AppendsReadOnlyLocalEnvironmentInstruction()
    {
        var package = new PackageUpdateItem
        {
            Name = "Python",
            Id = "Python.Python.3.12",
            CurrentVersion = "3.12.7",
            AvailableVersion = "3.12.8"
        };

        var prompt = AiAssistantService.BuildTerminalPrompt(package, details: null);

        Assert.Contains("Voer uitsluitend alleen-lezen checks uit: pas niets aan op deze pc en installeer geen updates.", prompt);
        Assert.Contains("nvm, fnm, pyenv of uv", prompt);
    }

    [Fact]
    public async Task DetectInstalledCliToolsAsync_ReturnsEmptyWhenNoneInstalled_AndOnlyFoundOnesWhenPresent()
    {
        var noneService = new AiAssistantService(new FakeWhereRunner());
        var noneDetected = await noneService.DetectInstalledCliToolsAsync();
        Assert.Empty(noneDetected);

        var partialRunner = new FakeWhereRunner("claude", "codex");
        var partialService = new AiAssistantService(partialRunner);
        var detected = await partialService.DetectInstalledCliToolsAsync();

        Assert.Equal(2, detected.Count);
        Assert.Equal(LocalAiCliKind.Claude, detected[0].Kind);
        Assert.Equal("Check op deze pc met Claude (terminal)", detected[0].MenuLabel);
        Assert.Equal(LocalAiCliKind.Codex, detected[1].Kind);
        Assert.Equal("Check op deze pc met Codex (terminal)", detected[1].MenuLabel);
        Assert.Contains(partialRunner.Invocations, inv => inv.FileName == "where.exe" && inv.Args.SequenceEqual(["gemini"]));
    }

    [Fact]
    public void BuildPowerShellCommand_UsesSafeReadOnlyFlagsAndCleansTempFile()
    {
        var tempPath = @"C:\Users\O'Connor\Temp\prompt.txt";

        var claudeCmd = AiAssistantService.BuildPowerShellCommand(LocalAiCliKind.Claude, tempPath);
        Assert.Contains("O''Connor", claudeCmd);
        Assert.Contains("Get-Content -LiteralPath $p -Raw -Encoding UTF8", claudeCmd);
        Assert.Contains("Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue", claudeCmd);
        Assert.Contains("claude --permission-mode plan $prompt", claudeCmd);

        var geminiCmd = AiAssistantService.BuildPowerShellCommand(LocalAiCliKind.Gemini, tempPath);
        Assert.Contains("gemini --approval-mode=plan -i $prompt", geminiCmd);

        var codexCmd = AiAssistantService.BuildPowerShellCommand(LocalAiCliKind.Codex, tempPath);
        Assert.Contains("codex --sandbox read-only --ask-for-approval on-request $prompt", codexCmd);
    }
}
