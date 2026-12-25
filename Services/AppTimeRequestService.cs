using MonitorAndControl.Data;
using MonitorAndControl.Models;
using MonitorAndControl.ScreenTime;

namespace MonitorAndControl.Services;

/// <summary>
/// "Ask for more time" on an app's limit warning. The child presses the button, the parent gets an
/// alert (ParentReportService) and answers from it or from the Limits page; this account's DeviceMon
/// then tells the child the answer. A request grants nothing by itself: only bonus time does.
/// </summary>
public sealed class AppTimeRequestService : IDisposable
{
    private readonly UsageDatabase _db;
    private readonly LimitEnforcer _enforcer;
    private readonly System.Threading.Timer _timer;
    private int _telling;

    public AppTimeRequestService(UsageDatabase db, LimitEnforcer enforcer)
    {
        _db = db;
        _enforcer = enforcer;
        _timer = new System.Threading.Timer(_ => _ = TellAnswersAsync(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    /// <summary>Whether this app's limit warning gets the "Ask for more time" button for this account.</summary>
    public async Task<bool> CanAskAsync(string appName)
    {
        try
        {
            var sid = AccountIdentity.CurrentSid;
            if (AccountIdentity.IsAdministrator || sid.Length == 0) return false;
            if (await _db.GetSettingAsync("AppTimeRequestsEnabled", "true") != "true") return false;
            // Bonus time is what answers a request, and it only exists for apps with a limit
            // (not for a group's shared limit or the schedule).
            if (!await HasLimitAsync(_db, appName, sid)) return false;
            return await _db.CanAskForAppTimeAsync(sid, appName);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn("Could not check whether more time can be asked for: " + ex.Message);
            return false;
        }
    }

    /// <summary>True when the app has an enabled daily limit for everyone, or for this account.</summary>
    public static async Task<bool> HasLimitAsync(UsageDatabase db, string appName, string? userSid)
    {
        if ((await db.GetLimitRulesAsync()).Any(l => l.Enabled && l.AppName.Equals(appName, StringComparison.OrdinalIgnoreCase)))
            return true;
        return !string.IsNullOrEmpty(userSid) &&
            (await db.GetUserLimitRulesAsync(userSid)).Any(l => l.Enabled && l.AppName.Equals(appName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The child pressed the button: record the request and say what happens next.</summary>
    public async Task AskAsync(string appName)
    {
        try
        {
            var sid = AccountIdentity.CurrentSid;
            if (sid.Length == 0) return;
            var added = await _db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = sid, Account = Environment.UserName, AppName = appName });
            Logger.Instance.Info(added ? $"Asked the parent for more time on {appName}." : $"More time on {appName} was asked again; a request is already waiting.");
            var language = await _db.GetSettingAsync("UiLanguage", "en");
            ChildNotice.Show(ChildText.Get(language, added ? ChildText.AppAsked : ChildText.AppAlreadyAsked, appName));
        }
        catch (Exception ex) { Logger.Instance.Warn("Could not record the request for more time: " + ex.Message); }
    }

    // The parent answered (from the alert, the Limits page, or by adding bonus time some other way): tell the child, once.
    private async Task TellAnswersAsync()
    {
        if (Interlocked.Exchange(ref _telling, 1) != 0) return;
        try
        {
            var sid = AccountIdentity.CurrentSid;
            if (sid.Length == 0) return;
            foreach (var request in (await _db.GetAppTimeRequestsAsync(null, sid)).Where(r => !r.Told && r.State != "waiting"))
            {
                if (!await _db.MarkAppTimeRequestToldAsync(request.Id)) continue;
                var language = await _db.GetSettingAsync("UiLanguage", "en");
                if (request.State == "granted")
                {
                    // The bonus may have been given from another account's dashboard: let the app open again here too.
                    _enforcer.ClearExceeded(request.AppName);
                    ChildNotice.Show(ChildText.Get(language, ChildText.AppGranted, ChildText.Minutes(language, request.Minutes), request.AppName));
                }
                else
                {
                    ChildNotice.Show(ChildText.Get(language, ChildText.AppDeclined, request.AppName));
                }
            }
        }
        catch (Exception ex) { Logger.Instance.Warn("Could not check the answers to requests for more time: " + ex.Message); }
        finally { Volatile.Write(ref _telling, 0); }
    }

    public void Dispose() => _timer.Dispose();
}
