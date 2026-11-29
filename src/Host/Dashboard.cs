using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Stillwall.Host;

sealed class Dashboard : IDisposable
{
    sealed class Output(Rectangle bounds, Rectangle work, nint parent) : IDisposable
    {
        public Rectangle Bounds { get; } = bounds;
        public Rectangle Work { get; } = work;
        public nint Parent { get; } = parent;
        public Dictionary<DashboardWidget, DashboardWindow> Widgets { get; } = new();
        public string Reason { get; set; } = "starting";
        public bool Active => Reason == "visible";
        public Color Accent { get; set; }
        public Bitmap? Backdrop { get; set; }
        public (string? Path, DateTime Modified, bool Live)? Source { get; set; }
        public void Dispose()
        {
            foreach (var widget in Widgets.Values) widget.Dispose();
            Backdrop?.Dispose();
        }
    }

    readonly Dictionary<string, Output> outputs = new();
    readonly DashboardGitHub github = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly List<(double Cpu, double Ram)> history = new(61);
    readonly Action openSettings;
    HardwareUsage? usage;
    DateTime minute;
    string? branch;
    CancellationTokenSource? request;
    (DashboardWindow Window, DashboardWidget Widget, int Action, Point Origin)? pressed;
    bool fetching, disposed;
    int submissions, samples;
    public DashboardSettings Settings { get; } = DashboardSettings.Load();
    public bool Active => timer.Enabled;

    public Dashboard(Action openSettings)
    {
        this.openSettings = openSettings;
        timer.Tick += (_, _) =>
        {
            try { Tick(); }
            catch (Exception ex) { HostLog.Write("Dashboard update: " + ex.Message); }
        };
    }

    public object Status() => new { settings = Settings, github.Connected, login = github.Calendar?.Login,
        updated = github.Calendar?.Updated, github.Error, branch, running = Active, samples, submissions,
        outputs = outputs.Select(o => new { displayId = o.Key, o.Value.Active, o.Value.Reason, accent = ColorTranslator.ToHtml(o.Value.Accent),
            widgets = o.Value.Widgets.ToDictionary(w => w.Key.ToString(), w => new
            {
                x = w.Value.Area.X, y = w.Value.Area.Y, width = w.Value.Area.Width, height = w.Value.Area.Height,
                hwnd = (long)w.Value.Handle, w.Value.Submissions
            })
        }) };

    public void Connect(string token)
    {
        request?.Cancel();
        github.Connect(token);
        Redraw(DashboardWidget.GitHub, onlyActive: false);
        Fetch();
    }

    public void Disconnect()
    {
        request?.Cancel();
        github.Disconnect();
        Redraw(DashboardWidget.GitHub, onlyActive: false);
    }

    public void RefreshGitHub()
    {
        github.RefreshSoon();
        Fetch();
    }

    public void RepositoryChanged()
    {
        branch = DashboardGit.Branch(Settings.Repository);
        Redraw(DashboardWidget.Clock, onlyActive: false);
    }

    public void ChangeRange(int months)
    {
        if (months is not (3 or 6 or 12)) throw new ArgumentException("Choose 3, 6, or 12 months.");
        Settings.Months = months;
        Settings.Save();
        Redraw(DashboardWidget.GitHub, onlyActive: false);
    }

    public void Update(string display, Screen screen, nint parent, nint after, string reason, string? source, bool live,
        string fit, Rectangle scene, bool raise)
    {
        try
        {
            if (!outputs.TryGetValue(display, out var output) || output.Work != screen.WorkingArea ||
                output.Bounds != screen.Bounds || output.Parent != parent ||
                output.Widgets.Values.Any(w => w.IsDisposed || !Win.IsWindow(w.Handle)))
            {
                Remove(display);
                output = new(screen.Bounds, screen.WorkingArea, parent);
                outputs.Add(display, output);
            }

            bool resumed = !output.Active && reason == "visible";
            output.Reason = reason;
            var stamp = (source, source != null ? File.GetLastWriteTimeUtc(source) : DateTime.MinValue, live);
            bool changed = output.Source != stamp;
            if (changed)
            {
                output.Source = stamp;
                output.Backdrop?.Dispose();
                (output.Accent, output.Backdrop) = Palette(source, live, screen.WorkingArea, scene, fit);
            }
            if (resumed) branch = DashboardGit.Branch(Settings.Repository);
            foreach (var widget in Enum.GetValues<DashboardWidget>())
            {
                var bounds = Place(output.Work, widget);
                if (output.Widgets.TryGetValue(widget, out var window) && window.Area != bounds)
                {
                    window.Dispose();
                    output.Widgets.Remove(widget);
                    window = null;
                }
                bool create = window == null;
                if (create) output.Widgets[widget] = window = new(widget, bounds, parent);
                if (create || changed || resumed) Render(output, window!);
                if (create || raise)
                    window!.Place(parent, after);
            }
        }
        catch
        {
            Remove(display);
            throw;
        }
    }

    Rectangle Place(Rectangle work, DashboardWidget widget)
    {
        var frame = DashboardSettings.Frame(widget);
        var origin = Settings.Position(widget);
        return new(work.X + (int)Math.Round(work.Width * origin.X),
            work.Y + (int)Math.Round(work.Height * origin.Y),
            Math.Max(1, (int)Math.Round(work.Width * frame.Width)),
            Math.Max(1, (int)Math.Round(work.Height * frame.Height)));
    }

    static (Color, Bitmap?) Palette(string? source, bool live, Rectangle work, Rectangle scene, string fit)
    {
        Color fallback = SystemColors.Highlight;
        if (source == null || !File.Exists(source)) return (fallback, null);
        try
        {
            using var image = new Bitmap(source);
            using var sample = new Bitmap(image, new Size(24, 16));
            var bins = new (double Weight, double Red, double Green, double Blue)[24];
            for (int y = 0; y < sample.Height; y++)
            for (int x = 0; x < sample.Width; x++)
            {
                var color = sample.GetPixel(x, y);
                double weight = color.GetSaturation() * Math.Sqrt(color.GetBrightness());
                if (weight < .17) continue;
                ref var bin = ref bins[(int)(color.GetHue() / 15) % bins.Length];
                bin.Weight += weight;
                bin.Red += color.R * weight;
                bin.Green += color.G * weight;
                bin.Blue += color.B * weight;
            }
            var winner = bins.MaxBy(bin => bin.Weight);
            Color accent = winner.Weight < .5 ? fallback : Color.FromArgb(
                (int)(100 + .6 * winner.Red / winner.Weight),
                (int)(100 + .6 * winner.Green / winner.Weight),
                (int)(100 + .6 * winner.Blue / winner.Weight));
            if (live) return (accent, null);

            // A tiny image makes the blurred glass cheap to reuse on every redraw.
            var blur = new Bitmap(48, 27);
            using var graphics = Graphics.FromImage(blur);
            graphics.Clear(Color.FromArgb(23, 19, 29));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.ScaleTransform(blur.Width / (float)work.Width, blur.Height / (float)work.Height);
            graphics.TranslateTransform(-work.X, -work.Y);
            var target = (RectangleF)scene;
            if (fit != "stretch")
            {
                float sx = target.Width / image.Width, sy = target.Height / image.Height;
                float scale = fit == "contain" ? Math.Min(sx, sy) : Math.Max(sx, sy);
                float width = image.Width * scale, height = image.Height * scale;
                target = new(target.X + (target.Width - width) / 2, target.Y + (target.Height - height) / 2, width, height);
            }
            graphics.DrawImage(image, target);
            return (accent, blur);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or ExternalException)
        { return (fallback, null); }
    }

    public void Retain(HashSet<string> wanted)
    {
        foreach (string display in outputs.Keys.Where(k => !wanted.Contains(k)).ToArray()) Remove(display);
        bool active = outputs.Values.Any(o => o.Active);
        if (active == timer.Enabled) return;
        if (active)
        {
            usage = new();
            minute = CurrentMinute();
            timer.Start();
            Fetch();
        }
        else
        {
            timer.Stop();
            request?.Cancel();
            usage = null;
            pressed = null;
        }
    }

    void Remove(string key)
    {
        if (outputs.Remove(key, out var output)) output.Dispose();
    }

    static DateTime CurrentMinute() => new(DateTime.Now.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute);

    void Tick()
    {
        if (usage == null) return;
        var report = usage.Read();
        history.Add((report.Cpu, report.Total > 0 ? Math.Clamp(1 - report.Available / (double)report.Total, 0, 1) : 0));
        if (history.Count > 60) history.RemoveAt(0);
        samples++;
        Redraw(DashboardWidget.System);
        var now = CurrentMinute();
        if (now != minute)
        {
            bool dayChanged = now.Date != minute.Date;
            minute = now;
            branch = DashboardGit.Branch(Settings.Repository);
            Redraw(DashboardWidget.Clock);
            if (dayChanged) Redraw(DashboardWidget.GitHub);
        }
        Fetch();
    }

    async void Fetch()
    {
        if (disposed || fetching || !Active || !github.Connected || github.NextRefresh > DateTimeOffset.UtcNow) return;
        request = new();
        fetching = true;
        try
        {
            await github.Refresh(request.Token);
            if (!request.IsCancellationRequested && !disposed) Redraw(DashboardWidget.GitHub);
        }
        catch (Exception ex) { HostLog.Write("Dashboard contributions: " + ex.Message); }
        finally { request.Dispose(); request = null; fetching = false; }
    }

    void Redraw(DashboardWidget widget, bool onlyActive = true)
    {
        foreach (var output in outputs.Values)
            if ((!onlyActive || output.Active) && output.Widgets.TryGetValue(widget, out var window) &&
                !window.IsDisposed && Win.IsWindow(window.Handle)) Render(output, window);
    }

    void Render(Output output, DashboardWindow window)
    {
        window.Draw(Settings, output.Accent, output.Backdrop, output.Work.Size,
            new(window.Area.X - output.Work.X, window.Area.Y - output.Work.Y), DateTime.Now, branch, history, github);
        submissions++;
    }

    [DllImport("user32")] static extern nint WindowFromPoint(Win.Point point);
    [DllImport("oleacc")] static extern int AccessibleObjectFromPoint(Win.Point point,
        [MarshalAs(UnmanagedType.Interface)] out object accessible, [MarshalAs(UnmanagedType.Struct)] out object child);

    static bool EmptyDesktop(Point pointer)
    {
        Win.Point point = new() { X = pointer.X, Y = pointer.Y };
        nint window = WindowFromPoint(point);
        if (Win.Desktop(window)) return true;
        if (Win.Class(window) != "SysListView32" || Win.Class(Win.GetParent(window)) != "SHELLDLL_DefView")
            return false;
        if (AccessibleObjectFromPoint(point, out var accessible, out var child) != 0) return false;
        if (Marshal.IsComObject(accessible)) Marshal.ReleaseComObject(accessible);
        return child is int id && id == 0;
    }

    public bool Mouse(int message, Point point)
    {
        if (!Active || message is not (0x201 or 0x202)) return false;
        if (message == 0x202)
        {
            var start = pressed;
            pressed = null;
            if (start is not {} click) return false;
            var drag = SystemInformation.DragSize;
            if (!click.Window.IsDisposed && Math.Abs(point.X - click.Origin.X) <= drag.Width &&
                Math.Abs(point.Y - click.Origin.Y) <= drag.Height && click.Window.Hit(point) == click.Action && EmptyDesktop(point))
                Activate(click.Widget, click.Action);
            return true;
        }
        pressed = null;
        foreach (var output in outputs.Values.Where(o => o.Active && o.Work.Contains(point)))
        foreach (var (widget, window) in output.Widgets)
        {
            int action = window.Hit(point);
            if (action < 0) continue;
            if (!EmptyDesktop(point)) return false;
            pressed = (window, widget, action, point);
            return true;
        }
        return false;
    }

    void Activate(DashboardWidget widget, int action)
    {
        try
        {
            if (widget == DashboardWidget.Workspace && action > 0 &&
                Settings.Folders.GetValueOrDefault(DashboardSettings.FolderNames[action - 1]) is string folder &&
                Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            else if (widget == DashboardWidget.GitHub && action == 0)
            {
                var menu = new ContextMenuStrip();
                foreach (int months in new[] { 3, 6, 12 })
                    menu.Items.Add($"Last {months} Months", null, (_, _) => ChangeRange(months));
                menu.Closed += (_, _) => menu.Dispose();
                menu.Show(Cursor.Position);
            }
            else if (widget == DashboardWidget.GitHub && github.Calendar is {} calendar)
                Process.Start(new ProcessStartInfo("https://github.com/" + Uri.EscapeDataString(calendar.Login)) { UseShellExecute = true });
            else openSettings();
        }
        catch (Exception ex) { HostLog.Write("Dashboard action: " + ex.Message); }
    }

    public void Dispose()
    {
        disposed = true;
        request?.Cancel();
        timer.Dispose();
        foreach (var output in outputs.Values) output.Dispose();
        outputs.Clear();
    }
}
