#Requires -Version 7
<#
  Update-ThemeList.ps1 - regenerate themes/themes.json from Omarchy's themes (github.com/basecamp/omarchy).

  Reads every themes/<name>/colors.toml (+ chromium.theme, light.mode, backgrounds/) from Omarchy's
  master branch. Community themes already in themes.json that Omarchy doesn't ship (Mechanoonna) are
  kept as they are. Run it when Omarchy adds or changes themes, then commit themes/themes.json.
#>
param([string]$Out = "$PSScriptRoot\..\themes\themes.json")
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$raw = 'https://raw.githubusercontent.com/basecamp/omarchy/master'

$tree = (Invoke-RestMethod 'https://api.github.com/repos/basecamp/omarchy/git/trees/master?recursive=1').tree
$paths = @($tree | Where-Object type -eq 'blob' | ForEach-Object path)
$existing = if (Test-Path $Out) { (Get-Content $Out -Raw | ConvertFrom-Json -AsHashtable).themes } else { @{} }

$themes = [ordered]@{}
foreach ($n in $paths | Where-Object { $_ -match '^themes/([^/]+)/colors\.toml$' } | ForEach-Object { $Matches[1] } | Sort-Object) {
    $toml = (Invoke-WebRequest "$raw/themes/$n/colors.toml" -UseBasicParsing).Content
    $c = [ordered]@{}
    foreach ($line in $toml -split "`n") {
        if ($line -match '^\s*([a-z_0-9]+)\s*=\s*"(#[0-9a-fA-F]{6})"') { $c[$Matches[1]] = $Matches[2].ToLower() }
    }
    $missing = @('accent', 'foreground', 'background') + (0..15 | ForEach-Object { "color$_" }) | Where-Object { -not $c[$_] }
    if ($missing) { Write-Warning "$n skipped: colors.toml lacks $($missing -join ', ')"; continue }

    $title = (Get-Culture).TextInfo.ToTitleCase(($n -replace '-', ' '))
    if ($existing[$n] -and $existing[$n].title) { $title = $existing[$n].title }
    $e = [ordered]@{ title = $title; light = $paths -contains "themes/$n/light.mode"; colors = $c }
    if ($paths -contains "themes/$n/chromium.theme") {
        $rgb = (Invoke-WebRequest "$raw/themes/$n/chromium.theme" -UseBasicParsing).Content.Trim() -split ','
        if ($rgb.Count -eq 3) { $e.browser = '#{0:x2}{1:x2}{2:x2}' -f [int]$rgb[0], [int]$rgb[1], [int]$rgb[2] }
    }
    $e.backgrounds = @($paths | Where-Object { $_ -like "themes/$n/backgrounds/*" -and $_ -notmatch '/omarchy\.png$' } |
        ForEach-Object { "$raw/" + (($_ -split '/' | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/') })
    $themes[$n] = $e
    Write-Host "  $n"
}
foreach ($k in $existing.Keys) { if (-not $themes.Contains($k)) { $themes[$k] = $existing[$k]; Write-Host "  $k (kept)" } }

$doc = [ordered]@{
    '_comment' = 'Theme colours from Omarchy (github.com/basecamp/omarchy, MIT) themes/*/colors.toml; Mechanoonna from HANCORE-linux/omarchy-mechanoonna-theme. Regenerate with tools/Update-ThemeList.ps1.'
    themes = [ordered]@{}
}
foreach ($k in $themes.Keys | Sort-Object) { $doc.themes[$k] = $themes[$k] }
[IO.File]::WriteAllText((Resolve-Path (Split-Path $Out)).Path + '\' + (Split-Path $Out -Leaf), ($doc | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding $false))
Write-Host "$($doc.themes.Count) themes -> $Out"
