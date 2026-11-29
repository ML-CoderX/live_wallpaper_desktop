using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Stillwall.Check;

static partial class Bench
{
    [DllImport("user32")] static extern nint GetParent(nint window);
    [DllImport("user32")] static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32", SetLastError = true)] static extern bool BitBlt(nint destination, int x, int y, int width,
        int height, nint source, int sourceX, int sourceY, uint operation);

    static Bitmap CaptureDashboard(Rectangle bounds)
    {
        var result = new Bitmap(bounds.Width, bounds.Height);
        try
        {
            using var graphics = Graphics.FromImage(result);
            nint display = GetDC(0), target = graphics.GetHdc();
            try
            {
                if (!BitBlt(target, 0, 0, bounds.Width, bounds.Height, display, bounds.Left, bounds.Top, 0x40cc0020))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { graphics.ReleaseHdc(target); ReleaseDC(0, display); }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static async Task DashboardProbe(Form form, string install, string output, bool benchmark, bool verifyPixels)
    {
        form.Hide();
        if (Process.GetProcessesByName("explorer").All(p => p.SessionId != Process.GetCurrentProcess().SessionId))
            throw new InvalidOperationException("Run the dashboard probe inside a Windows Explorer session.");
        Directory.CreateDirectory(output);
        var profile = Path.Combine(Path.GetDirectoryName(install)!, "qa-profiles", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        Environment.SetEnvironmentVariable("STILLWALL_HOME", profile);
        Environment.SetEnvironmentVariable("STILLWALL_INSTANCE", Guid.NewGuid().ToString("N"));
        var bounds = Screen.PrimaryScreen!.Bounds;
        var results = new List<string>();
        void Pass(bool passed, string name)
        {
            if (!passed) throw new InvalidOperationException(name);
            results.Add(name);
            Console.WriteLine("PASS " + name);
        }

        var repo = Path.Combine(profile, "repository");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        string head = Path.Combine(repo, ".git", "HEAD");
        File.WriteAllText(head, "ref: refs/heads/main\n");
        var days = Enumerable.Range(0, 365).Select(i => new
        {
            date = DateOnly.FromDateTime(DateTime.Today).AddDays(-i),
            count = i % 17,
            level = i % 5
        });
        var token = System.Security.Cryptography.ProtectedData.Protect("test-only"u8.ToArray(), null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(profile, "dashboard-github.bin"), token);
        Files.Write(Path.Combine(profile, "dashboard-github.json"), new { login = "fixture", updated = DateTimeOffset.UtcNow, days });

        if (benchmark)
        {
            GetSystemTimes(out long idle, out long kernel, out long user);
            await Task.Delay(TimeSpan.FromSeconds(30));
            GetSystemTimes(out long endIdle, out long endKernel, out long endUser);
            var memory = Windows.System.Diagnostics.SystemDiagnosticInfo.GetForCurrentSystem().MemoryUsage.GetReport();
            using var version = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            Files.Write(Path.Combine(output, "environment.json"), new
            {
                windows = $"{version?.GetValue("CurrentBuild")}.{version?.GetValue("UBR")}",
                cpu = (string?)Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null),
                logicalProcessors = Environment.ProcessorCount, memory = memory.TotalPhysicalSizeInBytes,
                monitors = Screen.AllScreens.Select(s => new { bounds = s.Bounds.ToString(), working = s.WorkingArea.ToString() }),
                plainWindowsBaselineSeconds = 30,
                totalMachineCpuPercent = 100 * (1 - (endIdle - idle) / (double)((endKernel - kernel) + (endUser - user))),
                otherStillwallHosts = Process.GetProcessesByName("Stillwall.Host").Length
            });
        }

        using var host = Process.Start(new ProcessStartInfo(Path.Combine(install, "Stillwall.Host.exe")){UseShellExecute=false})!;
        async Task<string> Call(params string[] args)
        {
            var reply = await Bus.Call(args, false);
            return reply.Ok ? reply.Message : throw new InvalidOperationException(reply.Message);
        }
        async Task<JsonElement> Get(params string[] args) => JsonSerializer.Deserialize<JsonElement>(await Call(args));
        Task<JsonElement> Dashboard() => Get("dashboard", "status");
        async Task<JsonElement> Wait(Func<JsonElement, bool> ready)
        {
            JsonElement value = default;
            for (int i = 0; i < 80; i++)
            {
                value = await Dashboard();
                if (ready(value)) return value;
                await Task.Delay(125);
            }
            throw new InvalidOperationException("Dashboard state did not converge. " + value + " " + await Call("status"));
        }

        var energy = new Guid("550e8400-e29b-41d4-a716-446655440000");
        var ac = new Guid("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
        static int Count(JsonElement status, string key) => status.GetProperty(key).GetInt32();
        static bool Running(JsonElement status) => status.GetProperty("running").GetBoolean();
        string? failure = null;
        Form? left = null, right = null;
        dynamic? shell = null;
        try
        {
            for (int i = 0; ; i++)
            {
                try { await Call("status"); break; }
                catch (TimeoutException) when (i < 20) { await Task.Delay(100); }
            }
            string primary = (await Get("displays")).EnumerateArray().Single(x => x.GetProperty("primary").GetBoolean()).GetProperty("id").GetString()!;
            JsonElement Primary(JsonElement dashboard) => dashboard.GetProperty("outputs").EnumerateArray()
                .SingleOrDefault(x => x.GetProperty("displayId").GetString() == primary);
            nint Widget(JsonElement dash, string name) => (nint)Primary(dash).GetProperty("widgets").GetProperty(name).GetProperty("hwnd").GetInt64();
            Broadcast(host.Id, ac, 0);
            Broadcast(host.Id, energy, 0);
            if (verifyPixels && (await Get("status")).GetProperty("locked").GetBoolean())
                throw new InvalidOperationException("Unlock Windows to verify the composed desktop pixels.");
            // This changes the isolated test host's state only. Windows stays locked if the user locked it.
            SendMessage(Receiver(host.Id), 0x2b1, 8, 0);
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            shell!.MinimizeAll();
            await Task.Delay(450);
            await Call("set", "game", "false");
            await Call("set", "remote", "false");
            await Call("dashboard", "folder", "Projects", repo);
            await Call("dashboard", "repository", repo);
            using var originalPixels = verifyPixels ? CaptureDashboard(bounds) : null;
            await Call("dashboard", "enable", "true");
            var normal = await Wait(value => Running(value) && Count(value, "samples") > 0);
            nint clock = Widget(normal, "Clock");
            Pass(Primary(normal).GetProperty("widgets").EnumerateObject().Count()==4 &&
                IsWindowVisible(clock) && GetParent(clock)!=0 &&
                (await Get("status")).GetProperty("outputs").GetArrayLength() == 0, "four desktop widgets over ordinary Windows wallpaper");
            if (originalPixels != null)
            {
                using var composed = CaptureDashboard(bounds);
                foreach (var widget in Primary(normal).GetProperty("widgets").EnumerateObject())
                {
                    var area = widget.Value;
                    int leftEdge = area.GetProperty("x").GetInt32() - bounds.X;
                    int topEdge = area.GetProperty("y").GetInt32() - bounds.Y;
                    int rightEdge = leftEdge + area.GetProperty("width").GetInt32();
                    int bottomEdge = topEdge + area.GetProperty("height").GetInt32();
                    int changed = 0;
                    for (int y = topEdge + 8; y < bottomEdge - 8; y += 4)
                    for (int x = leftEdge + 8; x < rightEdge - 8; x += 4)
                        if (composed.GetPixel(x, y).ToArgb() != originalPixels.GetPixel(x, y).ToArgb()) changed++;
                    Pass(changed > 20, widget.Name + " changes pixels in the composed Windows desktop");
                }
            }
            Pass(normal.GetProperty("branch").GetString() == "main" && normal.GetProperty("login").GetString() == "fixture",
                "local Git branch and cached GitHub calendar");
            await Call("dashboard", "months", "3");
            await Call("dashboard", "move", "Clock", "0.38", "0.05");
            var moved = await Dashboard();
            Pass(Widget(moved,"Clock") != clock && moved.GetProperty("settings").GetProperty("months").GetInt32() == 3, "layout and calendar range apply");
            await Call("dashboard", "reset");
            clock = Widget(await Dashboard(),"Clock");

            var video = JsonSerializer.Deserialize<Item[]>(await Call("list"), Files.Json)!.Single(i => i.Pack.Title == "Chromatic current");
            await Call("apply", video.Id, "primary");
            var colored = await Dashboard();
            var playback = await Get("status");
            var playbackOutput = playback.GetProperty("outputs").EnumerateArray().Single(o => o.GetProperty("displayId").GetString()==primary);
            Pass(playbackOutput.GetProperty("live").GetBoolean() && Widget(colored, "Clock") == clock,
                "live video and dashboard use independent windows");
            var predecessor = GetWindow(clock, 3);
            var icons = false;
            while (predecessor != 0)
            {
                var name = new StringBuilder(128);
                GetClassName(predecessor, name, name.Capacity);
                icons |= name.ToString()=="SHELLDLL_DefView";
                predecessor = GetWindow(predecessor, 3);
            }
            if (playbackOutput.GetProperty("parentWindowClass").GetString()=="Progman")
                Pass(icons,"desktop icons remain above dashboard and video");

            Form Tile(Rectangle rect) => new() { FormBorderStyle = FormBorderStyle.None, Bounds = rect,
                TopMost = true, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
            left = Tile(new(bounds.Left, bounds.Top, bounds.Width/2, bounds.Height));
            right = Tile(new(bounds.Left + bounds.Width/2, bounds.Top, bounds.Width-bounds.Width/2, bounds.Height));
            left.Show(); right.Show();
            await Wait(value => !Primary(value).GetProperty("active").GetBoolean());
            var hidden = await Get("status");
            Pass(hidden.GetProperty("outputs").EnumerateArray().First().GetProperty("reason").GetString() == "covered",
                "two opaque tiled windows stop dashboard and video on their display");
            if (Screen.AllScreens.Length > 1)
                Pass((await Dashboard()).GetProperty("outputs").EnumerateArray().Any(o =>
                    o.GetProperty("displayId").GetString()!=primary && o.GetProperty("active").GetBoolean()), "other display keeps updating");
            Broadcast(host.Id, ac, 1);
            Broadcast(host.Id, energy, 1);
            await Wait(value => !Running(value));
            left.Close(); right.Close();
            await Task.Delay(1500);
            var frozen = await Dashboard();
            Pass(!Running(frozen), "uncovering on battery with saver enabled keeps the overlay frozen");
            if (benchmark)
            {
                Files.Write(Path.Combine(output, "frozen-start.json"), frozen);
                var measurement = JsonSerializer.SerializeToElement(await Measure(host.Id, 300, "dashboard-static", output));
                Pass(measurement.GetProperty("wholeMachineCpuPercent").GetDouble() <= .1, "five-minute total-machine CPU average at most 0.1%");
            }
            else await Task.Delay(2200);
            var stillFrozen = await Dashboard();
            Files.Write(Path.Combine(output, "frozen-end.json"), stillFrozen);
            Pass(Count(frozen, "samples") == Count(stillFrozen, "samples") && Count(frozen, "submissions") == Count(stillFrozen, "submissions") &&
                Count(await Get("status"), "audioCaptures") == 0, "no dashboard samples or frame submissions and no audio capture while frozen");
            Broadcast(host.Id, ac, 0);
            await Wait(value => Running(value) && Count(value, "samples") > Count(frozen,"samples"));
            Pass((await Get("status")).GetProperty("outputs").EnumerateArray().First().GetProperty("live").GetBoolean(),
                "plugging in resumes the dashboard and video with saver still enabled");
            await Call("close", "all");
            Pass(Widget(await Dashboard(),"Clock")==clock && (await Get("status")).GetProperty("outputs").GetArrayLength()==0,
                "clearing a live wallpaper keeps its dashboard over Windows");
        }
        catch (Exception ex) { failure = ex.Message; throw; }
        finally
        {
            left?.Dispose(); right?.Dispose();
            if (!host.HasExited)
            {
                try { await Call("exit"); } catch { }
                if (!host.WaitForExit(3000)) host.Kill(true);
            }
            if (shell != null)
            {
                shell.UndoMinimizeALL();
                Marshal.ReleaseComObject(shell);
            }
            Files.Write(Path.Combine(output, "scenarios.json"), new { results, failure });
        }
    }
}
