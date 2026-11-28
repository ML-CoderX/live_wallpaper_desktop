$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$env:STILLWALL_INSTANCE=[guid]::NewGuid().ToString('N')
$env:STILLWALL_HOME=Join-Path $root ('.build/desktop-image-'+$env:STILLWALL_INSTANCE)
$null=New-Item -ItemType Directory $env:STILLWALL_HOME
$appDir=Join-Path $root '.build/app'
$cli=Join-Path $appDir 'wallctl.exe'
Add-Type -AssemblyName System.Drawing.Common
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class DesktopImageProbe {
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,IntPtr title);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,IntPtr title);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr window,int which);
    [DllImport("user32")] static extern int GetWindowLong(IntPtr window,int field);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    public static IntPtr RaisedDesktopSurface(int host) {
        var pm=FindWindow("Progman",IntPtr.Zero);
        var icons=FindWindowEx(pm,IntPtr.Zero,"SHELLDLL_DefView",IntPtr.Zero);
        var bg=FindWindowEx(pm,IntPtr.Zero,"WorkerW",IntPtr.Zero);
        bool belowIcons=false;
        for(var h=GetWindow(pm,5);h!=IntPtr.Zero;h=GetWindow(h,2)){
            if(h==bg)break;
            if(h==icons)belowIcons=true;
            GetWindowThreadProcessId(h,out int pid);
            if(pid==host && belowIcons && (GetWindowLong(h,-20)&0x80000)!=0)return h;
        }
        return IntPtr.Zero;
    }
}
"@
$hostProcess=Start-Process -FilePath (Join-Path $appDir 'Stillwall.Host.exe') -PassThru -WindowStyle Hidden
try {
    $results=foreach ($color in [Drawing.Color]::Magenta,[Drawing.Color]::Lime) {
        $file=Join-Path $env:STILLWALL_HOME ($color.Name+'.png')
        $bitmap=[Drawing.Bitmap]::new(128,72)
        $graphics=[Drawing.Graphics]::FromImage($bitmap)
        try {$graphics.Clear($color);$bitmap.Save($file,[Drawing.Imaging.ImageFormat]::Png)} finally {$graphics.Dispose();$bitmap.Dispose()}
        $item=(& $cli import $file | Out-String | ConvertFrom-Json)
        & $cli apply $item.id primary | Out-Null
        if($LASTEXITCODE){throw 'Test wallpaper assignment failed.'}
        $surface=[DesktopImageProbe]::RaisedDesktopSurface($hostProcess.Id)
        if($surface -eq [IntPtr]::Zero){throw 'Expected a layered wallpaper window between the desktop icons and the background.'}
        $capture=Join-Path $env:STILLWALL_HOME 'retained.png'
        & $cli capture $capture | Out-Null
        if($LASTEXITCODE){throw 'The host could not capture the retained frame.'}
        $sample=[Drawing.Bitmap]::new($capture)
        try {
            $match=0
            foreach($x in 20,40,60,80,100) {foreach($y in 12,24,36,48) {
                if($sample.GetPixel($x,$y).ToArgb() -eq $color.ToArgb()){$match++}
            }}
        } finally {$sample.Dispose()}
        [pscustomobject]@{testImage=$color.Name;layered=$true;betweenIconsAndBackground=$true;matchingRetainedPixels=$match;sampledPixels=20}
    }
    $results | ConvertTo-Json
    if(@($results | Where-Object matchingRetainedPixels -ne 20).Count){throw 'The assigned wallpaper retained the wrong image.'}
    $results | ConvertTo-Json | Set-Content (Join-Path $root 'evidence/desktop-image.json')
} finally {
    if(!$hostProcess.HasExited){& $cli exit | Out-Null}
}
