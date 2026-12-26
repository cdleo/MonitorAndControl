using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using MonitorAndControl.Data;
using MonitorAndControl.Models;
using MonitorAndControl.ScreenTime;
using MonitorAndControl.Services;

/// <summary>"Ask for more time" on an app's limit warning, and the child's messages in the dashboard's language.</summary>
internal static class AppTimeRequestTests
{
    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static UsageDatabase TempDatabase() =>
        new(Path.Combine(Path.GetTempPath(), "MonitorAndControlTests", $"{Guid.NewGuid():N}.db"));

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MonitorAndControl.csproj")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Could not find the repository root (MonitorAndControl.csproj).");
    }

    public static async Task AskingForMoreAppTimeIsAnsweredOnce()
    {
        const string tom = "S-1-5-21-1-2-3-1001", ann = "S-1-5-21-1-2-3-1002";
        using var db = TempDatabase();
        await db.SaveLimitRuleAsync(new AppLimitRule { AppName = "Minecraft", DailyMaxMinutes = 60, Enabled = true });

        Expect(await AppTimeRequestService.HasLimitAsync(db, "minecraft", tom), "An app with a limit for everyone can get more time.");
        Expect(!await AppTimeRequestService.HasLimitAsync(db, "Roblox", tom), "An app without a limit cannot: bonus time would change nothing.");

        Expect(await db.CanAskForAppTimeAsync(tom, "Minecraft"), "Tom may ask.");
        Expect(await db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = tom, Account = "Tom", AppName = "Minecraft" }), "The first request is recorded.");
        Expect(!await db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = tom, Account = "Tom", AppName = "minecraft" }), "Asking again while one waits adds nothing.");
        Expect(!await db.CanAskForAppTimeAsync(tom, "Minecraft"), "While a request waits, the warning has no button.");
        Expect(await db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = ann, Account = "Ann", AppName = "Minecraft" }), "Another account has its own request.");

        var waiting = await db.GetAppTimeRequestsAsync();
        Expect(waiting.Count == 2, "Both requests are waiting.");
        Expect(await db.ClaimAppTimeRequestAlertAsync(waiting[0].Id, true) && !await db.ClaimAppTimeRequestAlertAsync(waiting[0].Id, true),
            "Only one DeviceMon sends the alert.");

        // Bonus time, however it is given, answers everyone waiting for that app.
        await db.AddTodayBonusMinutesAsync("MINECRAFT", 15);
        var answered = await db.GetAppTimeRequestsAsync(null);
        Expect(answered.All(r => r.State == "granted" && r.Minutes == 15 && !r.Told && r.AnsweredUtc != null),
            "Adding 15 minutes answers both requests with 15 minutes.");
        Expect((await db.GetAppTimeRequestsAsync()).Count == 0, "Nothing is left waiting.");

        var toms = (await db.GetAppTimeRequestsAsync(null, tom)).Single();
        Expect(await db.MarkAppTimeRequestToldAsync(toms.Id) && !await db.MarkAppTimeRequestToldAsync(toms.Id), "Tom is told once.");
        Expect(await db.CanAskForAppTimeAsync(tom, "Minecraft"), "After more time was given, Tom can ask again when it runs out.");

        // "Not now": the child is told, and cannot ask about that app again for a while.
        Expect(await db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = tom, Account = "Tom", AppName = "Minecraft" }), "Tom asks again.");
        var again = (await db.GetAppTimeRequestsAsync("waiting", tom)).Single();
        Expect(await db.DeclineAppTimeRequestAsync(again.Id) && !await db.DeclineAppTimeRequestAsync(again.Id), "Not now answers a request once.");
        await db.AddTodayBonusMinutesAsync("Minecraft", 30);
        Expect((await db.GetAppTimeRequestsAsync(null, tom)).Single(r => r.Id == again.Id).State == "declined",
            "A declined request is not turned into a yes later.");
        Expect(!await db.CanAskForAppTimeAsync(tom, "Minecraft") &&
               !await db.AddAppTimeRequestAsync(new AppTimeRequest { UserSid = tom, Account = "Tom", AppName = "Minecraft" }),
            "Right after Not now, Tom cannot ask about the same app again.");
        Expect(await db.CanAskForAppTimeAsync(tom, "Fortnite"), "He can still ask about another app.");

        // The alert's buttons open the Limits page with the request (the link format is checked by the sender).
        Expect(PushSender.PageFor("app_time_request") == "limits", "The alert opens the Limits page.");
        var id = Guid.NewGuid().ToString("N");
        Expect(PushSender.BuildLink("http://pc:5000", $"limits&apptime={id}&grant=15") == $"http://pc:5000/index.html#limits&apptime={id}&grant=15",
            "The Add 15 min link keeps the request and the minutes.");
    }

    public static async Task MoreTimeCanBeAskedForAnAccountLimit()
    {
        const string tom = "S-1-5-21-1-2-3-1001", ann = "S-1-5-21-1-2-3-1002";
        using var db = TempDatabase();
        await db.SaveUserLimitRuleAsync(new AppLimitRule { UserSid = tom, AppName = "Roblox", DailyMaxMinutes = 30, Enabled = true });
        Expect(await AppTimeRequestService.HasLimitAsync(db, "Roblox", tom), "Tom's own Roblox limit can get more time.");
        Expect(!await AppTimeRequestService.HasLimitAsync(db, "Roblox", ann), "Ann has no Roblox limit, so her warning has no button.");
    }

    public static Task ChildMessagesAreTranslated()
    {
        var placeholder = new Regex(@"\{\d+\}");
        foreach (var (key, texts) in ChildText.Table)
        {
            var english = placeholder.Matches(texts["en"]).Select(m => m.Value).OrderBy(v => v).ToList();
            foreach (var language in ChildText.Languages)
            {
                Expect(texts.TryGetValue(language, out var text) && !string.IsNullOrWhiteSpace(text), $"{key} has no {language} text.");
                var found = placeholder.Matches(text!).Select(m => m.Value).OrderBy(v => v).ToList();
                Expect(found.SequenceEqual(english), $"{key} in {language} must fill in the same values as in English.");
                if (language != "en")
                    Expect(text != texts["en"], $"{key} in {language} is still in English.");
            }
        }

        Expect(ChildText.Normalize("es-AR") == "es" && ChildText.Normalize("RU") == "ru" && ChildText.Normalize("pt") == "en" && ChildText.Normalize(null) == "en",
            "Language codes are read leniently and fall back to English.");
        Expect(ChildText.Get("es", ChildText.AppAskButton) == "Pedir más tiempo", "The popup button speaks Spanish.");
        Expect(ChildText.Get("de", ChildText.PcTimeEndsSoon, ChildText.Minutes("de", 5)).Contains("5 Minuten"), "German counts minutes in German.");

        var russian = new Dictionary<long, string> { [1] = "1 минуту", [2] = "2 минуты", [5] = "5 минут", [11] = "11 минут", [12] = "12 минут", [21] = "21 минуту", [22] = "22 минуты", [25] = "25 минут" };
        foreach (var (n, expected) in russian)
            Expect(ChildText.Minutes("ru", n) == expected, $"Russian: {n} must read \"{expected}\", not \"{ChildText.Minutes("ru", n)}\".");
        Expect(ChildText.Minutes("en", 1) == "1 minute" && ChildText.Minutes("es", 10) == "10 minutos", "Minutes agree with their number.");

        Expect(ChildText.Duration("en", 7800) == "2h 10m" && ChildText.Duration("es", 7800) == "2 h 10 min" && ChildText.Duration("ru", 30) == "меньше минуты",
            "Durations are written the way each language writes them.");
        var spanish = TimeLeftReport.Build(7800, 45, false, null, null, Array.Empty<(string, long, long)>(), DateTimeOffset.UtcNow, "es");
        Expect(spanish.Lines.Contains("Tiempo de PC que te queda hoy: 2 h 10 min.") && spanish.Lines.Contains("Hora de dormir en 45 minutos."),
            "The time-left icon speaks the dashboard's language.");
        return Task.CompletedTask;
    }

    public static Task DashboardTextsForRequestsAreTranslated()
    {
        var root = FindRepoRoot();
        var wwwroot = Path.Combine(root, "Web", "wwwroot");
        var sites = File.ReadAllText(Path.Combine(wwwroot, "sites.js"));
        var section = sites[sites.IndexOf("// ---- \"Ask for more time\"", StringComparison.Ordinal)..];
        var index = File.ReadAllText(Path.Combine(wwwroot, "index.html"));
        var pageTexts = new[]
        {
            "A child asked for more time on an app. +15 min and +30 min add bonus time for today; Not now declines.",
            "When an app's daily limit is reached, the warning has a button to ask you for more time. You get an alert and can answer it here or from the alert.",
            "Let the child ask for more time when an app's limit is reached",
        };
        foreach (var text in pageTexts)
            Expect(index.Contains(text, StringComparison.Ordinal), $"index.html no longer shows \"{text}\".");
        // Errors the server may send back to these buttons.
        var errors = new[] { "Bonus time can only be granted to apps with a limit.", "Bonus time requires a valid app name and 1-240 minutes." };
        var needed = Regex.Matches(section, @"\bt\('([^']+)'").Select(m => m.Groups[1].Value)
            .Concat(pageTexts).Concat(errors).Distinct().ToList();
        Expect(needed.Count >= 12, $"Expected the request texts, found only {needed.Count}.");

        foreach (var language in new[] { "es", "de", "fr", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(wwwroot, "i18n", language + ".json")));
            var missing = needed.Where(text => !doc.RootElement.TryGetProperty(text, out var value) || string.IsNullOrWhiteSpace(value.GetString())).ToList();
            Expect(missing.Count == 0, $"{language}.json has no translation for: {string.Join(" | ", missing)}");
            foreach (var text in needed)
            {
                var vars = Regex.Matches(text, @"\{[a-z]+\}").Select(m => m.Value).OrderBy(v => v);
                var translated = doc.RootElement.GetProperty(text).GetString()!;
                Expect(vars.All(translated.Contains), $"{language}.json drops a value from \"{text}\".");
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>The button fits under the text, cannot be pressed from the keyboard, and reports the press.</summary>
    public static Task WarningPopupAskButtonFitsAndAnswers() => RunOnStaThread(() =>
    {
        foreach (var language in ChildText.Languages)
        {
            using var popup = new PopupHost.WarningPopup("Microsoft Flight Simulator 2024 & Extras", 30, "", "",
                "Límite diario alcanzado", "Tiempo permitido hoy: 120 min. Se restablece a las 0:00.",
                "Cerrando {app} en {seconds} segundos...", "{app} se cerró.", "Cerrando...",
                ChildText.Get(language, ChildText.AppAskButton));
            popup.PerformLayout();
            var button = popup.AskButton ?? throw new InvalidOperationException("The popup has no button.");
            var lowestLabel = popup.Controls.OfType<Label>().Max(l => l.Bottom);
            Expect(button.Top >= lowestLabel, $"[{language}] The button covers the text.");
            Expect(button.Bottom <= popup.ClientSize.Height && button.Left >= 0 && button.Right <= popup.ClientSize.Width,
                $"[{language}] The button falls outside the popup.");
            var needed = TextRenderer.MeasureText(button.Text, button.Font);
            Expect(needed.Width <= button.Width && needed.Height <= button.Height, $"[{language}] \"{button.Text}\" does not fit on the button.");
            Expect(!button.CanSelect, $"[{language}] The button must not take the keyboard focus (a key pressed in a game would press it).");
            Expect(!popup.AskedForMoreTime, "Nothing is asked before the button is pressed.");
            // Enter, Space and mnemonics go through PerformClick, which needs a button that can take the focus.
            button.PerformClick();
            Expect(!popup.AskedForMoreTime, $"[{language}] A key must not press the button.");
            // A mouse click raises Click.
            typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(button, new object[] { EventArgs.Empty });
            Expect(popup.AskedForMoreTime, $"[{language}] Clicking the button asks for more time.");
        }

        using var plain = new PopupHost.WarningPopup("Chess", 30, "", "", "Daily limit reached", "Allowed today: 60 min.");
        Expect(plain.AskButton == null, "Without the text from DeviceMon there is no button.");
    });

    private static Task RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return Task.CompletedTask;
    }
}
