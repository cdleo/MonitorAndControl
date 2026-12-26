using System.Text.Json;

namespace MonitorAndControl.ScreenTime;

/// <summary>One time a parent let an account in with the PIN: who, for how long, and until when.</summary>
public sealed record SignInUnlock(string UserSid, string Name, int Minutes, DateTimeOffset AtUtc, DateTimeOffset UntilUtc);

/// <summary>
/// "Let them in with the PIN". At bedtime, or when an account's PC time for the day is used up, the GameHost
/// service signs the account out. Before it does, it shows a box on that desktop for <see cref="PromptSeconds"/>
/// seconds: a parent who is at the PC types the remote PIN there and picks how long, and the account may then
/// stay signed in that long (a "pass"). Without it the parent had to sign in to their own Windows account first,
/// because with nobody signed in there is no dashboard.
///
/// The passes live in the SYSTEM/Administrators-only folder next to the PIN, so the child cannot write one.
/// The service counts every unlock, and DeviceMon alerts the parent about each new one (see the status file).
/// </summary>
public sealed class SignInPassStore
{
    /// <summary>What the parent can choose in the box, in minutes.</summary>
    public static readonly int[] MinuteChoices = { 15, 30, 60, 120 };
    public const int DefaultMinutes = 30;
    /// <summary>How long the box waits for the PIN before the account is signed out.</summary>
    public const int PromptSeconds = 60;
    /// <summary>After a box ends without the PIN, signing in again within this time signs out at once (no new minute).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(3);
    /// <summary>
    /// The most a parent can give from their phone or the dashboard in one go. Time typed as bonus minutes in the
    /// PC Time form may be any number up to this (as bonus time itself), not only one of <see cref="MinuteChoices"/>.
    /// </summary>
    public const int MaxRemoteMinutes = 1440;

    private sealed class Record
    {
        public Dictionary<string, DateTimeOffset> Passes { get; set; } = new();
        /// <summary>Every unlock ever (never lowered), so DeviceMon can alert on each new one.</summary>
        public int TotalUnlocks { get; set; }
        public SignInUnlock? Last { get; set; }
    }

    private readonly string _path;
    private readonly object _sync = new();
    private Record _record;

    public SignInPassStore(string path)
    {
        _path = path;
        _record = Load();
    }

    public static bool IsChoice(int minutes) => Array.IndexOf(MinuteChoices, minutes) >= 0;

    /// <summary>
    /// The command line for the box (PopupHost.exe --signin-pin ...): everything it shows, in the dashboard's
    /// language. The PIN itself is checked by the service, never by the box. With <paramref name="askAgainAt"/> the
    /// child asked a short while ago (SignInAsks): the box says when they may ask again instead of the ask button.
    /// </summary>
    public static string PromptArguments(string? language, bool bedtime, DateTimeOffset? askAgainAt = null)
    {
        string Text(string key, params object[] args) => ChildText.Get(language, key, args);
        var json = JsonSerializer.Serialize(new
        {
            title = Text(ChildText.Title),
            heading = Text(bedtime ? ChildText.ItIsBedtime : ChildText.PcTimeUsedUp),
            askPrompt = Text(ChildText.AskPrompt),
            askText = askAgainAt == null ? Text(ChildText.AskButton) : "",
            askNote = askAgainAt is { } at ? Text(ChildText.AskAgainAt, $"{ParentClock.ToRuleTime(at):HH:mm}") : "",
            askSendingText = Text(ChildText.AskSending),
            askCountdownTemplate = Text(ChildText.AskCountdown, "{time}"),
            askFailedText = Text(ChildText.AskFailed),
            message = Text(ChildText.PinPrompt),
            pinLabel = Text(ChildText.PinLabel),
            timeLabel = Text(ChildText.PinTimeLabel),
            allowText = Text(ChildText.PinAllowButton),
            countdownTemplate = Text(ChildText.PinSigningOut, "{seconds}"),
            tooShortText = Text(ChildText.PinTooShort, RemotePinStore.MinLength),
            checkingText = Text(ChildText.PinChecking),
            unavailableText = Text(ChildText.PinUnavailable),
            seconds = PromptSeconds,
            minLength = RemotePinStore.MinLength,
            choices = MinuteChoices.Select(m => new { minutes = m, text = ChildText.Minutes(language, m) }).ToList(),
            defaultMinutes = DefaultMinutes
        });
        return "--signin-pin " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
    }

    /// <summary>When the account's pass ends, or null when it has none running.</summary>
    public DateTimeOffset? Until(string userSid, DateTimeOffset now)
    {
        lock (_sync)
            return _record.Passes.TryGetValue(userSid, out var until) && until > now ? until : null;
    }

    /// <summary>
    /// Lets the account stay signed in <paramref name="minutes"/> longer (from now, or from the end of a pass it
    /// already has), and saves it. <paramref name="atThePc"/> is false when the parent answered a request from
    /// their phone or the dashboard: only the PIN typed on the PC is counted for the parent's alert. At the PC the
    /// minutes are one of the box's choices; from elsewhere, 1 to <see cref="MaxRemoteMinutes"/>.
    /// </summary>
    public SignInUnlock Grant(string userSid, string name, int minutes, DateTimeOffset now, bool atThePc = true)
    {
        if (atThePc ? !IsChoice(minutes) : minutes is < 1 or > MaxRemoteMinutes) throw new ArgumentOutOfRangeException(nameof(minutes));
        if (!userSid.StartsWith("S-1-5-21-", StringComparison.Ordinal)) throw new ArgumentException("Not a local account.", nameof(userSid));
        lock (_sync)
        {
            var next = new Record
            {
                Passes = _record.Passes.Where(p => p.Value > now && p.Key != userSid).ToDictionary(p => p.Key, p => p.Value),
                TotalUnlocks = _record.TotalUnlocks + (atThePc ? 1 : 0),
                Last = _record.Last
            };
            var start = _record.Passes.TryGetValue(userSid, out var running) && running > now ? running : now;
            var unlock = new SignInUnlock(userSid, name, minutes, now, start.AddMinutes(minutes));
            next.Passes[userSid] = unlock.UntilUtc;
            if (atThePc) next.Last = unlock;
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            ScreenTimeFiles.WriteAtomic(_path, next);
            _record = next;
            return unlock;
        }
    }

    public (int TotalUnlocks, SignInUnlock? Last) Status()
    {
        lock (_sync) return (_record.TotalUnlocks, _record.Last);
    }

    // A missing or damaged file means no pass: nobody is let in by mistake.
    private Record Load()
    {
        foreach (var path in new[] { _path, _path + ".bak" })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var record = JsonSerializer.Deserialize<Record>(File.ReadAllText(path));
                if (record?.Passes != null && record.TotalUnlocks >= 0) return record;
            }
            catch { /* try the backup */ }
        }
        return new Record();
    }
}
