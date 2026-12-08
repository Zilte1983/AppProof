using System.IO;
using AppProof.Models;
using AppProof.Services;
using Xunit;

namespace AppProof.Tests;

public class WinGetServiceTests
{
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<IReadOnlyList<string>> Invocations { get; } = [];
        public Func<IReadOnlyList<string>, ProcessResult> Handler { get; set; } = _ => new ProcessResult(0, "", "");

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add(arguments.ToList());
            return Task.FromResult(Handler(arguments));
        }
    }

    [Fact]
    public async Task ScanAsync_ResolvesTruncatedIdsAndCleansUpTempExportFile()
    {
        string? capturedExportPath = null;
        var runner = new FakeProcessRunner
        {
            Handler = args =>
            {
                if (args[0] == "upgrade")
                {
                    return new ProcessResult(0,
                        "Name                 Id                      Version  Available  Source\n" +
                        "------------------------------------------------------------------------\n" +
                        "VS Code              Microsoft.VisualStudi…  1.95.0   1.96.0     winget\n",
                        "");
                }

                if (args[0] == "pin")
                {
                    return new ProcessResult(0,
                        "Name                 Id                      Version  Source  Pin type  Pinned version\n" +
                        "---------------------------------------------------------------------------------------\n" +
                        "VS Code              Microsoft.VisualStudi…  1.95.0   winget  Gating    1.*\n",
                        "");
                }

                if (args[0] == "export")
                {
                    capturedExportPath = args[2];
                    File.WriteAllText(capturedExportPath, """
                        { "Sources": [{ "Packages": [{ "PackageIdentifier": "Microsoft.VisualStudioCode" }] }] }
                        """);
                    return new ProcessResult(0, "", "");
                }

                return new ProcessResult(0, "", "");
            }
        };

        var service = new WinGetService(runner);
        var result = await service.ScanAsync();

        Assert.Single(result.Updates);
        Assert.Equal("Microsoft.VisualStudioCode", result.Updates[0].Id);
        Assert.True(result.Updates[0].IsPinned);
        Assert.Equal(PinType.Gating, result.Updates[0].PinType);
        Assert.Equal("1.*", result.Updates[0].PinnedVersion);
        Assert.NotNull(capturedExportPath);
        Assert.False(File.Exists(capturedExportPath));
    }

    [Fact]
    public async Task GetPackageDetailsAsync_CachesByIdAndVersion()
    {
        var runner = new FakeProcessRunner
        {
            Handler = _ => new ProcessResult(0, "Homepage: https://example.com\nRelease Date: 2026-12-01\n", "")
        };

        var service = new WinGetService(runner);
        var first = await service.GetPackageDetailsAsync("Git.Git", "2.56.1.2");
        var second = await service.GetPackageDetailsAsync("Git.Git", "2.56.1.2");

        Assert.Single(runner.Invocations);
        Assert.Equal("https://example.com", first.Homepage);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task UpgradePackageAsync_NeverPassesAllowReboot_AndMapsExitCodes()
    {
        var runner = new FakeProcessRunner
        {
            Handler = _ => new ProcessResult(3010, "", "")
        };

        var service = new WinGetService(runner);
        var outcome = await service.UpgradePackageAsync("Git.Git");

        Assert.Single(runner.Invocations);
        Assert.DoesNotContain("--allow-reboot", runner.Invocations[0]);
        Assert.True(outcome.Succeeded);
        Assert.True(outcome.RequiresReboot);
        Assert.Equal("Bijgewerkt (herstart later nodig)", outcome.StatusText);

        Assert.Equal("Bijgewerkt", WinGetService.MapUpgradeOutcome(0).StatusText);
        Assert.Equal("Mislukt (code 1603)", WinGetService.MapUpgradeOutcome(1603).StatusText);
    }

    [Fact]
    public void SettingsService_SavesAndLoadsSettingsAndLastScan()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-test-{Guid.NewGuid():N}");
        try
        {
            var settingsService = new SettingsService(tempDir);
            settingsService.SaveSettings(new AppSettings { HideBetaVersions = false, AutoScanOnStartup = false });
            var loaded = settingsService.LoadSettings();

            Assert.False(loaded.HideBetaVersions);
            Assert.False(loaded.AutoScanOnStartup);

            var snapshot = new ScanSnapshot
            {
                Items = [new ScanSnapshotItem { Name = "Git", Id = "Git.Git", CurrentVersion = "2.55", AvailableVersion = "2.56" }]
            };
            settingsService.SaveLastScan(snapshot);
            var loadedSnapshot = settingsService.LoadLastScan();

            Assert.NotNull(loadedSnapshot);
            Assert.Single(loadedSnapshot!.Items);
            Assert.Equal("Git.Git", loadedSnapshot.Items[0].Id);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
