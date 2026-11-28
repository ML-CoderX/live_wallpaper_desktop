using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Drawing.Imaging;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
namespace Stillwall.Host;

sealed class VlcPlayer(Panel panel,string entry,Settings settings,double position,int volume):Player(panel,entry)
{
    nint lib,media,player;
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern nint libvlc_new(int n,nint args);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern nint libvlc_media_new_path(nint lib,[MarshalAs(UnmanagedType.LPUTF8Str)]string p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern nint libvlc_media_new_location(nint lib,[MarshalAs(UnmanagedType.LPUTF8Str)]string p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_add_option(nint obj,[MarshalAs(UnmanagedType.LPUTF8Str)]string opt);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern nint libvlc_media_player_new_from_media(nint m);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_player_set_hwnd(nint p,nint h);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern int libvlc_media_player_play(nint p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_player_set_pause(nint p,int pause);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern int libvlc_audio_set_volume(nint p,int v);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern int libvlc_video_take_snapshot(nint p,uint n,[MarshalAs(UnmanagedType.LPUTF8Str)]string dest,uint w,uint h);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern long libvlc_media_player_get_time(nint p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_player_set_time(nint p,long ms);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_player_stop(nint p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_player_release(nint p);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_media_release(nint m);
    [DllImport("libvlc",CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_release(nint lib);
    static nint native;
    static VlcPlayer()
    {
        NativeLibrary.SetDllImportResolver(typeof(VlcPlayer).Assembly,(name,_,_)=>name=="libvlc"?native:0);
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern nint LoadLibraryEx(string file,nint h,uint flags);
    static nint OpenLibrary()
    {
        string[] options=["--no-osd","--no-snapshot-preview","--no-video-title-show"];
        var argv=Marshal.AllocHGlobal(options.Length*nint.Size);
        var strings=new nint[options.Length];
        try{
            for(int i=0;i<options.Length;i++){
                strings[i]=Marshal.StringToCoTaskMemUTF8(options[i]);
                Marshal.WriteIntPtr(argv,i*nint.Size,strings[i]);
            }
            return libvlc_new(options.Length,argv);
        }finally{
            foreach(nint option in strings)Marshal.FreeCoTaskMem(option);
            Marshal.FreeHGlobal(argv);
        }
    }
    public override Task Open()
    {
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"VideoLAN","VLC");
        if(native==0)native=LoadLibraryEx(Path.Combine(dir,"libvlc.dll"),0,0x8);
        if(native==0)throw new FileNotFoundException("Install 64-bit VLC 3 to select this player.");
        Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH",Path.Combine(dir,"plugins"));
        lib=OpenLibrary();if(lib==0)throw new IOException("VLC could not initialize.");
        media=Entry.StartsWith("http",StringComparison.OrdinalIgnoreCase)?libvlc_media_new_location(lib,Entry):libvlc_media_new_path(lib,Entry);
        if(media==0)throw new IOException("VLC could not read the entry.");
        libvlc_media_add_option(media,":input-repeat=65535");libvlc_media_add_option(media,":avcodec-hw="+(settings.HardwareDecode?"any":"none"));
        libvlc_media_add_option(media,":start-time="+position.ToString(System.Globalization.CultureInfo.InvariantCulture));
        player=libvlc_media_player_new_from_media(media);if(player==0)throw new IOException("VLC player initialization failed.");
        libvlc_media_player_set_hwnd(player,Panel.Handle);Volume(volume);
        if(libvlc_media_player_play(player)<0)throw new IOException("VLC playback failed.");
        return Task.CompletedTask;
    }
    public override void Volume(int v){if(player!=0)libvlc_audio_set_volume(player,v);}
    public override Task Seek(double sec){if(player!=0)libvlc_media_player_set_time(player,(long)(sec*1000));return Task.CompletedTask;}
    public override Task<double?> Position()=>Task.FromResult<double?>(player==0?null:Math.Max(0,libvlc_media_player_get_time(player)/1000d));
    public override Task<double?> Freeze(string dest)
    {
        uint width=(uint)Panel.Width;
        return Task.Run<double?>(()=>{
            Volume(0);
            libvlc_media_player_set_pause(player,1);
            var pos=libvlc_media_player_get_time(player);
            libvlc_video_take_snapshot(player,0,dest,width,0);
            return Math.Max(0,pos/1000d);
        });
    }
    public override Task<bool> Snapshot(string dest)=>Task.Run(()=>
        player!=0&&libvlc_video_take_snapshot(player,0,dest,0,0)==0&&File.Exists(dest));
    public override Task Close()
    {
        var handles=(player,media,lib);
        player=media=lib=0;
        if(handles.lib==0)return Task.CompletedTask;
        return Task.Run(()=>{
            if(handles.player!=0){
                libvlc_media_player_stop(handles.player);
                libvlc_media_player_release(handles.player);
            }
            if(handles.media!=0)libvlc_media_release(handles.media);
            libvlc_release(handles.lib);
        });
    }
    public override void Dispose()=>_=Close();
}
sealed class CefPlayer(Panel panel,string entry,string folder,Pack pack,Settings settings,Dictionary<string,string> values,int volume):Player(panel,entry)
{
    Process? worker;Signals? signals;
    void Message(string type,object detail)
    {
        if(worker==null)return;
        try{lock(worker){worker.StandardInput.WriteLine(JsonSerializer.Serialize(new{type,detail}));worker.StandardInput.Flush();}}catch(IOException){}catch(InvalidOperationException){}
    }
    public override Task Open()
    {
        var exe=Path.Combine(Files.Install,"players","cef","Stillwall.Cef.exe");
        if(!File.Exists(exe))throw new FileNotFoundException("Install the Stillwall optional CEF player.");
        var psi=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var arg in new[]{Panel.Handle.ToInt64().ToString(),Entry,folder,volume.ToString()})psi.ArgumentList.Add(arg);
        worker=OwnedProcesses.Track(Process.Start(psi)??throw new IOException("CEF worker failed."));
        ObserveExit(worker);
        foreach(var c in pack.Controls??[])Property(c.Name,values.GetValueOrDefault(c.Name,c.Default));
        signals=new(pack.Kind==Kind.Web?pack.Signals??[]:[],settings,Message);return Task.CompletedTask;
    }
    public override void Property(string name,string value){var c=pack.Controls?.FirstOrDefault(k=>k.Name==name);
        object parsed=c?.Type switch{"number"=>double.Parse(value,System.Globalization.CultureInfo.InvariantCulture),"toggle"=>bool.Parse(value),_=>value};Message("property",new{name,value=parsed});}
    public override void Volume(int v)=>Message("volume",v);
    public override void Mouse(int msg,int x,int y,int key)=>Message("mouse",new{msg,x,y,key});
    public override void Key(int msg,int vk)=>Message("key",new{msg,vk});
    public override async Task<bool> Snapshot(string dest)
    {
        if(worker==null||worker.HasExited)return false;
        Message("snapshot",dest);
        using var timeout=new CancellationTokenSource(1300);
        try{return await worker.StandardOutput.ReadLineAsync(timeout.Token)=="captured"&&File.Exists(dest);}
        catch(OperationCanceledException){return false;}
    }
    public override async Task<double?> Freeze(string dest){signals?.Dispose();signals=null;Volume(0);await Snapshot(dest);return null;}
    public override void Dispose(){signals?.Dispose();Stop(worker);worker=null;}
}
static class Taskbar
{
    [StructLayout(LayoutKind.Sequential)] struct Policy{public int State,Flags,Color,Animation;}
    [StructLayout(LayoutKind.Sequential)] struct Data{public int Attribute;public nint Ptr;public int Size;}
    [DllImport("user32")]static extern bool SetWindowCompositionAttribute(nint hwnd,ref Data data);
    public static void Apply(string style)
    {
        var task=Win.FindWindow("Shell_TrayWnd",null);if(task==0)return;
        var p=new Policy{State=style=="clear"?2:style=="blur"?3:0};
        var b=Marshal.AllocHGlobal(Marshal.SizeOf<Policy>());
        try{Marshal.StructureToPtr(p,b,false);var data=new Data{Attribute=19,Ptr=b,Size=Marshal.SizeOf<Policy>()};
            if(!SetWindowCompositionAttribute(task,ref data))throw new IOException("This Windows shell does not support the selected taskbar appearance.");}
        finally{Marshal.FreeHGlobal(b);}
    }
}
static class Depth
{
    public static Item Create(Library lib,string photo,string model)
    {
        using var session=new InferenceSession(model);var input=session.InputMetadata.First();
        var dims=input.Value.Dimensions;
        if(dims.Length!=4 || dims[1]!=3)throw new InvalidDataException("Expected a MiDaS RGB NCHW ONNX model.");
        int h=dims[2]>0?dims[2]:256,w=dims[3]>0?dims[3]:256;
        using var source=new Bitmap(photo);using var small=new Bitmap(source,w,h);
        var tensor=new DenseTensor<float>(new[]{1,3,h,w});
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){var c=small.GetPixel(x,y);
            tensor[0,0,y,x]=(c.R/255f-.485f)/.229f;tensor[0,1,y,x]=(c.G/255f-.456f)/.224f;tensor[0,2,y,x]=(c.B/255f-.406f)/.225f;}
        using var result=session.Run([NamedOnnxValue.CreateFromTensor(input.Key,tensor)]);
        var depth=result.First().AsTensor<float>();int dh=depth.Dimensions[^2],dw=depth.Dimensions[^1];var data=depth.ToArray();
        float lo=data.Min(),range=Math.Max(.00001f,data.Max()-lo);
        var stage=Path.Combine(Files.Home,"Depth-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            using var map=new Bitmap(dw,dh);
            for(int y=0;y<dh;y++)for(int x=0;x<dw;x++){int k=Math.Clamp((int)((data[y*dw+x]-lo)/range*255),0,255);map.SetPixel(x,y,Color.FromArgb(k,k,k));}
            map.Save(Path.Combine(stage,"depth.png"),ImageFormat.Png);source.Save(Path.Combine(stage,"photo.jpg"),ImageFormat.Jpeg);
            File.Copy(Path.Combine(Files.Install,"Templates","depth.html"),Path.Combine(stage,"index.html"));
            Files.Write(Path.Combine(stage,"manifest.json"),new Pack(1,Path.GetFileNameWithoutExtension(photo)+" · Depth",Kind.Web,"index.html","photo.jpg"));
            return lib.Import(stage);
        }finally{Directory.Delete(stage,true);}
    }
}

