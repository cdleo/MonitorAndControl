using System.Net;
using System.Net.Sockets;
using MonitorAndControl.Data;
using MonitorAndControl.Models;
using MonitorAndControl.Services;
using MonitorAndControl.Web;

internal static class DashboardSessionTests
{
    private static string TempDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "MonitorAndControlTests", $"{Guid.NewGuid():N}.db");

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Each Windows account runs its own DeviceMon on the same database, and DeviceMon restarts
    /// with every sign-in. The parent's dashboard session has to carry across both.
    /// </summary>
    public static async Task SignInSurvivesARestartAndExpires()
    {
        var path = TempDatabasePath();
        string token;
        using (var db = new UsageDatabase(path))
        {
            token = await DashboardServer.RotateAdminTokenAsync(db);
            Expect(DashboardServer.IsValidAdminToken(token), "The new session must work right away.");
            Expect(!DashboardServer.IsValidAdminToken("wrong"), "Another value must not pass as the session.");
            Expect(!DashboardServer.IsValidAdminToken(""), "An empty value must not pass as the session.");
            Expect(!DashboardServer.IsValidAdminToken(null), "No value must not pass as the session.");
            Expect(await db.GetSettingAsync("DashboardAdminToken", "x") == "", "The usable cookie value must never be stored.");
            Expect(await db.GetSettingAsync("DashboardAdminTokenHash", "") != token, "Only the hash may be stored.");
        }

        // Another DeviceMon with a database that has no session: nothing to resume.
        using (var other = new UsageDatabase(TempDatabasePath()))
        {
            await DashboardServer.LoadAdminSessionAsync(other);
            Expect(!DashboardServer.IsValidAdminToken(token), "A database without a session must not let the old cookie in.");
        }

        // DeviceMon starting again on the same database (another account signs in, or a restart).
        using (var db = new UsageDatabase(path))
        {
            await DashboardServer.LoadAdminSessionAsync(db);
            Expect(DashboardServer.IsValidAdminToken(token), "The session must survive a DeviceMon restart.");

            var replacement = await DashboardServer.RotateAdminTokenAsync(db);
            Expect(DashboardServer.IsValidAdminToken(replacement), "Signing in again must give a working session.");
            Expect(!DashboardServer.IsValidAdminToken(token), "Signing in again must end the previous session.");

            await db.SetSettingAsync("DashboardAdminTokenIssuedUtc", DateTimeOffset.UtcNow.AddDays(-31).ToString("O"));
            await DashboardServer.LoadAdminSessionAsync(db);
            Expect(!DashboardServer.IsValidAdminToken(replacement), "A session older than 30 days must need a new sign-in.");

            replacement = await DashboardServer.RotateAdminTokenAsync(db);
            await db.SetSettingAsync("DashboardAdminTokenIssuedUtc", "");
            await DashboardServer.LoadAdminSessionAsync(db);
            Expect(!DashboardServer.IsValidAdminToken(replacement), "A session with no start time (older versions) must need a new sign-in.");

            replacement = await DashboardServer.RotateAdminTokenAsync(db);
            await DashboardServer.EndAdminSessionAsync(db);
            Expect(!DashboardServer.IsValidAdminToken(replacement), "Signing out must end the session at once.");
            await DashboardServer.LoadAdminSessionAsync(db);
            Expect(!DashboardServer.IsValidAdminToken(replacement), "Signing out must end the session after a restart too.");
        }
    }

    /// <summary>
    /// When another account's DeviceMon holds the port, starting fails; once it lets go, the next
    /// attempt (Program.StartWebServer tries every 10 s) must bring the dashboard up.
    /// </summary>
    public static async Task DashboardStartsOnceThePortIsFree()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var port = ((IPEndPoint)blocker.LocalEndpoint).Port;

        using var db = new UsageDatabase(TempDatabasePath());
        using var tracker = new WindowTracker();
        var enforcer = new LimitEnforcer(db, tracker);
        var scheduler = new SchedulerService(db);
        using var usage = new UsageTracker(db, tracker, enforcer, scheduler, new AppCategories());
        using var email = new EmailService(db, tracker, enforcer, scheduler);
        var config = new AppConfig { DashboardPort = port, EnableRemoteDashboard = false, DashboardBindAddress = "127.0.0.1" };

        try
        {
            var refused = false;
            try
            {
                await DashboardServer.StartAsync(db, tracker, enforcer, scheduler, usage, email, config);
            }
            catch (IOException)
            {
                refused = true;
            }
            Expect(refused, "Starting while another program holds the port must fail, so the caller tries again.");

            blocker.Stop();
            await DashboardServer.StartAsync(db, tracker, enforcer, scheduler, usage, email, config);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/api/auth/status");
            Expect(response.IsSuccessStatusCode, $"The dashboard must answer after the retry (got {(int)response.StatusCode}).");
        }
        finally
        {
            blocker.Stop();
            await DashboardServer.StopAsync();
        }
    }
}
