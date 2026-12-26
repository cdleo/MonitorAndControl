namespace MonitorAndControl.ScreenTime;

/// <summary>
/// "Ask for more time" in the box shown at bedtime or when PC time is used up (see SignInPassStore). The child
/// presses it, DeviceMon alerts the parent, and the account waits up to <see cref="Wait"/> for the answer instead
/// of being signed out. Meanwhile its session is locked (sent to the sign-in screen with its programs still open),
/// so DeviceMon, and with it the dashboard the parent answers from, keeps running. A yes from the parent lets the
/// child sign in again and carry on; "Not now", or no answer in time, signs the account out as before.
///
/// The GameHost service keeps this book in memory, under its own lock: a restart of the service ends the waits.
/// </summary>
public sealed class SignInAsks
{
    /// <summary>How long the account waits, locked, for the parent's answer.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(5);
    /// <summary>After "Not now" or no answer, the box offers to ask again only after this.</summary>
    public static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(30);
    /// <summary>
    /// While waiting, the session is locked once it has been at the desktop this long, after asking or after signing
    /// in again, so the box (and the PIN, for a parent who is there) can be used first.
    /// </summary>
    public static readonly TimeSpan LockAfter = TimeSpan.FromSeconds(15);

    public sealed record Waiting(string Sid, int SessionId, string RequestId, DateTimeOffset Until);

    private readonly Dictionary<string, Waiting> _waits = new();
    private readonly Dictionary<string, DateTimeOffset> _atDesktopSince = new();
    private readonly Dictionary<string, DateTimeOffset> _askAgain = new();

    public IReadOnlyList<Waiting> All => _waits.Values.ToList();

    public Waiting? Find(string sid) => _waits.GetValueOrDefault(sid);

    /// <summary>When the account may ask again, or null when it may ask now.</summary>
    public DateTimeOffset? AskAgainAt(string sid, DateTimeOffset now) =>
        _askAgain.TryGetValue(sid, out var at) && at > now ? at : null;

    public Waiting Start(string sid, int sessionId, string requestId, DateTimeOffset now)
    {
        var waiting = new Waiting(sid, sessionId, requestId, now + Wait);
        _waits[sid] = waiting;
        _atDesktopSince[sid] = now;
        return waiting;
    }

    /// <summary>Called every second for a waiting account's session: true when it is time to lock it.</summary>
    public bool ShouldLock(string sid, bool atDesktop, DateTimeOffset now)
    {
        if (!_waits.ContainsKey(sid) || !atDesktop) { _atDesktopSince.Remove(sid); return false; }
        if (!_atDesktopSince.TryGetValue(sid, out var since)) { _atDesktopSince[sid] = now; return false; }
        if (now - since < LockAfter) return false;
        _atDesktopSince.Remove(sid);
        return true;
    }

    /// <summary>The parent gave time (from the alert, the dashboard or the PIN at the PC): the wait is over.</summary>
    public Waiting? Answered(string sid)
    {
        _askAgain.Remove(sid);
        _atDesktopSince.Remove(sid);
        return _waits.Remove(sid, out var waiting) ? waiting : null;
    }

    /// <summary>"Not now", or no answer in time: the wait is over, and the box offers to ask again only later.</summary>
    public Waiting? Refused(string sid, DateTimeOffset now)
    {
        _askAgain[sid] = now + AskAgainAfter;
        _atDesktopSince.Remove(sid);
        return _waits.Remove(sid, out var waiting) ? waiting : null;
    }

    /// <summary>The account has time again some other way (the rules were changed): the wait just ends.</summary>
    public Waiting? Drop(string sid)
    {
        _atDesktopSince.Remove(sid);
        return _waits.Remove(sid, out var waiting) ? waiting : null;
    }
}
