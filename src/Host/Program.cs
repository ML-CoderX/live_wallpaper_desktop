using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinTimer=System.Windows.Forms.Timer;

namespace Stillwall.Host;
static class Program
{
    [STAThread] static void Main()
    {
        using var unique=new Mutex(true,@"Local\"+Bus.Pipe,out bool first);if(!first)return;
        ApplicationConfiguration.Initialize();
        Application.ThreadException+=(_,e)=>HostLog.Write(e.Exception.ToString());
        try{using var host=new Engine();Application.Run(host);}catch(Exception e){HostLog.Write(e.ToString());}
    }
}
sealed partial class Engine : ApplicationContext
{
    readonly Settings s=Settings.Load();
    Library Library=>new(s.Library);
    readonly MonitorWindow events=new();
    readonly Control dispatcher=new();
    readonly WinTimer debounce=new(){Interval=110};
    readonly SemaphoreSlim gate=new(1,1);
    readonly SemaphoreSlim libraryGate=new(1,1);
    readonly CancellationTokenSource stop=new();
    readonly Dictionary<string,Surface> outputs=new();
    readonly DesktopPictures desktopPictures=new();
    readonly Dashboard dashboard=new(()=>Studio("--dashboard"));
    readonly Dictionary<string,string?> windowsBackgrounds=new();
    readonly Dictionary<string,Form> blanks=new();
    readonly NotifyIcon tray;
    nint parent,after,preview;
    bool refresh=true,saver,exiting,syncRunning,syncAgain;
    long saverStart; string? lastFault;
    TaskCompletionSource? saverFinished;
    readonly Dictionary<string,double> coverage=new();
    public Engine()
    {
        _=dispatcher.Handle;
        if(!File.Exists(Files.StatePath)){
            foreach(var source in Directory.Exists(Path.Combine(Files.Install,"Samples"))?Directory.GetDirectories(Path.Combine(Files.Install,"Samples")):[]){
                try{Library.Import(source);}catch(Exception e){HostLog.Write("sample: "+e.Message);}
            }s.Save();
        }
        var menu=new ContextMenuStrip();menu.Items.Add("Open Stillwall",null,(_,_)=>Studio());
        menu.Items.Add("Pause / resume",null,async(_,_)=>await Run(["pause",(!s.Paused).ToString()]));
        menu.Items.Add("Exit",null,async(_,_)=>{await Run(["exit"]);ExitThread();});
        tray=new(){Icon=SystemIcons.Application,Text="Stillwall",Visible=s.TrayVisible,ContextMenuStrip=menu};tray.DoubleClick+=(_,_)=>Studio();
        events.Changed+=Schedule;
        events.Topology+=()=>{if(!saver)refresh=true;windowsBackgrounds.Clear();Schedule();};
        events.WallpaperChanged+=()=>{if(dashboard.Settings.Enabled){windowsBackgrounds.Clear();Schedule();}};
        events.Mouse+=(msg,pt,key)=>{if(!dashboard.Mouse(msg,pt)&&s.Input)foreach(var surf in outputs.Values.Where(w=>w.Live&&w.MonitorBounds.Contains(pt)))surf.ForwardMouse(msg,pt,key);};
        events.Key+=(msg,vk)=>{if(s.Keyboard)foreach(var surf in outputs.Values.Where(w=>w.Live&&w.MonitorBounds.Contains(Cursor.Position)))surf.ForwardKey(msg,vk);};
        events.SaverDismiss+=()=>{if(saver&&preview==0&&Environment.TickCount64-saverStart>350)_=Run(["screensaver","dismiss"]);};
        debounce.Tick+=async(_,_)=>{debounce.Stop();await Sync();};
        Schedule();_=Listen();
    }
    static void Studio(string arguments="")=>Process.Start(new ProcessStartInfo(Bus.Exe("Stillwall"),arguments){UseShellExecute=false});
    void Schedule(){
        if(exiting)return;
        if(syncRunning){syncAgain=true;return;}
        if(!debounce.Enabled)debounce.Start();
    }
    async Task Listen()
    {
        while(!stop.IsCancellationRequested)
        {
            try{
                var pipe=new NamedPipeServerStream(Bus.Pipe,PipeDirection.InOut,8,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                try{await pipe.WaitForConnectionAsync(stop.Token);}catch{pipe.Dispose();throw;}
                _=Serve(pipe);
            }catch(OperationCanceledException){break;}catch(Exception e){HostLog.Write(e.Message);await Task.Delay(300);}
        }
    }
    async Task Serve(NamedPipeServerStream pipe)
    {
        using(pipe)try{
            using var reader=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
            using var writer=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
            var request=await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var args=JsonSerializer.Deserialize<string[]>(request??"[]")??[];
            Reply res;
            if(args is ["screensaver","wait"]){
                if(saverFinished!=null)await saverFinished.Task.WaitAsync(stop.Token);
                res=new(true,"Screensaver finished");
            }else res=await Run(args);
            await writer.WriteLineAsync(JsonSerializer.Serialize(res));
            if(args is ["exit"]&&res.Ok)dispatcher.BeginInvoke(ExitThread);
        }catch(Exception e){HostLog.Write("IPC "+e.Message);}
    }
    async Task<Reply> Run(string[] args)
    {
        string? verb=args.FirstOrDefault();
        bool libraryOperation=verb is "import" or "depth" or "export" or "remove" or "library" or "rename";
        bool background=verb is "import" or "depth" or "export";
        if(libraryOperation)await libraryGate.WaitAsync();
        if(!background)await gate.WaitAsync();
        try{
            var result=background?await Task.Run(()=>Command(args)):await Command(args);
            return new(true,result);
        }catch(Exception e){return new(false,e.GetBaseException().Message);}
        finally{if(!background)gate.Release();if(libraryOperation)libraryGate.Release();}
    }
    async Task Sync()
    {
        syncRunning=true;
        await gate.WaitAsync();
        try{await Reconcile();}
        catch(Exception e){lastFault=e.GetBaseException().Message;HostLog.Write("desktop "+lastFault);}
        finally{gate.Release();syncRunning=false;if(syncAgain){syncAgain=false;Schedule();}}
    }
    static string Name(Screen d)=>DisplayIdentity.Get(d.DeviceName);
    int Volume(string display)=>!saver&&s.DesktopOnlyAudio&&!Win.Desktop(Win.GetForegroundWindow())?0:
        s.AudioDisplay=="all"||s.AudioDisplay==display||(s.AudioDisplay=="primary"&&display==Name(Screen.PrimaryScreen!))?(saver?s.SaverVolume:s.Volume):0;
    async Task Drop(string key)
    {
        var surf=outputs[key];
        try{await surf.Freeze();}finally{outputs.Remove(key);surf.Dispose();}
    }
    async Task Reconcile()
    {
        if(exiting)return;
        var screens=Screen.AllScreens;
        if(refresh||(!saver&&parent!=0&&!Win.IsWindow(parent))){
            var layer=saver?(parent,after):Win.Layer();
            if(layer!=(parent,after))foreach(var k in outputs.Keys.ToArray())await Drop(k);
            (parent,after)=layer;refresh=false;
        }
        bool observe=!saver&&!events.SaverPausesPlayback&&!events.Locked&&!events.Off&&!s.Paused&&!s.ReducedMotion&&
            (dashboard.Settings.Enabled||screens.Any(d=>s.Assigned(Name(d))!=null));
        events.ObserveCoverage(observe);
        var windows=observe?Win.Windows():[];
        nint fg=Win.GetForegroundWindow();
        bool appRule=!saver&&((s.ForegroundPause&&!Win.Desktop(fg)&&fg!=0)||
            (s.OnBatteryPause&&events.OnBattery)||
            (s.PauseApps.Length>0&&s.PauseApps.Contains(Win.ForegroundProcess(fg),StringComparer.OrdinalIgnoreCase))||
            (s.RemotePause&&SystemInformation.TerminalServerSession)||
            (s.GamePause&&Win.SHQueryUserNotificationState(out int state)==0&&state==3));
        var wanted=new HashSet<string>();
        var blankDisplays=new HashSet<string>();
        var dashboardDisplays=new HashSet<string>();
        var raisedDisplays=new HashSet<string>();
        bool allCovered=s.PauseAllDisplays&&screens.Any(d=>Visibility.Fraction(new(d.Bounds.X,d.Bounds.Y,d.Bounds.Width,d.Bounds.Height),windows)>=s.Coverage/100d);
        Rectangle span=screens.Select(d=>d.Bounds).Aggregate(Rectangle.Union);
        if(preview!=0&&!Win.IsWindow(preview))EndSaver();
        foreach(var d in screens)
        {
            var key=Name(d);string? id=(saver?s.SaverDisplays.GetValueOrDefault(key):null)??s.Assigned(key);
            if(saver&&preview==0&&id==null){
                blankDisplays.Add(key);
                if(!blanks.TryGetValue(key,out var blank)){
                    blank=new Form{FormBorderStyle=FormBorderStyle.None,BackColor=Color.Black,ShowInTaskbar=false,TopMost=true,StartPosition=FormStartPosition.Manual,Bounds=d.Bounds};
                    blanks[key]=blank;blank.Show();
                }else blank.Bounds=d.Bounds;
            }
            if(id==null || (!saver&&parent==0) || (preview!=0&&!d.Primary))continue;
            var bounds=d.Bounds;var scene=s.Layout==Layout.Span?span:bounds;
            if(preview!=0&&Win.GetClientRect(preview,out var client)){bounds=new(0,0,client.Right,client.Bottom);scene=bounds;}
            var config=string.Join("|",s.VideoPlayer,s.WebPlayer,s.HardwareDecode,s.Fit,s.Hdr,s.VideoFilter,s.AudioDevice);
            wanted.Add(key);
            if(outputs.TryGetValue(key,out var old)&&(old.ItemId!=id||old.IsSaver!=saver||old.IsDisposed||old.MonitorBounds!=bounds||old.SceneBounds!=scene||old.ConfigKey!=config||old.PreviewParent!=preview)){
                HostLog.Write($"replace surface: selection={old.ItemId!=id}, saver={old.IsSaver!=saver}, disposed={old.IsDisposed}, bounds={old.MonitorBounds}->{bounds}, configuration={old.ConfigKey!=config}");
                await Drop(key);
            }
            if(!outputs.TryGetValue(key,out var surface)){
                surface=new(key,id,bounds,scene,Library,s,saver,config);
                try{surface.Attach(saver?preview:parent,after);outputs[key]=surface;raisedDisplays.Add(key);if(saver&&preview==0&&s.SaverFade&&!events.SaverPausesPlayback)surface.FadeIn();}catch{surface.Dispose();throw;}
            }
            double covered=saver?0:Visibility.Fraction(new(bounds.X,bounds.Y,bounds.Width,bounds.Height),windows);
            coverage[key]=covered;
            string reason=Visibility.Reason(events.SaverPausesPlayback,events.Off,events.Locked,s.Paused,s.ReducedMotion,appRule,allCovered?1:covered,s.Coverage);
            if(s.Layout!=Layout.PerDisplay&&reason=="visible"&&!surface.Live&&outputs.Values.FirstOrDefault(o=>o!=surface&&o.ItemId==id&&o.Live) is {} peer&&await peer.Position() is double position)
                await surface.Seek(position);
            await surface.SetMode(reason,Volume(key));
            if(!saver&&!surface.Live&&surface.NeedsDesktopPicture){
                surface.NeedsDesktopPicture=false;
                try{desktopPictures.Apply(surface);surface.DesktopPictureError=null;}
                catch(Exception ex){surface.DesktopPictureError=ex.GetBaseException().Message;HostLog.Write("Desktop picture: "+surface.DesktopPictureError);}
            }
        }
        foreach(var key in desktopPictures.Displays.Where(k=>s.Assigned(k)==null).ToArray())desktopPictures.Release(key);
        foreach(var k in outputs.Keys.Except(wanted).ToArray())await Drop(k);
        foreach(var k in blanks.Keys.Except(blankDisplays).ToArray()){blanks[k].Dispose();blanks.Remove(k);}
        if(dashboard.Settings.Enabled&&!saver&&parent!=0)
        {
            foreach(var screen in screens)
            {
                string key=Name(screen);
                var surface=outputs.GetValueOrDefault(key);
                var bounds=screen.Bounds;
                double covered=surface!=null?coverage.GetValueOrDefault(key):Visibility.Fraction(new(bounds.X,bounds.Y,bounds.Width,bounds.Height),windows);
                string reason=Visibility.Reason(events.SaverPausesPlayback,events.Off,events.Locked,s.Paused,s.ReducedMotion,appRule,allCovered?1:covered,s.Coverage);
                try
                {
                    string? source=surface?.DashboardSource;
                    if(surface==null&&!windowsBackgrounds.TryGetValue(key,out source))
                    {
                        try { source=desktopPictures.Current(key); }
                        catch(COMException) { source=null; }
                        windowsBackgrounds[key]=source;
                    }
                    dashboard.Update(key,screen,parent,after,reason,source,surface?.Live==true,
                        surface!=null?s.Fit:"cover",surface?.SceneBounds??bounds,raisedDisplays.Contains(key));
                    dashboardDisplays.Add(key);
                }
                catch(Exception ex) { lastFault=ex.GetBaseException().Message;HostLog.Write("Dashboard: "+lastFault); }
            }
        }
        dashboard.Retain(dashboardDisplays);
        events.ListenMouse((saver&&preview==0)||(!saver&&(dashboard.Active||s.Input&&outputs.Values.Any(o=>o.Live))));
        events.ListenSaverKeyboard((saver&&preview==0)||(!saver&&s.Keyboard&&Win.Desktop(fg)&&outputs.Values.Any(o=>o.Live)));
    }
    protected override void ExitThreadCore()
    {
        exiting=true;stop.Cancel();debounce.Dispose();tray.Visible=false;tray.Dispose();events.Dispose();dashboard.Dispose();
        foreach(var key in desktopPictures.Displays.ToArray())desktopPictures.Release(key);
        foreach(var surf in outputs.Values)surf.Dispose();
        foreach(var blank in blanks.Values)blank.Dispose();
        dispatcher.Dispose();base.ExitThreadCore();
    }
    void EndSaver()
    {
        saver=false;preview=0;events.ObservePreview(0);events.SavingScreen=false;events.ListenSaverKeyboard(false);
        saverFinished?.TrySetResult();saverFinished=null;refresh=true;
    }
}
static class DisplayIdentity
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Device{
        public int Size;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;}
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool EnumDisplayDevices(string name,uint index,ref Device d,uint flags);
    public static string Get(string name){Device d=new(){Size=Marshal.SizeOf<Device>()};return EnumDisplayDevices(name,0,ref d,1)&&!string.IsNullOrEmpty(d.Id)?d.Id:name;}
}

