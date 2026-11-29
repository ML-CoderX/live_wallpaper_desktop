using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace Stillwall.Host;

sealed class DashboardWindow : Form
{
    readonly DashboardWidget widget;
    readonly Size logical;
    static readonly Color Transparency = Color.Fuchsia;
    Bitmap? frame;
    public Rectangle Area { get; }
    public int Submissions { get; private set; }

    public DashboardWindow(DashboardWidget widget, Rectangle area, nint parent)
    {
        this.widget = widget;
        logical = widget switch
        {
            DashboardWidget.Workspace => new(300, 470),
            DashboardWidget.Clock => new(420, 230),
            DashboardWidget.System => new(552, 200),
            _ => new(552, 190)
        };
        Area = area;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        BackColor = Transparency;
        DoubleBuffered = true;
        Bounds = area;
        Win.Child(Handle, parent);
        // Explorer's raised desktop on Windows 11 can omit children uploaded
        // via UpdateLayeredWindow. A redirected, color-keyed child is composed.
        if (!Win.SetLayeredWindowAttributes(Handle, 0xff00ff, 224, 3))
            throw new InvalidOperationException("Windows could not prepare the dashboard layer.");
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var settings = base.CreateParams;
            settings.ExStyle |= 0x80000 | 0x08000000 | 0x80 | 0x20;
            return settings;
        }
    }

    public void Place(nint parent, nint after)
    {
        var point = new Win.Point { X = Area.X, Y = Area.Y };
        Win.MapWindowPoints(0, parent, ref point, 1);
        if (!Win.SetWindowPos(Handle, after, point.X, point.Y, Area.Width, Area.Height, 0x50))
            throw new InvalidOperationException("Windows could not position a dashboard widget.");
        Invalidate();
    }

    public int Hit(Point point)
    {
        if (!Area.Contains(point)) return -1;
        float x = (point.X - Area.X) * logical.Width / (float)Area.Width;
        float y = (point.Y - Area.Y) * logical.Height / (float)Area.Height;
        return widget switch
        {
            DashboardWidget.Workspace when y is >= 8 and < 68 && x >= 225 => 0,
            DashboardWidget.Workspace when y is >= 73 and < 463 && x is >= 12 and <= 288 => 1 + (int)((y - 73) / 65),
            DashboardWidget.Clock when y is >= 167 and < 225 && x is >= 25 and <= 395 => 0,
            DashboardWidget.GitHub when y is >= 8 and < 50 && x >= 376 => 0,
            DashboardWidget.GitHub when y is >= 55 and < 171 => 1,
            _ => -1
        };
    }

    public void Draw(DashboardSettings settings, Color accent, Bitmap? backdrop, Size workingSize, Point workingOffset,
        DateTime now, string? branch, IReadOnlyList<(double Cpu, double Ram)> history, DashboardGitHub github)
    {
        using var bitmap = new Bitmap(Area.Width, Area.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.ScaleTransform(Area.Width / (float)logical.Width, Area.Height / (float)logical.Height);
            using var text = new SolidBrush(Color.FromArgb(250, 247, 252));
            using var ink = new SolidBrush(accent);
            using var thin = new Pen(Color.FromArgb(95, accent), 1);
            using var outline = new Pen(accent, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (widget != DashboardWidget.Clock)
                Glass(g, new(5, 5, logical.Width - 10, logical.Height - 10), accent, backdrop, workingSize, workingOffset);

            switch (widget)
            {
                case DashboardWidget.Workspace:
                    Folder(g, outline, 24, 22);
                    DrawText(g, "~/workspace", 56, 23, 17, text);
                    for (int i = 0; i < 3; i++) g.FillEllipse(ink, 244 + 10 * i, 31, 4, 4);
                    g.DrawLine(thin, 17, 66, 283, 66);
                    for (int i = 0; i < DashboardSettings.FolderNames.Count; i++)
                    {
                        Folder(g, outline, 25, 93 + 65 * i);
                        DrawText(g, DashboardSettings.FolderNames[i], 66, 93 + 65 * i, 17, text);
                    }
                    break;
                case DashboardWidget.Clock:
                    Clock(g, accent, now, branch, ink, text, thin, backdrop, workingSize, workingOffset);
                    break;
                case DashboardWidget.System:
                    SystemMonitor(g, text, outline, thin, accent, history);
                    break;
                case DashboardWidget.GitHub:
                    Calendar(g, text, ink, outline, thin, accent, settings.Months, github, now);
                    break;
            }
        }
        Present(bitmap);
    }

    static void DrawText(Graphics g, string value, float x, float y, float size, Brush brush, float max = 0,
        StringAlignment alignment = StringAlignment.Near)
    {
        using var font = new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormatFlags.NoWrap)
        { Alignment = alignment, Trimming = StringTrimming.EllipsisCharacter };
        g.DrawString(value, font, brush, new RectangleF(x, y, max > 0 ? max : 800, size * 1.5f), format);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    void Glass(Graphics g, RectangleF r, Color accent, Bitmap? backdrop, Size work, Point offset, float radius = 8)
    {
        using var path = Round(r, radius);
        if (backdrop != null)
        {
            var state = g.Save();
            g.SetClip(path);
            float x = offset.X * logical.Width / (float)Area.Width, y = offset.Y * logical.Height / (float)Area.Height;
            g.DrawImage(backdrop, new RectangleF(-x, -y, work.Width * logical.Width / (float)Area.Width,
                work.Height * logical.Height / (float)Area.Height));
            g.Restore(state);
        }
        using var tint = new LinearGradientBrush(r, Color.FromArgb(64, 12, 10, 22), Color.FromArgb(164, 12, 10, 22), 90);
        using var shade = new SolidBrush(Color.FromArgb(backdrop == null ? 115 : 38, 12, 10, 22));
        g.FillPath(shade, path);
        g.FillPath(tint, path);
        using var glow = new Pen(Color.FromArgb(25, accent), 6);
        using var light = new LinearGradientBrush(r, Color.FromArgb(225, accent), Color.FromArgb(115, accent), 90);
        using var border = new Pen(light, 1);
        g.DrawPath(glow, path);
        g.DrawPath(border, path);
    }

    static void Folder(Graphics g, Pen pen, float x, float y)
    {
        g.DrawPolygon(pen, new PointF[] {new(x, y), new(x+10, y), new(x+14, y+4), new(x+26, y+4),
            new(x+26, y+21), new(x, y+21) });
    }

    void Clock(Graphics g, Color accent, DateTime now, string? branch, Brush ink, Brush text, Pen thin,
        Bitmap? backdrop, Size work, Point offset)
    {
        g.DrawLine(thin, 15, 29, 168, 29);
        g.DrawLine(thin, 252, 29, 405, 29);
        g.FillEllipse(ink, 166, 27, 4, 4);
        g.FillEllipse(ink, 250, 27, 4, 4);
        DrawText(g, "</>", 0, 4, 40, ink, logical.Width, StringAlignment.Center);
        string time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        using var digits = new FontFamily("Segoe UI Light");
        using var center = new StringFormat { Alignment = StringAlignment.Center };
        using var numerals = new GraphicsPath();
        numerals.AddString(time, digits, (int)FontStyle.Regular, 109, new RectangleF(0, 39, logical.Width, 128), center);
        using var shadow = new Pen(Color.FromArgb(190, 23, 13, 29), 3) { LineJoin = LineJoin.Round };
        g.DrawPath(shadow, numerals);
        g.FillPath(text, numerals);
        Glass(g, new(25, 168, 370, 52), accent, backdrop, work, offset, 25);
        using var branchPen = new Pen(accent, 1.7f);
        g.DrawLine(branchPen, 50, 186, 50, 204);
        g.DrawBezier(branchPen, 50, 201, 50, 192, 64, 201, 64, 190);
        foreach (var dot in new[] { new Point(50, 185), new Point(50, 205), new Point(64, 189) })
            g.DrawEllipse(branchPen, dot.X - 2, dot.Y - 2, 4, 4);
        DrawText(g, branch ?? "Select repo", 78, 184, 17, ink, 120);
        g.DrawLine(thin, 210, 183, 210, 207);
        string date = (now.ToString("ddd", CultureInfo.InvariantCulture) + " • " +
            now.ToString("dd MMM", CultureInfo.InvariantCulture)).ToLowerInvariant();
        DrawText(g, date, 225, 184, 17, text, 159);
    }

    static void SystemMonitor(Graphics g, Brush text, Pen outline, Pen thin, Color accent,
        IReadOnlyList<(double Cpu, double Ram)> history)
    {
        g.DrawRectangle(outline, 24, 21, 17, 16);
        for (int i = 0; i < 3; i++)
        {
            g.DrawLine(outline, 27 + i*5, 17, 27 + i*5, 21);
            g.DrawLine(outline, 27 + i*5, 37, 27 + i*5, 41);
            g.DrawLine(outline, 20, 24 + i*5, 24, 24 + i*5);
            g.DrawLine(outline, 41, 24 + i*5, 45, 24 + i*5);
        }
        DrawText(g, "System Monitor", 56, 21, 18, text);
        g.DrawLine(thin, 19, 50, 533, 50);
        g.DrawLine(thin, 178, 71, 178, 173);
        g.DrawLine(thin, 347, 71, 347, 173);
        var last = history.Count > 0 ? history[^1] : (Cpu: double.NaN, Ram: double.NaN);
        Gauge(g, 95, "CPU", last.Cpu, text, accent);
        Gauge(g, 263, "RAM", last.Ram, text, accent);
        if (history.Count < 2) return;
        using var secondary = new Pen(Color.FromArgb(150, accent), 1.5f);
        g.DrawLines(outline, history.Select((v,i) => new PointF(368 + i*158f/59, 171 - (float)v.Cpu * 96)).ToArray());
        g.DrawLines(secondary, history.Select((v,i) => new PointF(368 + i*158f/59, 171 - (float)v.Ram * 96)).ToArray());
    }

    static void Gauge(Graphics g, float x, string label, double value, Brush text, Color accent)
    {
        var ring = new RectangleF(x - 53, 70, 106, 106);
        using var track = new Pen(Color.FromArgb(60, accent), 8);
        using var fill = new Pen(accent, 8) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(track, ring);
        if (value > 0) g.DrawArc(fill, ring, -90, (float)value * 360);
        DrawText(g, label, x - 51, 99, 15, text, 102, StringAlignment.Center);
        DrawText(g, double.IsNaN(value) ? "—" : $"{value:P0}", x - 51, 121, 23, text, 102, StringAlignment.Center);
    }

    static void Calendar(Graphics g, Brush text, Brush ink, Pen outline, Pen thin, Color accent, int months,
        DashboardGitHub github, DateTime now)
    {
        // Small cat silhouette in a circular GitHub mark.
        g.FillEllipse(ink, 19, 15, 30, 30);
        using (var cutout = new SolidBrush(Color.FromArgb(27, 19, 30)))
        {
            g.FillPolygon(cutout, new Point[] {new(25, 22), new(30, 25), new(38, 25), new(43, 22),
                new(44, 33), new(40, 37), new(37, 38), new(37, 44), new(31, 44), new(31, 38), new(26, 36), new(24, 32) });
        }
        DrawText(g, "GitHub Contributions", 60, 20, 18, text, 305);
        g.DrawRectangle(thin, 382, 14, 150, 29);
        DrawText(g, $"Last {months} Months", 391, 20, 13, text);
        g.DrawLines(outline, new Point[] { new(515, 26), new(519, 30), new(523, 26) });
        if (github.Calendar is not {} data)
        {
            DrawText(g, github.Error != null ? "GitHub unavailable" : github.Connected ? "Loading contributions…" : "Connect GitHub",
                21, 84, 18, ink, 510, StringAlignment.Center);
            return;
        }
        var end = DateOnly.FromDateTime(now);
        var start = end.AddMonths(-months).AddDays(1);
        var firstSunday = start.AddDays(-(int)start.DayOfWeek);
        int weeks = (end.DayNumber - firstSunday.DayNumber) / 7 + 1;
        float step = Math.Min(14, 467f / weeks), cell = step - 1.5f;
        float top = 71, left = 65;
        DrawText(g, "Mon", 23, top + 13, 13, text);
        DrawText(g, "Wed", 23, top + 39, 13, text);
        DrawText(g, "Fri", 23, top + 65, 13, text);
        using var low = new SolidBrush(Color.FromArgb(57, accent));
        using var one = new SolidBrush(Color.FromArgb(95, accent));
        using var two = new SolidBrush(Color.FromArgb(150, accent));
        using var three = new SolidBrush(Color.FromArgb(202, accent));
        Brush[] levels = [low, one, two, three, ink];
        foreach (var day in data.Days)
        {
            if (day.Date < start || day.Date > end) continue;
            float x = left + ((day.Date.DayNumber - firstSunday.DayNumber) / 7) * step;
            float y = top + (int)day.Date.DayOfWeek * 13;
            g.FillRectangle(levels[day.Level], x, y, cell, cell);
        }
        if (github.Error != null) DrawText(g, "Cached", 471, 165, 12, text);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (frame != null) e.Graphics.DrawImageUnscaled(frame, Point.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) frame?.Dispose();
        base.Dispose(disposing);
    }

    unsafe void Present(Bitmap bitmap)
    {
        var next = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppRgb);
        try
        {
            var bounds = new Rectangle(Point.Empty, bitmap.Size);
            var source = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var destination = next.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    const uint key = 0x00ff00ff;
                    for (int y = 0; y < bitmap.Height; y++)
                    {
                        var input = (uint*)(source.Scan0 + y * source.Stride);
                        var output = (uint*)(destination.Scan0 + y * destination.Stride);
                        for (int x = 0; x < bitmap.Width; x++)
                        {
                            uint rgb = input[x] & 0x00ffffff;
                            output[x] = (input[x] >> 24) < 30 ? key : rgb == key ? key - 1 : rgb;
                        }
                    }
                }
                finally { next.UnlockBits(destination); }
            }
            finally { bitmap.UnlockBits(source); }
        }
        catch
        {
            next.Dispose();
            throw;
        }
        frame?.Dispose();
        frame = next;
        Invalidate();
        Submissions++;
    }
}
