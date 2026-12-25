# Run as Administrator.
# Removes the GameHost watchdog. When GameHost.exe can be found (next to this script, or where the
# service points), its own --uninstall runs first: it also takes the website blocks and safe-browsing
# settings out of the browsers and releases the protection on the data files.
param(
    [string]$ServiceName = 'GameHost'
)

$watchdogExe = Join-Path $PSScriptRoot 'GameHost.exe'
if (-not (Test-Path -LiteralPath $watchdogExe)) {
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
    if ($service -and $service.PathName -match '^\s*"?([^"]+?\.exe)') { $watchdogExe = $Matches[1] }
}
if (Test-Path -LiteralPath $watchdogExe) {
    & $watchdogExe --uninstall
}
else {
    Write-Warning "GameHost.exe not found: removing the service only. Website blocks stay in the browsers' policy until removed by hand."
}

foreach ($name in @($ServiceName, 'MonitorAndControlWatchdog', 'SystemHelperWatchdog')) {
    $existing = Get-Service -Name $name -ErrorAction SilentlyContinue
    if (-not $existing) {
        Write-Host "$name is not installed."
        continue
    }

    Stop-Service -Name $name -Force -ErrorAction SilentlyContinue
    sc.exe delete $name | Out-Null
    Write-Host "Removed $name."
}
