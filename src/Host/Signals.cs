using NAudio.Wave;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Dsp;
using Windows.Media.Control;
using System.Runtime.InteropServices;
using System.Net.NetworkInformation;
namespace Stillwall.Host;

sealed class Signals : IDisposable, IMMNotificationClient
{
    internal static int ActiveAudio,ActiveHardware;
    readonly Action<string,object> send;
    WasapiLoopbackCapture? capture;
    MMDeviceEnumerator? devices; MMDevice? device;
    System.Windows.Forms.Timer? system;
    GlobalSystemMediaTransportControlsSessionManager? media;
    GlobalSystemMediaTransportControlsSession? session;
    bool disposed; long last;
    readonly string requestedEndpoint;
    readonly SynchronizationContext? ui=SynchronizationContext.Current;
    string? currentEndpoint;
    ulong oldIdle,oldKernel,oldUser;
    [DllImport("kernel32")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    public Signals(string[] requested,Settings s,Action<string,object> send)
    {
        this.send=send;requestedEndpoint=s.AudioDevice;
        if(requested.Contains("spectrum"))try{
            devices=new();devices.RegisterEndpointNotificationCallback(this);BindAudio();
        }catch(Exception e){HostLog.Write("Audio visualizer: "+e.Message);}
        if(requested.Contains("hardware")){
            GetSystemTimes(out oldIdle,out oldKernel,out oldUser);
            system=new(){Interval=1000};system.Tick+=(_,_)=>Hardware();system.Start();Interlocked.Increment(ref ActiveHardware);
        }
        if(requested.Contains("music"))_=AttachMusic();
    }
    void BindAudio()
    {
        if(disposed||devices==null)return;
        try{
            MMDevice? next=null;
            if(requestedEndpoint!="default")try{next=devices.GetDevice(requestedEndpoint);if(next.State!=DeviceState.Active){next.Dispose();next=null;}}catch(COMException){}
            next??=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            if(next.ID==currentEndpoint){next.Dispose();return;}
            StopAudio();device=next;capture=new(device);capture.DataAvailable+=Samples;capture.StartRecording();currentEndpoint=next.ID;Interlocked.Increment(ref ActiveAudio);
        }catch(Exception ex){StopAudio();HostLog.Write("Audio device: "+ex.Message);}
    }
    void StopAudio(){
        if(capture!=null){capture.DataAvailable-=Samples;capture.StopRecording();capture.Dispose();capture=null;}
        if(currentEndpoint!=null)Interlocked.Decrement(ref ActiveAudio);
        device?.Dispose();device=null;currentEndpoint=null;
    }
    public void OnDefaultDeviceChanged(DataFlow flow,Role role,string defaultDeviceId){if(flow==DataFlow.Render&&role==Role.Multimedia)ui?.Post(_=>BindAudio(),null);}
    public void OnDeviceStateChanged(string id,DeviceState state){if(id==currentEndpoint||id==requestedEndpoint)ui?.Post(_=>BindAudio(),null);}
    public void OnDeviceRemoved(string id)=>OnDeviceStateChanged(id,DeviceState.NotPresent);
    public void OnDeviceAdded(string id)=>OnDeviceStateChanged(id,DeviceState.Active);
    public void OnPropertyValueChanged(string id,PropertyKey key){}
    void Samples(object? sender,WaveInEventArgs e)
    {
        if(disposed||capture==null||Environment.TickCount64-last<33)return;
        last=Environment.TickCount64;
        int stride=capture.WaveFormat.BlockAlign;
        if(capture.WaveFormat.BitsPerSample!=32||e.BytesRecorded<256*stride)return;
        var fft=new Complex[256];
        for(int i=0;i<256;i++)fft[i].X=BitConverter.ToSingle(e.Buffer,i*stride)*(float)FastFourierTransform.HannWindow(i,256);
        FastFourierTransform.FFT(true,8,fft);
        var bands=fft.Take(128).Select(v=>Math.Sqrt(v.X*v.X+v.Y*v.Y)).ToArray();
        send("spectrum",bands);
    }
    void Hardware()
    {
        GetSystemTimes(out var i,out var k,out var u);
        double total=(k-oldKernel)+(u-oldUser);
        double cpu=total>0?1-(i-oldIdle)/total:0;oldIdle=i;oldKernel=k;oldUser=u;
        var mem=Windows.System.Diagnostics.SystemDiagnosticInfo.GetForCurrentSystem().MemoryUsage.GetReport();
        long received=0,sent=0;
        foreach(var link in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)){
            try{var counters=link.GetIPStatistics();received+=counters.BytesReceived;sent+=counters.BytesSent;}catch(NetworkInformationException){}
        }
        send("hardware",new{cpu,availableBytes=mem.AvailableSizeInBytes,totalBytes=mem.TotalPhysicalSizeInBytes,networkReceivedBytes=received,networkSentBytes=sent});
    }
    async Task AttachMusic()
    {
        try{
            var manager=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if(disposed)return;media=manager;media.CurrentSessionChanged+=SessionChanged;BindSession();
        }catch(Exception e){HostLog.Write("Media session: "+e.Message);}
    }
    void SessionChanged(GlobalSystemMediaTransportControlsSessionManager s,CurrentSessionChangedEventArgs e)=>BindSession();
    void BindSession()
    {
        if(session!=null)session.MediaPropertiesChanged-=MusicChanged;
        session=media?.GetCurrentSession();
        if(session!=null)session.MediaPropertiesChanged+=MusicChanged;
        _=EmitMusic();
    }
    void MusicChanged(GlobalSystemMediaTransportControlsSession s,MediaPropertiesChangedEventArgs e)=>_=EmitMusic();
    async Task EmitMusic()
    {
        try{var props=session==null?null:await session.TryGetMediaPropertiesAsync();if(!disposed)send("music",new{title=props?.Title,artist=props?.Artist,album=props?.AlbumTitle});}catch{}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;system?.Dispose();if(system!=null)Interlocked.Decrement(ref ActiveHardware);
        devices?.UnregisterEndpointNotificationCallback(this);StopAudio();devices?.Dispose();
        if(media!=null)media.CurrentSessionChanged-=SessionChanged;
        if(session!=null)session.MediaPropertiesChanged-=MusicChanged;
    }
}
static class HostLog
{
    static readonly object gate=new();
    public static void Write(string line)
    {
        lock(gate)try{
            var path=Path.Combine(Files.Home,"host.log");Directory.CreateDirectory(Files.Home);
            if(File.Exists(path)&&new FileInfo(path).Length>1024*1024)File.Move(path,path+".1",true);
            File.AppendAllText(path,DateTimeOffset.Now.ToString("o")+" "+line+Environment.NewLine);
        }catch(IOException){}
    }
}

