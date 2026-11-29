param([switch]$Benchmark,[switch]$VerifyPixels)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root '.build/app'
$check = Join-Path $root '.build/check/Check.exe'
$cli = Join-Path $app 'wallctl.exe'
$session = (Get-Process -Id $PID).SessionId
$existing = @(Get-Process -Name Stillwall.Host -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)
if ($existing.Count -gt 1) { throw 'Close additional test hosts before running the desktop probe.' }
$restore = $null
try {
    if ($existing.Count -eq 1) {
        $restore = $existing[0].Path
        & $cli exit
        if ($LASTEXITCODE) { throw 'The existing Stillwall host could not be stopped.' }
        if (!$existing[0].WaitForExit(6000)) { throw 'The existing Stillwall host did not exit.' }
    }
    $mode = if ($VerifyPixels) { 'dashboard-display' } elseif ($Benchmark) { 'dashboard-bench' } else { 'dashboard' }
    $output = if ($VerifyPixels) { 'evidence/dashboard-display' } elseif ($Benchmark) { 'evidence/dashboard' } else { '.build/dashboard-smoke' }
    & $check $mode $app (Join-Path $root $output)
    if ($LASTEXITCODE) { throw 'The dashboard probe failed.' }
} finally {
    if ($restore -and $existing[0].HasExited) {
        Start-Process -FilePath $restore -WindowStyle Hidden
    }
}
