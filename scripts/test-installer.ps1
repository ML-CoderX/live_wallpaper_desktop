param([Parameter(Mandatory)][string]$Msi)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$msiPath = (Resolve-Path -LiteralPath $Msi).Path
$testId = [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $root ".build/installer-test-$testId"
$app = Join-Path $testRoot 'application'
New-Item -ItemType Directory -Path $testRoot | Out-Null
$windowsInstaller = New-Object -ComObject WindowsInstaller.Installer
$db = $windowsInstaller.OpenDatabase($msiPath,0)
$query = $db.OpenView('SELECT `Value` FROM `Property` WHERE `Property`=''ProductCode''')
$query.Execute()
$product = $query.Fetch().StringData(1)
$query.Close()
if ($product -notmatch '^\{[0-9A-Fa-f-]{36}\}$') {throw 'Unexpected MSI product identity.'}
if ($windowsInstaller.ProductState($product) -ne -1) {throw 'This product is already registered. Leave the existing installation intact.'}
$preferred = Join-Path ([Environment]::GetFolderPath('Programs')) 'Stillwall'
if (Test-Path -LiteralPath $preferred) {throw 'An existing Stillwall Start menu folder is present.'}
function Invoke-TestMsi([string[]]$Options) {
    $start = [Diagnostics.ProcessStartInfo]::new('msiexec.exe')
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    # Windows Installer parses PROPERTY="path with spaces" itself.
    $tokens=foreach($option in $Options){
        if($option -match '^([A-Z_]+)=(.+)$'){ $Matches[1]+'="'+$Matches[2]+'"' }
        elseif($option -match '\s'){ '"'+$option+'"' }
        else{$option}
    }
    $start.Arguments=$tokens -join ' '
    $proc=[Diagnostics.Process]::Start($start)
    $proc.WaitForExit()
    if($proc.ExitCode -ne 0) {throw "Windows Installer returned $($proc.ExitCode). Logs are in $testRoot"}
}
$report=[ordered]@{sha256=(Get-FileHash $msiPath).Hash;product=$product;install=$false;sampleCount=0;studioControls=@();uninstall=$false}
$installed=$false
$ui=$null
try {
    Invoke-TestMsi @('/i',$msiPath,'/qn','REBOOT=ReallySuppress',"INSTALLFOLDER=$app",'ADDLOCAL=Desktop,Chromium','/L*v',(Join-Path $testRoot 'install.log'))
    $installed=$true
    $report.install=$true
    foreach($entry in 'Stillwall.exe','Stillwall.Host.exe','wallctl.exe','Stillwall.scr','Models/midas-small.onnx','players/mpv/mpv.exe','players/cef/Stillwall.Cef.exe') {
        if(!(Test-Path -LiteralPath (Join-Path $app $entry))) {throw "Missing installed component $entry"}
    }
    $env:STILLWALL_HOME=Join-Path $testRoot 'test-profile'
    $env:STILLWALL_INSTANCE=$testId
    $cli=Join-Path $app 'wallctl.exe'
    $list=& $cli list
    if($LASTEXITCODE){throw 'Installed CLI failed to contact the installed host.'}
    $report.sampleCount=@(($list -join [Environment]::NewLine | ConvertFrom-Json)).Count
    if($report.sampleCount -ne 3){throw 'Unexpected initial library.'}
    $ui=Start-Process -FilePath (Join-Path $app 'Stillwall.exe') -WindowStyle Hidden -PassThru
    Add-Type -AssemblyName UIAutomationClient
    for($i=0;$i -lt 30;$i++){
        Start-Sleep -Milliseconds 400
        $ui.Refresh()
        if($ui.HasExited){throw 'Installed Studio exited before opening the library.'}
        $handle=$ui.MainWindowHandle
        if($handle -eq [IntPtr]::Zero){continue}
        $el=[Windows.Automation.AutomationElement]::FromHandle($handle)
        $names=@($el.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) | ForEach-Object {$_.Current.Name})
        $report.studioControls=@($names | Where-Object {$_ -in 'Wallpaper library','Import files','Tidal glass','Chromatic current','Signal field'} | Sort-Object -Unique)
        if($report.studioControls.Count -eq 5){break}
    }
    if($report.studioControls.Count -ne 5){throw 'Installed Studio did not expose its library actions and samples.'}
} finally {
    if($null -ne $ui -and !$ui.HasExited){
        $null=$ui.CloseMainWindow()
        if(!$ui.WaitForExit(4000)){$ui.Kill()}
    }
    if($installed) {
        if($env:STILLWALL_INSTANCE -eq $testId -and (Test-Path -LiteralPath (Join-Path $app 'wallctl.exe'))) {
            & (Join-Path $app 'wallctl.exe') exit | Out-Null
            Start-Sleep -Milliseconds 800
        }
        Invoke-TestMsi @('/x',$product,'/qn','REBOOT=ReallySuppress','/L*v',(Join-Path $testRoot 'uninstall.log'))
        $report.uninstall=($windowsInstaller.ProductState($product) -eq -1 -and !(Test-Path -LiteralPath (Join-Path $app 'Stillwall.exe')))
    }
    $report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'evidence/installer.json')
}
if(!$report.uninstall){throw 'The test installation did not uninstall cleanly.'}
$report | ConvertTo-Json -Depth 4
