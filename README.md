# AppProof

A lightweight, native Windows 11 desktop GUI wrapper for **WinGet**, built with **C# and .NET 10 WPF**.

AppProof is designed with zero external UI libraries, a calm deep ocean-blue and teal interface matched to its app icon, fixed non-shifting layouts, 1-click and batch updates with inline row progress, pre-update AI risk checks, full update history with guided rollbacks, and silent scheduled update checks without keeping a background process running.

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
    - **Major version gate (`Gating`)** — e.g. `2.*` (automatically allows minor/patch updates inside the mask while blocking major jumps outside it)
  - Dedicated **All Pins** window to inspect and remove any active WinGet pin (even for apps without pending updates).
- **Update Details Panel (`winget show`) & "Ask AI" Pre-Update Risk Check**
  - Resizable side panel showing release date, scrollable multiline release notes, and quick links to the changelog and website, with in-memory caching and instant cancellation when switching rows.
  - **"Vraag AI"** dropdown button builds a concise risk-assessment prompt from the selected package and fetched `winget show` release notes (cleanly truncated to 3,000 characters):
    - Always-available web options: **Open in Gemini**, **Open in Claude**, **Open in ChatGPT**, and **Copy prompt** (with retry-safe clipboard handling plus a silent, self-clearing Windows toast confirming *"Prompt gekopieerd — plak met Ctrl+V"* above the browser).
    - Optional local CLI detection via `where.exe` once on startup: if `claude`, `gemini`, or `codex` is installed, adds read-only/plan-mode terminal checks (`--permission-mode plan`, `--approval-mode=plan`, `--sandbox read-only`) launched via UTF-8 temp prompt files in PowerShell.
- **1-Click & Batch Updates with Inline Progress**
  - Dedicated table action bar directly above the updates list (**Alles / Niets** on the left; **Als Admin** / passive **Admin** badge, **Update selectie (X)**, and **Annuleren** aligned above the `Status` column).
  - Dynamic `Status` column per row:
    - Calm status text (`Beschikbaar`, `Wachten...`, `Vastgepind`) when idle.
    - Checking a single updatable app transforms its `Status` cell into a compact 1-click **Update** button (unchecking it or selecting 2+ apps switches cleanly back to calm text / batch mode via **Update selectie (X)**).
    - During 1-click or batch updates, the active row displays an inline animated gradient progress bar with live phase text (`Downloaden...`, `Verifiëren...`, `Installeren...`), shifting smoothly row by row while queued items wait.
    - Completed updates display clear per-row badges (**`✓ Bijgewerkt`**, **`Herstart nodig`**, or **`Mislukt`** with error tooltip).
  - Deliberately omits `--allow-reboot` to prevent unexpected system restarts, clearly reporting exit code `3010` when a reboot is needed later.
  - Clean bottom status bar with highlighted completion/clipboard feedback and a clear `14px` overall progress bar.
- **Update History (`history.json`) & Guided Rollback**
  - Automatically logs every completed update and rollback to `%AppData%\AppProof\history.json` (ISO 8601 timestamp, versions, exit code, reboot flag, and error summary) with atomic writes and corrupt-file recovery.
  - Dedicated **Geschiedenis** window with instant search (app name / package ID), its own **Als Admin** restart button (reopening straight back into History via `--open-history`), log folder shortcut, clear-with-confirmation, and a safe 4-step rollback workflow:
    1. Checks WinGet version availability via `winget show --id <Id> --exact --versions` (including trailing `.0` tolerance such as `2.4.1.0` vs `2.4.1`).
    2. Displays an explicit confirmation dialog with the exact version jump and uninstall warning.
    3. Runs a clean two-step `winget uninstall` (without `--accept-package-agreements`) followed by `winget install --version <MatchedVersion>`, streaming all output to the live log and recording the rollback in `history.json`.
    4. Immediately offers to add a blocking pin (`winget pin add --blocking`) and refreshes the main list.
- **Silent Scheduled Checks & Native Notifications**
  - Flexible Windows Task Scheduler integration (`AppProofCheck` — **Off**, **Daily**, **Weekly**, or **Monthly** at a chosen time, no admin rights required).
  - Runs silently via `--check-only`, caches results to `%AppData%\AppProof\last-scan.json`, and displays a single native Windows toast notification. Clicking the toast opens AppProof with the cached scan loaded immediately.
- **Clean Portable & Installer Support**
  - Ships as a single-file portable `AppProof.exe` with a built-in cleanup button (`--cleanup`) that removes the scheduled task, notification shortcut, and app settings/history directory.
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
| `--open-history` | Opens AppProof directly into the **Geschiedenis** window (loading `%AppData%\AppProof\last-scan.json` instead of blocking on a fresh scan) — used automatically when clicking **Als Admin** inside History. |
| `--cleanup` | Removes the `AppProofCheck` Windows Task Scheduler entry, toast notification shortcut, and `%AppData%\AppProof` settings/cache/history directory. |

---

## Project Structure

```text
AppProof/
├── Assets/                     # App icon source, transparent app.ico & app-icon.png
├── installer/AppProof.iss      # Per-user Inno Setup installer script
├── src/AppProof/
│   ├── Models/                 # Data models (updates, pins, details, settings, schedule, history, local AI CLI)
│   ├── Services/               # WinGet runner/parser, AI assistant, history, clipboard, elevation, beta filter, Task Scheduler, toast, cleanup
│   ├── ViewModels/             # MVVM view models & async commands
│   └── Views/                  # MainWindow, AllPinsWindow, ScheduleWindow, HistoryWindow
└── tests/AppProof.Tests/       # xUnit tests (parsers, filters, AI assistant, history/rollback, pin workflows, Task Scheduler XML, Phase 7 WPF visual-tree & UX workflows)
```
