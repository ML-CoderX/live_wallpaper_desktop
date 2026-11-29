using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Stillwall.Host;

// Windows draws the retained frame even when Explorer composites over the player HWND.
sealed class DesktopPictures
{
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string display,[MarshalAs(UnmanagedType.LPWStr)] string path);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string display);
    }
    sealed record Assignment(string Original,string Picture);
    static readonly string directory=Path.Combine(Files.Home,"DesktopPictures");
    static readonly string journal=Path.Combine(directory,"assignments.json");
    readonly Dictionary<string,Assignment> assignments=File.Exists(journal)?Files.Read<Dictionary<string,Assignment>>(journal):new();
    IDesktopWallpaper? desktop;
    IDesktopWallpaper Desktop => desktop??=(IDesktopWallpaper)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"),true)!)!;
    static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    public IEnumerable<string> Displays=>assignments.Keys;
    public string? Current(string display) => Desktop.GetWallpaper(display);
    public void Apply(Surface surface)
    {
        var display=surface.DisplayId;
        string current=Desktop.GetWallpaper(display);
        assignments.TryGetValue(display,out var previous);
        string original=previous!=null&&Same(current,previous.Picture)?previous.Original:current;
        string prefix=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(display)));
        string first=Path.Combine(directory,prefix+"-1.png");
        string next=Same(current,first)?Path.Combine(directory,prefix+"-2.png"):first;
        Directory.CreateDirectory(directory);
        surface.WriteDesktopPicture(next);
        if(previous!=null&&Same(current,previous.Picture)&&File.Exists(current)){
            using var oldPicture=File.OpenRead(current);
            using var newPicture=File.OpenRead(next);
            if(oldPicture.Length==newPicture.Length&&SHA256.HashData(oldPicture).AsSpan().SequenceEqual(SHA256.HashData(newPicture)))return;
        }
        // Keep the previous desktop recoverable if the host exits after the shell call.
        assignments[display]=new(original,next);
        Files.Write(journal,assignments);
        try{
            Desktop.SetWallpaper(display,next);
            if(!Same(Desktop.GetWallpaper(display),next))throw new IOException("Windows did not accept the selected desktop picture.");
        }catch{
            if(Same(Desktop.GetWallpaper(display),current)){
                if(previous==null)assignments.Remove(display);else assignments[display]=previous;
                Files.Write(journal,assignments);
            }
            throw;
        }
    }
    public void Release(string display)
    {
        if(!assignments.TryGetValue(display,out var owned))return;
        try{
            if(Same(Desktop.GetWallpaper(display),owned.Picture))
                Desktop.SetWallpaper(display,owned.Original);
            assignments.Remove(display);Files.Write(journal,assignments);
        }catch(Exception ex){HostLog.Write("Desktop picture restore: "+ex.Message);}
    }
}
