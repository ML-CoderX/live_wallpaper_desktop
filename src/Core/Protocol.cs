using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ComponentModel;
using System.Runtime.InteropServices;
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
            StartHost();
            await pipe.ConnectAsync(9000);
        }
        using var reader=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args)+"\n"));
        var line=await reader.ReadLineAsync() ?? throw new IOException("Desktop host disconnected.");
        return JsonSerializer.Deserialize<Reply>(line)!;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int size;
        public nint reserved,desktop,title;
        public uint x,y,width,height,xChars,yChars,fill,flags;
        public ushort show,reservedLength;
        public nint reservedBytes,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public nint process,thread; public uint pid,tid; }
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string application,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inheritHandles,uint flags,nint environment,string directory,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    static void StartHost()
    {
        // Redirecting standard I/O alone can still inherit extra copies of a
        // shell's pipe handles. The persistent GUI host needs no caller handles.
        var executable=Exe("Stillwall.Host");
        var startup=new StartupInfo{size=Marshal.SizeOf<StartupInfo>()};
        if(!CreateProcess(executable,new StringBuilder("\""+executable+"\""),0,0,false,0x08000000,0,Files.Install,ref startup,out var child))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(child.thread);
        CloseHandle(child.process);
    }
}

