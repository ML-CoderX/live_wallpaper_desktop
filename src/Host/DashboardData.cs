using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Stillwall.Host;

sealed class HardwareUsage
{
    [DllImport("kernel32")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    ulong idle, kernel, user;

    public HardwareUsage() => GetSystemTimes(out idle, out kernel, out user);

    public (double Cpu, ulong Available, ulong Total) Read()
    {
        double cpu = 0;
        if (GetSystemTimes(out var i, out var k, out var u))
        {
            double elapsed = (k - kernel) + (u - user);
            if (elapsed > 0) cpu = Math.Clamp(1 - (i - idle) / elapsed, 0, 1);
            (idle, kernel, user) = (i, k, u);
        }
        var memory = Windows.System.Diagnostics.SystemDiagnosticInfo.GetForCurrentSystem().MemoryUsage.GetReport();
        return (cpu, memory.AvailableSizeInBytes, memory.TotalPhysicalSizeInBytes);
    }
}

static class DashboardGit
{
    public static string? Branch(string? folder)
    {
        if (folder == null) return null;
        try
        {
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            {
                string git = Path.Combine(dir.FullName, ".git");
                if (File.Exists(git))
                {
                    string pointer = File.ReadAllText(git).Trim();
                    if (!pointer.StartsWith("gitdir: ", StringComparison.Ordinal)) return null;
                    git = Path.GetFullPath(pointer[8..], dir.FullName);
                }
                if (!Directory.Exists(git)) continue;
                string head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
                const string branch = "ref: refs/heads/";
                return head.StartsWith(branch, StringComparison.Ordinal) ? head[branch.Length..] :
                    head.Length >= 7 && head.All(Uri.IsHexDigit) ? head[..7] : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }
}

sealed record Contribution(DateOnly Date, int Count, int Level);
sealed record ContributionCalendar(string Login, DateTimeOffset Updated, Contribution[] Days);

sealed class DashboardGitHub
{
    static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15) };
    static string Credential => Path.Combine(Files.Home, "dashboard-github.bin");
    static string Cache => Path.Combine(Files.Home, "dashboard-github.json");
    public bool Connected => File.Exists(Credential);
    public string? Error { get; private set; }
    public ContributionCalendar? Calendar { get; private set; }
    public DateTimeOffset NextRefresh { get; private set; }

    public DashboardGitHub()
    {
        try { if (Connected && File.Exists(Cache)) Calendar = Files.Read<ContributionCalendar>(Cache); }
        catch (Exception ex) { HostLog.Write("Dashboard calendar: " + ex.Message); }
        NextRefresh = Calendar?.Updated.AddHours(6) ?? DateTimeOffset.MinValue;
    }

    public void Connect(string token)
    {
        token = token.Trim();
        if (token.Length is < 20 or > 512 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException("Enter a valid GitHub access token.");
        var secret = Encoding.UTF8.GetBytes(token);
        try
        {
            var encrypted = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
            string tmp = Credential + ".tmp";
            try { File.WriteAllBytes(tmp, encrypted); File.Move(tmp, Credential, true); }
            finally { File.Delete(tmp); }
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
        ClearCalendar();
    }

    public void Disconnect()
    {
        File.Delete(Credential);
        ClearCalendar();
    }

    void ClearCalendar()
    {
        Calendar = null;
        Error = null;
        NextRefresh = DateTimeOffset.MinValue;
        File.Delete(Cache);
    }

    public void RefreshSoon() => NextRefresh = DateTimeOffset.MinValue;

    public async Task Refresh(CancellationToken cancellation)
    {
        NextRefresh = DateTimeOffset.UtcNow.AddMinutes(20);
        try
        {
            var secret = ProtectedData.Unprotect(File.ReadAllBytes(Credential), null, DataProtectionScope.CurrentUser);
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql");
            try { request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.UTF8.GetString(secret)); }
            finally { CryptographicOperations.ZeroMemory(secret); }
            request.Headers.UserAgent.ParseAdd("Stillwall/0.1.6");
            request.Content = JsonContent.Create(new
            {
                query = "{ viewer { login contributionsCollection { contributionCalendar { weeks { contributionDays { date contributionCount contributionLevel } } } } } }"
            });
            using var result = await client.SendAsync(request, cancellation);
            if (result.StatusCode is System.Net.HttpStatusCode.Unauthorized)
            {
                Error = "GitHub rejected the access token. Reconnect in Stillwall.";
                return;
            }
            result.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await result.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation);
            var calendar = Parse(json.RootElement, DateTimeOffset.UtcNow);
            cancellation.ThrowIfCancellationRequested();
            Files.Write(Cache, calendar);
            Calendar = calendar;
            Error = null;
            NextRefresh = calendar.Updated.AddHours(6);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { RefreshSoon(); }
        catch (Exception) { Error = "GitHub data unavailable. Stillwall will retry when the dashboard is visible."; }
    }

    internal static ContributionCalendar Parse(JsonElement root, DateTimeOffset updated)
    {
        var viewer = root.GetProperty("data").GetProperty("viewer");
        var weeks = viewer.GetProperty("contributionsCollection").GetProperty("contributionCalendar").GetProperty("weeks");
        var days = weeks.EnumerateArray().SelectMany(week => week.GetProperty("contributionDays").EnumerateArray())
            .Select(day => new Contribution(DateOnly.ParseExact(day.GetProperty("date").GetString()!, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture), day.GetProperty("contributionCount").GetInt32(),
                day.GetProperty("contributionLevel").GetString() switch
                {
                    "FIRST_QUARTILE" => 1,
                    "SECOND_QUARTILE" => 2,
                    "THIRD_QUARTILE" => 3,
                    "FOURTH_QUARTILE" => 4,
                    _ => 0
                })).ToArray();
        return new(viewer.GetProperty("login").GetString()!, updated, days);
    }
}
