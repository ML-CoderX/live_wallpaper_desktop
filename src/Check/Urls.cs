using System.Diagnostics;
using System.Text.Json;
namespace Stillwall.Check;

static partial class Bench
{
    static async Task Urls(Form form,string dir,string install,int pid,Guid saver,
        Func<string[],Task<string>> call,Func<string,bool,Task<JsonElement>> wait)
    {
        const string fixture = """
            from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
            server = ThreadingHTTPServer(("127.0.0.1", 0), SimpleHTTPRequestHandler)
            print(server.server_port, flush=True)
            server.serve_forever()
            """;
        var launch=new ProcessStartInfo("python"){
            WorkingDirectory=Path.Combine(install,"Samples"),UseShellExecute=false,
            CreateNoWindow=true,RedirectStandardOutput=true
        };
        launch.ArgumentList.Add("-c");
        launch.ArgumentList.Add(fixture);
        using var server=Process.Start(launch)??throw new IOException("Could not start loopback fixture.");
        try{
            string port=await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(6))
                ??throw new IOException("No fixture port.");
            var root=new Uri($"http://127.0.0.1:{int.Parse(port)}/");
            var cases=new List<object>();
            foreach(var (path,kind) in new[]{("Tide/index.html",Kind.Url),("Orbit/current.mp4",Kind.Stream)}){
                var json=await call(["import",new Uri(root,path).AbsoluteUri]);
                var item=JsonSerializer.Deserialize<Item>(json,Files.Json)!;
                if(item.Pack.Kind!=kind)throw new InvalidOperationException("Wrong renderer selected.");
                Broadcast(pid,saver,1);
                await call(["screensaver","select",item.Id]);
                await call(["screensaver","preview",form.Handle.ToInt64().ToString()]);
                await wait("energy saver",false);
                Broadcast(pid,saver,0);
                await wait("visible",true);
                await Task.Delay(1400);
                var frame=Path.Combine(dir,kind+".png");
                await call(["capture",frame]);
                using var bmp=new Bitmap(frame);
                int expected=kind==Kind.Url?form.ClientSize.Width:1920;
                if(bmp.Width!=expected)throw new InvalidDataException("Player returned a fallback preview.");
                var display=new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
                Broadcast(pid,display,0);
                await wait("display off",false);
                Broadcast(pid,saver,1);
                Broadcast(pid,display,1);
                await wait("energy saver",false);
                Broadcast(pid,saver,0);
                await wait("visible",true);
                cases.Add(new{kind,frameWidth=bmp.Width,frameHeight=bmp.Height,displayOffStopped=true,wakeWhileSavingStayedStatic=true});
                await call(["screensaver","stop"]);
            }
            Files.Write(Path.Combine(dir,"urls.json"),cases);
        }finally{if(!server.HasExited){server.Kill(true);await server.WaitForExitAsync();}}
    }
}
