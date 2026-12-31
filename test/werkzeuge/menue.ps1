# Test tool for Flimmer Werkzeuge: menu with arrow keys (needs a real console).
$items = 'Erster', 'Zweiter', 'Dritter'
$sel = 0
Write-Host 'Mit Pfeiltasten waehlen, Enter bestaetigt'
while ($true) {
    for ($i = 0; $i -lt $items.Count; $i++) {
        if ($i -eq $sel) { Write-Host ('> ' + $items[$i]) -ForegroundColor Cyan } else { Write-Host ('  ' + $items[$i]) }
    }
    $k = $Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown')
    if ($k.VirtualKeyCode -eq 13) { break }
    if ($k.VirtualKeyCode -eq 40) { $sel = [Math]::Min($sel + 1, 2) }
    if ($k.VirtualKeyCode -eq 38) { $sel = [Math]::Max($sel - 1, 0) }
    [Console]::SetCursorPosition(0, [Console]::CursorTop - 3)
}
$text = 'Gewaehlt: ' + $items[$sel]
Write-Host $text
Set-Content -Path (Join-Path $env:FLIMMER_ZIEL 'menue.txt') -Value $text
