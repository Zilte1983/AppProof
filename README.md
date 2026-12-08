# AppProof

A lightweight, native Windows 11 desktop GUI wrapper for **WinGet**, built with **C# and .NET 10 WPF**.

AppProof is designed with zero external UI libraries, a calm deep ocean-blue and teal interface matched to its app icon, fixed non-shifting layouts, and silent scheduled update checks without keeping a background process running.

---

## Features

- **Async Update & Pin Scanning**
  - Runs `winget upgrade --include-pinned` and `winget pin list` asynchronously without spawning console windows.
  - Supports both English and Dutch WinGet output (including WinGet `v1.29+` table layouts) and automatically resolves truncated `…` / `...` package IDs via a temporary `winget export` file.
- **Stable-Only Filter**
  - Optional pre-release filter (enabled by default and shared with background checks) that hides `alpha`, `beta`, `rc`, `preview`, `prerelease`, `canary`, `nightly`, `dev`, and `insiders` packages.
- **Full 4-State Package Pinning**
  - Direct dropdown selector per row and right-click context menu supporting:
    - **Not pinned** (remove pin)
    - **Standard pin (`Pinning`)** — skipped during upgrades
    - **Block all updates (`Blocking`)**
    - **Major version gate (`Gating`)** — e.g. `2.*`
  - Dedicated **All Pins** window to inspect and remove any active WinGet pin (even for apps without pending updates).
- **Update Details Panel (`winget show`)**
  - Resizable side panel showing release date, scrollable multiline release notes, and quick links to the changelog and website, with in-memory caching and instant cancellation when switching rows.
- **Safe Sequential Updates**
  - Updates selected non-pinned apps one by one with a live animated progress bar, cancellation support, expandable live WinGet log, and post-update row locking.
  - Deliberately omits `--allow-reboot` to prevent unexpected system restarts, clearly reporting exit code `3010` when a reboot is needed later.
  - Includes a one-click **Restart as Administrator** option when elevated privileges are required.
- **Silent Scheduled Checks & Native Notifications**
  - Flexible Windows Task Scheduler integration (`AppProofCheck` — **Off**, **Daily**, **Weekly**, or **Monthly** at a chosen time, no admin rights required).
  - Runs silently via `--check-only`, caches results to `%AppData%\AppProof\last-scan.json`, and displays a single native Windows toast notification. Clicking the toast opens AppProof with the cached scan loaded immediately.
- **Clean Portable & Installer Support**
  - Ships as a single-file portable `AppProof.exe` with a built-in cleanup button (`--cleanup`) that removes the scheduled task, notification shortcut, and app settings.
  - Includes a per-user [Inno Setup script](installer/AppProof.iss) (`installer/AppProof.iss`) that automatically runs `AppProof.exe --cleanup` during uninstall.

---

## Requirements

- Windows 10 (19041+) or Windows 11
- [WinGet](https://learn.microsoft.com/windows/package-manager/winget/) (`winget.exe`)
- [.NET 10 SDK](https://dotnet.microsoft.com/) (for building from source) or [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/) (for running the framework-dependent single-file `AppProof.exe`)

---

## Build, Test & Publish

```powershell
# Build solution
dotnet build AppProof.sln

# Run unit & WPF workflow tests
dotnet test AppProof.sln

# Publish portable single-file executable
dotnet publish src/AppProof/AppProof.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

The compiled portable executable is written to:

```text
src\AppProof\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\AppProof.exe
```

---

## Command-Line Flags

| Flag | Description |
|---|---|
| `--check-only` | Runs a silent background scan using the saved beta filter, writes `%AppData%\AppProof\last-scan.json`, shows a native Windows toast if updates are found, and exits immediately. |
| `--cleanup` | Removes the `AppProofCheck` Windows Task Scheduler entry, toast notification shortcut, and `%AppData%\AppProof` settings/cache directory. |

---

## Project Structure

```text
AppProof/
├── Assets/                     # App icon source, transparent app.ico & app-icon.png
├── installer/AppProof.iss      # Per-user Inno Setup installer script
├── src/AppProof/
│   ├── Models/                 # Data models (updates, pins, details, settings, schedule)
│   ├── Services/               # WinGet runner/parser, beta filter, Task Scheduler, toast, cleanup
│   ├── ViewModels/             # MVVM view models & async commands
│   └── Views/                  # MainWindow, AllPinsWindow, ScheduleWindow
└── tests/AppProof.Tests/       # xUnit tests (parsers, filters, pin workflows, Task Scheduler XML)
```
