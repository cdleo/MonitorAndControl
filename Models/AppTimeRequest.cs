namespace MonitorAndControl.Models;

/// <summary>
/// A child's "Ask for more time" from an app's limit warning. The parent answers from the alert or the
/// Limits page; adding bonus time to the app in any other way (the +15m buttons, an email command)
/// answers it too. A request grants nothing by itself.
/// </summary>
public class AppTimeRequest
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);
    /// <summary>After "Not now", the same account cannot ask about the same app again for this long.</summary>
    public static readonly TimeSpan AskAgainAfterDecline = TimeSpan.FromMinutes(30);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserSid { get; set; } = "";
    public string Account { get; set; } = "";
    public string AppName { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>"waiting", "granted" or "declined".</summary>
    public string State { get; set; } = "waiting";
    /// <summary>For "granted": the minutes added.</summary>
    public int Minutes { get; set; }
    public DateTimeOffset? AnsweredUtc { get; set; }
    /// <summary>The parent has been sent an alert about it.</summary>
    public bool Alerted { get; set; }
    /// <summary>The child has been told the answer.</summary>
    public bool Told { get; set; } = true;
}
