using System.Diagnostics;
using Stillwall;
bool scr=Path.GetExtension(Environment.ProcessPath)?.Equals(".scr",StringComparison.OrdinalIgnoreCase)==true;
if(scr&&args.Length==0)args=["/s"];
if(args.Length==0||args[0] is "--help" or "help")
{
    Console.WriteLine("""
    Stillwall · Windows wallpaper controls
    list | displays | devices | settings | status
    import <file, folder, .wallpack or URL> [--trust-app]
    apply <id> [display] | random [display] | close [display|all] | reload
    layout perDisplay|duplicate|span | pause true|false | seek <seconds> [display]
    prop <name> <value> [display] | volume <0-100> | capture <png> [display]
    export <id> <wallpack> | rename <id> <title> | remove <id> | library <new-folder>
    depth <photo> [MiDaS ONNX model] | snapshot <png> [display]
    set <setting> <value> | startup true|false
    dashboard enable true|false | dashboard status | dashboard reset
    screensaver select <id> [display] | screensaver start|stop|register | exit
    Displays accept a 1-based number, primary, or a device ID.
    """);
    return 0;
}
try{
    string[] request=args;
    if(scr){
        var token=args[0].Split(':',2);string mode=token[0].ToLowerInvariant();
        if(mode=="/c"){Process.Start(new ProcessStartInfo(Bus.Exe("Stillwall")){UseShellExecute=false});return 0;}
        request=mode=="/p"?["screensaver","preview",token.ElementAtOrDefault(1)??args.ElementAtOrDefault(1)??"0"]:["screensaver","start"];
    }
    var reply=await Bus.Call(request,request[0]!="exit");
    if(!reply.Ok){Console.Error.WriteLine(reply.Message);return 1;}
    if(!scr)Console.WriteLine(reply.Message);
    else await Bus.Call(["screensaver","wait"],false);
    return 0;
}catch(Exception e){Console.Error.WriteLine(e.GetBaseException().Message);return 1;}

