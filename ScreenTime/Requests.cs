using System.Text.Json;

namespace MonitorAndControl.ScreenTime;

/// <summary>A child's "please give me more PC time" request, written by the SYSTEM service.</summary>
public sealed class TimeRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserSid { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Resolved { get; set; }
    /// <summary>
    /// Set for a request made in the box at bedtime or with no PC time left: the account is locked waiting for the
    /// answer until then, and signed out if none comes (SignInAsks).
    /// </summary>
    public DateTimeOffset? AnswerByUtc { get; set; }
    /// <summary>With <see cref="AnswerByUtc"/>: true when it was bedtime, false when the day's PC time was used up.</summary>
    public bool Bedtime { get; set; }
}

public static class TimeRequestStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    private const int MaxEntries = 50;

    public static string Path => System.IO.Path.Combine(ScreenTimeFiles.DirectoryPath, "time-requests.json");

    public static List<TimeRequest> Read(string? path = null)
    {
        path ??= Path;
        try
        {
            if (!File.Exists(path)) return new();
            return JsonSerializer.Deserialize<List<TimeRequest>>(File.ReadAllText(path)) ?? new();
        }
        catch { return new(); }
    }

    public static List<TimeRequest> Pending(DateTimeOffset now, string? path = null) =>
        Read(path).Where(r => !r.Resolved && now - r.CreatedUtc < Lifetime).OrderBy(r => r.CreatedUtc).ToList();

    /// <summary>Adds a request unless the account already has one waiting. Returns false for a duplicate.</summary>
    public static bool Add(string sid, string name, DateTimeOffset now, string? path = null)
    {
        path ??= Path;
        var all = Read(path).Where(r => now - r.CreatedUtc < TimeSpan.FromDays(2)).ToList();
        if (all.Any(r => r.UserSid == sid && !r.Resolved && now - r.CreatedUtc < Lifetime)) return false;
        all.Add(new TimeRequest { UserSid = sid, Name = name, CreatedUtc = now });
        ScreenTimeFiles.WriteAtomic(path, all.OrderBy(r => r.CreatedUtc).TakeLast(MaxEntries).ToList());
        return true;
    }

    /// <summary>
    /// A request from the box at bedtime or with no PC time left, answered by <paramref name="answerBy"/> or not at
    /// all. A request the account still has open is closed, so the parent answers this one (and gets a new alert).
    /// </summary>
    public static TimeRequest AddWaiting(string sid, string name, DateTimeOffset now, DateTimeOffset answerBy, bool bedtime, string? path = null)
    {
        path ??= Path;
        var all = Read(path).Where(r => now - r.CreatedUtc < TimeSpan.FromDays(2)).ToList();
        foreach (var open in all.Where(r => r.UserSid == sid && !r.Resolved)) open.Resolved = true;
        var request = new TimeRequest { UserSid = sid, Name = name, CreatedUtc = now, AnswerByUtc = answerBy, Bedtime = bedtime };
        all.Add(request);
        ScreenTimeFiles.WriteAtomic(path, all.OrderBy(r => r.CreatedUtc).TakeLast(MaxEntries).ToList());
        return request;
    }

    /// <summary>The account's request <paramref name="requestId"/>, while it is still waiting for an answer.</summary>
    public static TimeRequest? FindPending(string sid, string requestId, DateTimeOffset now, string? path = null) =>
        string.IsNullOrEmpty(requestId) ? null : Pending(now, path).FirstOrDefault(r => r.UserSid == sid && r.Id == requestId);

    /// <summary>Marks the account's waiting requests as answered (only <paramref name="requestId"/> when given).</summary>
    public static int Resolve(string sid, string? path = null, string? requestId = null)
    {
        path ??= Path;
        var all = Read(path);
        var count = 0;
        foreach (var r in all.Where(r => r.UserSid == sid && !r.Resolved && (string.IsNullOrEmpty(requestId) || r.Id == requestId)))
        { r.Resolved = true; count++; }
        if (count > 0) ScreenTimeFiles.WriteAtomic(path, all);
        return count;
    }
}
