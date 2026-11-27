using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stillwall;

public static class Files
{
    public static readonly string Home = Environment.GetEnvironmentVariable("STILLWALL_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stillwall");
    public static string StatePath => Path.Combine(Home, "state.json");
    public static string Install => AppContext.BaseDirectory;
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    public static void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json)); File.Move(tmp, file, true); }
        finally { File.Delete(tmp); }
    }
    public static T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? throw new InvalidDataException(file);
}
public enum Kind { Picture, Video, Web, App, Stream, Url }
public enum Layout { PerDisplay, Duplicate, Span }
public sealed record Knob(string Name, string Type, string Default, string[]? Options = null, double Min = 0, double Max = 100);
public sealed record Pack(int Version, string Title, Kind Kind, string Entry, string? Preview = null, Knob[]? Controls = null,
    string[]? Signals = null, Dictionary<string,string>? Titles = null);
public sealed record Item(string Id, Pack Pack);
public sealed class Settings
{
    public string Library { get; set; } = Path.Combine(Files.Home,"Library");
    public Layout Layout { get; set; }
    public Dictionary<string,string> Displays { get; set; } = new();
    public string? Shared { get; set; }
    public Dictionary<string,double> Positions { get; set; } = new();
    public Dictionary<string,Dictionary<string,string>> Properties { get; set; } = new();
    public Dictionary<string,string> SaverDisplays { get; set; } = new();
    public bool Paused { get; set; }
    public bool ReducedMotion { get; set; }
    public bool RemotePause { get; set; } = true;
    public bool ForegroundPause { get; set; }
    public bool OnBatteryPause { get; set; }
    public bool PauseAllDisplays { get; set; }
    public bool DesktopOnlyAudio { get; set; }
    public bool TrayVisible { get; set; } = true;
    public bool GamePause { get; set; } = true;
    public string[] PauseApps { get; set; } = [];
    public int Coverage { get; set; } = 100;
    public int Volume { get; set; } = 35;
    public string AudioDisplay { get; set; } = "primary";
    public string AudioDevice { get; set; } = "default";
    public string VideoPlayer { get; set; } = "mpv";
    public string WebPlayer { get; set; } = "webview2";
    public string Fit { get; set; } = "cover";
    public bool HardwareDecode { get; set; } = true;
    public string VideoFilter { get; set; } = "";
    public bool Hdr { get; set; } = true;
    public bool Input { get; set; } = true;
    public bool Keyboard { get; set; }
    public bool LockOnResume { get; set; }
    public int SaverVolume {get;set;}=0;
    public bool SaverFade {get;set;}=true;
    public string Theme { get; set; } = "system";
    public string Language { get; set; } = "en";
    public string Taskbar { get; set; } = "system";
    public void Save() => Files.Write(Files.StatePath,this);
    public static Settings Load() => File.Exists(Files.StatePath) ? Files.Read<Settings>(Files.StatePath) : new();
    public string? Assigned(string display) => Layout == Layout.PerDisplay ? Displays.GetValueOrDefault(display) : Shared;
}
public readonly record struct Box(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}
public static class Visibility
{
    // Sweep the clipped rectangles. Overlaps count once, even with negative monitor coordinates.
    public static double Fraction(Box screen, IEnumerable<Box> windows)
    {
        if (screen.Width <= 0 || screen.Height <= 0) return 1;
        var clipped = windows.Select(w => (x: Math.Max(w.X,screen.X), r: Math.Min(w.Right,screen.Right),
            y: Math.Max(w.Y,screen.Y), b: Math.Min(w.Bottom,screen.Bottom))).Where(w=>w.r>w.x && w.b>w.y).ToArray();
        var edges = clipped.SelectMany(w=>new[]{w.x,w.r}).Distinct().Order().ToArray();
        long area = 0;
        for(int i=1;i<edges.Length;i++)
        {
            int high = screen.Y;
            foreach(var w in clipped.Where(w=>w.x<=edges[i-1] && w.r>=edges[i]).OrderBy(w=>w.y))
            {
                area += (long)Math.Max(0,w.b-Math.Max(high,w.y))*(edges[i]-edges[i-1]);
                high = Math.Max(high,w.b);
            }
        }
        return (double)area/((long)screen.Width*screen.Height);
    }
    public static string Reason(bool saver,bool off,bool locked,bool paused,bool reduced,bool rule,double fraction,int threshold)
        => saver ? "energy saver" : off ? "display off" : locked ? "locked" : paused ? "paused" :
           reduced ? "reduced motion" : rule ? "application rule" : fraction >= threshold / 100d ? "covered" : "visible";
}

