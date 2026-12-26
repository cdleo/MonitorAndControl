using MonitorAndControl.Data;
using MonitorAndControl.ScreenTime;

namespace MonitorAndControl.Services;

public sealed record TimeLeftView(string Tooltip, List<string> Lines);

/// <summary>What the child is shown when "show time left" is on: PC time, bedtime, lock, homework mode and app allowances.</summary>
public static class TimeLeftReport
{
    public static string Duration(long seconds, string? language = "en") => ChildText.Duration(language, seconds);

    /// <summary>Pure formatting, so it can be tested without a database or a screen.</summary>
    public static TimeLeftView Build(long? pcRemainingSeconds, int? minutesToBedtime, bool inBedtime, DateTimeOffset? lockedUntil,
        DateTimeOffset? homeworkUntil, IEnumerable<(string App, long Used, long Max)> apps, DateTimeOffset now, string? language = "en",
        DateTimeOffset? passUntil = null)
    {
        var lines = new List<string>();
        var tip = new List<string>();
        string Text(string key, params object[] args) => ChildText.Get(language, key, args);
        string Span(long seconds) => Duration(seconds, language);

        if (lockedUntil is { } locked && locked > now)
            lines.Add(Text(ChildText.LockedUntil, $"{ParentClock.ToRuleTime(locked):HH:mm}"));
        // A parent typed the PIN on this PC: that, not the used-up allowance or bedtime, says how long is left.
        if (passUntil is { } pass && pass > now)
        {
            lines.Add(Text(ChildText.PinPassUntilLine, $"{ParentClock.ToRuleTime(pass):HH:mm}"));
            tip.Add(Text(ChildText.PinPassUntilLine, $"{ParentClock.ToRuleTime(pass):HH:mm}").TrimEnd('.'));
        }
        if (pcRemainingSeconds is { } left)
        {
            lines.Add(Text(ChildText.PcTimeLeftLine, Span(left)));
            tip.Add(Text(ChildText.PcTimeLeftTip, Span(left)));
        }
        if (inBedtime) lines.Add(Text(ChildText.ItIsBedtime));
        else if (minutesToBedtime is { } mins)
        {
            lines.Add(Text(ChildText.BedtimeInLine, mins >= 60 ? Span(mins * 60L) : ChildText.Minutes(language, mins)));
            if (mins <= 120) tip.Add(Text(ChildText.BedtimeInTip, Span(mins * 60L)));
        }
        if (homeworkUntil is { } hw && hw > now)
        {
            lines.Add(Text(ChildText.HomeworkUntilLine, $"{ParentClock.ToRuleTime(hw):HH:mm}"));
            tip.Add(Text(ChildText.HomeworkUntilTip, $"{ParentClock.ToRuleTime(hw):HH:mm}"));
        }

        var rows = apps.OrderBy(a => a.Max - a.Used).ToList();
        foreach (var (app, used, max) in rows)
        {
            var remaining = Math.Max(0, max - used);
            lines.Add(remaining == 0
                ? Text(ChildText.AppUsedUp, app, Span(used))
                : Text(ChildText.AppTimeLeftLine, app, Span(remaining), Span(max)));
        }
        if (rows.Count > 0)
        {
            var first = rows[0];
            tip.Add(Text(ChildText.AppTimeLeftTip, first.App, Span(Math.Max(0, first.Max - first.Used))));
        }

        if (lines.Count == 0) lines.Add(Text(ChildText.NoLimitsLine));
        var tooltip = tip.Count > 0 ? string.Join(" | ", tip) : Text(ChildText.NoLimitsTip);
        return new TimeLeftView(tooltip.Length > 120 ? tooltip[..117] + "..." : tooltip, lines);
    }

    /// <summary>Gathers the numbers for the account this DeviceMon is running for.</summary>
    public static async Task<TimeLeftView> CollectAsync(UsageDatabase db)
    {
        var now = DateTimeOffset.UtcNow;
        var sid = AccountIdentity.CurrentSid;
        long? pcRemaining = null;
        int? untilBed = null;
        var inBed = false;
        DateTimeOffset? lockedUntil = null;
        DateTimeOffset? passUntil = null;

        try
        {
            var policy = sid.Length > 0 ? ScreenTimeFiles.ReadPolicies().FirstOrDefault(p => p.UserSid == sid && p.Enabled) : null;
            if (policy != null)
            {
                untilBed = ScreenTimeRules.MinutesUntilBedtime(policy, ParentClock.Now);
                inBed = ScreenTimeRules.InBedtime(policy, ParentClock.Now);
                if (ScreenTimeRules.IsLocked(policy, now)) lockedUntil = policy.LockUntilUtc;
                // The service keeps the running counters; read this account's remaining time from its status file.
                if (File.Exists(ScreenTimeFiles.StatusPath))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ScreenTimeFiles.StatusPath));
                    if (doc.RootElement.TryGetProperty("profiles", out var profiles))
                        foreach (var p in profiles.EnumerateArray())
                        {
                            if (!p.TryGetProperty("userSid", out var u) || u.GetString() != sid) continue;
                            if (p.TryGetProperty("remainingSeconds", out var r)) pcRemaining = r.GetInt64();
                            if (p.TryGetProperty("passUntilUtc", out var pass) && pass.ValueKind == System.Text.Json.JsonValueKind.String
                                && pass.TryGetDateTimeOffset(out var until)) passUntil = until;
                        }
                }
            }
        }
        catch { /* the service may not be installed; show what is known */ }

        var apps = new List<(string App, long Used, long Max)>();
        try
        {
            var bonus = (await db.GetTodayBonusTimeAsync()).ToDictionary(b => b.AppName, b => b.BonusMinutes, StringComparer.OrdinalIgnoreCase);
            var shared = await db.GetTodayUsageAsync();
            foreach (var l in (await db.GetLimitRulesAsync()).Where(l => l.Enabled))
            {
                bonus.TryGetValue(l.AppName, out var extra);
                var used = shared.FirstOrDefault(u => u.AppName.Equals(l.AppName, StringComparison.OrdinalIgnoreCase))?.TotalSeconds ?? 0;
                apps.Add((l.AppName, used, (l.DailyMaxMinutes + extra) * 60L));
            }
            apps.AddRange(await AccountAllowances.ForAccountAsync(db, sid));
        }
        catch { /* the database may be busy; the next refresh will fill it in */ }

        var homework = HomeworkState.Read();
        var language = await db.GetSettingAsync("UiLanguage", "en");
        return Build(pcRemaining, untilBed, inBed, lockedUntil, HomeworkState.IsActive(homework, now) ? homework!.UntilUtc : null, apps, now, language, passUntil);
    }
}
