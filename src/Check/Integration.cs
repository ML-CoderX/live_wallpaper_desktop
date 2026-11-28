using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
namespace Stillwall.Check;
static partial class Bench
{
    static async Task Integration(Form window,string dir,string install,Item video,Item web,int host,Guid energy,
        Func<string[],Task<string>> call,Func<Task<JsonElement>> status,Func<string,bool,Task<JsonElement>> wait,bool vlcOnly)
    {
        var report=new Dictionary<string,object>();
        async Task Case(string name,Func<Task> test)
        {
            try{await test();report[name]=new{passed=true};}
            catch(Exception ex){report[name]=new{passed=false,error=ex.GetBaseException().Message};}
            Files.Write(Path.Combine(dir,"results.json"),report);Console.WriteLine(name+" "+JsonSerializer.Serialize(report[name]));
        }
        void Saver(bool enabled)=>Broadcast(host,energy,enabled?1:0);
        await call(["screensaver","select",video.Id]);Saver(true);
        await call(["screensaver","preview",window.Handle.ToInt64().ToString()]);
        await wait("energy saver",false);Saver(false);
        if(!vlcOnly){
        await Case("mpv playback and full-resolution capture",async()=>{
            await wait("visible",true);await Task.Delay(1100);
            await call(["capture",Path.Combine(dir,"mpv.png")]);using var b=new Bitmap(Path.Combine(dir,"mpv.png"));
            if(b.Width!=1920)throw new InvalidDataException($"Captured width {b.Width}, expected 1920.");
            await call(["screensaver","stop"]);await call(["screensaver","preview",window.Handle.ToInt64().ToString()]);
        });
        foreach(var backend in new[]{"vlc","mpv"}){
            await Case(backend+" saver cycle",async()=>{
                await call(["set","videoplayer",backend]);await wait("visible",true);await Task.Delay(800);
                Saver(true);await wait("energy saver",false);Saver(false);await wait("visible",true);
            });Saver(false);
        }
        }
        await Case("VLC freeze retains a captured frame",async()=>{
            await call(["set","videoplayer","vlc"]);
            await wait("visible",true);
            await Task.Delay(1200);
            var before=DateTime.UtcNow;
            Saver(true);
            await wait("energy saver",false);
            string[] stills=Directory.GetFiles(Path.Combine(Files.Home,"Stills"),"*.png");
            if(!stills.Any(path=>File.GetLastWriteTimeUtc(path)>=before&&new FileInfo(path).Length>0))
                throw new IOException("VLC did not retain a captured frame.");
            Saver(false);await wait("visible",true);
            await call(["set","videoplayer","mpv"]);
        });
        if(!vlcOnly){
        await call(["screensaver","select",web.Id]);
        foreach(var backend in new[]{"cef","webview2"}){
            await Case(backend+" capture and saver cycle",async()=>{
                await call(["set","webplayer",backend]);await wait("visible",true);await Task.Delay(2000);
                var dest=Path.Combine(dir,backend+".png");await call(["capture",dest]);
                using var b=new Bitmap(dest);if(b.Width!=window.ClientSize.Width)throw new Exception("Captured fallback preview instead of renderer.");
                Saver(true);await wait("energy saver",false);Saver(false);await wait("visible",true);
            });Saver(false);
        }
        await Case("record live, static, live",async()=>{
            await call(["set","webplayer","webview2"]);await wait("visible",true);await Task.Delay(1000);
            string temp=Path.Combine(Path.GetDirectoryName(install)!,"record-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
            try{
                var hashes=new List<string>();var timer=new Stopwatch();
                for(int i=0;i<48;i++){
                    if(i==16){Saver(true);await wait("energy saver",false);}
                    if(i==32){Saver(false);await wait("visible",true);await Task.Delay(500);}
                    timer.Restart();string file=Path.Combine(temp,$"{i:000}.png");await call(["capture",file]);
                    hashes.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
                    await Task.Delay(Math.Max(1,125-(int)timer.ElapsedMilliseconds));
                }
                int moving=hashes.Take(16).Distinct().Count(),frozen=hashes.Skip(16).Take(16).Distinct().Count(),resumed=hashes.Skip(32).Distinct().Count();
                Files.Write(Path.Combine(dir,"frame-comparison.json"),new{moving,frozen,resumed,hashes});
                if(moving<2||frozen!=1||resumed<2)throw new Exception($"Unique frames before/during/after: {moving}/{frozen}/{resumed}");
                var opts=new ProcessStartInfo("ffmpeg"){UseShellExecute=false,CreateNoWindow=true};
                foreach(var arg in new[]{"-loglevel","error","-y","-framerate","8","-i",Path.Combine(temp,"%03d.png"),"-c:v","libx264","-pix_fmt","yuv420p","-movflags","+faststart",Path.Combine(dir,"live-static-live.mp4")})opts.ArgumentList.Add(arg);
                using var ff=Process.Start(opts)!;await ff.WaitForExitAsync();if(ff.ExitCode!=0)throw new IOException("Video encoding failed.");
            }finally{Directory.Delete(temp,true);}
        });
        await Case("offline depth generation",async()=>{
            var result=await call(["depth",Path.Combine(install,"Samples","Orbit","preview.jpg")]);var generated=JsonSerializer.Deserialize<Item>(result,Files.Json)!;
            string map=Path.Combine(Settings.Load().Library,generated.Id,"depth.png");using var bmp=new Bitmap(map);
            if(bmp.Width<32||bmp.Height<32)throw new InvalidDataException("Invalid depth output.");
            File.Copy(map,Path.Combine(dir,"estimated-depth.png"),true);
        });
        var fixtures=Path.Combine(Path.GetDirectoryName(install)!,"fixtures");
        async Task<Item> Import(string source,bool trusted=false)=>JsonSerializer.Deserialize<Item>(
            await call(trusted?["import",source,"--trust-app"]:["import",source]),Files.Json)!;
        foreach(var (name,source,animated) in new[]{
            ("still picture",Path.Combine(install,"Samples","Orbit","preview.jpg"),false),
            ("animated GIF",Path.Combine(fixtures,"loop.gif"),true),("animated WebP",Path.Combine(fixtures,"loop.webp"),true),
            ("windowed application",Path.Combine(fixtures,"TestWallpaper.exe"),true)})
        {
            await Case(name+" saver lifecycle",async()=>{
                var item=await Import(source,name=="windowed application");
                Saver(true);await call(["screensaver","select",item.Id]);var initial=await wait("energy saver",false);
                if(initial.GetProperty("starts").GetInt32()!=0)throw new Exception("Player started under saver.");
                Saver(false);await wait("visible",animated);await Task.Delay(400);
                Saver(true);await wait("energy saver",false);
                if(name=="windowed application"&&Tree(host).Values.Any(v=>v.name=="TestWallpaper"))throw new Exception("External application survived freeze.");
            });Saver(false);
        }
        await Case("reactive wallpaper releases collectors",async()=>{
            var pack=JsonSerializer.Deserialize<Item[]>(await call(["list"]),Files.Json)!.Single(i=>i.Pack.Title=="Signal field");
            await call(["screensaver","select",pack.Id]);await wait("visible",true);await Task.Delay(2400);
            Saver(true);await wait("energy saver",false);
            var frozen=await status();Files.Write(Path.Combine(dir,"signals-static.json"),frozen);
            if(frozen.GetProperty("audioCaptures").GetInt32()!=0||frozen.GetProperty("hardwareCollectors").GetInt32()!=0)throw new Exception("Collector remained active.");
        });Saver(false);
        await call(["screensaver","stop"]);
        await Case("desktop attachment and two tiled opaque windows",async()=>{
            using var left=new Form{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,TopMost=true};
            using var right=new Form{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,TopMost=true};
            var bounds=Screen.PrimaryScreen!.Bounds;int half=bounds.Width/2;
            left.Bounds=new(bounds.X,bounds.Y,half,bounds.Height);right.Bounds=new(bounds.X+half,bounds.Y,bounds.Width-half,bounds.Height);
            left.BackColor=right.BackColor=Color.FromArgb(20,35,42);
            await call(["set","game","false"]);await call(["apply",video.Id]);left.Show();right.Show();
            var covered=await wait("covered",false);Files.Write(Path.Combine(dir,"desktop-covered.json"),await status());
            Saver(true);left.Hide();right.Hide();await wait("energy saver",false);
            await call(["close","all"]);Saver(false);
        });
        }
        await Case("Exit stops live VLC without capturing another frame",async()=>{
            await call(["set","videoplayer","vlc"]);
            await call(["screensaver","select",video.Id]);
            await call(["screensaver","preview",window.Handle.ToInt64().ToString()]);
            Saver(false);await wait("visible",true);
            using var process=Process.GetProcessById(host);
            var before=DateTime.UtcNow;
            var elapsed=Stopwatch.StartNew();
            await call(["exit"]);
            var replyMilliseconds=elapsed.ElapsedMilliseconds;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if(Directory.EnumerateFiles(Path.Combine(Files.Home,"Stills"),"*.png").Any(path=>File.GetLastWriteTimeUtc(path)>=before))
                throw new IOException("Exit captured another wallpaper frame.");
            Files.Write(Path.Combine(dir,"vlc-exit.json"),new{replyMilliseconds,exitMilliseconds=elapsed.ElapsedMilliseconds,capturedOnExit=false});
        });
        if(report.Values.Any(v=>!JsonSerializer.SerializeToElement(v).GetProperty("passed").GetBoolean()))throw new Exception("One or more Windows integration scenarios failed.");
    }
}

