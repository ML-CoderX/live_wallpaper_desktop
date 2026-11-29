using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;

namespace Stillwall.Host;
sealed class Surface : Form
{
    readonly Panel canvas=new(){Visible=false,BackColor=Color.Black};
    readonly string folder,frame,key; readonly Pack pack;
    readonly Settings settings; readonly string entry;
    readonly Rectangle monitor; readonly Rectangle scene;
    Bitmap? still; IPlayer? player; bool failed;
    int currentVolume=-1;
    System.Windows.Forms.Timer? fade;
    public void FadeIn()
    {
        Opacity=0;var start=Environment.TickCount64;fade=new(){Interval=32};
        fade.Tick+=(_,_)=>{Opacity=Math.Min(1,(Environment.TickCount64-start)/240d);if(Opacity>=1){fade!.Dispose();fade=null;}};fade.Start();
    }
    public string DisplayId { get; }
    public string ItemId { get; }
    public string Reason { get; private set; }="starting";
    public bool Live=>player!=null;
    public int Starts {get;private set;}
    public int Stops {get;private set;}
    public string? Error {get;private set;}
    public bool NeedsDesktopPicture {get;set;}
    public string? DesktopPictureError {get;set;}
    public bool IsSaver {get;}
    public nint PreviewParent {get;private set;}
    public Rectangle MonitorBounds=>monitor;
    public Rectangle SceneBounds=>scene;
    public string ConfigKey {get;}
    public string? DashboardSource => !Live && File.Exists(frame) ? frame :
        pack.Preview is string file ? Library.Inside(folder,file) : pack.Kind == Kind.Picture ? entry : null;
    public Surface(string display,string id,Rectangle monitor,Rectangle scene,Library library,Settings settings,bool saver,string configKey)
    {
        DisplayId=display;ItemId=id;IsSaver=saver;ConfigKey=configKey;this.monitor=monitor;this.scene=scene;this.settings=settings;
        folder=library.Folder(id);pack=library.Get(id);
        entry=pack.Kind is Kind.Url or Kind.Stream?pack.Entry:Library.Inside(folder,pack.Entry);
        key=id+"@"+display;
        frame=Path.Combine(Files.Home,"Stills",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))+".png");
        Directory.CreateDirectory(Path.GetDirectoryName(frame)!);
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;BackColor=Color.FromArgb(14,19,24);DoubleBuffered=true;
        Bounds=monitor;Controls.Add(canvas);canvas.Bounds=new Rectangle(scene.X-monitor.X,scene.Y-monitor.Y,scene.Width,scene.Height);
        LoadStill();
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams { get{var p=base.CreateParams;p.ExStyle|=0x80|0x08000000;return p;} }
    public void Attach(nint parent,nint after)
    {
        if(IsSaver){
            PreviewParent=parent;
            if(parent!=0){Win.Child(Handle,parent);Win.SetWindowPos(Handle,0,0,0,monitor.Width,monitor.Height,0x50);}
            else {TopMost=true;Bounds=monitor;}
        }else{
            if(after!=0){
                Win.SetWindowLong(Handle,-20,Win.GetWindowLong(Handle,-20)|0x80000);
                if(!Win.SetLayeredWindowAttributes(Handle,0,255,2))throw new InvalidOperationException("Windows could not prepare the desktop wallpaper layer.");
            }
            Win.Child(Handle,parent);
            Show();
            var pt=new Win.Point{X=monitor.X,Y=monitor.Y};Win.MapWindowPoints(0,parent,ref pt,1);
            if(Win.GetParent(Handle)!=parent||!Win.SetWindowPos(Handle,after,pt.X,pt.Y,monitor.Width,monitor.Height,0x50))
                throw new InvalidOperationException("Windows could not position the wallpaper behind the desktop icons.");
            if(after!=0){
                var background=Win.FindWindowEx(parent,0,"WorkerW",null);
                if(background!=0&&Win.GetWindow(background,1)!=background)
                    Win.SetWindowPos(background,1,0,0,0,0,0x13);
            }
        }
        if(IsSaver)Show();
        canvas.Bounds=new(scene.X-monitor.X,scene.Y-monitor.Y,scene.Width,scene.Height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        DrawStill(e.Graphics);
    }
    void DrawStill(Graphics graphics)
    {
        if(still==null)return;
        var dest=new Rectangle(scene.X-monitor.X,scene.Y-monitor.Y,scene.Width,scene.Height);
        graphics.InterpolationMode=InterpolationMode.HighQualityBilinear;
        if(settings.Fit!="stretch"){
            double sx=dest.Width/(double)still.Width,sy=dest.Height/(double)still.Height;
            double ratio=settings.Fit=="contain"?Math.Min(sx,sy):Math.Max(sx,sy);
            int w=(int)Math.Round(still.Width*ratio),h=(int)Math.Round(still.Height*ratio);
            dest=new(dest.X+(dest.Width-w)/2,dest.Y+(dest.Height-h)/2,w,h);
        }
        graphics.DrawImage(still,dest);
    }
    public void WriteDesktopPicture(string path)
    {
        using var picture=new Bitmap(monitor.Width,monitor.Height,PixelFormat.Format24bppRgb);
        using(var graphics=Graphics.FromImage(picture)){graphics.Clear(BackColor);DrawStill(graphics);}
        string tmp=path+".tmp";
        try{picture.Save(tmp,ImageFormat.Png);File.Move(tmp,path,true);}finally{File.Delete(tmp);}
    }
    void LoadStill()
    {
        string? preview=pack.Preview==null?null:Library.Inside(folder,pack.Preview);
        foreach(var file in new[]{frame,preview,pack.Kind==Kind.Picture?entry:null})
        {
            if(!File.Exists(file))continue;
            try{using var original=new Bitmap(file!);var copy=new Bitmap(original);still?.Dispose();still=copy;break;}catch(ArgumentException){}
        }
        Invalidate();
        NeedsDesktopPicture=true;
    }
    public async Task SetMode(string reason,int volume)
    {
        Reason=reason;
        if(reason!="visible" || pack.Kind==Kind.Picture)
        { if(reason!="visible"&&fade!=null){fade.Dispose();fade=null;Opacity=1;}if(player!=null)await Freeze();return; }
        if(player!=null){if(currentVolume!=volume)Volume(volume);return;}
        if(failed)return;
        var values=settings.Properties.GetValueOrDefault(key)??new();
        double position=settings.Positions.GetValueOrDefault(key);
        try
        {
            player=pack.Kind switch{
                Kind.App=>new ApplicationPlayer(canvas,entry,[]),
                Kind.Web or Kind.Url when settings.WebPlayer=="cef"=>new CefPlayer(canvas,entry,folder,pack,settings,values,volume),
                Kind.Web or Kind.Url=>new WebPlayer(canvas,entry,folder,pack,settings,values,volume),
                _ when settings.VideoPlayer=="vlc"=>new VlcPlayer(canvas,entry,settings,position,volume),
                _=>new Mpv(canvas,entry,settings,position,volume)
            };
            var active=player;
            active.Faulted+=message=>{
                if(IsDisposed||!IsHandleCreated)return;
                try{BeginInvoke(()=>{if(player!=active||IsDisposed)return;player=null;active.Dispose();failed=true;Error=message;canvas.Visible=false;Invalidate();HostLog.Write(message);});}
                catch(InvalidOperationException){}
            };
            canvas.Visible=true;
            await player.Open();currentVolume=volume;Starts++;
            HostLog.Write("live "+key);
        }catch(Exception e){Error=e.GetBaseException().Message;HostLog.Write("player error "+key+" "+Error);await StopPlayer(false);failed=true;}
    }
    public Task Freeze()=>StopPlayer(true);
    public async Task StopPlayer(bool retainFrame)
    {
        if(player is not {} active)return;
        player=null;
        var tmp=frame+".next.png";
        try
        {
            if(retainFrame){
                double? pos=await active.Freeze(tmp);
                if(pos.HasValue)settings.Positions[key]=pos.Value;
                if(File.Exists(tmp)&&new FileInfo(tmp).Length>0){File.Move(tmp,frame,true);LoadStill();}
                settings.Save();
            }
        }catch(Exception e){HostLog.Write("still fallback "+e.Message);}
        finally{
            canvas.Visible=false;
            Invalidate();
            await active.Close();
            Stops++;
            if(retainFrame)File.Delete(tmp);
        }
        if(retainFrame)HostLog.Write("static "+key+" "+Reason);
    }
    public async Task Seek(double pos){settings.Positions[key]=pos;if(player!=null)await player.Seek(pos);}
    public Task<double?> Position()=>player?.Position()??Task.FromResult<double?>(null);
    public void Property(string name,string value)=>player?.Property(name,value);
    public void Volume(int v){currentVolume=v;player?.Volume(v);}
    public void ForwardMouse(int msg,Point p,int keyState)=>player?.Mouse(msg,p.X-scene.X,p.Y-scene.Y,keyState);
    public void ForwardKey(int msg,int vk)=>player?.Key(msg,vk);
    public async Task SaveCapture(string path,int volume)
    {
        if(player!=null&&await player.Snapshot(path))return;
        if(still==null)throw new InvalidOperationException("This wallpaper has no captured frame or preview.");
        still.Save(path,ImageFormat.Png);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){fade?.Dispose();player?.Dispose();player=null;still?.Dispose();still=null;}
        base.Dispose(disposing);
    }
}

