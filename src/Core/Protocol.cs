using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Stillwall;
public sealed record Reply(bool Ok,string Message);
public static class Bus
{
    public static string Pipe => "Stillwall-"+WindowsIdentity.GetCurrent().User!.Value+"-"+Process.GetCurrentProcess().SessionId+
        (Environment.GetEnvironmentVariable("STILLWALL_INSTANCE") is string test ? "-"+test : "");
    public static string Exe(string name) => Path.Combine(Files.Install,name+".exe");
    public static async Task<Reply> Call(string[] args,bool start=true)
    {
        using var pipe=new NamedPipeClientStream(".",Pipe,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try {await pipe.ConnectAsync(350);}
        catch(TimeoutException) when(start)
        {
            Process.Start(new ProcessStartInfo(Exe("Stillwall.Host")) {UseShellExecute=false});
            await pipe.ConnectAsync(9000);
        }
        using var reader=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args)+"\n"));
        var line=await reader.ReadLineAsync() ?? throw new IOException("Desktop host disconnected.");
        return JsonSerializer.Deserialize<Reply>(line)!;
    }
}

