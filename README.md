# Quick Sweep

A small Windows tray utility that answers one question without opening anything: **"is my PC OK right now, and was it OK during that game?"**

Task Manager does not show CPU temperature, hides where memory really goes and says nothing after a game ends. Quick Sweep puts the CPU and GPU temperature as numbers on the tray icon, opens a compact panel when you click it, notices when a game is running and writes a short health summary when the game closes. It can also slow down background work (video encodes, builds, renders) while a game is short on CPU, GPU or RAM, and it has a careful disk cleaner.

It is written in C# on .NET 10 with WPF (no Electron, no web view). On the developer's PC it idles at about 12 MB of private memory and about 0.2 % of one CPU core. There is also a [Linux version](#linux), which needs considerably more memory.

![The tray flyout opening](docs/screenshots/flyout.gif)

| Flyout | Where did my RAM go | Disk cleaner |
|---|---|---|
| ![flyout](docs/screenshots/flyout.png) | ![memory](docs/screenshots/memory.png) | ![disk](docs/screenshots/disk.png) |

More pictures in [`docs/screenshots`](docs/screenshots): sessions, startup apps, audio, biggest folders (treemap), drive health, network, settings, and the tray icon at 16 to 32 px. All pictures were made with `--shots --demo`, which fills every page with sample data instead of real readings.

## What it does

**Tray icon and flyout**
- CPU temperature (top) and GPU temperature (bottom) drawn as numbers on the icon, coloured when warm or hot.
- One click opens: CPU temperature and load, GPU name, temperature, load, VRAM and fan (what is available depends on the GPU, see [Hardware support](#hardware-support)), RAM used and committed, free space on every fixed drive, uptime, and the five biggest memory users **grouped per app** (all browser processes are one row), each with a confirmed "End".
- It closes on click-away. The window is created once and kept hidden, so it opens instantly.

**Game awareness**
- A game is detected when a program from a Steam, Epic, GOG, Riot, Ubisoft, EA or Xbox library folder (or a folder you add) shows a real window, or when an unknown program holds the foreground in true fullscreen while the GPU is busy. In the second case the session also ends when the program has not been fullscreen for a minute, and a game from a library folder takes over at once. Nothing is special-cased for particular games.
- **Game Mode** slows background work only when the game needs the room. It is on by default and has one switch in the flyout and in Settings. While a game runs it watches the load; nothing is touched until the PC is overloaded **and** background work is part of it. Then it lowers that work to Idle (or Below Normal) priority. It never stops or kills anything, and never touches the game or the program you are looking at.
  - *Background work* is a list you can edit in Settings. The defaults are encoders (ffmpeg, HandBrake, x264, x265, ImageMagick), 3D and slicer tools (Blender, PrusaSlicer, Bambu Studio, Orca Slicer, Cura), build tools (MSBuild, CMake, Ninja, Cargo, rustc), headless Chrome, Chromium and Edge, busy script runtimes (node, bun, deno, python), and everything an AI coding agent such as Claude Code or Codex started (its builds, renders and browsers).
  - *Overloaded* means one of these limits is crossed for most of the last 12 seconds (all editable in Settings):

    | Signal | Default limit | Relieved by |
    |---|---|---|
    | Total CPU load | 85 % or more | lowering the CPU priority of background work |
    | GPU load | 95 % or more | lowering the GPU scheduling class of background processes that use the GPU (and their CPU priority) |
    | Available RAM | under 2 GB, or commit at 93 % with under 4 GB left | memory priority "very low", so Windows trims those pages first |
    | Game threads waiting for a core | 25 % or more of the game's runnable threads (with total CPU over 55 %) | CPU priority. This is a stand-in for frame time; real frame times need ETW or PresentMon, which Quick Sweep does not run. |

  - *Contributing* means the background work adds up to at least 5 % of the CPU (or GPU), or 500 MB of RAM for the RAM case. If nothing contributes, nothing is slowed.
  - Everything is put back when the game closes, or when the load has stayed calm for 90 seconds, followed by a 120 second cooldown so a borderline load cannot flap. If Quick Sweep is killed mid-game, the list is stored and restored at the next start.
  - Every action is written into that game's session summary, and there is at most one quiet notification per game. No sounds.
- **Game flag file.** While a game runs, `%ProgramData%\QuickSweep\public\gaming.json` exists (a plain, non-elevated run uses `%LOCALAPPDATA%\QuickSweep\public\gaming.json`): `{"game": "Some Game", "exe": "SomeGame.exe", "since": "2026-10-11T21:14:03+03:00", "pid": 4242}`. It is deleted when the game closes, at start-up and on exit, so it is never stale. Other programs can look for it and put off heavy work, for example in PowerShell: `if (Test-Path "$env:ProgramData\QuickSweep\public\gaming.json") { "wait" }`.
- **After-game summary** (one entry per game, the last 20 are shown on the Sessions page): duration, peak and average CPU and GPU temperature (when the GPU has a temperature sensor), peak loads, peak RAM and VRAM, whether anything throttled, router and internet ping spikes, and what Game Mode did. If the game had a ping spike or lost packets, one extra line gives the worst ping (value, time and whether it was the router or the internet) and the number of lost packets. Sessions under a minute are ignored.

**Alerts, only when something is really wrong** (never a sound, never repeated within three hours): CPU over 90 °C or GPU over 83 °C for a sustained stretch, low free space on C:, an app whose memory climbs steadily (a leak), Windows kernel memory ballooning while memory is also short (a large kernel pool with plenty of free RAM is only cache; the limits are in Settings), a drive that is failing or getting worse. A drive with old damage that has not grown, or a cable problem, shows as a quiet note in the flyout without a notification. Click an alert in the flyout to open the page that explains it. During a game they are held back and shown after it ends.

**Memory explained**: physical memory split into apps, Windows kernel, compressed, other, modified, standby cache and free, each with a plain-words description; committed memory against the commit limit; the biggest kernel pool users by tag (needs admin).

**Startup apps**: every Run-key and Startup-folder entry with its measured RAM cost and an on/off switch. It uses the same reversible StartupApproved keys as Task Manager's Startup tab; nothing is deleted.

**Audio**: switch the default output device and set per-app mixer levels. An app (or the device) sitting well below 100 % in the Windows mixer is flagged, with a "Set to 100 %" button.

**Disk cleaner**: a "safe to clean" list with sizes per category, and a sortable folder tree with a treemap. See the safety rules below.

**Drive health**: SMART status, wear, temperature, reallocated, pending and uncorrectable sectors, power-on time and written TB for SATA drives, and a comparison with the remembered baseline: a reallocated-sector count that has stayed the same is only a warning ("old damage, keep a backup"), a count that grows, or any pending or uncorrectable sector, is critical. Many interface (CRC) errors point at the SATA cable, not the drive: a warning, critical only while the count is still rising. NVMe and USB-bridged drives are listed, but their SMART is not read in this version.

**Network**: one ICMP packet every 3 seconds to your default gateway and to 1.1.1.1, with latency, loss, spikes and a verdict: your network, the internet, or neither. Each chart covers the last 10 minutes. Move the pointer over a chart to see the time (`HH:mm:ss`) and the exact latency of the nearest ping (or "lost"), with a marker line and a highlighted point. The chart is capped at 500 ms: a slower reply is drawn as a red arrow at the top edge, labelled with its real value, and the tooltip shows it in full. Above each chart: the current ping, the 10-minute peak and when it happened, the average, and the loss if there was any.

![Network page with a hover readout on each chart](docs/screenshots/network.png)

## Hardware support

**GPU.** Quick Sweep shows one GPU: the discrete one if there is one (integrated graphics only when nothing else is installed), and among several discrete cards the one with the most dedicated video memory. The card title shows its real name, for example "Radeon RX 580" or "RTX 3060". What it can read depends on the GPU:

| GPU | Temperature | Usage | VRAM | Fan | Read through |
|---|---|---|---|---|---|
| NVIDIA | yes | yes | yes | yes | NVML, part of the NVIDIA display driver |
| AMD Radeon | where the driver reports a sensor (core, else hot spot) | yes | yes | where reported | LibreHardwareMonitor (AMD's display library, user mode: no admin and no PawnIO needed), Windows counters as the cross-check |
| Intel Arc, Intel integrated | where the driver reports one (integrated graphics usually has none) | yes | dedicated memory | where reported | LibreHardwareMonitor, then Windows counters |
| any other GPU | no | yes | yes | no | Windows' GPU performance counters (the figures Task Manager shows), no admin |

A GPU without a readable temperature shows "--" with a small "no sensor" hint; its usage and VRAM still work, and Game Mode's GPU check, the tray tooltip and the after-game summary use them. The "GPU is running hot" alert needs a temperature. Usage from the Windows counters is the busiest 3D or compute engine of the adapter (processes added up per engine), the same figure Task Manager shows; NVIDIA's own figure counts any activity on the GPU and can read higher while video is being encoded.

If a GPU shows "no sensor" or numbers that look wrong, run `QuickSweep.exe --gpu-probe=gpu.txt` from a normal (not elevated) prompt. It writes what every source saw (adapters, each sensor LibreHardwareMonitor lists, the raw counters) and changes nothing. Settings > status shows which source supplies the temperature, usage and memory.

**CPU temperature and drive SMART** need administrator rights (see Install).

## Install

You need Windows 10 or Windows 11, 64-bit. Quick Sweep is developed and tested on Windows 11; Windows 10 should work but has had less testing.

1. Download the latest zip from the [Releases](../../releases) page and extract it anywhere.
2. Double-click **Install Quick Sweep.bat** and click **Yes** in the Windows permission prompt.
3. Answer the questions in the window that opens (press Enter to accept the defaults). When it is done, Quick Sweep is in the tray; Windows may put it in the overflow arrow first, so drag it onto the taskbar if you want it visible.

Windows SmartScreen may say "Windows protected your PC" the first time, because the program is not code-signed (a certificate costs money). The source is in this repository and the release zip is built by the workflow in `.github/workflows`, so you can check what you run or build it yourself.

**Why it asks for administrator rights.** CPU temperature lives in model-specific registers and PCI configuration space that normal programs cannot read, and drive SMART data needs raw disk access. Both need admin. So the installer registers a Windows scheduled task that starts Quick Sweep at logon with the highest privileges, hidden, with no permission prompt each time. Without admin, Quick Sweep still works, but the CPU temperature and drive health show as unavailable.

**What the installer does:**
1. Copies the program to `C:\Program Files\QuickSweep` (only administrators can change it, because the program runs elevated) and creates the data folder `C:\ProgramData\QuickSweep` (users can read it, only administrators and the system can write). Because the installer runs with administrator rights, it does not trust your environment variables: the folders come from Windows' own records, it refuses to install into a folder that non-administrators could write to (including a permission entry that only new files would inherit), writes a complete set of permissions to the install folder before copying (it replaces what was there instead of editing it, so no leftover entry survives), gives every copied file and folder the same set with Administrators as owner, one item at a time without following any junction or symbolic link, and checks each one afterwards, judges a data folder that already exists (any user can create `C:\ProgramData\QuickSweep` before the installer runs) before changing anything in it and renames it aside, never re-owning or deleting it, if its owner, permissions or contents are not administrators-only (and a folder that appears while the installer is creating its own is treated the same way: the folder is created in one step together with its permissions, and an "already exists" answer is never taken as success), tools and PowerShell modules are taken from the system folders only (it runs in Windows PowerShell 5.1, and runs itself again there if you started it from PowerShell 7), and after registering the task it reads it back to check that it points at the program below the real `Program Files`.
2. Installs the **.NET 10 Desktop Runtime** from Microsoft through `winget` if it is missing, after asking.
3. Installs the **PawnIO** driver through `winget` (`namazso.PawnIO`) if it is missing, after asking. Skip it with `install.ps1 -SkipSensorDriver`; the CPU temperature then shows as unavailable.
4. Registers the scheduled task `QuickSweep` and adds a Start-menu shortcut.
5. Starts Quick Sweep.

**About the PawnIO driver, honestly.** Reading CPU temperature needs code that runs in the Windows kernel, so a signed driver is unavoidable. [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), which Quick Sweep uses for the CPU, switched in 2025 from the old WinRing0 driver (which Windows Defender flags) to [PawnIO](https://pawnio.eu). PawnIO does not expose raw port and register access to every program; it loads small signed modules that do one job each. It is a third-party project that Quick Sweep does not control. It is installed only if you agree, it is not part of this repository, and `uninstall.ps1` removes it only if the installer put it there. NVIDIA GPUs are read through NVIDIA's NVML library (part of the NVIDIA display driver), AMD and Intel GPUs through LibreHardwareMonitor's display-driver access and Windows' GPU counters; none of these needs PawnIO or administrator rights.

## Privacy

- **No telemetry, no accounts, no update checks, no analytics.** Quick Sweep never uploads anything.
- The only network traffic is one small ping every 3 seconds to your default gateway and to `1.1.1.1`. Switch it off in Settings; Game Mode, the cleaner and everything else keep working.
- Everything it records (settings, game sessions, logs) stays in `C:\ProgramData\QuickSweep` on your PC. You can open that folder from Settings, and delete it any time.
- The installer downloads only through `winget`, from Microsoft's and the PawnIO publisher's packages, and only after asking.

## The disk cleaner's safety rules

The cleaner is built so that a mistake costs nothing.

- **Dry run is the default.** The switch stays on until you turn it off. A dry run does everything (measuring, safety checks, the confirmation list, the log) except the final delete.
- **Nothing is deleted unless you tick it and confirm.** The confirmation dialog lists the exact paths, sizes and how each is removed, and shows the total. Anything on the system drive needs a typed `DELETE`.
- **Recycle Bin where it makes sense.** Folders you add yourself go to the Recycle Bin. Pure caches (temp files, shader caches, package-manager caches) are deleted permanently, because moving them to the bin of the same drive would not free space. A switch in the dialog sends everything to the bin instead.
- **Hard protection list**, checked when an item is found and again right before it is touched, and also against everything inside a folder: the Windows folder (except `Temp`), `Program Files`, `ProgramData` (except named cache folders: NVIDIA downloads, Windows error reports), your Documents, Desktop, Pictures, Videos, Music, Downloads and OneDrive folders (wherever Windows says they are, so a Downloads folder you moved to another drive is protected there, and also in their default places under your profile), every `.git` folder, drive roots and whole-profile folders, UNC paths, short 8.3 names, paths with `..`, and any folder you add under **Protected folders** in Settings. A folder that contains a protected folder is refused as a whole. A protected-folder line has to be a full path (see Settings below); a relative path or a bare folder name could never match, so Settings flags it and it is ignored instead of silently protecting nothing.
- **Your folders are cleaned with your own rights, not with admin rights.** Quick Sweep normally runs elevated, but it does not delete in a place a normal program can write to (your Temp, browser and package caches, extra folders you added). For those it starts a small helper process with your own, non-elevated token, which deletes and reports back; if the helper cannot be started, nothing is deleted. A program running as you could otherwise swap a folder for a junction between the safety check and the delete and make an elevated delete land somewhere else. The elevated side deletes only inside a short fixed list of system locations that need admin rights (`C:\Windows\Temp`, NVIDIA's download and shader-cache folders in `ProgramData`, Windows error reports), always permanently, and even there it deletes through handles: the parent folder is opened and verified once, every entry is opened relative to its parent and removed as the very object that was opened, and a junction or symlink is removed as a link and never entered.
- **Cache folders named by environment variables** (`PIP_CACHE_DIR`, `UV_CACHE_DIR`, `NUGET_PACKAGES`, `npm_config_cache`) are only offered when they are plain folders owned by you (or by Administrators) outside Windows, Program Files and ProgramData; anything else is ignored and noted in the log. Your Temp folder and profile come from Windows' profile records, not from the `TEMP` or `USERPROFILE` variables.
- **Never follows junctions or symlinks.** Walking, measuring and deleting stop at a link. A link inside a tree is removed as a link and its target is untouched; a path below a link is refused.
- **Flags recent changes.** Anything modified in the last 7 days is marked and never ticked automatically.
- **Windows-managed data** (Windows Update leftovers, `Windows.old`, setup logs) is only measured. The app offers to open Windows' own Disk Cleanup for them.
- **Every action is logged** in `deletions.log` in the data folder (time, mode, result, bytes, path).

Built-in categories: user and Windows temp files, browser caches, package-manager caches (npm, pnpm, Yarn, pip, uv, NuGet, Gradle), GPU shader caches, NVIDIA installer leftovers, and crash dumps and error reports. Each one says what it is, why it is safe and what regenerating costs. **Extra folders to scan** (empty by default) lets you add your own, for example build output of your projects; see below.

## Settings

Most things are in the Settings page. The file behind it is `settings.json` in the data folder; **Export settings** and **Import settings** in the Settings page copy it to and from a file you choose (an import changes only the keys that are in the file). The useful keys:

```json
{
  "ExtraGameFolders": ["D:\\Games"],
  "BackgroundProcesses": ["ffmpeg", "blender", "mytool"],
  "ScriptRuntimes": ["node", "python"],
  "AgentApps": ["claude", "codex"],
  "ExtraScanFolders": [
    { "Pattern": "D:\\Projects\\*\\build", "Label": "Build output", "IdleDays": 0 },
    { "Pattern": "D:\\Projects\\**\\node_modules", "Label": "node_modules", "IdleDays": 30 }
  ],
  "ProtectedFolders": ["D:\\Important", "D:\\Projects\\**\\src"],
  "CpuAlertC": 90, "GpuAlertC": 83, "LowSpaceGb": 10
}
```

In a folder pattern, `*` stands for part of one folder name, `?` for exactly one character, `**` for any number of folders, and a few well-known variables work (`%LOCALAPPDATA%`, `%APPDATA%`, `%USERPROFILE%`, `%TEMP%`, `%ProgramData%`, `%SystemRoot%`, `%ProgramFiles%`); they are filled in from Windows' own records, not from the environment, so a changed variable cannot point the cleaner somewhere else. `IdleDays` offers a folder only when nothing in it has changed for that many days. Matches are offered as separate items, go to the Recycle Bin, and the protection list still wins. **Protected folders** need full paths (a drive letter first, or `*:` for any drive): a relative path, a bare folder name, a network path, a `..` or an unknown `%variable%` is ignored and flagged in Settings, and a valid line that matches no folder right now gets a note (it will protect the folder if it appears later).

## Uninstall

Open PowerShell as administrator in the extracted folder and run `.\uninstall.ps1`. It removes the scheduled task, the shortcut, the program files and (unless you pass `-KeepData`) the data folder (a junction or symbolic link is removed as a link and never followed; a data folder that is not administrators-only, and the per-user folder `%LOCALAPPDATA%\QuickSweep` that a plain run may have created, are left in place and named on screen, because nothing is deleted as an administrator inside a folder a normal program can write to), and it removes the PawnIO driver only if `install.ps1` installed it (`-KeepSensorDriver` leaves it).

## Linux

Quick Sweep for Linux is a second program in this repository (`src/QuickSweep.Linux`, Avalonia instead of WPF) with the same pages, the same look and the same words where the thing is the same.

**What it needs.** A 64-bit Intel or AMD PC, glibc 2.27 or newer (musl distributions such as Alpine are not supported) and a graphical session with X11 or XWayland. No .NET and no root: the download carries its runtime and the program runs as you. It also needs libX11, libICE, libSM, libXrandr, libXi, libXcursor, fontconfig and libstdc++, which every desktop has; `install.sh` checks for them and prints the command for your package manager (dnf, apt, pacman, zypper, xbps, emerge, apk) when one is missing.

**Install.** Download [`QuickSweep-linux-x64-1.0.6.tar.gz`](../../releases/download/linux-v1.0.6/QuickSweep-linux-x64-1.0.6.tar.gz) (on the [Releases](../../releases) page the Linux versions are the ones called "Quick Sweep for Linux"), extract it, open a terminal in its folder and run `./install.sh`. Or all of it in a terminal:

```sh
tar -xzf QuickSweep-linux-x64-1.0.6.tar.gz
cd QuickSweep-linux-x64-1.0.6
./install.sh
```

It copies the program to `~/.local/share/quicksweep`, adds the menu entry and icons, links `~/.local/bin/quicksweep`, asks whether to start at login (`--yes` and `--no-autostart` answer for a script) and starts it. Nothing outside your home folder is changed.

**Update.** Run `install.sh` from the newer download. The running copy (and anything a module runs from the program folder) is stopped and replaced; your settings, installed modules and the start-at-login choice stay.

**Uninstall.** `~/.local/share/quicksweep/app/uninstall.sh`. It asks whether to delete your settings and history too (`--delete-settings` or `--keep-settings` for a script).

**Tray.** KDE, Cinnamon, XFCE, MATE, LXQt, Ubuntu and bars such as Waybar show the two temperatures in the tray and open the panel on a click. Plain GNOME has no tray: Quick Sweep is then an ordinary window, and closing it quits unless you tick "keep running" in Settings. For a tray icon on GNOME add the extension "AppIndicator and KStatusNotifierItem Support".

**What is different from Windows.**

- There is no Audio page and no Game Mode: desktops have the first and Feral GameMode does the second properly.
- CPU temperature comes from the kernel's sensor drivers. When none is loaded, Settings names the one to load (`sudo modprobe k10temp` for AMD, `coretemp` for Intel).
- NVIDIA graphics are read through NVML; AMD and Intel through what their kernel drivers publish (how much each gives differs).
- Drive health, NVMe included, comes from UDisks2, which most desktops have.
- Games are found by what starts them (Steam with Proton, Heroic, Lutris, Bottles, itch, Prism Launcher) or by the folder they are in; fullscreen windows are not guessed from, because Wayland does not list windows.
- Startup apps are your `~/.config/autostart` entries, the system's `/etc/xdg/autostart` ones (switched off with your own copy) and your systemd user services.
- Settings, history and the log are in `~/.local/state/quicksweep`.
- It uses much more memory than the Windows version: a .NET program with its own drawing needs about 100 MB of private memory on Linux.

**How far it is tested.** The program was installed, used and removed in KDE Plasma 6, Cinnamon and GNOME sessions without a monitor, and installed on Ubuntu, Debian, Fedora, Arch, openSUSE, AlmaLinux and Linux Mint. It has not been used for long on many real PCs yet: if a temperature, a drive or a game is missing on yours, please open an [issue](../../issues) with your distribution, desktop and hardware.

**What needs root is only shown.** The disk cleaner measures the package caches (dnf, apt, pacman, zypper), the system journal, crash dumps, unused Flatpak runtimes and old snaps, and shows the command to copy. Quick Sweep never asks for your password and never runs it.

**Modules** work as on Windows: a module is one DLL in `~/.local/share/quicksweep/app/modules` that references `src/QuickSweep.Linux`. `tools/package-linux.ps1 -Module <project>` builds it into the download, and `-Extra <folder>` adds a folder of the module's own files as `app/modules/<name>/`, programs and scripts in it executable. When that folder has an `uninstall.sh`, uninstalling runs it first, so a module can undo what it changed. Installed modules stay through updates.

**Build and test** (needs the .NET 10 SDK; packaging also needs PowerShell):

```sh
dotnet test tests/QuickSweep.Linux.Tests -c Release
pwsh tools/package-linux.ps1 -Version 1.0.6          # on Windows: .\tools\package-linux.ps1 -Version 1.0.6
packaging/linux/test-distros.sh release/QuickSweep-linux-x64-1.0.6.tar.gz   # install, run and remove it on other distributions (podman)
```

## Build from source

You need the .NET 10 SDK on Windows.

```powershell
dotnet build QuickSweep.slnx -c Release
dotnet test tests/QuickSweep.Tests -c Release --filter "Needs!=NonAdmin"   # the tests that do not depend on the account being a non-admin
.\build.ps1          # publishes the app to .\dist
.\install.ps1        # from an elevated PowerShell: installs what is in .\dist
```

**Testing.** The unit tests need no hardware and no installed copy. GitHub's hosted Windows runner works as an administrator, so the main CI step runs everything except the tests marked `Needs=NonAdmin` (they check what an ordinary account can and cannot do). A second, best-effort job creates a fresh local standard user on the runner and runs exactly those tests as that user; if the runner refuses to create or log on that account, the job reports a warning instead of failing the workflow, so treat those tests as possibly not run in CI. Locally, `dotnet test tests/QuickSweep.Tests -c Release` from a normal (non-elevated) prompt runs all of them. The tests for the installer scripts load the scripts' own functions in a child Windows PowerShell, also with a PowerShell-7-style module path inherited the way the workflow's `pwsh` step hands it down; the installer itself is never run by the tests.

The tests build their sandboxes under `%QUICKSWEEP_TEST_TMP%` (default: the temp folder). They include real NTFS junctions to prove that a link's target survives. `tests/e2e-security.ps1` runs an isolated `--dev` instance with a scratch data folder. `tests/e2e-game.ps1` starts a stand-in game and refuses to run unless you pass `-IUnderstandThisSlowsRealBackgroundWork`, because Game Mode would slow every real encoder, script and browser while it runs; use it on an idle test PC only.

Developer switches of the executable: `--shots=<dir>` renders every page to PNG without showing a window, add `--demo` to fill them with sample data (add `--gif` for the flyout animation frames), `--dump=<file>` writes the live readings, `--gpu-probe=<file>` writes what each GPU source sees (normal prompt only), `--clean-scan=<file>` runs the cleaner measurement read-only, `--dev` starts a separate instance next to an installed one, `--data=<folder>` gives that instance its own data folder (honored only together with `--dev` and never by an elevated process).

## Modules

A module is a DLL that adds one page of its own to the main window, so a page only you need does not have to go into the program. Quick Sweep without modules is the plain program; nothing is loaded and nothing changes.

- **Write one:** copy `tests/SampleModule`. A module is a class library with one public class that implements `IModule` (a key, a title and the page).
- **Install one:** build with `.\build.ps1 -Module <your project folder>` and run the installer, or, as an administrator, copy (not move) the DLL into `C:\Program Files\QuickSweep\modules`, then restart Quick Sweep. Modules you installed stay when you update the program. Delete the DLL to remove one.
- **Safety:** a module runs inside Quick Sweep with the same administrator rights, so only install one you trust. The installed program loads a DLL only when it and all folders above it belong to Administrators, SYSTEM or TrustedInstaller, nobody else can write there and no link is on the way. A module that fails is left out and named in the log.
- Modules load when the main window opens, so they cost nothing while Quick Sweep sits in the tray.

## Limits

- GPU temperature needs a sensor the driver exposes (NVIDIA; AMD and Intel where LibreHardwareMonitor sees one); usage and VRAM work on any GPU. Only one GPU is shown. NVMe SMART is not read.
- The CPU "throttled" flag is a heuristic (package temperature at the 95 °C level); the GPU flag comes from the driver's throttle reasons.
- Game detection is heuristic. If a launcher or tool is mistaken for a game, switch Game Mode off in the flyout (it only ever lowers priorities, and restores them).
- Windows balloon notifications have no buttons, so Game Mode has no action in its notification; its switch is in the flyout and Settings.

## For the security-minded

The installed instance runs elevated, so it never trusts a place a normal process can write to. Its state is in `C:\ProgramData\QuickSweep` (SYSTEM and Administrators full control, users read-only); the app re-checks owner, permissions and links at every start, refuses the folder if it is wrong, and opens every file there without following links and verifies it through the handle. The only user-writable input is a tiny request file (`open.txt` in `%LOCALAPPDATA%\QuickSweep`) that a launcher leaves next to a named event: it is capped at 64 bytes and may only say "open the main window", "toggle the flyout" or name one known page; anything else is ignored and logged, and there is no way to name a path or a command. The elevated instance also ignores `QUICKSWEEP_DATA` and `--data`, so nothing a user-level program sets can move its state folder, and it re-checks that folder at every start. See [SECURITY.md](SECURITY.md) to report a problem.

## License

[MIT](LICENSE). Bundled libraries and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). What changed in each version: [CHANGELOG.md](CHANGELOG.md).
