using AppProof.Models;
using AppProof.Services;
using Xunit;

namespace AppProof.Tests;

public class WinGetOutputParserTests
{
    [Fact]
    public void ParseUpgradeOutput_EnglishWithSpinnersAndTightColumns_ParsesAllRows()
    {
        var raw =
            "   - \r   \\ \r   | \rName                                                         Id                                     Version       Available     Source\r\n" +
            "--------------------------------------------------------------------------------------------------------------------------------------\r\n" +
            "Git                                                          Git.Git                                2.55.0.5      2.56.1.2      winget\r\n" +
            "Microsoft Visual C++ v14 Redistributable (x64) - 14.51.36247 Microsoft.VCRedist.2015+.x64           14.51.36247.0 14.52.37029.0 winget\r\n" +
            "2 upgrades available.\r\n";

        var items = WinGetOutputParser.ParseUpgradeOutput(raw);

        Assert.Equal(2, items.Count);
        Assert.Equal("Git", items[0].Name);
        Assert.Equal("Git.Git", items[0].Id);
        Assert.Equal("2.55.0.5", items[0].CurrentVersion);
        Assert.Equal("2.56.1.2", items[0].AvailableVersion);
        Assert.Equal("winget", items[0].Source);

        Assert.Equal("Microsoft.VCRedist.2015+.x64", items[1].Id);
        Assert.Equal("14.51.36247.0", items[1].CurrentVersion);
        Assert.Equal("14.52.37029.0", items[1].AvailableVersion);
    }

    [Fact]
    public void ParseUpgradeOutput_DutchHeaders_ParsesCorrectly()
    {
        var raw =
            "Naam                         Id                        Versie        Beschikbaar   Bron\n" +
            "---------------------------------------------------------------------------------------\n" +
            "Visual Studio Code           Microsoft.VisualStudioC…  1.95.0        1.96.2        winget\n" +
            "Node.js                      OpenJS.NodeJS.24          24.22.1       24.22.3       winget\n" +
            "2 upgrades beschikbaar.\n";

        var items = WinGetOutputParser.ParseUpgradeOutput(raw);

        Assert.Equal(2, items.Count);
        Assert.Equal("Visual Studio Code", items[0].Name);
        Assert.Equal("Microsoft.VisualStudioC…", items[0].Id);
        Assert.True(WinGetOutputParser.IsTruncatedId(items[0].Id));
        Assert.Equal("1.96.2", items[0].AvailableVersion);
        Assert.Equal("OpenJS.NodeJS.24", items[1].Id);
    }

    [Fact]
    public void ParsePinListOutput_SingleSpaceSeparatedHeadersFromWinGet129_ParsesAllPinTypes()
    {
        // Exact live output captured from WinGet v1.29.380 (single spaces between Source, Pin type, Pinned version).
        var rawGating =
            "Name                   Id                    Version  Source Pin type Pinned version\n" +
            "------------------------------------------------------------------------------------\n" +
            "Antigravity IDE (User) Google.AntigravityIDE 2.8.0    winget Pinning  \n" +
            "Git                    Git.Git               2.55.0.5 winget Gating   2.*\n";

        var pins = WinGetOutputParser.ParsePinListOutput(rawGating);

        Assert.Equal(2, pins.Count);
        Assert.Equal("Google.AntigravityIDE", pins[0].Id);
        Assert.Equal(PinType.Pinning, pins[0].PinType);
        Assert.Equal(string.Empty, pins[0].PinnedVersion);

        Assert.Equal("Git.Git", pins[1].Id);
        Assert.Equal(PinType.Gating, pins[1].PinType);
        Assert.Equal("2.*", pins[1].PinnedVersion);

        var rawBlocking =
            "Name                   Id                    Version  Source Pin type\n" +
            "---------------------------------------------------------------------\n" +
            "Antigravity IDE (User) Google.AntigravityIDE 2.8.0    winget Pinning\n" +
            "Git                    Git.Git               2.55.0.5 winget Blocking\n";

        var blockingPins = WinGetOutputParser.ParsePinListOutput(rawBlocking);

        Assert.Equal(2, blockingPins.Count);
        Assert.Equal(PinType.Pinning, blockingPins[0].PinType);
        Assert.Equal(PinType.Blocking, blockingPins[1].PinType);
    }

    [Fact]
    public void ResolveTruncatedId_MatchesPrefixFromExportJson()
    {
        var exportJson = """
        {
          "Sources": [
            {
              "Packages": [
                { "PackageIdentifier": "Microsoft.VisualStudioCode" },
                { "PackageIdentifier": "BlenderFoundation.Blender" }
              ]
            }
          ]
        }
        """;

        var exported = WinGetOutputParser.ParseExportPackageIds(exportJson);

        Assert.Equal("Microsoft.VisualStudioCode", WinGetOutputParser.ResolveTruncatedId("Microsoft.VisualStudioC…", exported));
        Assert.Equal("BlenderFoundation.Blender", WinGetOutputParser.ResolveTruncatedId("BlenderFoundation.Bl...", exported));
    }

    [Fact]
    public void ParseShowOutput_EnglishWithMultilineReleaseNotesAndIndentedReleaseDate()
    {
        var raw = """
            Found Git [Git.Git]
            Version: 2.56.1.2
            Homepage: https://gitforwindows.org/
            Release Notes:
              Changes since v2.56.1
              - Added feature A
              - Fixed bug B
            Release Notes Url: https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2
            Installer:
              Installer Type: inno
              Release Date: 2026-11-30
            """;

        var details = WinGetOutputParser.ParseShowOutput("Git.Git", "2.56.1.2", raw);

        Assert.Equal("2026-11-30", details.ReleaseDate);
        Assert.Equal("https://gitforwindows.org/", details.Homepage);
        Assert.Equal("https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2", details.ReleaseNotesUrl);
        Assert.Contains("Changes since v2.56.1", details.ReleaseNotes);
        Assert.Contains("- Added feature A", details.ReleaseNotes);
        Assert.Contains("- Fixed bug B", details.ReleaseNotes);
    }

    [Fact]
    public void ParseShowOutput_DutchFieldNames_ParsesCorrectly()
    {
        var raw = """
            Gevonden App [Vendor.App]
            Versie: 3.1.0
            Startpagina: https://example.com
            Opmerkingen bij de release:
              Eerste regel van release notes
              Tweede regel van release notes
            URL voor opmerkingen bij de release: https://example.com/changelog
            Installatieprogramma:
              Releasedatum: 2026-12-01
            """;

        var details = WinGetOutputParser.ParseShowOutput("Vendor.App", "3.1.0", raw);

        Assert.Equal("2026-12-01", details.ReleaseDate);
        Assert.Equal("https://example.com", details.Homepage);
        Assert.Equal("https://example.com/changelog", details.ReleaseNotesUrl);
        Assert.Contains("Eerste regel van release notes", details.ReleaseNotes);
        Assert.Contains("Tweede regel van release notes", details.ReleaseNotes);
    }
}
