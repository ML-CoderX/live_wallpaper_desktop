param([switch]$Physical)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$env:STILLWALL_INSTANCE=[guid]::NewGuid().ToString('N')
$env:STILLWALL_HOME=Join-Path $root ('.build/desktop-image-'+$env:STILLWALL_INSTANCE)
$null=New-Item -ItemType Directory $env:STILLWALL_HOME
$appDir=Join-Path $root '.build/app'
$cli=Join-Path $appDir 'wallctl.exe'
Add-Type -AssemblyName System.Drawing.Common
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMonitorPicture {
    void Set([MarshalAs(UnmanagedType.LPWStr)] string monitor,[MarshalAs(UnmanagedType.LPWStr)] string path);
    [return: MarshalAs(UnmanagedType.LPWStr)] string Get([MarshalAs(UnmanagedType.LPWStr)] string monitor);
}
public static class DesktopImageProbe {
    public static string WindowsPicture(string monitor){
        var api=(IMonitorPicture)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")));
        try{return api.Get(monitor);}finally{Marshal.ReleaseComObject(api);}
    }
    [DllImport("user32")] public static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] public static extern int ReleaseDC(IntPtr window,IntPtr dc);
    [DllImport("gdi32")] public static extern uint GetPixel(IntPtr dc,int x,int y);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(long point);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int capacity);
    static string ClassName(IntPtr window) {var s=new System.Text.StringBuilder(128);GetClassName(window,s,128);return s.ToString();}
    public static string Context(int x,int y) => ClassName(GetForegroundWindow())+" / "+ClassName(WindowFromPoint(((long)y<<32)|(uint)x));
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
    $monitor=(& $cli displays | Out-String | ConvertFrom-Json | Where-Object primary).id
    $original=[DesktopImageProbe]::WindowsPicture($monitor)
    if($Physical){
        $shell=New-Object -ComObject Shell.Application
        $screen=[Windows.Forms.Screen]::PrimaryScreen.Bounds
    }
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
        $row=[ordered]@{testImage=$color.Name;layered=$true;betweenIconsAndBackground=$true;matchingRetainedPixels=$match;sampledPixels=20}
        $windowsPath=[DesktopImageProbe]::WindowsPicture($monitor)
        if(!$windowsPath.StartsWith((Join-Path $env:STILLWALL_HOME 'DesktopPictures'),[StringComparison]::OrdinalIgnoreCase)){throw 'Windows still has the previous wallpaper.'}
        $windowsPicture=[Drawing.Bitmap]::new($windowsPath)
        try{
            $row.windowsPictureMatched=($windowsPicture.GetPixel([int]($windowsPicture.Width/2),[int]($windowsPicture.Height/2)).ToArgb() -eq $color.ToArgb())
            if(!$row.windowsPictureMatched){throw 'Windows selected a different picture.'}
        }finally{$windowsPicture.Dispose()}
        if($Physical){
            if($Physical -and $color.Name -eq 'Magenta' -and [DesktopImageProbe]::Context($screen.Width/2,$screen.Height/2) -notmatch '/ (SysListView32|SHELLDLL_DefView|Progman|WorkerW)'){
                $shell.ToggleDesktop()
                $toggled=$true
                Start-Sleep -Milliseconds 450
            }
            $matchesOnScreen=0
            for($attempt=0;$attempt -lt 15 -and $matchesOnScreen -lt 16;$attempt++){
                Start-Sleep -Milliseconds 120
                [Windows.Forms.Application]::DoEvents()
                $matchesOnScreen=0
                $dc=[DesktopImageProbe]::GetDC([IntPtr]::Zero)
                try{
                    foreach($x in 0.25,0.375,0.5,0.625,0.75){foreach($y in 0.25,0.4,0.6,0.75){
                        $pixel=[DesktopImageProbe]::GetPixel($dc,($screen.Left+$screen.Width*$x),($screen.Top+$screen.Height*$y))
                        if($pixel -eq [uint32]::MaxValue){throw 'Windows did not grant access to pixels on the active desktop.'}
                        if([Math]::Abs(($pixel -band 255)-[int]$color.R) -lt 16 -and
                           [Math]::Abs((($pixel -shr 8) -band 255)-[int]$color.G) -lt 16 -and
                           [Math]::Abs((($pixel -shr 16) -band 255)-[int]$color.B) -lt 16){$matchesOnScreen++}
                    }}
                }finally{$null=[DesktopImageProbe]::ReleaseDC([IntPtr]::Zero,$dc)}
            }
            $row.matchingScreenPixels=$matchesOnScreen
            if($matchesOnScreen -lt 16){
                $row.windowContext=[DesktopImageProbe]::Context($screen.Left+$screen.Width/2,$screen.Top+$screen.Height/2)
                $row.lastRgb=$pixel.ToString('X6')
                $row.output=(& $cli status | Out-String | ConvertFrom-Json).outputs[0].reason
            }
        }
        [pscustomobject]$row
    }
    $results | ConvertTo-Json
    & $cli close all | Out-Null
    if($LASTEXITCODE -or [DesktopImageProbe]::WindowsPicture($monitor) -ne $original){throw 'Closing the wallpaper did not restore the previous Windows picture.'}
    if(@($results | Where-Object matchingRetainedPixels -ne 20).Count){throw 'The assigned wallpaper retained the wrong image.'}
    if($Physical -and @($results | Where-Object matchingScreenPixels -lt 16).Count){throw 'The visible desktop did not display the assigned image.'}
    $fileName=if($Physical){'desktop-physical.json'}else{'desktop-image.json'}
    $results | ConvertTo-Json | Set-Content (Join-Path $root ('evidence/'+$fileName))
} finally {
    try{if(!$hostProcess.HasExited){& $cli exit | Out-Null}}finally{
        if($toggled -and [DesktopImageProbe]::Context($screen.Width/2,$screen.Height/2) -match '/ (SysListView32|SHELLDLL_DefView|Progman|WorkerW)'){$shell.ToggleDesktop()}
    }
}
