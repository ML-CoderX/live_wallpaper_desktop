using CefSharp;
using CefSharp.WinForms;
using System.Runtime.InteropServices;
using System.Text.Json;
namespace Stillwall.CefWorker;
static class Program
{
    [DllImport("user32")]static extern nint SetParent(nint h,nint parent);
    [DllImport("user32")]static extern int SetWindowLong(nint h,int index,int value);
    [DllImport("user32")]static extern bool GetClientRect(nint h,out Bounds b);
    [StructLayout(LayoutKind.Sequential)]struct Bounds{public int X,Y,R,B;}
    [STAThread]static void Main(string[] args)
    {
        if(args.Length!=4)return;
        ApplicationConfiguration.Initialize();
        var prefs=new CefSettings{CachePath=Path.Combine(Files.Home,"CefData"),LogSeverity=LogSeverity.Disable};
        prefs.CefCommandLineArgs.Add("autoplay-policy","no-user-gesture-required");
        if(!CefSharp.Cef.Initialize(prefs))return;
        try{
            var parent=(nint)long.Parse(args[0]);var local=File.Exists(args[1]);var uri=local?new Uri(args[1]).AbsoluteUri:args[1];
            using var form=new Form{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,BackColor=Color.Black};
            using var view=new ChromiumWebBrowser("about:blank"){Dock=DockStyle.Fill};form.Controls.Add(view);
            var props=new Dictionary<string,JsonElement>();int volume=int.Parse(args[3]);bool loaded=false;
            void Send(string type,JsonElement detail){
                if(!local||!loaded||view.Address!=uri)return;
                view.ExecuteScriptAsync("window.__stillwall?.("+JsonSerializer.Serialize(type)+","+detail.GetRawText()+")");
            }
            void Audio(){if(view.IsBrowserInitialized){view.GetBrowserHost().SetAudioMuted(volume==0);view.ExecuteScriptAsync("document.querySelectorAll('audio,video').forEach(e=>e.volume="+(volume/100d).ToString(System.Globalization.CultureInfo.InvariantCulture)+")");}}
            view.IsBrowserInitializedChanged+=async(_,_)=>{if(!view.IsBrowserInitialized)return;
                using var dev=view.GetDevToolsClient();
                if(local)await dev.Page.AddScriptToEvaluateOnNewDocumentAsync("""
                (()=>{const t=new EventTarget,p={};window.wallpaper={properties:p,on(k,fn){const h=e=>fn(e.detail);t.addEventListener(k,h);return ()=>t.removeEventListener(k,h)}};
                window.__stillwall=(k,d)=>{if(k==='property')p[d.name]=d.value;t.dispatchEvent(new CustomEvent(k,{detail:d}))}})();
                """);
                view.LoadUrl(uri);
            };
            view.FrameLoadEnd+=(_,e)=>{if(e.Frame.IsMain&&!form.IsDisposed)form.BeginInvoke(()=>{loaded=true;Audio();foreach(var v in props.Values)Send("property",v);Send("playback",JsonSerializer.SerializeToElement(new{playing=true,maxFps=30}));});};
            form.Shown+=async(_,_)=>{
                SetWindowLong(form.Handle,-16,0x50000000);SetParent(form.Handle,parent);
                GetClientRect(parent,out var box);form.SetBounds(0,0,box.R,box.B);
                try{while(await Console.In.ReadLineAsync() is string line){
                    using var doc=JsonDocument.Parse(line);var root=doc.RootElement;var type=root.GetProperty("type").GetString()!;var d=root.GetProperty("detail");
                    if(type=="snapshot"){
                        try{using var dev=view.GetDevToolsClient();var shot=await dev.Page.CaptureScreenshotAsync(CefSharp.DevTools.Page.CaptureScreenshotFormat.Png);
                            File.WriteAllBytes(d.GetString()!,shot.Data);Console.WriteLine("captured");}
                        catch{Console.WriteLine("unavailable");}Console.Out.Flush();
                    }
                    else if(type=="key"&&view.IsBrowserInitialized){
                        int vk=d.GetProperty("vk").GetInt32();view.GetBrowserHost().SendKeyEvent(new CefSharp.KeyEvent{Type=d.GetProperty("msg").GetInt32()==0x100?KeyEventType.RawKeyDown:KeyEventType.KeyUp,WindowsKeyCode=vk,NativeKeyCode=vk});
                    }
                    else if(type=="volume"){volume=d.GetInt32();Audio();}
                    else if(type=="mouse"&&view.IsBrowserInitialized){var host=view.GetBrowserHost();var mouse=new MouseEvent(d.GetProperty("x").GetInt32(),d.GetProperty("y").GetInt32(),CefEventFlags.None);
                        int msg=d.GetProperty("msg").GetInt32();if(msg==0x200)host.SendMouseMoveEvent(mouse,false);else host.SendMouseClickEvent(mouse,MouseButtonType.Left,msg==0x202,1);}
                    else{if(type=="property")props[d.GetProperty("name").GetString()!]=d.Clone();Send(type,d);}
                }}finally{form.Close();}
            };
            Application.Run(form);
        }finally{CefSharp.Cef.Shutdown();}
    }
}

