# Fetch pinned media and model assets. The .NET 8 SDK may be installed normally or in .tools.
. "$PSScriptRoot/env.ps1"
$toolsDir = Join-Path $root '.tools'
function Get-Verified([string]$url,[string]$target,[string]$hash){
    if(!(Test-Path $target) -or ((Get-FileHash $target).Hash -ne $hash)){
        Invoke-WebRequest $url -OutFile "$target.partial"
        if((Get-FileHash "$target.partial").Hash -ne $hash){throw "Checksum mismatch for $target"}
        Move-Item "$target.partial" $target -Force
    }
}
New-Item -Type Directory -Force "$toolsDir/mpv","$toolsDir/models" | Out-Null
Get-Verified 'https://github.com/mpv-player/mpv/releases/download/v0.42.0/mpv-v0.42.0-x86_64-pc-windows-msvc.zip' "$toolsDir/mpv.zip" '8DD69CBAB079086765FA5D873C09513B2834B85D146C1301718A757E8C0595EF'
tar.exe -xf "$toolsDir/mpv.zip" -C "$toolsDir/mpv"
if($LASTEXITCODE){throw 'mpv archive extraction failed'}
Get-Verified 'https://github.com/isl-org/MiDaS/releases/download/v2_1/model-small.onnx' "$toolsDir/models/midas-small.onnx" '2D8C6CB8F415229DAF1EB041024208E2608C9F98E17C81CC7C6ECB449C56FD58'

