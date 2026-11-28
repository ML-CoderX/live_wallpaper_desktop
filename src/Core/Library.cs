using System.IO.Compression;
using System.Text.Json;
using System.Globalization;

namespace Stillwall;

public sealed class Library(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public IEnumerable<Item> Items() => !Directory.Exists(Root) ? [] : Directory.EnumerateDirectories(Root)
        .Where(p=>Guid.TryParseExact(Path.GetFileName(p),"N",out _) && File.Exists(Path.Combine(p,"manifest.json")))
        .Select(p=>new Item(Path.GetFileName(p),Files.Read<Pack>(Path.Combine(p,"manifest.json"))));
    public string Folder(string id) => Guid.TryParseExact(id,"N",out _) ? Path.Combine(Root,id) : throw new ArgumentException("Invalid wallpaper ID.");
    public Pack Get(string id) => Files.Read<Pack>(Path.Combine(Folder(id),"manifest.json"));
    public static string Inside(string root,string name)
    {
        if(string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name.Contains(':') ||
            name.Replace('\\','/').Split('/').Any(s=>s==".." || s.TrimEnd(' ','.')!=s && s!=".")) throw new InvalidDataException("Unsafe package path: "+name);
        var full=Path.GetFullPath(Path.Combine(root,name));
        if(!full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Entry outside package.");
        return full;
    }
    public static void CopyTree(string source,string dest)
    {
        var src=Path.GetFullPath(source);
        if(Path.GetFullPath(dest).StartsWith(Path.TrimEndingDirectorySeparator(src)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Destination cannot be inside source.");
        Directory.CreateDirectory(dest);
        foreach(var entry in new DirectoryInfo(src).EnumerateFileSystemInfos())
        {
            if(entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked files are not portable.");
            var target=Path.Combine(dest,entry.Name);
            if(entry is DirectoryInfo dir) CopyTree(dir.FullName,target); else File.Copy(entry.FullName,target);
        }
    }
    static void Extract(string path,string dest)
    {
        using var zip=ZipFile.OpenRead(path);
        if(zip.Entries.Count>20000 || zip.Entries.Sum(e=>e.Length)>8L*1024*1024*1024) throw new InvalidDataException("Package exceeds import limits.");
        foreach(var entry in zip.Entries)
        {
            var file=Inside(dest,entry.FullName.TrimEnd('/','\\'));
            if(entry.Name.Length==0){Directory.CreateDirectory(file);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file,false);
        }
    }
    public static IReadOnlyList<string> VideoExtensions { get; } = Array.AsReadOnly(new[]{
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts",
        ".m2ts", ".mts", ".ogg", ".ogv", ".flv", ".3gp", ".gif", ".webp"
    });
    public static Kind Detect(string file) => Path.GetExtension(file).ToLowerInvariant() switch {
        ".jpg" or ".jpeg" or ".bmp" or ".png" => Kind.Picture,
        var extension when VideoExtensions.Contains(extension) => Kind.Video,
        ".html" or ".htm" => Kind.Web, ".exe" => Kind.App, _=>throw new InvalidDataException("Unsupported wallpaper file.") };
    public Item Import(string source,bool allowApp=false)
    {
        Directory.CreateDirectory(Root);
        var id=Guid.NewGuid().ToString("N"); var stage=Path.Combine(Root,".import-"+id);
        Directory.CreateDirectory(stage);
        try
        {
            Pack pack;
            if(Uri.TryCreate(source,UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https")
            {
                bool shader=uri.Host is "shadertoy.com" or "www.shadertoy.com" && uri.AbsolutePath.StartsWith("/view/");
                string entry=shader ? "https://www.shadertoy.com/embed/"+Uri.EscapeDataString(uri.Segments.Last())+"?gui=false&t=10&paused=false&muted=true" : uri.AbsoluteUri;
                bool media=new[]{".m3u8",".mpd",".mp4",".webm"}.Contains(Path.GetExtension(uri.AbsolutePath).ToLowerInvariant());
                pack=new(1,uri.Host,media?Kind.Stream:Kind.Url,entry);
            }
            else if(Directory.Exists(source) || Path.GetExtension(source).Equals(".wallpack",StringComparison.OrdinalIgnoreCase))
            {
                if(Directory.Exists(source)) CopyTree(source,stage); else Extract(source,stage);
                pack=File.Exists(Path.Combine(stage,"manifest.json"))? Files.Read<Pack>(Path.Combine(stage,"manifest.json")) :
                    new(1,Path.GetFileName(source),Kind.Web,"index.html");
            }
            else
            {
                var kind=Detect(source); var entry=Path.GetFileName(source);
                if(kind==Kind.App&&!allowApp) throw new InvalidDataException("Executable wallpapers require an explicit trusted-app import.");
                File.Copy(source,Inside(stage,entry));
                pack=new(1,Path.GetFileNameWithoutExtension(source),kind,entry,kind==Kind.Picture?entry:null);
            }
            Validate(stage,pack,allowApp);
            Files.Write(Path.Combine(stage,"manifest.json"),pack);
            Directory.Move(stage,Folder(id));
            return new(id,pack);
        }
        finally { if(Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
    public static void Validate(string folder,Pack p,bool allowApp)
    {
        if(p.Version!=1 || !Enum.IsDefined(p.Kind) || string.IsNullOrWhiteSpace(p.Title)) throw new InvalidDataException("Unsupported manifest.");
        if(p.Kind==Kind.App && !allowApp) throw new InvalidDataException("Executable wallpapers require an explicit trusted-app import.");
        if(p.Kind is Kind.Stream or Kind.Url)
        { if(!Uri.TryCreate(p.Entry,UriKind.Absolute,out var u)||u.Scheme is not ("https" or "http"))throw new InvalidDataException("Expected HTTP(S) URL."); }
        else if(!File.Exists(Inside(folder,p.Entry)) || Detect(p.Entry)!=p.Kind) throw new InvalidDataException("Missing or mismatched entry.");
        if(p.Preview!=null && !File.Exists(Inside(folder,p.Preview)))throw new InvalidDataException("Missing preview.");
        var names=new HashSet<string>();
        foreach(var c in p.Controls??[]) {if(!names.Add(c.Name)||string.IsNullOrWhiteSpace(c.Name))throw new InvalidDataException("Duplicate or empty control."); ValidateValue(c,c.Default);}
    }
    public static void ValidateValue(Knob c,string value)
    {
        bool valid=c.Type switch {
            "number"=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)&&n>=c.Min&&n<=c.Max,
            "toggle"=>bool.TryParse(value,out _),"choice"=>c.Options?.Contains(value)==true,
            "color"=>System.Text.RegularExpressions.Regex.IsMatch(value,"^#[0-9a-fA-F]{6}$"), "text"=>true,_=>false };
        if(!valid)throw new InvalidDataException("Invalid value for "+c.Name);
    }
    public void Export(string id,string file)
    {
        var tmp=Path.GetFullPath(file)+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { ZipFile.CreateFromDirectory(Folder(id),tmp,CompressionLevel.Fastest,false); File.Move(tmp,file,true); }
        finally { File.Delete(tmp); }
    }
}

