using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;

namespace Stillwall.Host;

internal static class Win
{
    internal delegate bool EnumProc(nint hwnd,nint data);
    internal delegate void EventProc(nint hook,uint evt,nint hwnd,int obj,int child,uint thread,uint time);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect {public int Left,Top,Right,Bottom; public Box Box=>new(Left,Top,Right-Left,Bottom-Top);}
    [StructLayout(LayoutKind.Sequential)] internal struct Point {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] internal struct Power {public byte AC,Battery,Percent,Saver;public uint Remaining,Full;}
    [DllImport("user32")] internal static extern bool EnumWindows(EnumProc fn,nint arg);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern nint FindWindow(string cls,string? name);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern nint FindWindowEx(nint parent,nint after,string cls,string? name);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd,StringBuilder buf,int len);
    [DllImport("user32")] internal static extern nint SendMessageTimeout(nint hwnd,uint msg,nint wp,nint lp,uint flags,uint timeout,out nint res);
    [DllImport("user32")] internal static extern nint SendMessage(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32")] internal static extern bool PostMessage(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32")] internal static extern nint SetParent(nint hwnd,nint parent);
    [DllImport("user32")] internal static extern nint GetParent(nint hwnd);
    [DllImport("user32")] internal static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32")] internal static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] internal static extern int GetWindowLong(nint hwnd,int n);
    [DllImport("user32")] internal static extern int SetWindowLong(nint hwnd,int n,int flags);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32")] internal static extern int MapWindowPoints(nint from,nint to,ref Point p,uint count);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32")] internal static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32")] internal static extern bool GetLayeredWindowAttributes(nint hwnd,out uint key,out byte alpha,out uint flags);
    [DllImport("user32")] internal static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint min,uint max,nint mod,EventProc cb,uint pid,uint thread,uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] internal static extern nint RegisterPowerSettingNotification(nint hwnd,ref Guid id,uint flags);
    [DllImport("user32")] internal static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string name);
    [DllImport("kernel32")] internal static extern bool GetSystemPowerStatus(out Power status);
    [DllImport("wtsapi32")] internal static extern bool WTSRegisterSessionNotification(nint hwnd,int flags);
    [DllImport("wtsapi32")] internal static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("user32")] internal static extern bool LockWorkStation();
    [DllImport("dwmapi",EntryPoint="DwmGetWindowAttribute")] static extern int DwmInt(nint h,int key,out int value,int size);
    [DllImport("dwmapi",EntryPoint="DwmGetWindowAttribute")] static extern int DwmRect(nint h,int key,out Rect value,int size);
    [DllImport("shell32")] internal static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32")] internal static extern bool PrintWindow(nint h,nint dc,uint flags);
    [DllImport("user32")] internal static extern bool ShowWindow(nint h,int cmd);
    [DllImport("user32")] internal static extern bool SystemParametersInfo(int action,int param,string file,int flags);
    [DllImport("user32")] static extern int GetWindowRgn(nint hwnd,nint rgn);
    [DllImport("gdi32")] static extern nint CreateRectRgn(int l,int t,int r,int b);
    [DllImport("gdi32")] static extern uint GetRegionData(nint hrgn,uint size,nint data);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    public static string Class(nint hwnd){var b=new StringBuilder(128);GetClassName(hwnd,b,128);return b.ToString();}
    public static bool Desktop(nint h)=>Class(h) is "Progman" or "WorkerW";
    public static (nint parent,nint after) Layer()
    {
        var pm=FindWindow("Progman",null);
        if(pm==0)return default;
        SendMessageTimeout(pm,0x052c,13,1,2,800,out _);
        if((GetWindowLong(pm,-20)&0x00200000)!=0 && FindWindowEx(pm,0,"SHELLDLL_DefView",null) is var icons && icons!=0)
            return(pm,icons);
        nint worker=0;
        EnumWindows((w,_)=>{if(FindWindowEx(w,0,"SHELLDLL_DefView",null)!=0)worker=FindWindowEx(0,w,"WorkerW",null);
            return worker==0;},0);
        return(worker,0);
    }
    public static void Child(nint window,nint parent)
    {
        SetWindowLong(window,-16,(GetWindowLong(window,-16)&~unchecked((int)0x80cf0000))|0x40000000);
        SetParent(window,parent);
        if(GetParent(window)!=parent)throw new InvalidOperationException("Windows refused desktop attachment.");
    }
    public static List<Box> Windows()
    {
        List<Box> windows=[];
        EnumWindows((h,unused)=>{
            if(!IsWindowVisible(h)||IsIconic(h))return true;
            if(Desktop(h)) return FindWindowEx(h,0,"SHELLDLL_DefView",null)==0;
            if(DwmInt(h,14,out var cloak,4)==0&&cloak!=0)return true;
            int ex=GetWindowLong(h,-20);
            if((ex&0x20)!=0)return true;
            if((ex&0x80000)!=0 && (!GetLayeredWindowAttributes(h,out _,out var alpha,out var flags)||(flags&1)!=0||((flags&2)!=0&&alpha<255)))return true;
            if(!GetWindowRect(h,out var outer))return true;
            if(DwmRect(h,9,out var bounds,16)!=0)bounds=outer;
            if(bounds.Right<=bounds.Left||bounds.Bottom<=bounds.Top)return true;
            var rgn=CreateRectRgn(0,0,0,0);
            try
            {
                int shape=GetWindowRgn(h,rgn);
                if(shape==0)windows.Add(bounds.Box);
                else if(shape>1)
                {
                    uint bytes=GetRegionData(rgn,0,0);
                    if(bytes>=32 && bytes<=1024*1024)
                    {
                        var buf=Marshal.AllocHGlobal((int)bytes);
                        try{if(GetRegionData(rgn,bytes,buf)==bytes)
                            for(int offset=32;offset+16<=bytes;offset+=16){
                                var r=Marshal.PtrToStructure<Rect>(buf+offset);
                                var clip=Rectangle.Intersect(Rectangle.FromLTRB(outer.Left+r.Left,outer.Top+r.Top,outer.Left+r.Right,outer.Top+r.Bottom),
                                    Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom));
                                if(!clip.IsEmpty)windows.Add(new(clip.X,clip.Y,clip.Width,clip.Height));
                            }}finally{Marshal.FreeHGlobal(buf);}
                    }
                }
            }finally{DeleteObject(rgn);}
            return true;
        },0);
        return windows;
    }
    public static string ForegroundProcess(nint window)
    {
        GetWindowThreadProcessId(window,out uint pid);
        try{using var p=Process.GetProcessById((int)pid);return p.ProcessName;}catch{return "";}
    }
}

