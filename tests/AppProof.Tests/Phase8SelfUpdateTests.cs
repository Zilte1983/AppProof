using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

public class Phase8SelfUpdateTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null)
            {
                RequestedUris.Add(request.RequestUri);
            }

            return Task.FromResult(responder(request));
        }
    }

    private sealed class DummyProcessRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
    }

    private sealed class BindingErrorTraceListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }
    }

    private static string BuildSampleReleaseJson(
        string tag = "v1.1.0",
        bool draft = false,
        bool prerelease = false,
        bool includeChecksums = true,
        string? setupUrl = null,
        string? portableUrl = null)
    {
        var ver = tag.TrimStart('v', 'V');
        var actualSetupUrl = setupUrl ?? $"https://github.com/Zilte1983/AppProof/releases/download/{tag}/AppProof-Setup-{ver}-x64.exe";
        var actualPortableUrl = portableUrl ?? $"https://github.com/Zilte1983/AppProof/releases/download/{tag}/AppProof-Portable-{ver}-x64.exe";
        var standaloneUrl = $"https://github.com/Zilte1983/AppProof/releases/download/{tag}/AppProof-Portable-Standalone-{ver}-x64.exe";

        var assets = new List<object>
        {
            new { name = $"AppProof-Setup-{ver}-x64.exe", size = 4096L, browser_download_url = actualSetupUrl },
            new { name = $"AppProof-Portable-{ver}-x64.exe", size = 2048L, browser_download_url = actualPortableUrl },
            new { name = $"AppProof-Portable-Standalone-{ver}-x64.exe", size = 70000000L, browser_download_url = standaloneUrl }
        };

        if (includeChecksums)
        {
            assets.Add(new
            {
                name = "SHA256SUMS.txt",
                size = 256L,
                browser_download_url = $"https://github.com/Zilte1983/AppProof/releases/download/{tag}/SHA256SUMS.txt"
            });
        }

        var payload = new
        {
            tag_name = tag,
            html_url = $"https://github.com/Zilte1983/AppProof/releases/tag/{tag}",
            draft,
            prerelease,
            body = $"Nieuwe functies in {tag}",
            assets
        };

        return System.Text.Json.JsonSerializer.Serialize(payload);
    }
    private static string ComputeSha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"appproof-selfupdate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Theory]
    [InlineData("1.0.0", "1.1.0", true)]
    [InlineData("1.0.0", "v1.1.0", true)]
    [InlineData("1.2.0", "1.10.0", true)]
    [InlineData("1.0.0+abc123", "1.0.1", true)]
    [InlineData("1.0.0+abc123", "1.0.0", false)]
    [InlineData("1.1.0", "1.0.9", false)]
    [InlineData("1.0.0", "v1.1.0-beta.1", false)]
    [InlineData("1.0.0", "1.2.0-rc1", false)]
    public void VersionComparison_HandlesSemVer_BuildMetadata_AndRejectsPrereleases(string current, string candidate, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, AppUpdateService.IsNewerVersion(current, candidate));
    }

    [Fact]
    public void ParseReleaseJson_ExtractsAllAssets_IgnoresDraftPrereleaseAndUntrustedUrls()
    {
        var info = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0"), "1.0.0");
        Assert.NotNull(info);
        Assert.True(info!.IsUpdateAvailable);
        Assert.Equal("1.0.0", info.CurrentVersion);
        Assert.Equal("1.1.0", info.LatestVersion);
        Assert.Equal("AppProof-Setup-1.1.0-x64.exe", info.InstallerAsset?.Name);
        Assert.Equal("AppProof-Portable-1.1.0-x64.exe", info.PortableAsset?.Name);
        Assert.Equal("AppProof-Portable-Standalone-1.1.0-x64.exe", info.PortableStandaloneAsset?.Name);
        Assert.Equal("SHA256SUMS.txt", info.ChecksumsAsset?.Name);

        Assert.Null(AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.2.0", draft: true), "1.0.0"));
        Assert.Null(AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.2.0", prerelease: true), "1.0.0"));

        var untrusted = AppUpdateService.ParseReleaseJson(
            BuildSampleReleaseJson("v1.1.0", setupUrl: "https://evil.example/AppProof-Setup-1.1.0-x64.exe"),
            "1.0.0");
        Assert.NotNull(untrusted);
        Assert.Null(untrusted!.InstallerAsset);
    }

    [Fact]
    public void ParseSha256Sums_AndTrustedGitHubUrls_ValidateStrictly()
    {
        const string hash1 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string hash2 = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        var content = $"# comment\r\n{hash1}  AppProof-Setup-1.1.0-x64.exe\r\n{hash2} *AppProof-Portable-1.1.0-x64.exe\r\ninvalid line";

        var parsed = AppUpdateService.ParseSha256Sums(content);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(hash1, parsed["AppProof-Setup-1.1.0-x64.exe"]);
        Assert.Equal(hash2.ToLowerInvariant(), parsed["appproof-portable-1.1.0-x64.exe"]);

        Assert.True(AppUpdateService.IsTrustedGitHubUrl("https://github.com/Zilte1983/AppProof/releases/tag/v1.1.0"));
        Assert.True(AppUpdateService.IsTrustedGitHubUrl("https://objects.githubusercontent.com/github-production-release-asset/123"));
        Assert.True(AppUpdateService.IsTrustedGitHubUrl("https://release-assets.githubusercontent.com/file.exe"));
        Assert.False(AppUpdateService.IsTrustedGitHubUrl("http://github.com/Zilte1983/AppProof/releases"));
        Assert.False(AppUpdateService.IsTrustedGitHubUrl("https://github.com.evil.example/releases"));
        Assert.False(AppUpdateService.IsTrustedGitHubUrl("https://user:pass@github.com/Zilte1983/AppProof"));
        Assert.False(AppUpdateService.IsTrustedGitHubUrl("https://github.com:8443/Zilte1983/AppProof"));
    }

    [Fact]
    public void DetectInstallMode_AndAutoCheckCooldown_BehaveAccurately()
    {
        var tempDir = CreateTempDir();
        try
        {
            var portableExe = Path.Combine(tempDir, "AppProof.exe");
            File.WriteAllBytes(portableExe, [1, 2, 3]);

            var service = new AppUpdateService(processPathProvider: () => portableExe);
            Assert.Equal(AppInstallMode.Portable, service.DetectInstallMode());

            File.WriteAllBytes(Path.Combine(tempDir, "unins000.exe"), [1, 2, 3]);
            Assert.Equal(AppInstallMode.Installed, service.DetectInstallMode());

            var programFilesPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "AppProof",
                "AppProof.exe");
            Assert.Equal(AppInstallMode.Installed, service.DetectInstallMode(programFilesPath));

            var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
            var settings = new AppSettings { AutoCheckAppUpdates = true, LastAppUpdateCheckUtc = null };
            Assert.True(AppUpdateService.ShouldRunAutomaticCheck(settings, now));

            settings.LastAppUpdateCheckUtc = now - TimeSpan.FromHours(23) - TimeSpan.FromMinutes(59);
            Assert.False(AppUpdateService.ShouldRunAutomaticCheck(settings, now));

            settings.LastAppUpdateCheckUtc = now - TimeSpan.FromHours(24);
            Assert.True(AppUpdateService.ShouldRunAutomaticCheck(settings, now));

            settings.AutoCheckAppUpdates = false;
            Assert.False(AppUpdateService.ShouldRunAutomaticCheck(settings, now));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task CheckForUpdateAsync_HandlesAvailable_UpToDate_NotFound_RateLimit_AndOffline()
    {
        // 1. Update available
        var availableClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(BuildSampleReleaseJson("v1.1.0"), Encoding.UTF8, "application/json")
        }));
        var availableService = new AppUpdateService(httpClient: availableClient, currentVersionProvider: () => "1.0.0");
        var availableResult = await availableService.CheckForUpdateAsync();
        Assert.True(availableResult.Succeeded);
        Assert.True(availableResult.UpdateInfo?.IsUpdateAvailable);
        Assert.Contains("1.1.0", availableResult.Message);

        // 2. Already up-to-date
        var sameService = new AppUpdateService(httpClient: availableClient, currentVersionProvider: () => "1.1.0");
        var sameResult = await sameService.CheckForUpdateAsync();
        Assert.True(sameResult.Succeeded);
        Assert.False(sameResult.UpdateInfo?.IsUpdateAvailable);
        Assert.Contains("nieuwste versie", sameResult.Message);

        // 3. 404 NotFound
        var notFoundClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var notFoundResult = await new AppUpdateService(httpClient: notFoundClient, currentVersionProvider: () => "1.0.0").CheckForUpdateAsync();
        Assert.False(notFoundResult.Succeeded);
        Assert.False(notFoundResult.WasRateLimitedOrOffline);

        // 4. 403 Rate limit
        var rateLimitClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var rateLimitResult = await new AppUpdateService(httpClient: rateLimitClient, currentVersionProvider: () => "1.0.0").CheckForUpdateAsync();
        Assert.False(rateLimitResult.Succeeded);
        Assert.True(rateLimitResult.WasRateLimitedOrOffline);

        // 5. Network offline
        var offlineClient = new HttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("Offline")));
        var offlineResult = await new AppUpdateService(httpClient: offlineClient, currentVersionProvider: () => "1.0.0").CheckForUpdateAsync();
        Assert.False(offlineResult.Succeeded);
        Assert.True(offlineResult.WasRateLimitedOrOffline);
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_InstalledMode_VerifiesSha256AndStartsInstaller()
    {
        var tempDir = CreateTempDir();
        try
        {
            var installedExe = Path.Combine(tempDir, "AppProof.exe");
            File.WriteAllBytes(installedExe, [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, "unins000.exe"), [4, 5, 6]);

            var installerBytes = Encoding.UTF8.GetBytes("FAKE-APPPROOF-INSTALLER-PAYLOAD-V1.1.0");
            var installerHash = ComputeSha256Hex(installerBytes);
            var checksumsText = $"{installerHash}  AppProof-Setup-1.1.0-x64.exe\n";

            var handler = new StubHttpMessageHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksumsText, Encoding.UTF8, "text/plain")
                    };
                }

                if (url.EndsWith("AppProof-Setup-1.1.0-x64.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(installerBytes)
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            ProcessStartInfo? startedProcess = null;
            var service = new AppUpdateService(
                httpClient: new HttpClient(handler),
                processPathProvider: () => installedExe,
                currentVersionProvider: () => "1.0.0",
                processStarter: psi => startedProcess = psi);

            var updateInfo = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0"), "1.0.0")!;
            var result = await service.DownloadAndVerifyUpdateAsync(updateInfo);

            Assert.True(result.Succeeded, result.Message);
            Assert.True(result.ShouldExitApp);
            Assert.NotNull(startedProcess);
            Assert.Equal(result.DownloadedFilePath, startedProcess!.FileName);
            Assert.True(startedProcess.UseShellExecute);
            Assert.True(File.Exists(result.DownloadedFilePath));

            if (result.DownloadedFilePath is not null && File.Exists(result.DownloadedFilePath))
            {
                File.Delete(result.DownloadedFilePath);
            }
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_PortableMode_VerifiesSha256_SavesBesideExe_AndOpensExplorer()
    {
        var tempDir = CreateTempDir();
        try
        {
            var portableExe = Path.Combine(tempDir, "AppProof.exe");
            File.WriteAllBytes(portableExe, [1, 2, 3]);

            var portableBytes = Encoding.UTF8.GetBytes("FAKE-APPPROOF-PORTABLE-V1.1.0");
            var portableHash = ComputeSha256Hex(portableBytes);
            var checksumsText = $"{portableHash}  AppProof-Portable-1.1.0-x64.exe\n";

            var handler = new StubHttpMessageHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksumsText, Encoding.UTF8, "text/plain")
                    };
                }

                if (url.EndsWith("AppProof-Portable-1.1.0-x64.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(portableBytes)
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            ProcessStartInfo? startedProcess = null;
            var service = new AppUpdateService(
                httpClient: new HttpClient(handler),
                processPathProvider: () => portableExe,
                currentVersionProvider: () => "1.0.0",
                processStarter: psi => startedProcess = psi);

            var updateInfo = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0"), "1.0.0")!;
            var result = await service.DownloadAndVerifyUpdateAsync(updateInfo);

            Assert.True(result.Succeeded, result.Message);
            Assert.False(result.ShouldExitApp);
            var expectedPath = Path.Combine(tempDir, "AppProof-v1.1.0.exe");
            Assert.Equal(expectedPath, result.DownloadedFilePath);
            Assert.True(File.Exists(expectedPath));
            Assert.Equal(portableBytes, File.ReadAllBytes(expectedPath));
            Assert.NotNull(startedProcess);
            Assert.Equal("explorer.exe", startedProcess!.FileName);
            Assert.Contains(expectedPath, startedProcess.Arguments);
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_Sha256Mismatch_BlocksExecutionAndDeletesTempFile()
    {
        var tempDir = CreateTempDir();
        try
        {
            var installedExe = Path.Combine(tempDir, "AppProof.exe");
            File.WriteAllBytes(installedExe, [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, "unins000.exe"), [4, 5, 6]);

            var tamperedBytes = Encoding.UTF8.GetBytes("TAMPERED-BINARY-CONTENT");
            var wrongHash = new string('a', 64);
            var checksumsText = $"{wrongHash}  AppProof-Setup-1.1.0-x64.exe\n";

            var handler = new StubHttpMessageHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksumsText, Encoding.UTF8, "text/plain")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(tamperedBytes)
                };
            });

            var launched = false;
            var service = new AppUpdateService(
                httpClient: new HttpClient(handler),
                processPathProvider: () => installedExe,
                currentVersionProvider: () => "1.0.0",
                processStarter: _ => launched = true);

            var updateInfo = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0"), "1.0.0")!;
            var result = await service.DownloadAndVerifyUpdateAsync(updateInfo);

            Assert.False(result.Succeeded);
            Assert.False(result.ShouldExitApp);
            Assert.False(launched);
            Assert.Contains("SHA-256", result.Message);

            // Also verify missing SHA256SUMS.txt blocks execution cleanly without downloading the binary.
            var noChecksumsInfo = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0", includeChecksums: false), "1.0.0")!;
            var missingResult = await service.DownloadAndVerifyUpdateAsync(noChecksumsInfo);
            Assert.False(missingResult.Succeeded);
            Assert.False(launched);
            Assert.Contains("SHA256SUMS.txt", missingResult.Message);
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ViewModels_SilentCheck_BannerLifecycle_AndScheduleWindowManualCheckPersistSettings()
    {
        var tempDir = CreateTempDir();
        try
        {
            var portableExe = Path.Combine(tempDir, "AppProof.exe");
            File.WriteAllBytes(portableExe, [1, 2, 3]);

            var portableBytes = Encoding.UTF8.GetBytes("VERIFIED-PORTABLE-1.1.0");
            var portableHash = ComputeSha256Hex(portableBytes);
            var checksumsText = $"{portableHash}  AppProof-Portable-1.1.0-x64.exe\n";

            var apiCallCount = 0;
            var handler = new StubHttpMessageHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
                {
                    apiCallCount++;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(BuildSampleReleaseJson("v1.1.0"), Encoding.UTF8, "application/json")
                    };
                }

                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksumsText, Encoding.UTF8, "text/plain")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(portableBytes)
                };
            });

            var runner = new DummyProcessRunner();
            var settingsService = new SettingsService(tempDir);
            settingsService.SaveSettings(new AppSettings { AutoScanOnStartup = false, AutoCheckAppUpdates = true });
            var ts = new TaskSchedulerService(runner);
            var cleanup = new CleanupService(ts, settingsService);
            var updateService = new AppUpdateService(
                httpClient: new HttpClient(handler),
                processPathProvider: () => portableExe,
                currentVersionProvider: () => "1.0.0",
                processStarter: _ => { });

            var mainVm = new MainViewModel(
                new WinGetService(runner),
                settingsService,
                ts,
                cleanup,
                appUpdateService: updateService);

            Assert.False(mainVm.IsAppUpdateBannerVisible);

            await mainVm.CheckForAppUpdatesSilentlyAsync();
            Assert.Equal(1, apiCallCount);
            Assert.True(mainVm.IsAppUpdateBannerVisible);
            Assert.Contains("v1.1.0", mainVm.AppUpdateBannerTitle);
            Assert.Equal("Download update", mainVm.AppUpdatePrimaryButtonText);
            Assert.NotNull(settingsService.LoadSettings().LastAppUpdateCheckUtc);

            // Dismissing hides the banner
            mainVm.DismissAppUpdateBannerCommand.Execute(null);
            Assert.False(mainVm.IsAppUpdateBannerVisible);

            // Dismissing keeps HasAvailableAppUpdate true (for gear dot) while hiding banner
            Assert.True(mainVm.HasAvailableAppUpdate);

            // Manual check from SettingsViewModel persists AutoCheckAppUpdates immediately and notifies MainViewModel to show banner again
            var settingsVm = new SettingsViewModel(
                settingsService,
                mainVm.Settings,
                updateService,
                mainVm.AvailableAppUpdate,
                onAppUpdateFound: mainVm.ApplyDetectedAppUpdate);

            settingsVm.AutoCheckAppUpdates = false;
            Assert.False(settingsService.LoadSettings().AutoCheckAppUpdates);

            await settingsVm.CheckAppUpdateNowAsync();
            Assert.Equal(2, apiCallCount);
            Assert.True(settingsVm.HasDetectedAppUpdate);
            Assert.True(mainVm.IsAppUpdateBannerVisible);

            await settingsVm.ApplyAppUpdateAsync();
            Assert.True(File.Exists(Path.Combine(tempDir, "AppProof-v1.1.0.exe")));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void WpfVisualTree_MainWindowGearAndBanner_AndSettingsWindow_RenderWithoutClippingOrBindingErrors()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                var runner = new DummyProcessRunner();
                var settingsService = new SettingsService(tempDir);
                settingsService.SaveSettings(new AppSettings { AutoScanOnStartup = false, AutoCheckAppUpdates = false });
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settingsService);
                var updateService = new AppUpdateService(currentVersionProvider: () => "1.0.0");

                var mainVm = new MainViewModel(
                    new WinGetService(runner),
                    settingsService,
                    ts,
                    cleanup,
                    appUpdateService: updateService);

                var mainWindow = new MainWindow(mainVm)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0
                };

                mainWindow.Show();
                try
                {
                    mainWindow.UpdateLayout();

                    var banner = mainWindow.FindName("AppUpdateBannerBorder") as Border;
                    Assert.NotNull(banner);
                    Assert.Equal(Visibility.Collapsed, banner!.Visibility);

                    // Activate update banner and verify clean layout
                    var detected = AppUpdateService.ParseReleaseJson(BuildSampleReleaseJson("v1.1.0"), "1.0.0")!;
                    mainVm.ApplyDetectedAppUpdate(detected);
                    mainWindow.UpdateLayout();

                    Assert.Equal(Visibility.Visible, banner.Visibility);
                    Assert.True(banner.ActualHeight >= 40, $"Expected visible update banner height >= 40, got {banner.ActualHeight:F1}");

                    foreach (var btnName in new[] { "BannerOpenReleaseButton", "BannerApplyUpdateButton", "BannerDismissButton" })
                    {
                        var btn = mainWindow.FindName(btnName) as Button;
                        Assert.NotNull(btn);
                        var rightEdge = btn!.TranslatePoint(new Point(btn.ActualWidth, 0), banner).X;
                        Assert.True(rightEdge <= banner.ActualWidth + 0.5, $"{btnName} clipped outside banner ({rightEdge:F1} > {banner.ActualWidth:F1})");
                    }

                    // Verify compact top-right Settings gear button & update dot
                    var gearBtn = mainWindow.FindName("SettingsToolbarButton") as Button;
                    Assert.NotNull(gearBtn);
                    Assert.True(gearBtn!.ActualWidth >= 36);
                    var gearDot = mainWindow.FindName("SettingsUpdateIndicatorDot") as UIElement;
                    Assert.NotNull(gearDot);
                    Assert.Equal(Visibility.Visible, gearDot!.Visibility);

                    // Dismiss banner and verify it collapses cleanly while gear dot stays visible
                    mainVm.DismissAppUpdateBannerCommand.Execute(null);
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, banner.Visibility);
                    Assert.Equal(Visibility.Visible, gearDot.Visibility);

                    // Verify dedicated SettingsWindow renders AppProof-updates section cleanly without clipping
                    var settingsVm = new SettingsViewModel(
                        settingsService,
                        mainVm.Settings,
                        updateService,
                        detected);

                    var settingsWindow = new SettingsWindow(settingsVm)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Opacity = 0
                    };

                    settingsWindow.Show();
                    try
                    {
                        settingsWindow.UpdateLayout();
                        var section = settingsWindow.FindName("AppUpdatesSectionBorder") as Border;
                        Assert.NotNull(section);

                        var actionsGrid = settingsWindow.FindName("AppUpdateActionsGrid") as Grid;
                        Assert.NotNull(actionsGrid);
                        var actionsBottom = actionsGrid!.TranslatePoint(new Point(0, actionsGrid.ActualHeight), section!).Y;
                        Assert.True(actionsBottom <= section.ActualHeight - 4, $"SettingsWindow action buttons clip vertically ({actionsBottom:F1} > {section.ActualHeight:F1})");

                        foreach (var btnName in new[] { "CheckAppUpdateButton", "ApplyAppUpdateButton", "OpenAppReleaseButton" })
                        {
                            var btn = settingsWindow.FindName(btnName) as Button;
                            Assert.NotNull(btn);
                            var right = btn!.TranslatePoint(new Point(btn.ActualWidth, 0), section).X;
                            Assert.True(right <= section.ActualWidth - 4, $"{btnName} clips horizontally ({right:F1} > {section.ActualWidth:F1})");
                        }
                    }
                    finally
                    {
                        settingsWindow.Close();
                    }

                    Assert.Empty(bindingListener.Errors);
                }
                finally
                {
                    mainWindow.Close();
                }
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                CleanupTempDir(tempDir);
            }
        });
    }
}
