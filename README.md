# AppProof

**Keep all your Windows apps safely up to date in one place — without ads, bloatware, or surprise restarts.**

AppProof checks your PC for available software updates, shows you what changed before installing, lets you freeze ("pin") apps you don't want touched, helps you roll back a bad update, and backs up your installed apps for an easy reinstall on a new PC. Under the hood it uses Microsoft's official Windows Package Manager (**WinGet**), packaged in a fast, lightweight Windows 11/10 desktop app built with **C# and .NET 10 WPF**.

### What can you do with AppProof?
- **Update apps in one click (or all at once):** Scan your PC, read release notes first, and update silently without unwanted reboots.
- **Stay in control of versions:** Hide beta/test builds, block updates for specific apps, or allow only safe minor updates (e.g. stay on `2.*`).
- **Undo bad updates & inspect errors:** Every update is logged with full diagnostics; if a new version breaks something, roll back safely to the previous version.
- **Back up & move to a new PC:** Save your installed apps to a single file (plus a checklist for non-WinGet software) and restore them automatically on a fresh Windows install.
- **Set it and forget it:** Schedule quiet background update checks with a Windows notification and automatic app-list backups — available in **English & Dutch** with 4 live-switching themes (**Ocean Dark**, **Ocean Glass**, **Midnight Obsidian**, and **Crystal Light**).

![AppProof Main Window](docs/screenshots/main-window.png)

---

## Themes

Switch live across all open windows between **Ocean Dark**, **Ocean Glass (Frosted)** *(native Windows 11 Acrylic translucency + specular sheen)*, **Midnight Obsidian**, and **Crystal Light**:

| Midnight Obsidian | Crystal Light |
| :---: | :---: |
| ![AppProof Midnight Obsidian](docs/screenshots/main-window-midnight.png) | ![AppProof Crystal Light](docs/screenshots/main-window-light.png) |

---

## Screenshots

| App List Backup & Selective Restore | Settings (Themes, Language & Self-Updates) |
| :---: | :---: |
| ![AppProof Backup & Restore](docs/screenshots/backup-window.png) | ![AppProof Settings](docs/screenshots/settings-window.png) |

| Update History & Guided Rollback | Scheduled Background Checks & Automatic Backups |
| :---: | :---: |
| ![AppProof History & Rollback](docs/screenshots/history-window.png) | ![AppProof Schedule](docs/screenshots/schedule-window.png) |

---

## Download & Installation Options

Each release provides **3 Windows x64 downloads** (plus `SHA256SUMS.txt`):

| File | Approx. Size | Best For |
|---|---:|---|
| **`AppProof-Setup-<version>-x64.exe`** *(Recommended)* | ~6 MB | Standard Windows installer (`C:\Program Files\AppProof`). Automatically detects whether `.NET 10 Desktop Runtime (x64)` is present and offers to install it via WinGet if missing. During uninstall, asks whether to keep or remove your settings and update history (`%AppData%\AppProof`). |
| **`AppProof-Portable-Standalone-<version>-x64.exe`** | ~69 MB | All-in-one portable executable with `.NET 10` bundled. Run directly from any folder or USB drive with zero extra runtime installations. |
| **`AppProof-Portable-<version>-x64.exe`** | ~25 MB | Lightweight portable executable for users who already have `.NET 10 Desktop Runtime (x64)` installed. |

---

## Features

- **Async Update & Pin Scanning**
  - Runs `winget upgrade --include-pinned` and `winget pin list` asynchronously without spawning console windows (with non-interactive stdin/timeout safeguards for reliable scanning on both Windows 11 and Windows 10).
  - Supports both English and Dutch WinGet output (including WinGet `v1.29+` table layouts) and automatically resolves truncated `…` / `...` package IDs via a temporary `winget export` file.
- **Stable-Only Filter**
  - Optional pre-release filter (enabled by default and shared with background checks) that hides `alpha`, `beta`, `rc`, `preview`, `prerelease`, `canary`, `nightly`, `dev`, and `insiders` packages.
- **Full 4-State Package Pinning**
  - Direct dropdown selector per row and right-click context menu supporting:
    - **Not pinned** (remove pin)
    - **Standard pin (`Pinning`)** — skipped during upgrades
    - **Block all updates (`Blocking`)**
    - **Major version gate (`Gating`)** — e.g. `2.*` (automatically allows minor/patch updates inside the mask while blocking major jumps outside it)
  - Dedicated **All Pins** window (**All pins** in the table action bar) to inspect and remove any active WinGet pin (even for apps without pending updates).
- **Update Details Panel (`winget show`) & "Ask AI" Pre-Update Risk Check**
  - Resizable side panel showing release date, scrollable multiline release notes, and quick links to the changelog and website, with in-memory caching and instant cancellation when switching rows.
  - **"Ask AI"** dropdown button builds a concise risk-assessment prompt from the selected package and fetched `winget show` release notes (cleanly truncated to 3,000 characters):
    - Always-available web options: **Open in Gemini**, **Open in Claude**, **Open in ChatGPT**, and **Copy prompt** (with retry-safe clipboard handling plus a silent, self-clearing Windows toast confirming *"Prompt copied — paste with Ctrl+V"* above the browser).
    - Optional local CLI detection via `where.exe` once on startup: if `claude`, `gemini`, or `codex` is installed, adds read-only/plan-mode terminal checks (`--permission-mode plan`, `--approval-mode=plan`, `--sandbox read-only`) launched via UTF-8 temp prompt files in PowerShell.
- **1-Click & Batch Updates with Inline Progress**
  - Dedicated table action bar directly above the updates list (**All / None** and **All pins** on the left; **As Admin** / passive **Admin** badge, **Update selected (X)**, and **Cancel** aligned above the `Status` column).
  - Dynamic `Status` column per row:
    - Calm status text (`Available`, `Waiting...`, `Pinned`) when idle.
    - Checking a single updatable app transforms its `Status` cell into a compact 1-click **Update** button (unchecking it or selecting 2+ apps switches cleanly back to calm text / batch mode via **Update selected (X)**).
    - During 1-click or batch updates, the active row displays an inline animated gradient progress bar with live phase text (`Downloading...`, `Verifying...`, `Installing...`), shifting smoothly row by row while queued items wait.
    - Completed updates display clear per-row badges (**`✓ Updated`**, **`Reboot needed`**, or a clickable **`Failed`** badge that opens the error details banner and live log).
  - Streams per-update diagnostic logs to `%AppData%\AppProof\logs\` with automatic crash-protection logging (`last-crash.log`), memory-safe output capping for multi-GB downloads, and plain-language explanations for common installer/WinGet error codes.
  - Deliberately omits `--allow-reboot` to prevent unexpected system restarts, clearly reporting exit code `3010` when a reboot is needed later.
- **Backup & Selective Restore (`Backup`)**
  - Two-tab backup & migration tool (`BackupWindow`) matching the main window layout (unified top search, filter toggles, integrated table action bar with **As Admin** + `--open-backup`, inline row progress & status badges, and collapsible **Live WinGet Log**):
    - **Tab 1 — Automatic (WinGet):** Scans installed WinGet apps, lets you hide system components/runtimes and choose latest vs. exact versions, exports a standard `winget import`-compatible JSON, or loads an existing backup JSON to selectively install apps on a fresh PC (logging every result to `history.json`).
    - **Tab 2 — Manual checklist:** Lists installed desktop apps not managed by WinGet (such as hardware drivers or standalone licensed software) and saves/copies a clean checklist alongside your JSON backup.
- **Update History (`history.json`) & Guided Rollback**
  - Automatically logs every completed update, backup install, and rollback to `%AppData%\AppProof\history.json` (ISO 8601 timestamp, versions, exit code, reboot flag, and error summary) with atomic writes and corrupt-file recovery.
  - Dedicated **History** window with instant search, its own **As Admin** restart button (`--open-history`), log folder shortcut, clear-with-confirmation, and a safe 4-step rollback workflow (`winget show --versions` check → explicit confirmation → two-step `winget uninstall` + `winget install --version` → offer blocking pin).
- **Silent Scheduled Checks & Automatic Backups (`Schedule`)**
  - Flexible Windows Task Scheduler integration (no admin rights required) with two dedicated tabs:
    - **Update check (`AppProofCheck` / `--check-only`):** Runs silently on a daily, weekly, or monthly schedule, caches results to `%AppData%\AppProof\last-scan.json`, and displays a single native Windows toast notification.
    - **Automatic backup (`AppProofBackup` / `--auto-backup`):** Automatically refreshes `appproof-backup.json` and `appproof-handmatig.txt` in a fixed backup folder on your chosen schedule.
- **Live-Switching Themes & Bilingual Interface (`Settings`)**
  - Switch live across all open windows between **Ocean Dark**, **Ocean Glass (Frosted)** (Windows 11 DWM Acrylic translucency + subtle specular sheen, with a clean fallback on Windows 10), **Midnight Obsidian**, and **Crystal Light** (automatic WPF Dark/Light mode).
  - Full **Dutch (`nl`) & English (`en`)** localization across all 6 windows, status badges, toast notifications, and *Ask AI* prompts (`Automatic` follows Windows UI language, or override manually with instant live switching and zero satellite DLLs).
- **Built-In Self-Update with SHA-256 Verification (`Settings`)**
  - Compact gear icon in the top-right toolbar opens **Settings** (`SettingsWindow`) with version/install-mode info, automatic 24-hour GitHub Releases check toggle, and manual check/update actions.
  - When a newer stable release is found, shows a subtle dismissible banner in the main window and an indicator dot on the gear icon.
  - Strictly validates trusted `https://` GitHub download URLs and verifies `SHA256SUMS.txt` before launching the installer (installed version) or saving the verified `.exe` and selecting it in Explorer (portable version).
- **Clean Portable & Installer Support**
  - Built-in cleanup (`--cleanup` / `--cleanup-keep-data`) that cleanly removes both scheduled tasks (`AppProofCheck`, `AppProofBackup`), the Windows notification shortcut, and (optionally) `%AppData%\AppProof`.
  - Standard Windows [Inno Setup script](installer/AppProof.iss) (`installer/AppProof.iss`) with automatic `.NET 10 Desktop Runtime` detection and user-friendly uninstall choice.

---

## Requirements

- Windows 10 (19041+) or Windows 11 (x64)
- [WinGet](https://learn.microsoft.com/windows/package-manager/winget/) (`winget.exe`)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/) — required only for the lightweight portable build (the smart installer checks and offers to install it automatically; the standalone portable bundles `.NET 10` directly)
- [.NET 10 SDK](https://dotnet.microsoft.com/) + [Inno Setup 6](https://jrsoftware.org/isinfo.php) (only for building from source / creating the installer)

---

## Build, Test & Release

```powershell
# Build solution
dotnet build AppProof.sln

# Run unit & WPF UI tests
dotnet test AppProof.sln -c Release /p:TreatWarningsAsErrors=true

# Build all 3 release downloads (Smart Installer, Standalone Portable, Lightweight Portable) + SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
```

All generated release artifacts are written to `dist\v<version>\`.

---

## Command-Line Flags

| Flag | Description |
|---|---|
| `--check-only` | Runs a silent background scan using the saved beta filter, writes `%AppData%\AppProof\last-scan.json`, shows a native Windows toast if updates are found, and exits immediately. |
| `--auto-backup` | Runs a silent background app-list backup into the configured fixed backup folder (`appproof-backup.json` + `appproof-handmatig.txt`) and exits immediately. |
| `--open-history` | Opens AppProof directly into the **History** window (loading `%AppData%\AppProof\last-scan.json` instead of blocking on a fresh scan) — used automatically when clicking **As Admin** inside History. |
| `--open-backup` | Opens AppProof directly into the **Backup** window — used automatically when clicking **As Admin** inside Backup & Restore. |
| `--cleanup` | Removes the `AppProofCheck` and `AppProofBackup` Windows Task Scheduler entries, toast notification shortcut, and `%AppData%\AppProof` settings/cache/history directory. |
| `--cleanup-keep-data` | Removes the scheduled tasks and toast notification shortcut while keeping `%AppData%\AppProof` (settings & update history). Used by the uninstaller when the user chooses to keep their data. |

---

## Disclaimer

AppProof is an independent graphical wrapper around **Microsoft WinGet** (`winget.exe`). All software packages, manifests, and installers are provided by their respective third-party publishers and WinGet repositories — not by AppProof.

- **Use at your own risk:** Installing updates, restoring backups, or performing rollbacks (which uninstall the current version and reinstall a previous one) is performed at your own responsibility. Neither AppProof nor its authors can be held liable for broken installations, incompatible upgrades, lost application settings, or data loss caused by third-party installers or WinGet packages.
- **Back up critical settings:** Before major upgrades or rollbacks of important software, consider backing up important project files and application configurations. Use the built-in **Release Notes**, **Pinning**, **Backup**, and **Ask AI** tools to review changes beforehand.
- **AI risk checks are informational only:** Any summary or recommendation generated via external AI assistants (Gemini, Claude, ChatGPT, or local CLIs) is purely an informational aid and comes with no guarantee of accuracy.

---

## Project Structure

```text
AppProof/
├── Assets/                     # Transparent app.ico & app-icon.png
├── docs/screenshots/           # Application screenshots used in README
├── installer/AppProof.iss      # Smart Inno Setup 6 installer script (Program Files)
├── scripts/build-release.ps1   # Release script (3 executables + SHA256SUMS.txt)
├── src/AppProof/
│   ├── Helpers/                # Attached WPF behaviors (smooth DataGrid resizing), Tr markup extension & Win11 DWM backdrop helper
│   ├── Localization/           # Embedded Dutch (Strings.nl.xaml) & English (Strings.en.xaml) dictionaries (zero satellite DLLs)
│   ├── Models/                 # Data models (updates, pins, details, settings, language, theme, schedule, history, backup, self-update, local AI CLI)
│   ├── Services/               # WinGet runner/parser, backup, self-update, localization, theme switcher, AI assistant, history, clipboard, elevation, beta filter, Task Scheduler, toast, cleanup
│   ├── Themes/                 # Central AppProofTheme.xaml + Palettes/ (OceanDark, OceanGlass, MidnightObsidian, CrystalLight)
│   ├── ViewModels/             # MVVM view models & async commands
│   └── Views/                  # MainWindow, BackupWindow, HistoryWindow, ScheduleWindow, SettingsWindow, AllPinsWindow
└── tests/AppProof.Tests/       # xUnit tests (parsers, filters, backup, self-update/SHA-256, AI assistant, history/rollback, pin workflows, localization, multi-theme, WPF visual-tree tests)
```

---

## License

AppProof is open-source software licensed under the [MIT License](LICENSE).
