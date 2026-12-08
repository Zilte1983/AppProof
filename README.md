# AppProof

Een lichte, native Windows 11 desktop-app (C#, .NET 10 WPF) als overzichtelijke GUI-schil rondom **WinGet**.

## Kenmerken
- **Native Windows 11 Fluent UI** (`ThemeMode="System"`), zonder externe UI-libraries.
- **Updates & pins scannen** (`winget upgrade --include-pinned` + `winget pin list`) met tweetalige (NL/EN) kolomdetectie en automatische aanvulling van afgebroken Package ID's.
- **Stabiele versies filteren** met opgeslagen bèta-/testversiefilter.
- **Vastpinnen** inclusief normale pin (`Pinning`), harde blokkade (`Blocking`) en hoofdversie-pin (`Gating`, bijv. `2.*`), plus overzicht van alle actieve pins.
- **Detailpaneel** met release notes, releasedatum, changelog- en website-links via `winget show`.
- **Veilig updaten** zonder automatische herstarts (geen `--allow-reboot`), sequentieel en annuleerbaar, met live WinGet-log.
- **Stille achtergrondchecks** via Windows Taakplanner (Dagelijks / Wekelijks / Maandelijks + eigen tijdstip) en native Windows-meldingen zonder draaiend achtergrondproces.

## Bouwen

Vereisten: [.NET 10 SDK](https://dotnet.microsoft.com/) en Windows 10/11 met WinGet.

```powershell
dotnet build
dotnet test
dotnet publish src/AppProof/AppProof.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```
