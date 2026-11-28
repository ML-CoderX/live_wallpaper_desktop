using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using WinTimer=System.Windows.Forms.Timer;

namespace Stillwall.Host;

interface IPlayer : IDisposable
{
    event Action<string>? Faulted;
    Task Open();
    Task Close();
    Task<double?> Freeze(string destination);
    Task<bool> Snapshot(string destination);
    Task Seek(double seconds);
    Task<double?> Position();
    void Volume(int volume);
    void Property(string name,string value);
    void Mouse(int msg,int x,int y,int key);
    void Key(int msg,int vk);
}
abstract class Player(Panel panel, string entry) : IPlayer
{
    public event Action<string>? Faulted;
    protected void Failed(string reason)=>Faulted?.Invoke(reason);
    protected void ObserveExit(Process p){p.EnableRaisingEvents=true;p.Exited+=(_,_)=>Failed("The wallpaper process exited. Reload to retry.");}
    protected Panel Panel { get; }=panel;
    protected string Entry { get; }=entry;
    public abstract Task Open();
    public abstract void Dispose();
    public virtual Task Close(){Dispose();return Task.CompletedTask;}
    public virtual Task<double?> Freeze(string dest)=>Task.FromResult<double?>(null);
    public virtual Task<bool> Snapshot(string dest)=>Task.FromResult(false);
    public virtual Task Seek(double sec)=>Task.CompletedTask;
    public virtual Task<double?> Position()=>Task.FromResult<double?>(null);
    public virtual void Volume(int volume){}
    public virtual void Property(string name,string value){}
    public virtual void Key(int msg,int vk){}
    public virtual void Mouse(int msg,int x,int y,int key)
    {
        nint target=Win.FindWindowEx(Panel.Handle,0,"Chrome_WidgetWin_0",null);
        if(target==0)target=Panel.Handle;
        Win.PostMessage(target,(uint)msg,key,(y<<16)|(x&65535));
    }
    protected static Process Launch(string exe,string workdir,IEnumerable<string> args)
    {
        var psi=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=workdir};
        foreach(var arg in args)psi.ArgumentList.Add(arg);
        return OwnedProcesses.Track(Process.Start(psi)??throw new IOException("Could not start "+exe));
    }
    protected static void Stop(Process? p)
    {
        if(p==null)return;
        try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}finally{p.Dispose();}
    }
}
sealed class Mpv(Panel panel,string entry,Settings settings,double position,int volume) : Player(panel,entry)
{
    readonly string endpoint="Stillwall-mpv-"+Guid.NewGuid().ToString("N");
    NamedPipeClientStream? pipe; StreamReader? reader; StreamWriter? writer; Process? process;
    readonly SemaphoreSlim serial=new(1,1);
    public override async Task Open()
    {
        string exe=Path.Combine(Files.Install,"players","mpv","mpv.exe");
        List<string> args=["--no-config","--profile=fast","--no-terminal","--no-input-default-bindings","--no-osc","--no-osd-bar","--osc=no","--loop-file=inf","--force-window=immediate",
            "--wid="+Panel.Handle.ToInt64(),"--input-ipc-server="+@"\\.\pipe\"+endpoint,"--hwdec="+(settings.HardwareDecode?"auto-safe":"no"),
            "--volume="+volume,"--start="+Math.Max(0,position).ToString(CultureInfo.InvariantCulture),"--keepaspect="+(settings.Fit=="stretch"?"no":"yes"),
            "--panscan="+(settings.Fit=="cover"?"1":"0"),"--target-colorspace-hint="+(settings.Hdr?"auto":"no")];
        if(settings.VideoFilter.Length>0)args.Add("--vf="+settings.VideoFilter);
        args.Add("--");args.Add(Entry);
        process=Launch(exe,Path.GetDirectoryName(exe)!,args);ObserveExit(process);
        pipe=new NamedPipeClientStream(".",endpoint,PipeDirection.InOut,PipeOptions.Asynchronous);
        await pipe.ConnectAsync(4500);
        reader=new(pipe);writer=new(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
        for(int i=0;i<15;i++){
            var fps=await Command("get_property","container-fps");
            if(fps is JsonElement f&&f.ValueKind==JsonValueKind.Number){if(f.GetDouble()>30.1)await Command("vf","add","@stillwall:fps=30");break;}
            if(process.HasExited)throw new IOException("mpv exited while opening this wallpaper.");
            await Task.Delay(50);
        }
    }
    async Task<JsonElement?> Command(params object[] command)
    {
        await serial.WaitAsync();
        try
        {
            if(writer==null || reader==null)return null;
            using var token=new CancellationTokenSource(700);
            await writer.WriteLineAsync(JsonSerializer.Serialize(new {command,request_id=1}).AsMemory(),token.Token);
            while(await reader.ReadLineAsync(token.Token) is string line){
                using var doc=JsonDocument.Parse(line);var obj=doc.RootElement;
                if(obj.TryGetProperty("request_id",out _)){
                    if(obj.TryGetProperty("error",out var error)&&error.GetString()!="success")HostLog.Write("mpv "+command[0]+": "+error.GetString());
                    return obj.TryGetProperty("data",out var data)?data.Clone():null;
                }
            }
        }catch(Exception ex) when(ex is IOException or OperationCanceledException or ObjectDisposedException){}
        finally{serial.Release();}
        return null;
    }
    public override async Task<double?> Freeze(string dest)
    {
        await Command("set_property","mute",true); await Command("set_property","pause",true);
        var pos=await Command("get_property","time-pos");
        await Snapshot(dest);
        return pos is JsonElement e && e.ValueKind==JsonValueKind.Number?e.GetDouble():null;
    }
    public override async Task<bool> Snapshot(string dest)
    {
        await Command("screenshot-to-file",dest,"video");
        return File.Exists(dest)&&new FileInfo(dest).Length>0;
    }
    public override async Task Seek(double sec)=>await Command("seek",sec,"absolute");
    public override async Task<double?> Position(){var p=await Command("get_property","time-pos");return p is JsonElement e&&e.ValueKind==JsonValueKind.Number?e.GetDouble():null;}
    public override void Volume(int value)=>_=Command("set_property","volume",value);
    public override void Dispose(){Stop(process);process=null;pipe?.Dispose();writer=null;reader=null;}
}
sealed class WebPlayer(Panel panel,string entry,string folder,Pack pack,Settings settings,Dictionary<string,string> values,int volume) : Player(panel,entry)
{
    WebView2? view; Signals? signals; bool closed,ready;
    static readonly string Bridge="""
    (() => {
      const listeners = new EventTarget();
      const emit = (type, detail) => listeners.dispatchEvent(new CustomEvent(type, {detail}));
      const props = Object.create(null);
      window.wallpaper = Object.freeze({
        properties: props,
        on(type, callback) { const fn=e=>callback(e.detail); listeners.addEventListener(type,fn); return ()=>listeners.removeEventListener(type,fn); }
      });
      chrome.webview.addEventListener('message', ({data}) => {
        if(data.type==='property') props[data.detail.name]=data.detail.value;
        if(data.type==='playback' && !data.detail.playing) document.querySelectorAll('audio,video').forEach(el=>el.pause());
        emit(data.type,data.detail);
      });
    })();
    """;
    public override async Task Open()
    {
        view=new(){Dock=DockStyle.Fill,DefaultBackgroundColor=Color.Black};
        Panel.Controls.Add(view);
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Files.Home,"WebData"));
        if(closed)return;
        await view.EnsureCoreWebView2Async(env);
        if(closed)return;
        var core=view.CoreWebView2;
        core.ProcessFailed+=(_,e)=>{if(e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)Failed("WebView2 renderer exited. Reload to retry.");};
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreBrowserAcceleratorKeysEnabled=false;
        core.Settings.IsStatusBarEnabled=false;
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.DownloadStarting+=(_,e)=>e.Cancel=true;
        core.IsMuted=volume==0;
        bool local=pack.Kind==Kind.Web;
        if(local)
        {
            core.SetVirtualHostNameToFolderMapping("wallpaper.local",folder,CoreWebView2HostResourceAccessKind.DenyCors);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge);
        }
        core.NavigationCompleted+=(_,e)=>{
            if(closed||!e.IsSuccess)return;
            ready=true;Volume(volume);
            if(!local||!TrustedPage())return;
            foreach(var c in pack.Controls??[])Property(c.Name,values.GetValueOrDefault(c.Name,c.Default));
            Send("playback",new{playing=true,maxFps=30});
            signals?.Dispose();signals=new(pack.Signals??[],settings,Send);
        };
        core.NavigationStarting+=(_,e)=>{if(local&& !e.Uri.StartsWith("https://wallpaper.local/",StringComparison.OrdinalIgnoreCase))e.Cancel=true;};
        core.Navigate(local?"https://wallpaper.local/"+string.Join("/",Path.GetRelativePath(folder,Entry).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString)):Entry);
    }
    bool TrustedPage()=>view?.Source?.Host=="wallpaper.local";
    void Send(string type,object detail)
    {
        if(closed||view==null||view.IsDisposed)return;
        if(view.InvokeRequired){try{view.BeginInvoke(()=>Send(type,detail));}catch(InvalidOperationException){}return;}
        if(TrustedPage())view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new{type,detail}));
    }
    public override void Property(string name,string value)
    {
        var c=pack.Controls?.FirstOrDefault(k=>k.Name==name);
        object v=c?.Type switch{"number"=>double.Parse(value,CultureInfo.InvariantCulture),"toggle"=>bool.Parse(value),_=>value};
        Send("property",new{name,value=v});
    }
    public override void Volume(int value)
    {
        if(view?.CoreWebView2 is not {} core)return;
        core.IsMuted=value==0;
        _=core.ExecuteScriptAsync("document.querySelectorAll('audio,video').forEach(e=>e.volume="+(value/100d).ToString(CultureInfo.InvariantCulture)+")");
    }
    public override async Task<double?> Freeze(string dest)
    {
        signals?.Dispose();signals=null;
        if(view?.CoreWebView2 is {} core)
        {
            core.IsMuted=true;Send("playback",new{playing=false,maxFps=0});
            await Snapshot(dest);
        }
        return null;
    }
    public override async Task<bool> Snapshot(string dest)
    {
        if(!ready||view?.CoreWebView2 is not {} core)return false;
        using var ms=new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,ms).WaitAsync(TimeSpan.FromSeconds(1));
        File.WriteAllBytes(dest,ms.ToArray());return ms.Length>0;
    }
    public override void Mouse(int msg,int x,int y,int key)
    {
        if(view?.CoreWebView2 is not {} core)return;
        string type=msg switch{0x201=>"mousePressed",0x202=>"mouseReleased",_=>"mouseMoved"};
        var data=JsonSerializer.Serialize(new{type,x=x*96d/Panel.DeviceDpi,y=y*96d/Panel.DeviceDpi,button=msg==0x200?"none":"left",buttons=key,clickCount=msg==0x200?0:1});
        _=core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",data);
    }
    public override void Dispose(){closed=true;signals?.Dispose();view?.Dispose();}
    public override void Key(int msg,int vk)
    {
        if(view?.CoreWebView2 is {} core)_=core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",JsonSerializer.Serialize(new{
            type=msg==0x100?"keyDown":"keyUp",windowsVirtualKeyCode=vk,nativeVirtualKeyCode=vk,key=((Keys)vk).ToString()}));
    }
}
sealed class ApplicationPlayer(Panel panel,string entry,string[] args) : Player(panel,entry)
{
    Process? proc; nint hwnd;
    public override async Task Open()
    {
        proc=Launch(Entry,Path.GetDirectoryName(Entry)!,args);ObserveExit(proc);
        for(int i=0;i<80;i++)
        {
            proc.Refresh();if(proc.HasExited)throw new IOException("Application closed before opening its window.");
            hwnd=proc.MainWindowHandle;if(hwnd!=0)break;await Task.Delay(60);
        }
        if(hwnd==0)throw new IOException("No application window appeared.");
        Win.Child(hwnd,Panel.Handle);Resize();Panel.Resize+=OnResize;
    }
    void OnResize(object? s,EventArgs e)=>Resize();
    void Resize()=>Win.SetWindowPos(hwnd,0,0,0,Panel.Width,Panel.Height,0x14);
    public override void Mouse(int msg,int x,int y,int key)=>Win.PostMessage(hwnd,(uint)msg,key,(y<<16)|(x&65535));
    public override void Key(int msg,int vk)=>Win.PostMessage(hwnd,(uint)msg,vk,1);
    public override async Task<double?> Freeze(string dest){await Snapshot(dest);return null;}
    public override Task<bool> Snapshot(string dest)
    {
        if(hwnd==0||!Win.GetClientRect(hwnd,out var bounds)||bounds.Right<1||bounds.Bottom<1)return Task.FromResult(false);
        using var image=new Bitmap(bounds.Right,bounds.Bottom);
        using(var g=Graphics.FromImage(image)){
            var dc=g.GetHdc();try{if(Win.SendMessageTimeout(hwnd,0x0317,dc,0x1c,2,180,out _)==0)return Task.FromResult(false);}
            finally{g.ReleaseHdc(dc);}
        }
        if(image.GetPixel(0,0)==image.GetPixel(image.Width/2,image.Height/2)&&image.GetPixel(0,0)==image.GetPixel(image.Width-1,image.Height-1))return Task.FromResult(false);
        image.Save(dest,ImageFormat.Png);return Task.FromResult(true);
    }
    public override void Dispose(){Panel.Resize-=OnResize;Stop(proc);proc=null;}
}

