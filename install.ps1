<#
    winomarchy-komorebi: Omarchy-style tiling desktop for Windows 11
    ==============================================================
    komorebi (tiling WM) + whkd (hotkeys) + komorebi-bar, focus follows mouse (Windows' own, or masir)
    + Flow Launcher, with all Omarchy themes (picker on Win+Ctrl+Shift+Space); default "Mechanoonna".

    Run from a clone:      .\install.cmd            (or: powershell -ExecutionPolicy Bypass -File .\install.ps1)
    Run straight from GH:  irm https://raw.githubusercontent.com/badger2k/winomarchy-komorebi/main/install.ps1 | iex

    Run as your NORMAL user (not "Run as administrator"); winget asks for UAC itself
    where an installer needs it. Safe to re-run: existing configs are backed up first.

    Written for Windows PowerShell 5.1 (preinstalled), because PowerShell 7 is one of
    the things this script installs.
#>
param(
    # GitHub "owner/repo" to download the config files from when run via `irm | iex`.
    [string]$Repo = $(if ($env:OMARCHY_KOMOREBI_REPO) { $env:OMARCHY_KOMOREBI_REPO } else { 'badger2k/winomarchy-komorebi' }),
    [string]$Branch = 'main',
    # Install the newest package versions instead of the tested, pinned ones.
    [switch]$Latest,
    [switch]$SkipWallpaper,
    [switch]$SkipTaskbar,
    [switch]$SkipSquareCorners,
    # Keep Windows' default of opening new windows on the main monitor.
    [switch]$SkipSpawnAtCursor,
    # Use komorebi-bar's own workspace widget instead of the 1-5 + occupied workspace strip.
    [switch]$SkipWorkspaceStrip,
    # Theme to start with (see themes/themes.json), e.g. tokyo-night. Default: keep the current one, else mechanoonna.
    [string]$Theme = 'mechanoonna',
    # Don't ask for admin rights to theme Chrome / Brave / Chromium / Helium.
    [switch]$SkipBrowserTheme,
    # Keep Windows' default of opening Start when the Windows key is pressed on its own.
    [switch]$KeepStartMenuKey,
    # Keep Windows' own window animations (open/close fade, minimize/maximize).
    [switch]$KeepWindowsAnimations,
    # Focus follows mouse with komorebi's masir (tiled windows only) instead of Windows' own hover-to-activate.
    [switch]$UseMasir,
    # No focus follows mouse at all.
    [switch]$NoFocusFollowsMouse,
    # Configure everything but don't start komorebi & co. at the end.
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # makes Invoke-WebRequest much faster on 5.1
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Versions this config was tested with (komorebi's config schema changes between releases).
$Pinned = @{
    'LGUG2Z.komorebi'             = '0.1.41'
    'LGUG2Z.whkd'                 = '0.2.10'
    'LGUG2Z.masir'                = '0.1.2'
    'Flow-Launcher.Flow-Launcher' = '2.1.4'
}

$script:ThemeChosen = [bool]($PSBoundParameters -and $PSBoundParameters.ContainsKey('Theme'))
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false

# ----------------------------------------------------------------- helpers
function Write-Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Yellow }
function Write-Ok($msg)   { Write-Host "    $msg" -ForegroundColor DarkGray }
function Write-Note($msg) { Write-Host "    ! $msg" -ForegroundColor Magenta }

function Write-Utf8File([string]$Path, [string]$Text) {
    $dir = Split-Path $Path -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    [IO.File]::WriteAllText($Path, $Text, $Utf8NoBom)
}

function Read-Json([string]$Path) { Get-Content $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
function Write-Json([string]$Path, $Object) { Write-Utf8File $Path ($Object | ConvertTo-Json -Depth 50) }

function Set-Prop($Object, [string]$Name, $Value) {
    if ($Object.PSObject.Properties[$Name]) { $Object.$Name = $Value }
    else { $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value }
}

function Update-SessionPath {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' +
                [Environment]::GetEnvironmentVariable('Path', 'User') + ';' +
                "$env:LOCALAPPDATA\Microsoft\WindowsApps"
}

function Resolve-Exe([string]$Name, [string[]]$Candidates) {
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    foreach ($c in $Candidates) { if (Test-Path $c) { return $c } }
    throw "Could not find $Name after installation."
}

function New-Shortcut([string]$Path, [string]$Target, [string]$Arguments = '') {
    $ws = New-Object -ComObject WScript.Shell
    $lnk = $ws.CreateShortcut($Path)
    $lnk.TargetPath = $Target
    if ($Arguments) { $lnk.Arguments = $Arguments }
    $lnk.Save()
}

# ----------------------------------------------------------------- steps
function Get-RepoRoot {
    if ($PSScriptRoot -and (Test-Path (Join-Path $PSScriptRoot 'config\komorebi.json'))) { return $PSScriptRoot }

    # Running via `irm | iex`: fetch the rest of the repository.
    if ($Repo -like 'YOUR-GITHUB-USER/*') {
        throw "Set `$Repo at the top of install.ps1 (or `$env:OMARCHY_KOMOREBI_REPO = 'owner/repo') before running it via irm | iex."
    }
    Write-Step "Downloading $Repo ($Branch)"
    $tmp = Join-Path $env:TEMP ('omarchy-komorebi-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    $zip = Join-Path $tmp 'repo.zip'
    Invoke-WebRequest "https://github.com/$Repo/archive/refs/heads/$Branch.zip" -OutFile $zip -UseBasicParsing
    Expand-Archive -Path $zip -DestinationPath $tmp
    $root = Get-ChildItem $tmp -Directory | Select-Object -First 1
    if (-not $root -or -not (Test-Path (Join-Path $root.FullName 'config\komorebi.json'))) { throw "Downloaded archive doesn't look like this repository." }
    return $root.FullName
}

function Assert-Environment {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    if ((New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Please run this from a normal (non-administrator) PowerShell window. komorebi must run as your user; winget will ask for UAC where needed.'
    }
    $build = [Environment]::OSVersion.Version.Build
    if ($build -lt 22000) { Write-Note "Windows build $build detected. This setup targets Windows 11; square window corners and some visuals won't apply on Windows 10." }
}

function Install-Winget {
    Update-SessionPath
    if (Get-Command winget -ErrorAction SilentlyContinue) { return }
    Write-Step 'Setting up winget (App Installer)'
    # On a fresh Windows 11 install, App Installer is present but registers only after first login/Store update.
    try { Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe } catch { }
    Update-SessionPath
    if (Get-Command winget -ErrorAction SilentlyContinue) { return }

    $tmp = Join-Path $env:TEMP 'winget-bootstrap'
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    $deps = @(
        'https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx',
        'https://github.com/microsoft/microsoft-ui-xaml/releases/download/v2.8.6/Microsoft.UI.Xaml.2.8.x64.appx'
    )
    foreach ($u in $deps) {
        $f = Join-Path $tmp (Split-Path $u -Leaf)
        try { Invoke-WebRequest $u -OutFile $f -UseBasicParsing; Add-AppxPackage $f } catch { Write-Ok "dependency $(Split-Path $u -Leaf): $($_.Exception.Message)" }
    }
    $bundle = Join-Path $tmp 'winget.msixbundle'
    Invoke-WebRequest 'https://aka.ms/getwinget' -OutFile $bundle -UseBasicParsing
    Add-AppxPackage $bundle
    Update-SessionPath
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        throw 'winget is still unavailable. Install "App Installer" from the Microsoft Store, then re-run this script.'
    }
}

function Test-WingetInstalled([string]$Id) {
    $ErrorActionPreference = 'Continue'   # 5.1: redirected native stderr would otherwise throw
    $out = winget list --id $Id -e --accept-source-agreements --disable-interactivity 2>$null | Out-String
    return ($LASTEXITCODE -eq 0 -and $out -match [regex]::Escape($Id))
}

function Install-WingetPackage([string]$Id, [string]$Name) {
    if (Test-WingetInstalled $Id) { Write-Ok "$Name already installed"; return }
    $ErrorActionPreference = 'Continue'
    Write-Ok "installing $Name ..."
    $base = @('install', '--id', $Id, '-e', '--silent', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity')
    $version = $Pinned[$Id]
    if ($version -and -not $Latest) {
        $pinnedArgs = $base + @('--version', $version)
        winget @pinnedArgs | Out-Host
        if ($LASTEXITCODE -eq 0) { return }
        Write-Note "$Name $version not available (exit $LASTEXITCODE); trying the latest version instead."
    }
    winget @base | Out-Host
    # -1978335189 = APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE (already installed)
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189) { throw "winget could not install $Name (exit code $LASTEXITCODE)." }
}

function Install-Dependencies {
    Write-Step 'Installing dependencies with winget (UAC prompts may appear)'
    Install-WingetPackage 'Microsoft.PowerShell'          'PowerShell 7'
    if (-not (Get-AppxPackage -Name Microsoft.WindowsTerminal -ErrorAction SilentlyContinue)) {
        Install-WingetPackage 'Microsoft.WindowsTerminal' 'Windows Terminal'
    } else { Write-Ok 'Windows Terminal already installed' }
    Install-WingetPackage 'DEVCOM.JetBrainsMonoNerdFont' 'JetBrainsMono Nerd Font'
    Install-WingetPackage 'LGUG2Z.komorebi'              'komorebi'
    Install-WingetPackage 'LGUG2Z.whkd'                  'whkd'
    Install-WingetPackage 'LGUG2Z.masir'                 'masir'
    Install-WingetPackage 'Flow-Launcher.Flow-Launcher'  'Flow Launcher'
    Update-SessionPath
}

function Stop-Desktop {
    Write-Step 'Stopping running instances (if any)'
    $ErrorActionPreference = 'Continue'
    if (Get-Process komorebi -ErrorAction SilentlyContinue) { & $script:Komorebic stop --whkd --bar --masir 2>$null | Out-Null }
    Get-Process komorebi-bar, whkd, masir, Flow.Launcher, OmarchyHelper, OmarchySettings, OmarchyThemes, SquareCorners -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
}

function Backup-Existing {
    $script:BackupDir = Join-Path $HOME (".omarchy-komorebi-backup\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $files = @(Get-ChildItem $HOME -Filter 'komorebi*.json' -File -ErrorAction SilentlyContinue | ForEach-Object FullName) +
             @("$HOME\applications.json", "$HOME\.config\whkdrc", $script:WtSettings, "$env:APPDATA\FlowLauncher\Settings\Settings.json")
    $copied = 0
    foreach ($f in $files) {
        if ($f -and (Test-Path $f)) {
            New-Item -ItemType Directory -Force -Path $script:BackupDir | Out-Null
            Copy-Item $f (Join-Path $script:BackupDir ((Split-Path $f -Leaf) -replace '^settings\.json$', 'WindowsTerminal.settings.json'))
            $copied++
        }
    }
    if ($copied) { Write-Ok "backed up $copied existing file(s) to $script:BackupDir" }
}

function Install-KomorebiConfig([string]$Root) {
    Write-Step 'Writing komorebi, bar and hotkey configuration'
    Add-Type -AssemblyName System.Windows.Forms
    $monitorCount = [Math]::Max(1, [System.Windows.Forms.Screen]::AllScreens.Count)
    Write-Ok "$monitorCount monitor(s) detected"

    # applications.json: community fixes for apps that need special handling
    try { & $script:Komorebic fetch-app-specific-configuration | Out-Null } catch { }
    if (-not (Test-Path "$HOME\applications.json")) {
        Invoke-WebRequest 'https://raw.githubusercontent.com/LGUG2Z/komorebi-application-specific-configuration/master/applications.json' -OutFile "$HOME\applications.json" -UseBasicParsing
    }

    # bars: one per monitor; system tray only on the first
    $barPaths = @()
    for ($i = 0; $i -lt $monitorCount; $i++) {
        $bar = Read-Json (Join-Path $Root 'config\komorebi.bar.json')
        $bar.monitor.index = $i
        if ($i -gt 0) { $bar.right_widgets = @($bar.right_widgets | Where-Object { -not $_.PSObject.Properties['Systray'] }) }
        if ($SkipWorkspaceStrip) {
            # no OmarchyHelper strip: fall back to komorebi-bar's built-in workspace widget
            $bar.left_widgets = @([pscustomobject]@{ Komorebi = [pscustomobject]@{
                workspaces = [pscustomobject]@{ enable = $true; hide_empty_workspaces = $true; display = 'Text' } } })
        }
        $name = if ($i -eq 0) { 'komorebi.bar.json' } else { "komorebi.bar.monitor$i.json" }
        Write-Json (Join-Path $HOME $name) $bar
        $barPaths += "`$Env:USERPROFILE/$name"
    }
    # remove bar configs for monitors that no longer exist
    Get-ChildItem $HOME -Filter 'komorebi.bar.monitor*.json' -File | Where-Object {
        [int]($_.BaseName -replace '\D', '') -ge $monitorCount
    } | Remove-Item

    # komorebi.json: 10 workspaces (Win+1..0) on every monitor
    $k = Read-Json (Join-Path $Root 'config\komorebi.json')
    $monitors = @()
    for ($i = 0; $i -lt $monitorCount; $i++) {
        $ws = @(1..10 | ForEach-Object { [pscustomobject]@{ name = "$_"; layout = 'BSP' } })
        $monitors += [pscustomobject]@{ workspaces = $ws }
    }
    $k.monitors = $monitors
    $k.bar_configurations = $barPaths
    Write-Json "$HOME\komorebi.json" $k

    # whkdrc: fill in this PC's Spotify (the browser hotkeys look up the default browser when pressed)
    $spotify = if (Test-Path "$env:APPDATA\Spotify\Spotify.exe") { "$env:APPDATA\Spotify\Spotify.exe" } else { 'spotify:' }
    $whkd = Get-Content (Join-Path $Root 'config\whkdrc') -Raw -Encoding UTF8
    $whkd = $whkd.Replace('{{SPOTIFY}}', $spotify)
    Write-Utf8File "$HOME\.config\whkdrc" $whkd
    Write-Ok 'hotkeys written (browser keys open the current Windows default browser)'
}

function Install-TerminalTheme([string]$Root) {
    Write-Step 'Theming Windows Terminal'
    $theme = Read-Json (Join-Path $Root 'terminal\mechanoonna.json')
    $path = $script:WtSettings
    if (Test-Path $path) {
        $raw = Get-Content $path -Raw -Encoding UTF8
        $raw = [regex]::Replace($raw, '(?m)^\s*//.*$', '')          # older settings files contain // comments
        try { $wt = $raw | ConvertFrom-Json } catch { Write-Note "Couldn't parse $path; skipping the terminal theme."; return }
    } else {
        $wt = [pscustomobject]@{ profiles = [pscustomobject]@{ defaults = [pscustomobject]@{} }; schemes = @() }
    }
    if (-not $wt.PSObject.Properties['schemes']) { Set-Prop $wt 'schemes' @() }
    $wt.schemes = @(@($wt.schemes) | Where-Object { $_ -and $_.name -ne 'Mechanoonna' }) + @($theme.scheme)
    if (-not $wt.PSObject.Properties['profiles'] -or $wt.profiles -is [array]) {
        $list = if ($wt.PSObject.Properties['profiles']) { $wt.profiles } else { @() }
        Set-Prop $wt 'profiles' ([pscustomobject]@{ defaults = [pscustomobject]@{}; list = $list })
    }
    if (-not $wt.profiles.PSObject.Properties['defaults'] -or -not $wt.profiles.defaults) { Set-Prop $wt.profiles 'defaults' ([pscustomobject]@{}) }
    foreach ($p in $theme.defaults.PSObject.Properties) { Set-Prop $wt.profiles.defaults $p.Name $p.Value }
    Set-Prop $wt 'theme' 'dark'
    Write-Json $path $wt
    Write-Ok 'font, padding, opacity (colours follow the theme)'
}

function Install-FlowLauncher([string]$Root) {
    Write-Step 'Configuring Flow Launcher'
    $flowExe = "$env:LOCALAPPDATA\FlowLauncher\Flow.Launcher.exe"
    if (-not (Test-Path $flowExe)) { throw "Flow Launcher not found at $flowExe" }
    $settings = "$env:APPDATA\FlowLauncher\Settings\Settings.json"

    if (-not (Test-Path $settings)) {
        Write-Ok 'first launch to generate settings ...'
        Start-Process $flowExe
        $deadline = (Get-Date).AddSeconds(60)
        while (-not (Test-Path $settings) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
        Start-Sleep -Seconds 3
        Get-Process Flow.Launcher -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 1
        if (-not (Test-Path $settings)) { Write-Note 'Flow Launcher did not create its settings; open it once and re-run this script.'; return }
    }

    $appDir = Get-ChildItem "$env:LOCALAPPDATA\FlowLauncher" -Directory -Filter 'app-*' | Sort-Object Name | Select-Object -Last 1
    try { $s = Read-Json $settings } catch { Write-Note "Couldn't parse Flow Launcher settings; skipping. ($($_.Exception.Message))"; return }
    $values = [ordered]@{
        Hotkey = 'Alt + Space'                 # Win+Space is reserved by Windows; whkd maps it (see whkdrc)
        Theme = 'Omarchy'                      # written by Set-OmarchyTheme.ps1
        UseDropShadowEffect = $false; BackdropType = 0
        WindowSize = 720
        QueryBoxFont = 'JetBrainsMono NF'; ResultFont = 'JetBrainsMono NF'; ResultSubFont = 'JetBrainsMono NF'
        QueryBoxFontSize = 18; ResultItemFontSize = 15; ResultSubItemFontSize = 12; ItemHeightSize = 52
        UseSound = $false; UseAnimation = $true; AnimationSpeed = 'Fast'
        UseClock = $false; UseDate = $false
        ShowHomePage = $false; MaxResultsToShow = 8
        SearchWindowScreen = 'Cursor'; SearchWindowAlign = 'Center'   # open on the monitor under the mouse
        PlaceholderText = 'Suchen' + [char]0x2026
        HideNotifyIcon = $true; HideOnStartup = $true; HideWhenDeactivated = $true
        StartFlowLauncherOnSystemStartup = $true
        FirstLaunch = $false
    }
    if ($appDir) { $values['ReleaseNotesVersion'] = $appDir.Name -replace '^app-', '' }
    foreach ($key in $values.Keys) { Set-Prop $s $key $values[$key] }
    Write-Json $settings $s
    Write-Ok 'Win+Space / Alt+Space'
}

function Get-HelperArgs {
    $a = @()
    if ($SkipSquareCorners) { $a += '--no-square-corners' }
    if ($SkipSpawnAtCursor) { $a += '--no-spawn-at-cursor' }
    if ($SkipWorkspaceStrip) { $a += '--no-workspaces' }
    if ($KeepStartMenuKey) { $a += '--keep-start-menu-key' }
    return ($a -join ' ')
}

function Install-Helper([string]$Root) {
    Write-Step 'Building OmarchyHelper (square corners, windows open at the cursor, workspace strip, Win key, bars, sound and network) and Winomarchy Settings'
    $dir = "$env:LOCALAPPDATA\OmarchyHelper"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item (Join-Path $Root 'tools\OmarchyHelper.cs'), (Join-Path $Root 'tools\WorkspaceStrip.cs'), (Join-Path $Root 'tools\WinKeyMask.cs'), (Join-Path $Root 'tools\BarManager.cs'),
              (Join-Path $Root 'tools\StatusWidgets.cs'), (Join-Path $Root 'tools\ScrollingViewport.cs'), (Join-Path $Root 'tools\CursorHider.cs'), (Join-Path $Root 'tools\HoverFocus.cs'), (Join-Path $Root 'tools\BarOverlay.cs'), (Join-Path $Root 'tools\LauncherFocus.cs'), (Join-Path $Root 'tools\Json.cs'), (Join-Path $Root 'tools\SystemApis.cs'),
              (Join-Path $Root 'tools\OmarchySettings.cs'), (Join-Path $Root 'tools\Open-DefaultBrowser.ps1'), (Join-Path $Root 'tools\OmarchyHelper.exe.config') $dir -Force
    Unblock-File "$dir\Open-DefaultBrowser.ps1" -ErrorAction SilentlyContinue   # run by whkd on the browser hotkeys
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { Write-Note '.NET Framework C# compiler not found; skipping.'; return }
    & $csc /nologo /target:winexe /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll /r:System.Management.dll `
        /lib:"$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll `
        /out:"$dir\OmarchyHelper.exe" "$dir\OmarchyHelper.cs" "$dir\WorkspaceStrip.cs" "$dir\WinKeyMask.cs" "$dir\BarManager.cs" `
        "$dir\StatusWidgets.cs" "$dir\ScrollingViewport.cs" "$dir\CursorHider.cs" "$dir\HoverFocus.cs" "$dir\BarOverlay.cs" "$dir\LauncherFocus.cs" "$dir\Json.cs" "$dir\SystemApis.cs" | Out-Host
    if ($LASTEXITCODE -ne 0) { Write-Note 'OmarchyHelper failed to compile; skipping.'; return }
    & $csc /nologo /target:winexe /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll /r:Microsoft.CSharp.dll `
        /out:"$dir\OmarchySettings.exe" "$dir\OmarchySettings.cs" "$dir\Json.cs" "$dir\SystemApis.cs" | Out-Host
    if ($LASTEXITCODE -ne 0) { Write-Note 'Winomarchy Settings failed to compile.' }

    $startup = [Environment]::GetFolderPath('Startup')
    # migrate from the older single-purpose helper
    Remove-Item (Join-Path $startup 'SquareCorners.lnk') -ErrorAction SilentlyContinue
    Remove-Item "$env:LOCALAPPDATA\SquareCorners" -Recurse -Force -ErrorAction SilentlyContinue
    New-Shortcut (Join-Path $startup 'OmarchyHelper.lnk') "$dir\OmarchyHelper.exe" (Get-HelperArgs)
    Write-Ok 'starts at login'
}

function Install-WeekdayTask([string]$Root) {
    Write-Step 'Installing German weekday updater for the bar'
    $dir = "$env:LOCALAPPDATA\komorebi-weekday"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item (Join-Path $Root 'tools\Set-BarWeekday.ps1') $dir -Force
    $weekdayScript = "$dir\Set-BarWeekday.ps1"
    & $script:Pwsh -NoProfile -ExecutionPolicy Bypass -File $weekdayScript
    $taskArgs = "--headless `"$($script:Pwsh)`" -NoProfile -ExecutionPolicy Bypass -File `"$weekdayScript`""

    $taskName = 'komorebi-bar German weekday'
    try {
        $action = New-ScheduledTaskAction -Execute "$env:WINDIR\System32\conhost.exe" -Argument $taskArgs
        $triggers = @(
            (New-ScheduledTaskTrigger -Daily -At '00:00:05'),
            (New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME")
        )
        $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $triggers -Settings $settings -Force `
            -Description 'Writes the German weekday name into the komorebi-bar date format' | Out-Null
        Write-Ok "scheduled task '$taskName' (daily 00:00 + at login)"
    } catch {
        Write-Note "Couldn't register the scheduled task ($($_.Exception.Message)); falling back to updating at login only."
        New-Shortcut (Join-Path ([Environment]::GetFolderPath('Startup')) 'komorebi-weekday.lnk') "$env:WINDIR\System32\conhost.exe" $taskArgs
    }
}

function Disable-WindowsWinKeys {
    # Win+Q is Windows' own Search shortcut and Win+K is Cast; Explorer sometimes catches them before whkd
    # (Win+Q = close window, Win+K = keybindings). DisabledHotkeys turns single Win+letter shortcuts off
    # for this user; Explorer reads it when it starts.
    Write-Step 'Turning off the Windows Win+Q (Search) and Win+K (Cast) shortcuts'
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
    $current = [string](Get-ItemProperty $key -Name DisabledHotkeys -ErrorAction SilentlyContinue).DisabledHotkeys
    foreach ($letter in 'Q', 'K') { if ($current -notmatch $letter) { $current += $letter } }
    Set-ItemProperty $key -Name DisabledHotkeys -Value $current -Type String
    Write-Ok 'takes effect after signing out and back in (or restarting Explorer)'
}

function Set-HelperSetting([string]$Name, $Value) {
    $file = "$env:LOCALAPPDATA\OmarchyHelper\settings.json"
    $s = $null
    if (Test-Path $file) { try { $s = Read-Json $file } catch { $s = $null } }
    if ($null -eq $s) { $s = New-Object PSObject }
    Set-Prop $s $Name $Value
    New-Item -ItemType Directory -Force -Path (Split-Path $file) | Out-Null
    Write-Json $file $s
}

function Add-NativeHelpers {
    if ('OmarchyNative' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class OmarchyNative {
  [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint cb; public uint edge; public int l, t, r, b; public IntPtr lParam; }
  [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
  [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
  [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiAnim(uint action, uint param, ref ANIMATIONINFO info, uint flags);
  [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiPtr(uint action, uint param, IntPtr value, uint flags);
  // Same as Settings > Accessibility > Visual effects > Animation effects = Off,
  // plus "Animate windows when minimizing and maximizing" = Off. Persisted for the user.
  public static void DisableWindowsAnimations() {
    var ai = new ANIMATIONINFO(); ai.cbSize = (uint)Marshal.SizeOf(ai); ai.iMinAnimate = 0;
    SpiAnim(0x0049 /* SPI_SETANIMATION */, ai.cbSize, ref ai, 3 /* SPIF_UPDATEINIFILE | SPIF_SENDCHANGE */);
    SpiPtr(0x1043 /* SPI_SETCLIENTAREAANIMATION */, 0, IntPtr.Zero /* FALSE */, 3);
  }
  // Settings > Accessibility > Mouse: "Activate a window by hovering over it": focus only (no raise), 150 ms delay.
  public static void HoverFocus(bool on) {
    SpiPtr(0x1001 /* SPI_SETACTIVEWINDOWTRACKING */, 0, (IntPtr)(on ? 1 : 0), 3);
    if (!on) return;
    SpiPtr(0x100D /* SPI_SETACTIVEWNDTRKZORDER */, 0, IntPtr.Zero, 3);
    SpiPtr(0x2003 /* SPI_SETACTIVEWNDTRKTIMEOUT */, 0, (IntPtr)150, 3);
  }
  public static void TaskbarAutoHide(bool on) {
    var d = new APPBARDATA(); d.cbSize = Marshal.SizeOf(d); d.lParam = (IntPtr)(on ? 1 : 2);
    SHAppBarMessage(10 /* ABM_SETSTATE */, ref d);
  }
}
'@
}

function Install-Themes([string]$Root) {
    Write-Step 'Installing the Omarchy themes (Win+Ctrl+Shift+Space)'
    $dir = "$env:LOCALAPPDATA\OmarchyTheme"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item (Join-Path $Root 'themes\themes.json'), (Join-Path $Root 'tools\Set-OmarchyTheme.ps1'),
              (Join-Path $Root 'tools\Grant-BrowserPolicyAccess.ps1'), (Join-Path $Root 'flowlauncher\Omarchy.xaml.tpl'),
              (Join-Path $Root 'firefox\omarchy-theme.css.tpl') $dir -Force
    Copy-Item (Join-Path $Root 'tools\OmarchyThemes.cs') $dir -Force
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /target:winexe /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll `
        /out:"$dir\OmarchyThemes.exe" "$dir\OmarchyThemes.cs" | Out-Host
    if ($LASTEXITCODE -ne 0) { Write-Note 'theme picker failed to compile; themes still work via Set-OmarchyTheme.ps1' } else { Write-Ok "theme picker: $dir\OmarchyThemes.exe" }

    # Chromium browsers take the theme colour from a policy, and Windows only lets admins create
    # policy keys: one UAC prompt gives this user write access to just those keys.
    if (-not $SkipBrowserTheme) {
        $writable = $false
        try { $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Policies\Google\Chrome', $true); if ($k) { $writable = $true; $k.Close() } } catch { }
        if ($writable) { Write-Ok 'browser policy keys already writable' }
        else {
            Write-Ok 'asking for admin rights once (UAC) to allow theming Chrome / Brave / Chromium / Helium ...'
            $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            try {
                $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass',
                    '-File', "`"$dir\Grant-BrowserPolicyAccess.ps1`"", '-Sid', $sid)
                if ($p.ExitCode -eq 0) { Write-Ok 'browser policy keys ready' } else { Write-Note "browser policy step failed (exit $($p.ExitCode))" }
            } catch { Write-Note 'UAC was declined: Chromium-based browsers will not follow the theme (re-run the installer to retry).' }
        }
    }

    # apply: the chosen -Theme, or on a re-run the theme that was active, or Mechanoonna
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$dir\Set-OmarchyTheme.ps1")
    if ($script:ThemeChosen) { $a += @('-Theme', $Theme) }
    elseif (Test-Path "$dir\current.json") { $a += '-Reapply' }
    else { $a += @('-Theme', $Theme) }
    if ($SkipWallpaper) { $a += '-NoWallpaper' }
    & $script:Pwsh @a | ForEach-Object { Write-Ok $_ }
    if ($LASTEXITCODE -ne 0) { Write-Note 'applying the theme failed; run Set-OmarchyTheme.ps1 again to see the error' }
}

function Start-Desktop {
    Write-Step 'Enabling autostart'
    $extra = @(); if ($UseMasir -and -not $NoFocusFollowsMouse) { $extra = @('--masir') }
    & $script:Komorebic enable-autostart --whkd --bar @extra | Out-Null
    Write-Ok ('komorebi + whkd + bar' + $(if ($extra) { ' + masir' } else { '' }) + ' start at login')

    if ($NoStart) { return }
    Write-Step 'Starting the desktop'
    & $script:Komorebic start --whkd --bar @extra | Out-Null
    Start-Process "$env:LOCALAPPDATA\FlowLauncher\Flow.Launcher.exe"
    $helper = "$env:LOCALAPPDATA\OmarchyHelper\OmarchyHelper.exe"
    if (Test-Path $helper) {
        $helperArgs = Get-HelperArgs
        if ($helperArgs) { Start-Process $helper -ArgumentList $helperArgs } else { Start-Process $helper }
    }
    Start-Sleep -Seconds 3
    $running = (Get-Process komorebi, komorebi-bar, whkd, masir, Flow.Launcher -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name | Sort-Object -Unique) -join ', '
    Write-Ok "running: $running"
}

# ----------------------------------------------------------------- main
function Invoke-Install {
    Assert-Environment
    $root = Get-RepoRoot
    Install-Winget
    Install-Dependencies

    $script:Komorebic = Resolve-Exe 'komorebic' @("$env:ProgramFiles\komorebi\bin\komorebic.exe")
    $script:Pwsh = Resolve-Exe 'pwsh' @("$env:ProgramFiles\PowerShell\7\pwsh.exe")
    $script:WtSettings = "$env:LOCALAPPDATA\Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json"

    Stop-Desktop
    Backup-Existing
    Install-KomorebiConfig $root
    Install-TerminalTheme $root
    Install-FlowLauncher $root
    Install-Helper $root
    Install-WeekdayTask $root

    Disable-WindowsWinKeys
    Add-NativeHelpers
    Install-Themes $root
    if (-not $SkipTaskbar) { Write-Step 'Auto-hiding the Windows taskbar'; [OmarchyNative]::TaskbarAutoHide($true) }
    $ffm = if ($NoFocusFollowsMouse) { 'off' } elseif ($UseMasir) { 'masir' } else { 'windows' }
    Set-HelperSetting 'focus_follows_mouse' $ffm      # OmarchyHelper keeps Windows' own one switched on in "windows" mode
    if ($ffm -ne 'windows') { [OmarchyNative]::HoverFocus($false) }
    else { Write-Step 'Focus follows mouse: Windows hover-to-activate (focus only, no raise)'; [OmarchyNative]::HoverFocus($true) }
    if (-not $KeepWindowsAnimations) { Write-Step 'Turning off Windows window animations'; [OmarchyNative]::DisableWindowsAnimations() }

    Start-Desktop

    Write-Host "`nDone." -ForegroundColor Green
    Write-Host '  Win+Space  launcher        Win+Enter  terminal       Win+Q  close window'
    Write-Host '  Win+1..0   workspaces      Win+Arrows focus          Win+Shift+Arrows  swap'
    Write-Host '  Win+Ctrl+Shift+Space  themes   Win+Ctrl+Space  next wallpaper'
    Write-Host '  Win+Alt+Space  settings    Win+Ctrl+A  sound   Win+Ctrl+W  network   Win+K  keybindings'
    Write-Host '  Win+Ctrl+Shift+R  reload komorebi config'
    Write-Host '  Sign out and back in once so every app picks up the new font.'
}

try { Invoke-Install }
catch {
    Write-Host "`nInstall failed: $($_.Exception.Message)" -ForegroundColor Red
    if ($_.InvocationInfo) { Write-Host "  at line $($_.InvocationInfo.ScriptLineNumber): $($_.InvocationInfo.Line.Trim())" -ForegroundColor DarkGray }
}
