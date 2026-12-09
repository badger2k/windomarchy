#Requires -Version 7
<#
  Set-OmarchyTheme.ps1 - switch the whole desktop to one of the Omarchy themes.

    Set-OmarchyTheme.ps1 -Theme tokyo-night     apply a theme
    Set-OmarchyTheme.ps1 -NextBackground        cycle the wallpaper within the current theme
    Set-OmarchyTheme.ps1 -List                  list the themes
    Set-OmarchyTheme.ps1 -Reapply               apply the current theme again

  Themes: komorebi borders, komorebi-bar (+ workspace strip), Windows Terminal, Flow Launcher,
  wallpaper, Windows light/dark mode, Chromium-based browsers (BrowserThemeColor policy, like
  Omarchy; needs Grant-BrowserPolicyAccess.ps1 run once as admin) and Firefox/LibreWolf
  (userChrome.css, takes effect at the next browser start).
#>
param(
    [string]$Theme,
    [switch]$NextBackground,
    [switch]$List,
    [switch]$Reapply,
    [switch]$NoWallpaper
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# ------------------------------------------------------------------ files
function Find-File([string[]]$candidates) {
    foreach ($c in $candidates) { if (Test-Path $c) { return (Resolve-Path $c).Path } }
    throw "not found: $($candidates -join ' | ')"
}
# installed layout: everything next to this script; repo layout: themes/, flowlauncher/, firefox/
$ThemesFile = Find-File "$PSScriptRoot\themes.json", "$PSScriptRoot\..\themes\themes.json"
$FlowTpl    = Find-File "$PSScriptRoot\Omarchy.xaml.tpl", "$PSScriptRoot\..\flowlauncher\Omarchy.xaml.tpl"
$FoxTpl     = Find-File "$PSScriptRoot\omarchy-theme.css.tpl", "$PSScriptRoot\..\firefox\omarchy-theme.css.tpl"
$StateDir   = "$env:LOCALAPPDATA\OmarchyTheme"
$StateFile  = "$StateDir\current.json"
$Utf8       = New-Object System.Text.UTF8Encoding $false

$all = (Get-Content $ThemesFile -Raw | ConvertFrom-Json -AsHashtable).themes
$state = if (Test-Path $StateFile) { Get-Content $StateFile -Raw | ConvertFrom-Json -AsHashtable } else { @{ theme = 'mechanoonna'; background = 0 } }

function Say([string]$m) { Write-Host "  $m" }

if ($List) {
    foreach ($k in $all.Keys | Sort-Object) {
        $mark = if ($k -eq $state.theme) { '*' } else { ' ' }
        '{0} {1,-18} {2}' -f $mark, $k, $all[$k].title
    }
    return
}

# ------------------------------------------------------------------ colours
function ConvertTo-Rgb([string]$hex) { $h = $hex.TrimStart('#'); @([Convert]::ToInt32($h.Substring(0, 2), 16), [Convert]::ToInt32($h.Substring(2, 2), 16), [Convert]::ToInt32($h.Substring(4, 2), 16)) }
function Mix([string]$a, [string]$b, [double]$t) {
    $x = ConvertTo-Rgb $a; $y = ConvertTo-Rgb $b
    '#{0:x2}{1:x2}{2:x2}' -f ([int][Math]::Round($x[0] + ($y[0] - $x[0]) * $t)), ([int][Math]::Round($x[1] + ($y[1] - $x[1]) * $t)), ([int][Math]::Round($x[2] + ($y[2] - $x[2]) * $t))
}

# Base16-style palette for komorebi + the named colours the templates use
function Get-Palette($t) {
    $c = $t.colors; $bg = $c.background; $fg = $c.foreground
    $far = if ($t.light) { '#000000' } else { '#ffffff' }
    $p = [ordered]@{
        base_00 = $bg;                 base_01 = Mix $bg $fg 0.06;    base_02 = Mix $bg $fg 0.16
        base_03 = Mix $bg $fg 0.38;    base_04 = Mix $bg $fg 0.68;    base_05 = $fg
        base_06 = Mix $fg $far 0.25;   base_07 = Mix $fg $far 0.5;    base_08 = $c.color1
        base_09 = $c.color11;          base_0a = $c.color3;           base_0b = $c.color2
        base_0c = $c.color6;           base_0d = $c.accent;           base_0e = $c.color5
        base_0f = $c.color9
    }
    if ($t.palette) { foreach ($k in @($t.palette.Keys)) { $p[$k] = $t.palette[$k] } }
    $n = [ordered]@{
        bg = $p.base_00; bg_alt = $p.base_01; selection = $p.base_02; muted = $p.base_03
        subtle = Mix $p.base_00 $p.base_05 0.5; fg_dim = $p.base_04; fg = $p.base_05; fg_bright = $p.base_06
        accent = $p.base_0d; query_selection = Mix $p.base_00 $p.base_05 0.3
        highlight = if ($t.highlight) { $t.highlight } else { $p.base_0d }
        border = if ($t.border) { $t.border } else { $p.base_0d }
    }
    @{ base = $p; named = $n }
}

function Expand-Template([string]$text, $named) {
    [regex]::Replace($text, '\{\{ (\w+) \}\}', { param($m) $v = $named[$m.Groups[1].Value]; if ($null -eq $v) { throw "unknown template key $($m.Value)" }; $v })
}

# ------------------------------------------------------------------ native helpers (wallpaper, light/dark broadcast)
if (-not ('OmarchyThemeNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class OmarchyThemeNative {
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out long rect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }
    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")] class DesktopWallpaperClass { }

    public static void SetWallpaper(string path, uint colorref) {
        var w = (IDesktopWallpaper)new DesktopWallpaperClass();
        w.SetBackgroundColor(colorref);
        w.SetPosition(4);                       // DWPOS_FILL
        w.SetWallpaper(null, path);             // all monitors
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    public static void BroadcastColorSetChange() {
        IntPtr r; SendMessageTimeout((IntPtr)0xffff, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 2, 1000, out r);
    }
}
'@
}

# ------------------------------------------------------------------ wallpaper
function Set-ThemeWallpaper([string]$name, $t, [int]$index) {
    $urls = @($t.backgrounds)
    if ($urls.Count -eq 0) { Say 'wallpaper: theme has none'; return }
    $index = (($index % $urls.Count) + $urls.Count) % $urls.Count
    $url = $urls[$index]
    $dir = Join-Path ([Environment]::GetFolderPath('MyPictures')) "Wallpapers\$($t.title)"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $file = Join-Path $dir ([uri]::UnescapeDataString(($url -split '/')[-1]))
    if (-not (Test-Path $file)) {
        Invoke-WebRequest $url -OutFile "$file.part" -UseBasicParsing
        Move-Item "$file.part" $file -Force
    }
    $rgb = ConvertTo-Rgb $t.colors.background
    [OmarchyThemeNative]::SetWallpaper($file, [uint32]($rgb[0] + ($rgb[1] -shl 8) + ($rgb[2] -shl 16)))
    Say "wallpaper: $(Split-Path $file -Leaf) ($($index + 1)/$($urls.Count))"
    return $index
}

if ($NextBackground) {
    $t = $all[$state.theme]
    $state.background = Set-ThemeWallpaper $state.theme $t ([int]$state.background + 1)
    New-Item -ItemType Directory -Force $StateDir | Out-Null
    [IO.File]::WriteAllText($StateFile, ($state | ConvertTo-Json), $Utf8)
    return
}

if ($Reapply -or -not $Theme) { $Theme = $state.theme }
$Theme = $Theme.Trim().ToLower() -replace '\s+', '-'
if (-not $all.Contains($Theme)) { throw "unknown theme '$Theme'. Available: $(($all.Keys | Sort-Object) -join ', ')" }
$t = $all[$Theme]
$pal = Get-Palette $t
Write-Host "Applying theme: $($t.title)"

# ------------------------------------------------------------------ komorebi + bar
function Set-KomorebiColours([string]$file, [switch]$Border) {
    if (-not (Test-Path $file)) { return $false }
    $text = [IO.File]::ReadAllText($file)
    foreach ($k in $pal.base.Keys) {
        $text = [regex]::Replace($text, '("' + $k + '"\s*:\s*")#[0-9a-fA-F]{6}(")', '${1}' + $pal.base[$k] + '${2}')
    }
    if ($Border) {
        $key = 'Base0D'
        foreach ($k in $pal.base.Keys) { if ($pal.base[$k] -eq $pal.named.border) { $key = 'Base' + $k.Substring(5).ToUpper(); break } }
        $text = [regex]::Replace($text, '("single_border"\s*:\s*")\w+(")', '${1}' + $key + '${2}')
    }
    [IO.File]::WriteAllText($file, $text, $Utf8)
    return $true
}
$cfgHome = if ($env:KOMOREBI_CONFIG_HOME) { $env:KOMOREBI_CONFIG_HOME } else { $HOME }
if (Set-KomorebiColours "$cfgHome\komorebi.json" -Border) {
    $kc = Get-Command komorebic -ErrorAction SilentlyContinue
    $kc = if ($kc) { $kc.Source } elseif (Test-Path "$env:ProgramFiles\komorebi\bin\komorebic.exe") { "$env:ProgramFiles\komorebi\bin\komorebic.exe" }
    if ($kc -and (Get-Process komorebi -ErrorAction SilentlyContinue)) { & $kc reload-configuration | Out-Null }
    Say 'komorebi: borders'
}
$bars = @(Get-ChildItem $cfgHome -Filter 'komorebi.bar*.json' -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^komorebi\.bar(\.monitor\d+)?\.json$' })
foreach ($b in $bars) { Set-KomorebiColours $b.FullName | Out-Null }   # the bar and the workspace strip reload by themselves
if ($bars) { Say "bar: $($bars.Count) bar config(s)" }

# ------------------------------------------------------------------ Windows light / dark
$personalize = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$lightValue = if ($t.light) { 1 } else { 0 }
New-Item $personalize -Force -ErrorAction SilentlyContinue | Out-Null
Set-ItemProperty $personalize AppsUseLightTheme $lightValue -Type DWord
Set-ItemProperty $personalize SystemUsesLightTheme $lightValue -Type DWord
[OmarchyThemeNative]::BroadcastColorSetChange()
Say ("windows: {0} mode" -f $(if ($t.light) { 'light' } else { 'dark' }))

# ------------------------------------------------------------------ Windows Terminal
$wtFiles = @(
    "$env:LOCALAPPDATA\Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json",
    "$env:LOCALAPPDATA\Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json",
    "$env:LOCALAPPDATA\Microsoft\Windows Terminal\settings.json"
) | Where-Object { Test-Path $_ }
foreach ($wt in $wtFiles) {
    $raw = [IO.File]::ReadAllText($wt)
    $raw = ($raw -split "`r?`n" | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
    $s = $raw | ConvertFrom-Json -AsHashtable
    $c = $t.colors
    $scheme = [ordered]@{
        name = 'Omarchy'; background = $c.background; foreground = $c.foreground
        cursorColor = $(if ($c.cursor) { $c.cursor } else { $c.foreground })
        selectionBackground = $(if ($c.selection_background) { $c.selection_background } else { $pal.named.selection })
        black = $c.color0; red = $c.color1; green = $c.color2; yellow = $c.color3; blue = $c.color4; purple = $c.color5; cyan = $c.color6; white = $c.color7
        brightBlack = $c.color8; brightRed = $c.color9; brightGreen = $c.color10; brightYellow = $c.color11
        brightBlue = $c.color12; brightPurple = $c.color13; brightCyan = $c.color14; brightWhite = $c.color15
    }
    $s.schemes = @(@($s.schemes) | Where-Object { $_ -and $_.name -ne 'Omarchy' }) + @($scheme)
    if (-not $s.profiles) { $s.profiles = [ordered]@{} }
    if ($s.profiles -is [System.Collections.IDictionary]) {
        if (-not $s.profiles.defaults) { $s.profiles.defaults = [ordered]@{} }
        $s.profiles.defaults.colorScheme = 'Omarchy'
    }
    $s.theme = if ($t.light) { 'light' } else { 'dark' }
    [IO.File]::WriteAllText($wt, ($s | ConvertTo-Json -Depth 32), $Utf8)
}
if ($wtFiles) { Say 'terminal: Windows Terminal' }

# ------------------------------------------------------------------ Flow Launcher
$flowExe = "$env:LOCALAPPDATA\FlowLauncher\Flow.Launcher.exe"
$flowData = "$env:APPDATA\FlowLauncher"
if (Test-Path $flowData) {
    New-Item -ItemType Directory -Force "$flowData\Themes" | Out-Null
    $xaml = Expand-Template ([IO.File]::ReadAllText($FlowTpl)) $pal.named
    [IO.File]::WriteAllText("$flowData\Themes\Omarchy.xaml", $xaml, $Utf8)
    $flow = Get-Process Flow.Launcher -ErrorAction SilentlyContinue
    if ($flow) { $flow | Stop-Process -Force; $flow | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
    $fs = "$flowData\Settings\Settings.json"
    if (Test-Path $fs) {
        $settings = Get-Content $fs -Raw | ConvertFrom-Json -AsHashtable
        if ($settings.Theme -ne 'Omarchy') {
            $settings.Theme = 'Omarchy'
            [IO.File]::WriteAllText($fs, ($settings | ConvertTo-Json -Depth 32), $Utf8)
        }
    }
    if ($flow -and (Test-Path $flowExe)) { Start-Process $flowExe }   # restart to load the new colours
    Say 'launcher: Flow Launcher'
}

# ------------------------------------------------------------------ Chromium-based browsers (policy)
$browserColour = if ($t.browser) { $t.browser } else { $t.colors.background }
$policyKeys = [ordered]@{
    'Google Chrome'          = 'Google\Chrome'
    'Brave / Brave Origin'   = 'BraveSoftware\Brave'
    'Chromium / Helium'      = 'Chromium'
    'Helium (imput)'         = 'imput\Helium'
}
$themed = @(); $locked = $false
foreach ($name in $policyKeys.Keys) {
    $path = "Software\Policies\$($policyKeys[$name])"
    $key = $null
    try { $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path, $true) } catch { $locked = $true }
    if (-not $key) { if (-not [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path)) { $locked = $true }; continue }
    $key.SetValue('BrowserThemeColor', $browserColour, 'String')
    $key.Close()
    $themed += $name
}
if ($themed) { Say "browsers: $($themed -join ', ') -> $browserColour (live)" }
if ($locked) { Say 'browsers: Chromium policy keys are not writable; run Grant-BrowserPolicyAccess.ps1 once as admin (see README)' }

# ------------------------------------------------------------------ Firefox family (userChrome.css)
$foxCss = Expand-Template ([IO.File]::ReadAllText($FoxTpl)) $pal.named
$contentCss = @"
/* Omarchy theme: new tab / home page background, generated by Set-OmarchyTheme.ps1 */
@-moz-document url("about:newtab"), url("about:home"), url("about:privatebrowsing") {
  body { background-color: $($pal.named.bg) !important; color: $($pal.named.fg) !important; }
}
"@
$foxRoots = [ordered]@{ Firefox = 'Mozilla\Firefox'; LibreWolf = 'librewolf'; Zen = 'zen'; Floorp = 'Floorp'; Waterfox = 'Waterfox' }
function Add-Import([string]$file, [string]$import) {
    $existing = if (Test-Path $file) { [IO.File]::ReadAllText($file) } else { '' }
    if ($existing -notmatch [regex]::Escape($import)) { [IO.File]::WriteAllText($file, "$import`n$existing", $Utf8) }
}
$foxDone = @()
foreach ($fox in $foxRoots.Keys) {
    $root = "$env:APPDATA\$($foxRoots[$fox])"
    $ini = "$root\profiles.ini"
    if (-not (Test-Path $ini)) { continue }
    $profiles = @(); $rel = $true
    foreach ($line in Get-Content $ini) {
        if ($line -match '^\[') { $rel = $true }
        if ($line -match '^IsRelative=0') { $rel = $false }
        if ($line -match '^Path=(.+)$') { $profiles += , @($Matches[1], $rel) }
    }
    # IsRelative can come after Path within a section: resolve both ways
    $dirs = $profiles | ForEach-Object { $p = $_[0] -replace '/', '\'; if (Test-Path (Join-Path $root $p)) { Join-Path $root $p } elseif (Test-Path $p) { $p } } | Select-Object -Unique
    foreach ($d in $dirs) {
        New-Item -ItemType Directory -Force "$d\chrome" | Out-Null
        [IO.File]::WriteAllText("$d\chrome\omarchy-theme.css", $foxCss, $Utf8)
        [IO.File]::WriteAllText("$d\chrome\omarchy-content.css", $contentCss, $Utf8)
        Add-Import "$d\chrome\userChrome.css" '@import "omarchy-theme.css";'
        Add-Import "$d\chrome\userContent.css" '@import "omarchy-content.css";'
        $userJs = "$d\user.js"
        $pref = 'user_pref("toolkit.legacyUserProfileCustomizations.stylesheets", true);'
        $js = if (Test-Path $userJs) { [IO.File]::ReadAllText($userJs) } else { '' }
        if ($js -notmatch [regex]::Escape($pref)) { [IO.File]::WriteAllText($userJs, ($js.TrimEnd() + "`n$pref`n").TrimStart(), $Utf8) }
    }
    if ($dirs) {
        $running = [bool](Get-Process ($fox.ToLower()) -ErrorAction SilentlyContinue)
        $foxDone += "$fox ($(@($dirs).Count) profile(s)$(if ($running) { ', restart it to apply' }))"
    }
}
if ($foxDone) { Say "browsers: $($foxDone -join ', ')" }

# ------------------------------------------------------------------ wallpaper + state
$bgIndex = if ($Theme -eq $state.theme) { [int]$state.background } else { 0 }
if (-not $NoWallpaper) { $bgIndex = Set-ThemeWallpaper $Theme $t $bgIndex }
New-Item -ItemType Directory -Force $StateDir | Out-Null
[IO.File]::WriteAllText($StateFile, (@{ theme = $Theme; background = $bgIndex } | ConvertTo-Json), $Utf8)
Write-Host "Done: $($t.title)"
