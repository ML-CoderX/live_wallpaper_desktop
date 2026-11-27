param([switch]$SkipInstaller,[switch]$SkipRestore)
. "$PSScriptRoot/env.ps1"
Push-Location -LiteralPath $root
try {
    if (!$SkipRestore) { & "$PSScriptRoot/restore.ps1" }
    foreach ($project in 'Studio','Host','Cli','Saver','Check','Cef') {
        $out = switch ($project) { 'Check' {'check'} 'Cef' {'app/players/cef'} default {'app'} }
        Invoke-Dotnet publish "src/$project/$project.csproj" --no-restore -c Release '-p:Platform=x64' '-p:SelfContained=true' "-p:PublishDir=../../.build/$out/" -v quiet
    }
    $app = Join-Path $root '.build/app'
    foreach ($sub in 'Models','players/mpv','Notices') { New-Item -Type Directory -Force (Join-Path $app $sub) | Out-Null }
    Copy-Item .tools/mpv/mpv.exe,.tools/mpv/vulkan-1.dll "$app/players/mpv" -Force
    Copy-Item .tools/models/midas-small.onnx "$app/Models" -Force
    Copy-Item Samples,Templates $app -Recurse -Force
    Copy-Item notices/* "$app/Notices" -Recurse -Force
    $licenses = @{
       'WindowsAppSDK'='microsoft.windowsappsdk/1.7.250606001/license.txt'
       'WindowsAppSDK-NOTICE'='microsoft.windowsappsdk/1.7.250606001/NOTICE.txt'
       'CEF'='chromiumembeddedframework.runtime.win-x64/156.0.30/LICENSE.txt'
       'ONNXRuntime'='microsoft.ml.onnxruntime.managed/1.22.1/LICENSE.txt'
       'NAudio'='naudio/2.2.1/license.txt'
    }
    foreach($name in $licenses.Keys){Copy-Item (Join-Path $env:NUGET_PACKAGES $licenses[$name]) "$app/Notices/$name.txt" -Force}
    Copy-Item "$app/Stillwall.Saver.exe" "$app/Stillwall.scr" -Force
    & .build/check/Check.exe
    if($LASTEXITCODE){throw 'Core verification failed.'}
    if(!$SkipInstaller){
        python scripts/harvest.py
        if($LASTEXITCODE){throw 'Installer inventory failed.'}
        Invoke-Dotnet build installer/Stillwall.wixproj --no-restore -c Release '-p:Platform=x64' '-p:OutputPath=../artifacts/' -v quiet
    }
} finally { Pop-Location }

