. "$PSScriptRoot/env.ps1"
$fixtures=Join-Path $root '.build/fixtures'
New-Item -Type Directory -Force $fixtures | Out-Null
$source=(Resolve-Path -LiteralPath (Join-Path $root 'scripts\fixture.cs.txt')).Path
$target=Join-Path $fixtures 'TestWallpaper.exe'
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$target" $source
if($LASTEXITCODE){throw 'Cannot compile windowed test fixture'}
foreach($ext in 'gif','webp'){
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i 'testsrc2=size=192x108:rate=10:duration=1' -loop 0 "$fixtures/loop.$ext"
    if($LASTEXITCODE){throw 'Cannot encode test fixture'}
}

