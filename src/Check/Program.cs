using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using Stillwall;
namespace Stillwall.Check;
static class Program
{
    [STAThread] static int Main(string[] args)
    {
        if(args.Length==0)return Unit();
        if(args[0] is not ("bench" or "integration" or "visibility" or "urls" or "vlc" or "power" or "power-vlc" or "dashboard" or "dashboard-bench" or "dashboard-display")||args.Length<3)return 2;
        ApplicationConfiguration.Initialize();
        using var form=new Form{Text="Stillwall verification preview",ClientSize=new(640,360),StartPosition=FormStartPosition.CenterScreen};
        int code=0;
        form.Shown+=async(_,_)=>{try{
            if(args[0]=="visibility")await VisibilityProbe.Run(form,Path.GetFullPath(args[1]),Path.GetFullPath(args[2]));
            else if(args[0].StartsWith("dashboard"))await Bench.DashboardProbe(form,Path.GetFullPath(args[1]),Path.GetFullPath(args[2]),args[0]=="dashboard-bench",args[0]=="dashboard-display");
            else await Bench.Run(form,Path.GetFullPath(args[1]),Path.GetFullPath(args[2]),args[0]);}
            catch(Exception e){Console.Error.WriteLine(e);code=1;}finally{form.Close();}};
        Application.Run(form);return code;
    }
    static int Unit()
    {
        int count=0;void Pass(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS "+label);}
        var screen=new Box(-1920,0,1920,1080);
        Pass(Visibility.Fraction(screen,[new(-1920,0,960,1080),new(-960,0,960,1080)])==1,"two tiled windows cover monitor");
        Pass(Visibility.Fraction(screen,[new(-1920,0,960,1080),new(-1920,0,960,1080)])==.5,"overlap counts once");
        Pass(Visibility.Fraction(screen,[new(0,0,1920,1080)])==0,"visible second monitor");
        Pass(Visibility.Fraction(screen,[new(-1920,0,1919,1080)])<1,"one visible strip stays live");
        Pass(Visibility.Reason(true,false,false,false,false,false,0,100)=="energy saver","saver overrides uncover");
        Pass(Visibility.Reason(false,false,false,false,false,false,.96,95)=="covered","custom threshold");
        Pass(Visibility.Reason(false,false,false,false,false,false,.96,100)=="visible","default threshold");
        Pass(Visibility.Reason(false,true,false,false,false,false,0,100)=="display off","display sleep");
        Pass(Visibility.Reason(false,false,true,false,false,false,0,100)=="locked","locked session");
        var tmp=Path.Combine(Path.GetTempPath(),"Stillwall-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(tmp);
        try{
            var lib=new Library(Path.Combine(tmp,"library"));var sample=Path.Combine(tmp,"source");Directory.CreateDirectory(sample);File.WriteAllText(Path.Combine(sample,"index.html"),"hello");
            var item=lib.Import(sample);Directory.Delete(sample,true);
            Pass(File.Exists(Path.Combine(lib.Folder(item.Id),"index.html")),"import survives moving source");
            string zip=Path.Combine(tmp,"test.wallpack");lib.Export(item.Id,zip);var again=lib.Import(zip);
            Pass(again.Pack==item.Pack&&again.Id!=item.Id,"portable round trip");
            string escape=Path.Combine(tmp,"bad.wallpack");using(var z=ZipFile.Open(escape,ZipArchiveMode.Create))z.CreateEntry("../outside");
            try{lib.Import(escape);throw new Exception("unsafe package accepted");}catch(InvalidDataException){Pass(!File.Exists(Path.Combine(tmp,"outside")),"escaped entry rejected");}
            Pass(!Directory.EnumerateDirectories(lib.Root,".import-*").Any(),"failed import cleaned up");
            try{Library.ValidateValue(new("rate","number","1",null,0,2),"NaN");throw new Exception();}catch(InvalidDataException){Pass(true,"non-finite control rejected");}
            var u=lib.Import("https://www.shadertoy.com/view/Xsample");Pass(u.Pack.Entry.Contains("/embed/"),"shader URL conversion");
        }finally{Directory.Delete(tmp,true);}
        Console.WriteLine($"{count} checks passed");return 0;
    }
}
static partial class Bench
{
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint FindWindow(string? cls,string title);
    delegate bool Enumerator(nint h,nint arg);
    [DllImport("user32")]static extern bool EnumWindows(Enumerator callback,nint arg);
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern int GetWindowText(nint h,StringBuilder text,int len);
    [DllImport("user32")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32")]static extern nint SendMessage(nint h,uint m,nint w,nint l);
    [DllImport("kernel32")]static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("kernel32")]static extern nint CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool Process32First(nint snap,ref Entry e);
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool Process32Next(nint snap,ref Entry e);
    [DllImport("kernel32")]static extern bool CloseHandle(nint h);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct Entry{public uint size,usage,pid;public nint heap;public uint module,threads,parent;public int priority;public uint flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string exe;}
    static Dictionary<int,(TimeSpan cpu,long mem,string name)> Tree(int root)
    {
        var pids=new Dictionary<int,int>();var snap=CreateToolhelp32Snapshot(2,0);Entry e=new(){size=(uint)Marshal.SizeOf<Entry>()};
        try{if(Process32First(snap,ref e))do{pids[(int)e.pid]=(int)e.parent;}while(Process32Next(snap,ref e));}finally{CloseHandle(snap);}
        var result=new Dictionary<int,(TimeSpan,long,string)>();
        foreach(var id in pids.Keys){var seen=new HashSet<int>();var p=id;while(p!=root&&seen.Add(p)&&pids.TryGetValue(p,out int pp))p=pp;
            if(p!=root)continue;try{using var proc=Process.GetProcessById(id);result[id]=(proc.TotalProcessorTime,proc.WorkingSet64,proc.ProcessName);}catch(ArgumentException){}}
        return result;
    }
    static async Task<object> Measure(int pid,int seconds,string mode,string dir)
    {
        using var gpu=new GpuSampler();
        var baseline=Tree(pid);var sw=Stopwatch.StartNew();double cpu=0;long peak=0;var samples=new List<object>();
        var names=new HashSet<string>();
        while(sw.Elapsed.TotalSeconds<seconds){
            await Task.Delay(Math.Min(5000,Math.Max(1,(int)((seconds-sw.Elapsed.TotalSeconds)*1000))));
            var now=Tree(pid);double delta=0;
            foreach(var (id,p) in now){names.Add(p.name);if(baseline.TryGetValue(id,out var prev))delta+=Math.Max(0,(p.cpu-prev.cpu).TotalSeconds);else delta+=p.cpu.TotalSeconds;}
            cpu+=delta;long mem=now.Values.Sum(p=>p.mem);peak=Math.Max(peak,mem);samples.Add(new{elapsed=sw.Elapsed.TotalSeconds,cpuSeconds=cpu,workingSetBytes=mem,gpuEnginePercent=gpu.Read(now.Keys),processes=now.Values.Select(v=>v.name).ToArray()});baseline=now;
        }
        var data=new{mode,duration=sw.Elapsed.TotalSeconds,wholeMachineCpuPercent=100*cpu/(sw.Elapsed.TotalSeconds*Environment.ProcessorCount),peakWorkingSetBytes=peak,processes=names,samples};
        Files.Write(Path.Combine(dir,mode+".json"),data);Console.WriteLine(mode+" "+data.wholeMachineCpuPercent.ToString("F4")+"%");return data;
    }
    static nint Receiver(int pid)
    {
        nint hwnd=0;EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out var p);if(p!=pid)return true;
            var text=new StringBuilder(128);GetWindowText(h,text,128);if(text.ToString()=="Stillwall event receiver"){hwnd=h;return false;}return true;},0);
        if(hwnd==0)throw new Exception("Test could not locate host power notification window.");
        return hwnd;
    }
    static void Broadcast(int pid,Guid g,int state)
    {
        var hwnd=Receiver(pid);
        nint b=Marshal.AllocHGlobal(24);try{Marshal.StructureToPtr(g,b,false);Marshal.WriteInt32(b,16,4);Marshal.WriteInt32(b,20,state);SendMessage(hwnd,0x218,0x8013,b);}finally{Marshal.FreeHGlobal(b);}
    }
    public static async Task Run(Form form,string install,string dir,string mode)
    {
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("STILLWALL_HOME",Path.Combine(Path.GetDirectoryName(install)!,"qa-profiles",Guid.NewGuid().ToString("N")));
        Environment.SetEnvironmentVariable("STILLWALL_INSTANCE",Guid.NewGuid().ToString("N"));
        GetSystemTimes(out var i,out var k,out var u);await Task.Delay(10000);
        GetSystemTimes(out var i1,out var k1,out var u1);
        double baseline=100*(1-(double)(i1-i)/((k1-k)+(u1-u)));
        Files.Write(Path.Combine(dir,"environment.json"),new{os=Environment.OSVersion.VersionString,logicalCpu=Environment.ProcessorCount,
            cpu=Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),backgroundCpuPercent10s=baseline,display=Screen.PrimaryScreen!.Bounds.ToString(),
            note="Existing Windows session, no Stillwall host during baseline. Preview window; synthetic saver notifications target the QA host alone."});
        using var host=Process.Start(new ProcessStartInfo(Path.Combine(install,"Stillwall.Host.exe")){UseShellExecute=false})!;
        async Task<string> Call(params string[] args){var reply=await Bus.Call(args,false);if(!reply.Ok)throw new Exception(string.Join(" ",args)+": "+reply.Message);return reply.Message;}
        async Task<JsonElement> Status(){using var d=JsonDocument.Parse(await Call("status"));return d.RootElement.Clone();}
        async Task<JsonElement> Wait(string reason,bool live)
        {
            JsonElement status=default;
            for(int n=0;n<35;n++){status=await Status();foreach(var o in status.GetProperty("outputs").EnumerateArray())
                {if(o.GetProperty("error").ValueKind==JsonValueKind.String)throw new Exception(o.GetProperty("error").GetString());
                 if(o.GetProperty("reason").GetString()==reason&&o.GetProperty("live").GetBoolean()==live)return o.Clone();}
                await Task.Delay(250);}
            throw new Exception("Expected "+reason+" live="+live+": "+status);
        }
        try{
            for(int n=0;n<30;n++){try{await Call("status");break;}catch(TimeoutException){await Task.Delay(150);}}
            Files.Write(Path.Combine(dir,"initial.json"),await Status());
            var list=JsonSerializer.Deserialize<Item[]>(await Call("list"),Files.Json)!;
            var video=list.Single(i=>i.Pack.Title=="Chromatic current");var web=list.Single(i=>i.Pack.Title=="Tidal glass");
            var energy=new Guid("550e8400-e29b-41d4-a716-446655440000");
            var source=new Guid("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
            Broadcast(host.Id,source,1);
            Broadcast(host.Id,new Guid("e00958c0-c213-4ace-ac77-fecced2eeea5"),0);
            // Use a real child window and real renderers, without changing desktop assignments or system power settings.
            if(mode is "power" or "power-vlc"){
                if(mode=="power-vlc")await Call("set","videoplayer","vlc");
                var display=new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
                var transitions=new List<object>();
                async Task Check(string name,string reason,bool live,bool external,bool saving,bool neverStarted=false){
                    var output=await Wait(reason,live);
                    var current=await Status();
                    if(current.GetProperty("externalPower").GetBoolean()!=external||
                       current.GetProperty("energySaver").GetBoolean()!=saving)
                        throw new InvalidOperationException("Unexpected power state during "+name);
                    int starts=output.GetProperty("starts").GetInt32();
                    if(neverStarted&&starts!=0)throw new InvalidOperationException("A renderer launched on startup under battery saver.");
                    transitions.Add(new{name,externalPower=external,energySaver=saving,reason,live,
                        starts,stops=output.GetProperty("stops").GetInt32()});
                    Console.WriteLine("PASS "+name);
                }
                Broadcast(host.Id,energy,2);
                await Call("screensaver","select",video.Id);
                await Call("screensaver","preview",form.Handle.ToInt64().ToString());
                await Check("Starts static on battery with saver active","energy saver",false,false,true,neverStarted:true);
                Broadcast(host.Id,source,0);
                await Check("Plug in with saver still active","visible",true,true,true);
                Broadcast(host.Id,source,1);
                await Check("Unplug with saver still active","energy saver",false,false,true);
                string still=Path.Combine(dir,"battery-still.png");
                await Call("capture",still);
                using(var frame=new Bitmap(still)){
                    if(frame.Width<=1||frame.Height<=1)throw new InvalidOperationException("The battery still could not be read.");
                }
                Broadcast(host.Id,energy,0);
                await Check("Turn saver off while on battery","visible",true,false,false);
                Broadcast(host.Id,energy,1);
                await Check("Turn saver on while on battery","energy saver",false,false,true);
                Broadcast(host.Id,source,0);
                await Check("Plug back in with saver still active","visible",true,true,true);
                Broadcast(host.Id,display,0);
                await Check("Display sleep still stops playback while plugged in","display off",false,true,true);
                Broadcast(host.Id,display,1);
                await Check("Display wake resumes while plugged in","visible",true,true,true);
                Files.Write(Path.Combine(dir,"power-transitions.json"),transitions);
                await Call("screensaver","stop");
                return;
            }
            if(mode is "integration" or "vlc"){await Integration(form,dir,install,video,web,host.Id,energy,Call,Status,Wait,mode=="vlc");return;}
            if(mode=="urls"){await Urls(form,dir,install,host.Id,energy,Call,Wait);return;}
            await Call("screensaver","select",video.Id);
            Broadcast(host.Id,energy,1);
            await Call("screensaver","preview",form.Handle.ToInt64().ToString());
            var start=await Wait("energy saver",false);if(start.GetProperty("starts").GetInt32()!=0)throw new Exception("Renderer launched under saver");
            Broadcast(host.Id,energy,0);await Wait("visible",true);
            await Measure(host.Id,12,"video-visible",dir);
            await Call("capture",Path.Combine(dir,"video-frame.png"));
            await Call("screensaver","select",web.Id);await Wait("visible",true);
            await Task.Delay(1800);await Measure(host.Id,12,"web-visible",dir);
            await Call("capture",Path.Combine(dir,"web-frame.png"));
            Broadcast(host.Id,energy,1);await Wait("energy saver",false);await Task.Delay(7000);
            Files.Write(Path.Combine(dir,"static-start.json"),await Status());
            await Measure(host.Id,300,"all-static",dir);
            Files.Write(Path.Combine(dir,"static-end.json"),await Status());
            Broadcast(host.Id,energy,0);await Wait("visible",true);
            await Call("screensaver","stop");
        }finally{
            if(!host.HasExited){
                try{await Call("exit");}catch{}if(!host.WaitForExit(3000))host.Kill(true);
            }
        }
    }
}

