param([string]$App = '.build/app')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$appDir = (Resolve-Path -LiteralPath $App).Path
$token = [guid]::NewGuid().ToString('N')
$env:STILLWALL_INSTANCE = $token
$env:STILLWALL_HOME = Join-Path $root ".build/picker-test-$token"
$cli = Join-Path $appDir 'wallctl.exe'
$source = (Get-Item -LiteralPath (Join-Path $appDir 'Samples/Orbit/current.mp4')).FullName
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PickerDialog {
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    delegate bool Child(IntPtr hwnd,IntPtr data);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr window,Child callback,IntPtr data);
    [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder text,int capacity);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr hwnd,int msg,IntPtr wp,string text,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32")] static extern bool PostMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp);
    public static bool SelectFile(IntPtr dialog,string path) {
        IntPtr edit=IntPtr.Zero,open=IntPtr.Zero;
        EnumChildWindows(dialog,(h,_)=>{
            var cls=new System.Text.StringBuilder(80);
            GetClassName(h,cls,cls.Capacity);
            if(cls.ToString()=="Edit" && GetDlgCtrlID(h)==1148)edit=h;
            if(cls.ToString()=="Button" && GetDlgCtrlID(h)==1)open=h;
            return true;
        },IntPtr.Zero);
        return edit!=IntPtr.Zero && open!=IntPtr.Zero && SendMessageTimeout(edit,12,IntPtr.Zero,path,2,500,out var result)!=IntPtr.Zero && result!=IntPtr.Zero &&
            PostMessage(dialog,0x111,(IntPtr)1,open);
    }
    public static IntPtr Find(int process) {
        IntPtr h=IntPtr.Zero;
        while((h=FindWindowEx(IntPtr.Zero,h,"#32770","Set video wallpaper"))!=IntPtr.Zero) {
            GetWindowThreadProcessId(h,out var pid);
            if(pid==process)return h;
        }
        return IntPtr.Zero;
    }
}
'@
function Find-Control($element, $property, $value) {
    $condition = [Windows.Automation.PropertyCondition]::new($property,$value)
    $element.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Wait-For($action) {
    for ($i=0;$i -lt 80;$i++) {
        $value = & $action
        if ($value) { return $value }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for $action"
}
$ui=Start-Process -FilePath (Join-Path $appDir 'Stillwall.exe') -WindowStyle Hidden -PassThru
try {
    $main=Wait-For { $ui.Refresh(); if ($ui.MainWindowHandle -ne 0) { [Windows.Automation.AutomationElement]::FromHandle($ui.MainWindowHandle) } }
    $name=[Windows.Automation.AutomationElement]::NameProperty
    $button=Wait-For { Find-Control $main $name 'Set video wallpaper' }
    Write-Output 'Found the video action.'
    # The provider's Invoke can wait until its modal dialog has closed.
    $click=Start-Job -ArgumentList $ui.MainWindowHandle.ToInt64() -ScriptBlock {
        param($handle)
        Add-Type -AssemblyName UIAutomationClient
        $window=[Windows.Automation.AutomationElement]::FromHandle([IntPtr]::new($handle))
        $byName=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Set video wallpaper')
        $control=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$byName)
        $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    $h=Wait-For { $handle=[PickerDialog]::Find($ui.Id); if($handle -ne [IntPtr]::Zero){$handle} }
    $directory=[IO.Path]::GetDirectoryName($source)
    $null=Wait-For { [PickerDialog]::SelectFile($h,$directory+'\') }
    $dialog=[Windows.Automation.AutomationElement]::FromHandle($h)
    $file=Wait-For {
        $match=Find-Control $dialog $name 'current.mp4'
        if(!$match){$match=Find-Control $dialog $name 'current'}
        if($match){$match}
    }
    $file.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Output 'Selected the MP4 in the shell dialog.'
    $status=Wait-For {
        $snapshot=(& $cli status | Out-String | ConvertFrom-Json)
        if ($snapshot.outputs.Count -eq 1) { $snapshot }
        $alert=[PickerDialog]::Find($ui.Id)
        if($alert -ne [IntPtr]::Zero -and $alert -ne $h -and $click.State -eq 'Completed'){
            $dialog=[Windows.Automation.AutomationElement]::FromHandle($alert)
            $names=$dialog.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object {$_.Current.Name} | Where-Object {$_}
            if ($names -contains 'OK') {throw ($names -join ' ')}
        }
    }
    $out=$status.outputs[0]
    $imported=(& $cli list | Out-String | ConvertFrom-Json) | Where-Object id -eq $out.itemId
    if ($imported.pack.entry -ne 'current.mp4' -or $imported.pack.title -ne 'current' -or
        !$status.desktopAttached -or $out.parentWindowClass -notin 'Progman','WorkerW' -or $out.error) {
        throw 'Selected video did not reach the desktop.'
    }
    $message=Wait-For {
        $main.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
            ForEach-Object {$_.Current.Name} | Where-Object {$_ -match '^current · (Playing|Showing still)'} | Select-Object -First 1
    }
    $evidence=[ordered]@{file=$imported.pack.entry;assignmentConfirmed=$true;windowParent=$out.parentWindowClass;
        actualStartupSaver=$status.energySaver;live=$out.live;reason=$out.reason;confirmation=$message}
    $evidence | ConvertTo-Json | Set-Content (Join-Path $root 'evidence/video-picker.json')
    $evidence | ConvertTo-Json
} finally {
    if (!$ui.HasExited) { $null=$ui.CloseMainWindow(); if (!$ui.WaitForExit(2000)) { $ui.Kill() } }
    if ($click) { Remove-Job -Job $click -Force }
    if (Test-Path (Join-Path $env:STILLWALL_HOME 'state.json')) { & $cli exit | Out-Null }
}
