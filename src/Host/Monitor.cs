using System.Runtime.InteropServices;
namespace Stillwall.Host;

// Top-level invisible window receives shell broadcasts even when the studio is closed.
sealed class MonitorWindow : NativeWindow, IDisposable
{
    public static readonly Guid LegacySaver=new("e00958c0-c213-4ace-ac77-fecced2eeea5");
    public static readonly Guid EnergySaver=new("550e8400-e29b-41d4-a716-446655440000");
    static readonly Guid PowerSourceChanged=new("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
    static readonly Guid DisplayState=new("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
    enum PowerSource { Unknown, External, Battery, Backup }
    readonly List<nint> registrations=[],hooks=[];
    readonly Win.EventProc callback;
    Win.EventProc? previewCallback;
    nint previewHook;
    readonly uint taskbar=Win.RegisterWindowMessage("TaskbarCreated");
    public event Action? Changed,Topology,WallpaperChanged;
    public event Action<int,Point,int>? Mouse;
    public event Action<int,int>? Key;
    public event Action? SaverDismiss;
    bool legacy,energy,off,locked;
    PowerSource powerSource;
    public bool EnergySaving=>legacy||energy;
    public bool ExternalPower=>powerSource==PowerSource.External;
    public bool OnBattery=>powerSource==PowerSource.Battery;
    public bool SaverPausesPlayback=>EnergySaving&&!ExternalPower;
    public bool Off=>off;
    public bool Locked=>locked;
    public bool SavingScreen {get;set;}
    [StructLayout(LayoutKind.Sequential)] struct RawDevice{public ushort Page,Usage;public uint Flags;public nint Target;}
    [DllImport("user32")] static extern bool RegisterRawInputDevices(RawDevice[] devices,uint count,uint size);
    [DllImport("user32")] static extern uint GetRawInputData(nint input,uint cmd,nint data,ref uint size,uint headerSize);
    [DllImport("wtsapi32",CharSet=CharSet.Unicode)] static extern bool WTSQuerySessionInformation(nint server,int session,int info,out nint data,out uint bytes);
    [DllImport("wtsapi32")] static extern void WTSFreeMemory(nint data);
    bool listening,keyListening;
    public MonitorWindow()
    {
        CreateHandle(new CreateParams{Caption="Stillwall event receiver"});
        // Some builds accept the modern GUID without sending an initial value.
        // Use the power snapshot until Windows delivers a change notification.
        ReadPowerStatus();
        if(WTSQuerySessionInformation(0,-1,25,out var data,out var bytes)){
            try{locked=bytes>=20&&Marshal.ReadInt32(data)==1&&Marshal.ReadInt32(data,16)==0;}
            finally{WTSFreeMemory(data);}
        }
        foreach(var guid in new[]{LegacySaver,EnergySaver,DisplayState,PowerSourceChanged}){
            var g=guid;var n=Win.RegisterPowerSettingNotification(Handle,ref g,0);if(n!=0)registrations.Add(n);
        }
        Win.WTSRegisterSessionNotification(Handle,0);
        callback=OnWinEvent;
    }
    void ReadPowerStatus()
    {
        if(!Win.GetSystemPowerStatus(out var status)){
            legacy=true;
            powerSource=PowerSource.Unknown;
            return;
        }
        legacy=status.Saver==1;
        bool charging=status.Battery!=255&&(status.Battery&8)!=0;
        powerSource=status.AC==1||charging?PowerSource.External:
            status.AC==0?PowerSource.Battery:PowerSource.Unknown;
    }
    public void ObserveCoverage(bool enable)
    {
        if(enable==(hooks.Count>0))return;
        if(!enable){foreach(var h in hooks)Win.UnhookWinEvent(h);hooks.Clear();return;}
        foreach(var (first,last) in new (uint,uint)[]{(3,3),(0x16,0x17),(0x8001,0x8004),(0x800b,0x800b),(0x8017,0x8018)}){
            var hook=Win.SetWinEventHook(first,last,0,callback,0,0,2);
            if(hook!=0)hooks.Add(hook);
        }
    }
    void OnWinEvent(nint hook,uint evt,nint window,int obj,int child,uint tid,uint time)
    {
        if(window!=0&&obj==0&&child==0&&(evt==0x8001||Win.GetAncestor(window,2)==window))Changed?.Invoke();
    }
    public void ObservePreview(nint window)
    {
        if(previewHook!=0)Win.UnhookWinEvent(previewHook);
        previewHook=0;previewCallback=null;
        if(window==0)return;
        uint thread=Win.GetWindowThreadProcessId(window,out var pid);
        previewCallback=(_,_,h,obj,child,_,_)=>{if(h==window&&obj==0&&child==0)Changed?.Invoke();};
        previewHook=Win.SetWinEventHook(0x8001,0x8001,0,previewCallback,pid,thread,0);
    }
    public void ListenMouse(bool enable)
    {
        if(listening==enable)return;
        var targets=new[]{new RawDevice{Page=1,Usage=2,Flags=enable?0x100u:1u,Target=enable?Handle:0}};
        if(RegisterRawInputDevices(targets,1,(uint)Marshal.SizeOf<RawDevice>()))listening=enable;
    }
    public void ListenSaverKeyboard(bool enable)
    {
        if(keyListening==enable)return;
        var d=new[]{new RawDevice{Page=1,Usage=6,Flags=enable?0x100u:1u,Target=enable?Handle:0}};
        if(RegisterRawInputDevices(d,1,(uint)Marshal.SizeOf<RawDevice>()))keyListening=enable;
    }
    unsafe void Input(nint data)
    {
        if(!SavingScreen && !Win.Desktop(Win.GetForegroundWindow()))return;
        uint header=(uint)(IntPtr.Size==8?24:16),len=0;
        GetRawInputData(data,0x10000003,0,ref len,header);
        if(len==0||len>512)return;
        byte* buf=stackalloc byte[(int)len];
        if(GetRawInputData(data,0x10000003,(nint)buf,ref len,header)!=len)return;
        if(SavingScreen){SaverDismiss?.Invoke();return;}
        if(*(uint*)buf==1){
            var key=*(ushort*)(buf+header+6);
            var message=*(int*)(buf+header+8);
            if(message is 0x100 or 0x101)Key?.Invoke(message,key);
            return;
        }
        if(*(uint*)buf!=0)return;
        ushort buttons=*(ushort*)(buf+header+4);
        int msg=(buttons&1)!=0?0x201:(buttons&2)!=0?0x202:0x200;
        Mouse?.Invoke(msg,Cursor.Position,Control.MouseButtons.HasFlag(MouseButtons.Left)?1:0);
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0xff){Input(m.LParam);}
        else if(m.Msg==0x218 && m.WParam==0x8013 && m.LParam!=0)
        {
            var guid=Marshal.PtrToStructure<Guid>(m.LParam);
            if(Marshal.ReadInt32(m.LParam,16)>=4){
                int state=Marshal.ReadInt32(m.LParam,20);
                if(guid==LegacySaver)legacy=state!=0;else if(guid==EnergySaver)energy=state!=0;
                else if(guid==PowerSourceChanged)powerSource=state switch{
                    0=>PowerSource.External,1=>PowerSource.Battery,2=>PowerSource.Backup,_=>PowerSource.Unknown
                };
                else if(guid==DisplayState)off=state==0;
                Changed?.Invoke();
            }
        }
        else if(m.Msg==0x2b1){if(m.WParam==7)locked=true;if(m.WParam==8)locked=false;Changed?.Invoke();}
        else if(m.Msg==0x007e || (uint)m.Msg==taskbar)Topology?.Invoke();
        else if((m.Msg==0x1a && m.WParam==20) || m.Msg==0x0320)WallpaperChanged?.Invoke();
        else if(m.Msg==0x218 && (m.WParam==7||m.WParam==10||m.WParam==18)){ReadPowerStatus();Changed?.Invoke();}
        base.WndProc(ref m);
    }
    public void Dispose(){ObservePreview(0);ListenMouse(false);ListenSaverKeyboard(false);foreach(var h in hooks)if(h!=0)Win.UnhookWinEvent(h);
        foreach(var h in registrations)Win.UnregisterPowerSettingNotification(h);Win.WTSUnRegisterSessionNotification(Handle);DestroyHandle();}
}

