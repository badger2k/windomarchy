# winomarchy-komorebi

An [Omarchy](https://omarchy.org)-style tiling desktop for **Windows 11**, built on
[komorebi](https://github.com/LGUG2Z/komorebi), with all of Omarchy's themes one keypress away
(default: the community theme [Mechanoonna](https://github.com/HANCORE-linux/omarchy-mechanoonna-theme)).

> The main edition is now [winomarchy](https://github.com/badger2k/winomarchy), the same desktop on GlazeWM.

One script sets up a fresh PC: it installs every dependency with winget, writes all configs, and starts the desktop.

## Install

Open a **normal** PowerShell window (not "Run as administrator"). winget asks for UAC itself where an installer needs it.

**From a clone / downloaded ZIP**

```powershell
.\install.cmd
```

(or double-click `install.cmd`)

**Straight from GitHub, no clone**

```powershell
irm https://raw.githubusercontent.com/badger2k/winomarchy-komorebi/main/install.ps1 | iex
```

> To install from a fork, set `$env:OMARCHY_KOMOREBI_REPO = 'owner/repo'` first.

Options (pass to `install.cmd` or `install.ps1`):

| Switch | Effect |
|---|---|
| `-Latest` | install the newest package versions instead of the tested pinned ones |
| `-Theme <name>` | theme to start with, e.g. `tokyo-night` (default: keep the current one, else `mechanoonna`) |
| `-SkipBrowserTheme` | don't ask for admin rights to theme Chrome / Brave / Chromium / Helium |
| `-SkipWallpaper` | keep your current wallpaper |
| `-SkipTaskbar` | don't auto-hide the Windows taskbar |
| `-SkipSquareCorners` | keep Windows 11's rounded window corners |
| `-SkipSpawnAtCursor` | keep Windows' default of opening new windows on the main monitor |
| `-SkipWorkspaceStrip` | use komorebi-bar's own workspace widget instead of the strip |
| `-KeepStartMenuKey` | let the Windows key on its own open Start again |
| `-KeepWindowsAnimations` | keep Windows' own window animations (komorebi's stay off) |
| `-UseMasir` | focus follows mouse with masir (tiled windows only) instead of Windows' own hover-to-activate |
| `-NoFocusFollowsMouse` | no focus follows mouse |
| `-NoStart` | configure everything but don't start it yet |

Re-running is safe: existing configs are backed up to `~\.omarchy-komorebi-backup\<timestamp>\` first.

## What gets installed

| Component | Purpose |
|---|---|
| komorebi 0.1.41 | tiling window manager + status bar |
| whkd 0.2.10 | hotkey daemon (Omarchy keybindings) |
| masir 0.1.2 | komorebi's focus follows mouse (only with `-UseMasir`; the default is Windows' own hover-to-activate) |
| Flow Launcher 2.1.4 | app launcher (Win+Space) |
| PowerShell 7 | shell used by whkd |
| Windows Terminal | terminal (if missing) |
| JetBrainsMono Nerd Font | UI font |

Versions are pinned because komorebi's config schema changes between releases; `-Latest` overrides this.

It also:

- generates komorebi + one bar per monitor (system tray on the first)
- installs the **theme switcher** (see [Themes](#themes))
- builds **OmarchyHelper** (`tools/OmarchyHelper.cs`), a small background helper (~40 MB RAM) that
tools/LauncherFocus.cs           helper: Flow Launcher opened with Win+Space gets the keyboard focus
  - turns off Windows 11's rounded window corners (DWM corner-preference API; no system files are patched)
  - opens new windows on the monitor under the mouse cursor, like Hyprland: new app windows are moved to the
    cursor's monitor while they are still hidden, so komorebi tiles them there directly (no flicker); if a window only gets positioned as it appears, komorebi is told to move it. Browsers such as
    Chrome, Brave and Firefox appear by "uncloaking", which komorebi files on its *focused* monitor, so the helper
    also points komorebi's focus at the cursor's monitor the moment a new window is created, and whenever the
    mouse is over an empty workspace
  - a newly opened window gets the focus and the cursor jumps onto it, e.g. a terminal opened with a shortcut
    (Settings > Windows > Jump to new windows)
  - Flow Launcher opened with Win+Space always gets the keyboard focus (Windows sometimes refuses it the
    foreground because the key press went to whkd)
  - draws the **workspace strip** on each bar: 1–5 always visible, 6–10 only while focused or holding
    windows; focused = filled accent box, with windows = subtle box, empty = dim number; click to switch
    (komorebi-bar's own widget can't do this, so the bar's left side is left empty for the strip)
  - stops the **Windows key on its own** from opening Start (Win+... shortcuts work as before; Start still opens with
    Ctrl+Esc or the Start button): a lone Win-up is replayed after an unassigned "mask" key, the AutoHotkey trick
  - **tiles windows komorebi missed**: komorebi decides only once, when a window appears, whether to tile it, so
    apps that show their window first and add the title bar a moment later (Grayjay and other CEF/Electron apps)
    stayed floating. If such an app window is in front for a second without being tiled, the helper asks komorebi
    to manage it (`komorebic manage`, so komorebi's own ignore and float rules still apply). Each window is tried
    once, and a window you untile with `komorebic unmanage` stays untiled. Turn off with `--no-auto-manage`
  - **keeps the bars running**: the bar with the system tray always sits on the display Windows calls the main
    display, the other bar gets the other monitor, and only as many bars run as there are monitors. komorebi numbers
    monitors in detection order, which changes when a display is switched off (e.g. Sunshine/Moonlight streaming with
    only one display active), so the monitor index in the bar configs is rewritten to match. Bars that crash (komorebi-bar
    can crash in the graphics driver when displays change) are restarted, and the bars are kept out of the taskbar.
    Turn off with `--no-bar-manager`
  - **Launcher on the bar**: a small app-grid icon at the far left of every bar opens Flow Launcher.
    Turn off in Settings > Bar
  - **CPU, sound and network on the bar**: a CPU gauge whose needle shows the load (click: Task Manager; it replaces
    komorebi-bar's own CPU widget), a volume widget (click: sound panel, right-click: mute, scroll: volume) and a
    network widget (Ethernet / Wi-Fi with signal; click: network panel), drawn in the theme colours.
    They sit among komorebi-bar's own widgets wherever you put them in Settings > Bar: each one keeps a blank
    placeholder widget in the bar config, and the helper draws over it (it finds the placeholder through
    Windows' UI Automation). Turn off with `--no-status` or in Settings > Bar
  - **Scrolling layout on several monitors**: komorebi parks the columns scrolled out of view next to the monitor, which
    puts them on top of the neighbouring display. The helper clips those windows (and their komorebi border) to their own
    monitor, so only what is on that monitor is drawn. Turn off with `--no-scroll-clip`
- opens Flow Launcher on the monitor under the cursor
- turns off komorebi's "mouse follows focus", so the cursor never jumps between monitors
- writes the **German weekday** into the bar each day (komorebi-bar only knows English day names): OmarchyHelper
  does it at midnight, a scheduled task is the fallback
- turns off all window animations: komorebi's movement animations and Windows' open/close/minimize animations
- leaves games alone: komorebi and the helper ignore anything installed under `steamapps\common`, Epic Games,
  GOG, Xbox, Riot, EA, Ubisoft or Rockstar game folders, plus the Moonlight streaming client, so they keep their own resolution and fullscreen
- auto-hides the Windows taskbar and enables autostart for everything

## Settings

**Win+Alt+Space** opens Winomarchy Settings (`tools/OmarchySettings.cs`), a keyboard-friendly menu in the theme colours,
modelled on Omarchy's menu and its Super+Ctrl panels:

| Page | What you can change |
|---|---|
| Bar | which widgets show, and where (left / center / right, order); bar height, font size, spacing |
| Tray | which icons the system tray on the bar shows: per app, and Windows' own sound, network, battery and Bluetooth icons one by one (hidden ones sit behind the tray's arrow) |
| Windows | gaps between windows and at the screen edge, window border, mouse follows focus, jump to new windows, animations, focus follows mouse: Windows' own (default; hover to activate, also floating windows) or masir (komorebi's, tiled windows only), hide the cursor when the mouse is idle (off by default) |
| Workspaces | tiling layout per monitor and workspace; tiling on / off per workspace (saved in `komorebi.json`, so it is remembered) |
| Keybindings | every whkd shortcut: search, change, add (pick an action or a program, or type a command), remove, restore the original |
| Sound | output / input volume and mute, default output and input device |
| Network | connection status, Wi-Fi networks (connect with a password, disconnect) |
| Themes | apply a theme, next wallpaper |
| System | reload / pause / retile, restart hotkeys, bars or the helper, open the config files |

Changes are saved straight away to `komorebi.json`, the bar configs and `whkdrc` (the first keybinding change keeps
a copy as `whkdrc.bak`). **Win+Ctrl+A** and **Win+Ctrl+W** open small sound and network panels at the top right,
like clicking the bar widgets; **Win+K** jumps to the keybindings. Wi-Fi scanning needs location access for desktop
apps (Windows Settings > Privacy & security > Location).

## Keybindings

| Keys | Action |
|---|---|
| Win+Space (or Alt+Space) | launcher |
| Win+Enter | terminal |
| Win+Shift+B / Win+Shift+Enter | Windows' current default browser (Win+Shift+Alt+B private window) |
| Win+Shift+F / N / M | Explorer / Notepad / Spotify |
| Win+Q / Win+W | close window (Windows' own Win+Q Search shortcut is turned off via `DisabledHotkeys`) |
| Win+T / Win+Shift+T | toggle floating / tiling on or off for this workspace (until komorebi restarts; Settings > Workspaces remembers it) |
| Win+F / Win+Ctrl+F | fullscreen / monocle |
| Win+J | flip split |
| Win+Arrows / Win+Shift+Arrows | focus / swap |
| Win+`-` / Win+`+` (Shift = vertical) | resize |
| Win+1…0 / Win+Shift+1…0 | workspace of the monitor under the mouse / move window there |
| Win+Shift+Alt+1…0 | send window silently |
| Win+Tab, Win+Shift+Tab, Win+Ctrl+Tab | next / previous workspace of the monitor under the mouse / last workspace |
| Win+Alt+Arrows, Win+Alt+G, Win+Alt+Tab | stack / unstack / cycle stack |
| Ctrl+Alt+Tab | next monitor |
| Win+Ctrl+Shift+Space | theme picker |
| Win+Ctrl+Space | next wallpaper of the current theme |
| Win+Alt+Space | Winomarchy Settings |
| Win+Ctrl+A / Win+Ctrl+W | sound / network panel |
| Win+K | keybindings (Windows' own Win+K Cast shortcut is turned off) |
| Win+Ctrl+Shift+R / P | reload komorebi / pause tiling |

## Themes

All of Omarchy's themes, plus Mechanoonna: Catppuccin, Catppuccin Latte, Ethereal, Everforest, Flexoki Light,
Gruvbox, Hackerman, Kanagawa, Lumon, Matte Black, Mechanoonna, Miasma, Nord, Osaka Jade, Retro 82, Ristretto,
Rose Pine, Tokyo Night, Vantablack, White.

**Win+Ctrl+Shift+Space** opens the picker: type to filter, arrows + Enter (or click) to apply, Esc to close.
From a terminal: `Set-OmarchyTheme.ps1 -Theme tokyo-night` (`-List`, `-NextBackground`, `-Reapply`), in
`%LOCALAPPDATA%\OmarchyTheme`. A theme applies to:

| What | How | When |
|---|---|---|
| komorebi borders, bar, workspace strip | colours in `komorebi.json` / `komorebi.bar*.json` | instantly |
| Windows Terminal | an `Omarchy` colour scheme set as default | instantly |
| Flow Launcher | generated `Omarchy.xaml` theme | instantly (Flow restarts) |
| wallpaper | the theme's Omarchy backgrounds, downloaded on first use to `Pictures\Wallpapers\<theme>` | instantly |
| Windows light / dark mode | light themes switch Windows (and apps that follow it) to light mode | instantly |
| Chrome, Brave, Brave Origin, Chromium, Helium | `BrowserThemeColor` policy, like Omarchy on Linux | instantly |
| Firefox, LibreWolf (also Zen, Floorp, Waterfox) | `userChrome.css` / `userContent.css` in every profile | next browser start |

Notes:

- **Chromium-based browsers** read the colour from a per-user policy. Windows only lets administrators create policy
  keys, so the installer asks for admin rights **once** (UAC) and gives your account write access to just these keys
  (`tools/Grant-BrowserPolicyAccess.ps1`). Like any policy, it makes the browser show
  "Managed by your organisation" and locks the browser's own theme setting while set.
- **Firefox / LibreWolf**: the theme is a stylesheet imported into your `userChrome.css` (your own rules there are
  kept); `user.js` gets `toolkit.legacyUserProfileCustomizations.stylesheets = true` so Firefox loads it.
- New Omarchy themes: run `tools/Update-ThemeList.ps1` to regenerate `themes/themes.json`.

## Files

```
install.ps1 / install.cmd        installer
config/komorebi.json             komorebi (monitors + bars filled in by the installer)
config/komorebi.bar.json         bar template (one copy per monitor)
config/whkdrc                    hotkeys ({{SPOTIFY}} filled in by the installer)
themes/themes.json               all themes: Omarchy colors.toml values + wallpaper URLs
flowlauncher/Omarchy.xaml.tpl    Flow Launcher theme template
firefox/omarchy-theme.css.tpl    Firefox / LibreWolf theme template
terminal/mechanoonna.json        Windows Terminal defaults (font, padding, opacity)
tools/Set-OmarchyTheme.ps1       applies a theme
tools/OmarchyThemes.cs           theme picker (Win+Ctrl+Shift+Space)
tools/Grant-BrowserPolicyAccess.ps1  one-time admin step for theming Chromium-based browsers
tools/Update-ThemeList.ps1       regenerates themes.json from Omarchy
tools/OmarchyHelper.cs           helper: square corners, spawn windows at the cursor, weekday
tools/WorkspaceStrip.cs          helper: workspace numbers on the bar
tools/WinKeyMask.cs              helper: Windows key alone doesn't open Start
tools/BarManager.cs              helper: bars on the right monitors, restarted after crashes, no taskbar button
tools/StatusWidgets.cs           helper: launcher, CPU, sound and network widgets on the bar
tools/ScrollingViewport.cs       helper: keeps windows of the Scrolling layout on their own monitor
tools/CursorHider.cs             helper: hides the mouse pointer while the mouse is idle (Settings > Windows)
tools/HoverFocus.cs              helper: keeps Windows' own focus follows mouse on (the default mode)
tools/BarOverlay.cs              helper: shared base of the bar overlays (finds the bars, theme colours)
tools/OmarchySettings.cs         settings menu and the sound / network panels (Win+Alt+Space)
tools/SystemApis.cs              volume, audio devices, Wi-Fi and network status (shared)
tools/Json.cs                    JSON reading / writing that keeps the config files tidy (shared)
tools/Open-DefaultBrowser.ps1    browser hotkeys: starts the browser currently set as default in Windows
tools/Set-BarWeekday.ps1         German weekday updater for the bar
```

## Uninstall

```powershell
komorebic stop --whkd --bar --masir; komorebic disable-autostart
Stop-Process -Name OmarchyHelper -ErrorAction SilentlyContinue
Remove-Item "$([Environment]::GetFolderPath('Startup'))\OmarchyHelper.lnk" -ErrorAction SilentlyContinue
Unregister-ScheduledTask 'komorebi-bar German weekday' -Confirm:$false
winget uninstall LGUG2Z.komorebi; winget uninstall LGUG2Z.whkd; winget uninstall LGUG2Z.masir; winget uninstall Flow-Launcher.Flow-Launcher
```

To remove the browser theming, delete the `BrowserThemeColor` value under
`HKCU\Software\Policies\Google\Chrome`, `...\BraveSoftware\Brave`, `...\Chromium` and `...\imput\Helium`, and the
`@import "omarchy-theme.css";` line from each Firefox/LibreWolf profile's `chrome\userChrome.css`.

Then turn the taskbar's auto-hide off again in *Settings → Personalization → Taskbar*.

## Licences

komorebi is free for personal use; [a commercial licence is required for use at work](https://lgug2z.com/software/komorebi).
Theme colours come from [Omarchy](https://github.com/basecamp/omarchy) (MIT); its wallpapers are downloaded from
there when a theme is first applied, not redistributed here. The Mechanoonna palette and wallpapers belong to their
author and are downloaded from [HANCORE-linux/omarchy-mechanoonna-theme](https://github.com/HANCORE-linux/omarchy-mechanoonna-theme).
