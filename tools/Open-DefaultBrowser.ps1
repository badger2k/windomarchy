<#
  Open-DefaultBrowser.ps1 - start whatever browser is currently set as default in Windows.
  Used by the browser hotkeys (Win+Shift+B, Win+Shift+Enter, Win+Shift+Alt+B = -Private).

  The default is read on every call (the https handler chosen in Settings > Apps > Default apps),
  so changing the default browser needs no reinstall.
#>
param([switch]$Private)

$assoc = 'HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations'
$progId = $null
foreach ($p in 'https\UserChoiceLatest', 'https\UserChoice', 'http\UserChoiceLatest', 'http\UserChoice') {
    $v = (Get-ItemProperty "$assoc\$p" -ErrorAction SilentlyContinue).ProgId
    if ($v) { $progId = $v; break }
}

$exe = $null
if ($progId) {
    $cmd = (Get-ItemProperty "Registry::HKEY_CLASSES_ROOT\$progId\shell\open\command" -ErrorAction SilentlyContinue).'(default)'
    if ($cmd -match '^\s*"([^"]+)"') { $exe = $Matches[1] }
    elseif ($cmd -match '^\s*(\S+\.exe)') { $exe = $Matches[1] }
}

if (-not $exe -or -not (Test-Path $exe)) {
    Start-Process 'microsoft-edge:'          # no usable default found: Edge ships with Windows
    return
}

$name = [IO.Path]::GetFileNameWithoutExtension($exe).ToLower()
$firefoxLike = $name -in 'firefox', 'librewolf', 'zen', 'floorp', 'waterfox', 'mullvadbrowser'
if ($firefoxLike) {
    # The hotkeys hold Shift, and Firefox-based browsers open "Troubleshoot Mode?" when Shift is down at start.
    $env:MOZ_DISABLE_SAFE_MODE_KEY = '1'
}

$arguments = @()
if ($Private) {
    $arguments = switch -Regex ($name) {
        '^(firefox|librewolf|zen|floorp|waterfox|mullvadbrowser)$' { '-private-window' }
        '^msedge$' { '--inprivate' }
        '^(opera|opera_gx|launcher)$' { '--private' }
        default { '--incognito' }                # Chrome, Brave, Chromium, Helium, Vivaldi, ...
    }
}

if ($arguments) { Start-Process $exe -ArgumentList $arguments } else { Start-Process $exe }
