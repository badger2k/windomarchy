# Writes today's German weekday name into the komorebi-bar Date widget format.
# komorebi-bar (chrono without locales) only knows English day names, so the
# name is inserted as literal text. Run daily + at logon by a scheduled task.
$day = ([cultureinfo]'de-DE').DateTimeFormat.GetDayName((Get-Date).DayOfWeek)
$timeFormat = "%H:%M"
$dateFormat = "$day, %d.%m.%Y · KW %V"

foreach ($file in Get-ChildItem -Path $HOME -Filter 'komorebi.bar*.json' -File) {
    $cfg = Get-Content $file.FullName -Raw | ConvertFrom-Json -AsHashtable
    $changed = $false
    foreach ($w in @($cfg.left_widgets) + @($cfg.center_widgets) + @($cfg.right_widgets)) {
        if (-not $w) { continue }
        if ($w.ContainsKey('Time') -and $w.Time.format.Custom -ne $timeFormat) {
            $w.Time.format = @{ Custom = $timeFormat }; $changed = $true
        }
        if ($w.ContainsKey('Date') -and $w.Date.format.Custom -ne $dateFormat) {
            $w.Date.format = @{ Custom = $dateFormat }; $changed = $true
        }
    }
    if ($changed) { $cfg | ConvertTo-Json -Depth 10 | Set-Content $file.FullName -Encoding utf8NoBOM }
}
