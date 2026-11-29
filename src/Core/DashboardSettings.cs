namespace Stillwall;

public enum DashboardWidget { Workspace, Clock, System, GitHub }

public sealed record WidgetPosition(double X, double Y);

public sealed class DashboardSettings
{
    static string Pathname => Path.Combine(Files.Home, "dashboard.json");
    public static IReadOnlyList<string> FolderNames { get; } =
        Array.AsReadOnly(new[] { "Projects", "Clients", "Docs", "Resources", "Internship", "Hackathons" });

    public bool Enabled { get; set; }
    public Dictionary<string, string> Folders { get; set; } = new();
    public string? Repository { get; set; }
    public int Months { get; set; } = 12;
    public Dictionary<DashboardWidget, WidgetPosition> Positions { get; set; } = new();

    public static (WidgetPosition Origin, double Width, double Height) Frame(DashboardWidget widget) => widget switch
    {
        DashboardWidget.Workspace => (new(.022, .18), .17, .47),
        DashboardWidget.Clock => (new(.38, .18), .24, .20),
        DashboardWidget.System => (new(.668, .18), .31, .20),
        DashboardWidget.GitHub => (new(.668, .40), .31, .19),
        _ => throw new ArgumentOutOfRangeException(nameof(widget))
    };

    public WidgetPosition Position(DashboardWidget widget) =>
        Positions.GetValueOrDefault(widget, Frame(widget).Origin);

    public static DashboardSettings Load() =>
        File.Exists(Pathname) ? Files.Read<DashboardSettings>(Pathname) : new();

    public void Save() => Files.Write(Pathname, this);
}
