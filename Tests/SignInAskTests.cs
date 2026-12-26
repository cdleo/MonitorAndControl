using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using MonitorAndControl.ScreenTime;
using MonitorAndControl.Services;

/// <summary>
/// "Ask for more time" in the box at bedtime or when PC time is used up: the parent gets an alert and answers from
/// the phone while the child's session waits, locked, for up to 5 minutes.
/// </summary>
internal static class SignInAskTests
{
    private const string Sid = "S-1-5-21-1000000000-2000000000-3000000000-1001";
    private const string OtherSid = "S-1-5-21-1000000000-2000000000-3000000000-1002";
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static string TempDirectory() =>
        Path.Combine(Path.GetTempPath(), "MonitorAndControlTests", "ask-" + Guid.NewGuid().ToString("N"));

    /// <summary>The account waits 5 minutes, locked a little after asking and after each sign-in, until an answer.</summary>
    public static Task AskWaitsFiveMinutesLocked()
    {
        Expect(SignInAsks.Wait == TimeSpan.FromMinutes(5), "The child waits 5 minutes for the answer.");
        var asks = new SignInAsks();
        Expect(asks.Find(Sid) == null && asks.AskAgainAt(Sid, Now) == null, "At first nobody waits and anyone may ask.");

        var waiting = asks.Start(Sid, 3, "r1", Now);
        Expect(waiting.Until == Now.AddMinutes(5) && waiting.SessionId == 3 && waiting.RequestId == "r1" && asks.Find(Sid) == waiting,
            "Asking starts a 5-minute wait for that request.");
        Expect(asks.Find(OtherSid) == null, "Another account is not waiting.");

        Expect(!asks.ShouldLock(Sid, atDesktop: true, Now.AddSeconds(14)), "The box can be read for a few seconds after asking.");
        Expect(asks.ShouldLock(Sid, atDesktop: true, Now.AddSeconds(15)), "Then the session is locked.");
        // Locked: the session is not at the screen. Signing in again gives a few seconds again, then a new lock.
        var back = Now.AddMinutes(2);
        Expect(!asks.ShouldLock(Sid, atDesktop: true, back) && !asks.ShouldLock(Sid, atDesktop: true, back.AddSeconds(14)),
            "After signing in again the box can be read for a few seconds.");
        Expect(asks.ShouldLock(Sid, atDesktop: true, back.AddSeconds(15)), "Then the session is locked again.");
        Expect(!asks.ShouldLock(Sid, atDesktop: false, back.AddSeconds(30)) && !asks.ShouldLock(Sid, atDesktop: true, back.AddSeconds(31)),
            "Away from the screen (Windows lock), the count starts over.");
        Expect(!asks.ShouldLock(OtherSid, atDesktop: true, back.AddMinutes(1)), "An account that is not waiting is never locked for it.");

        Expect(asks.Answered(Sid) == waiting && asks.Find(Sid) == null && asks.AskAgainAt(Sid, Now) == null,
            "A yes ends the wait, and the child may ask again later.");
        Expect(!asks.ShouldLock(Sid, atDesktop: true, back.AddMinutes(3)), "After the answer the session is not locked.");

        asks.Start(Sid, 3, "r2", Now);
        Expect(asks.Refused(Sid, Now.AddMinutes(1))?.RequestId == "r2" && asks.Find(Sid) == null, "Not now ends the wait.");
        Expect(asks.AskAgainAt(Sid, Now.AddMinutes(2)) == Now.AddMinutes(31) && asks.AskAgainAt(Sid, Now.AddMinutes(31)) == null,
            "After Not now (or no answer) the child may ask again only 30 minutes later.");
        Expect(asks.Refused(OtherSid, Now) == null && asks.AskAgainAt(OtherSid, Now) == Now.AddMinutes(30),
            "Not now to a request made before the end also holds off asking again.");

        asks.Start(Sid, 4, "r3", Now.AddMinutes(40));
        Expect(asks.Drop(Sid)?.RequestId == "r3" && asks.Find(Sid) == null && asks.AskAgainAt(Sid, Now.AddMinutes(41)) == null,
            "When the account has time again some other way the wait just ends.");
        Expect(asks.All.Count == 0, "Nobody is left waiting.");
        return Task.CompletedTask;
    }

    /// <summary>A request from the box replaces one still open, says until when it can be answered, and why.</summary>
    public static Task WaitingRequestsCarryTheirDeadline()
    {
        var directory = TempDirectory();
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "time-requests.json");
            Expect(TimeRequestStore.Add(Sid, "Leo", Now.AddMinutes(-20), path), "A request from the 5-minute warning.");
            Expect(TimeRequestStore.Add(OtherSid, "Ana", Now.AddMinutes(-10), path), "Another account's request.");
            var older = TimeRequestStore.Pending(Now, path).Single(r => r.UserSid == Sid);

            var request = TimeRequestStore.AddWaiting(Sid, "Leo", Now, Now.AddMinutes(5), bedtime: true, path);
            var pending = TimeRequestStore.Pending(Now, path);
            Expect(pending.Count(r => r.UserSid == Sid) == 1 && pending.Single(r => r.UserSid == Sid).Id == request.Id,
                "The older request is closed: the parent answers the new one.");
            Expect(pending.Any(r => r.UserSid == OtherSid), "Another account's request stays open.");
            var stored = pending.Single(r => r.Id == request.Id);
            Expect(stored.AnswerByUtc == Now.AddMinutes(5) && stored.Bedtime, "The request says until when it can be answered, and why.");

            Expect(TimeRequestStore.FindPending(Sid, request.Id, Now, path)?.Id == request.Id, "The open request is found by its id.");
            Expect(TimeRequestStore.FindPending(Sid, older.Id, Now, path) == null, "A closed one is not.");
            Expect(TimeRequestStore.FindPending(OtherSid, request.Id, Now, path) == null, "Nor for another account.");
            Expect(TimeRequestStore.FindPending(Sid, "", Now, path) == null, "Nor without an id.");
            Expect(TimeRequestStore.Resolve(Sid, path, request.Id) == 1 && TimeRequestStore.FindPending(Sid, request.Id, Now, path) == null,
                "Answering closes it.");

            var machine = "PC-LEO";
            var waitingText = ParentReportService.TimeRequestMessage(stored, machine);
            Expect(waitingText.Contains("Leo") && waitingText.Contains(machine) && waitingText.Contains("bedtime")
                   && waitingText.Contains($"{ParentClock.ToRuleTime(Now.AddMinutes(5)):HH:mm}") && waitingText.Contains("locked"),
                "The alert says it is bedtime, that the PC is locked and until when the parent can answer.");
            stored.Bedtime = false;
            Expect(ParentReportService.TimeRequestMessage(stored, machine).Contains("used up"), "Or that the day's time is used up.");
            var earlier = ParentReportService.TimeRequestMessage(older, machine);
            Expect(earlier.Contains("Leo") && !earlier.Contains("locked"), "A request from the 5-minute warning keeps its own text.");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        return Task.CompletedTask;
    }

    /// <summary>Time given from the phone adds to a pass already running and is not counted as the PIN typed on the PC.</summary>
    public static Task TimeFromThePhoneIsNotThePinAtThePc()
    {
        var directory = TempDirectory();
        try
        {
            var path = Path.Combine(directory, "signin-passes.json");
            var store = new SignInPassStore(path);
            var remote = store.Grant(Sid, "Leo", 30, Now, atThePc: false);
            Expect(remote.UntilUtc == Now.AddMinutes(30) && store.Until(Sid, Now.AddMinutes(29)) == Now.AddMinutes(30),
                "Time given from the phone lets the account stay that long.");
            Expect(store.Status().TotalUnlocks == 0 && store.Status().Last == null,
                "It is not counted as the PIN typed on the PC (the parent gets no 'PIN typed' alert for it).");

            var more = store.Grant(Sid, "Leo", 15, Now.AddMinutes(10), atThePc: false);
            Expect(more.UntilUtc == Now.AddMinutes(45), "More time adds to the time already given.");

            var atPc = store.Grant(Sid, "Leo", 15, Now.AddMinutes(20));
            Expect(atPc.UntilUtc == Now.AddMinutes(60) && store.Status().TotalUnlocks == 1 && store.Status().Last?.Minutes == 15,
                "The PIN typed on the PC is still counted.");
            store.Grant(OtherSid, "Ana", 30, Now.AddMinutes(21), atThePc: false);
            Expect(store.Status().Last?.UserSid == Sid, "The last PIN unlock is kept for the alert.");

            // Bonus minutes typed in the PC Time form at bedtime become time signed in: any number, not only the box's choices.
            var typed = store.Grant(OtherSid, "Ana", 20, Now.AddMinutes(22), atThePc: false);
            Expect(typed.UntilUtc == Now.AddMinutes(71), "20 minutes typed in the form are given as they are.");
            foreach (var minutes in new[] { 0, -5, SignInPassStore.MaxRemoteMinutes + 1 })
            {
                var refused = false;
                try { store.Grant(OtherSid, "Ana", minutes, Now.AddMinutes(23), atThePc: false); } catch (ArgumentOutOfRangeException) { refused = true; }
                Expect(refused, $"{minutes} minutes from the phone is refused.");
            }
            var notAChoice = false;
            try { store.Grant(Sid, "Leo", 20, Now.AddMinutes(24)); } catch (ArgumentOutOfRangeException) { notAChoice = true; }
            Expect(notAChoice, "At the PC only the box's choices are accepted.");
            Expect(new SignInPassStore(path).Until(Sid, Now.AddMinutes(59)) == Now.AddMinutes(60), "It survives a restart.");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

        // The answer from the PC itself (Windows approval) carries the request and the minutes too.
        var approvals = new ScreenTimeApprovals();
        var ticket = approvals.Create("S-1-5-21-9-9-9-500", new ScreenTimeChange(Sid, 180, 0, false, Operation: "grant-request", RequestId: "r1", PassMinutes: 30), Now);
        Expect(approvals.TryClaim(ticket, true, Now, out var change) && change!.RequestId == "r1" && change.PassMinutes == 30 && change.Operation == "grant-request",
            "An approved answer keeps the request and the minutes.");
        return Task.CompletedTask;
    }

    /// <summary>The box offers to ask, in every language, or says when the child may ask again.</summary>
    public static Task AskTextsReachTheBox()
    {
        foreach (var language in ChildText.Languages)
        {
            var texts = PopupHost.Program.ReadSignInPinTexts(SignInPassStore.PromptArguments(language, bedtime: true)[13..], out _);
            Expect(texts.AskText == ChildText.Get(language, ChildText.AskButton) && texts.AskPrompt == ChildText.Get(language, ChildText.AskPrompt)
                   && texts.AskNote == "", $"[{language}] The box offers to ask for more time.");
            Expect(texts.AskCountdownTemplate.Contains("{time}") && texts.AskSendingText == ChildText.Get(language, ChildText.AskSending)
                   && texts.AskFailedText == ChildText.Get(language, ChildText.AskFailed), $"[{language}] The box has the texts for asking.");

            var againAt = Now.AddMinutes(30);
            var later = PopupHost.Program.ReadSignInPinTexts(SignInPassStore.PromptArguments(language, bedtime: false, againAt)[13..], out _);
            Expect(later.AskText == "" && later.AskNote == ChildText.Get(language, ChildText.AskAgainAt, $"{ParentClock.ToRuleTime(againAt):HH:mm}"),
                $"[{language}] After Not now the box says when the child may ask again, without the button.");
            Expect(later.Message == ChildText.Get(language, ChildText.PinPrompt), $"[{language}] The PIN is still offered.");

            foreach (var key in new[] { ChildText.AskWaiting, ChildText.AskCountdown, ChildText.AskAgainAt, ChildText.AskGranted })
                Expect(ChildText.Get(language, key, "21:35").Contains("21:35"), $"[{language}] {key} shows the time.");
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Asking takes a mouse click (keys from a game cannot ask), then the box shows until when the child waits and
    /// keeps the PIN for a parent who is there. Everything fits in every language.
    /// </summary>
    public static Task SignInBoxAsksWithAClick() => RunOnStaThread(() =>
    {
        foreach (var language in ChildText.Languages)
        {
            var texts = PopupHost.Program.ReadSignInPinTexts(SignInPassStore.PromptArguments(language, bedtime: true)[13..], out _);
            var asked = 0;
            var answer = (Ok: false, Message: ChildText.Get(language, ChildText.AskFailed), SecondsLeft: 0);
            var pinAnswer = (Ok: true, Message: ChildText.Get(language, ChildText.PinAllowed, "23:30"));
            using var box = new PopupHost.SignInPinForm(texts,
                (_, _) => Task.FromResult(pinAnswer),
                () => { asked++; return Task.FromResult(answer); });
            box.PerformLayout();
            ExpectFits(box, language, "before asking");
            var ask = box.AskButton!;
            Expect(ask != null && box.AskLine == texts.AskPrompt, $"[{language}] The box offers to ask for more time.");
            Expect(ask!.Top < box.PinBox.Top, $"[{language}] Asking comes before the parent's PIN.");
            var needed = TextRenderer.MeasureText(ask.Text, ask.Font);
            Expect(needed.Width <= ask.Width && needed.Height <= ask.Height, $"[{language}] \"{ask.Text}\" fits on the button.");

            Expect(!ask.CanSelect, $"[{language}] Ask must not take the keyboard focus.");
            ask.PerformClick();
            Expect(asked == 0 && box.LastAsk == null, $"[{language}] A key must not ask.");

            void Click(Button button, Func<Task?> last)
            {
                typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(button, new object[] { EventArgs.Empty });
                last()!.GetAwaiter().GetResult();
            }

            Click(ask, () => box.LastAsk);
            Expect(asked == 1 && !box.Asked && box.StatusText == answer.Message && ask.Enabled && box.Controls.Contains(ask),
                $"[{language}] When the parent cannot be asked, the box says so and the child can try again.");

            var until = $"{ParentClock.ToRuleTime(Now.AddMinutes(5)):HH:mm}";
            answer = (true, ChildText.Get(language, ChildText.AskWaiting, until), 300);
            Click(ask, () => box.LastAsk);
            Expect(asked == 2 && box.Asked && box.AskLine == answer.Message && !box.Controls.Contains(ask),
                $"[{language}] After asking the box says the parent was asked and until when.");
            Expect(box.CountdownText == ChildText.Get(language, ChildText.AskCountdown, "5:00"), $"[{language}] It counts down the 5 minutes: \"{box.CountdownText}\".");
            Expect(box.PinBox.Enabled && box.AllowButton.Enabled && box.StatusText == "", $"[{language}] A parent at the PC can still type the PIN.");
            ExpectFits(box, language, "while waiting");
            Click(ask, () => box.LastAsk);
            Expect(asked == 2, $"[{language}] Asking twice sends nothing more.");

            box.PinBox.Text = "483920";
            Click(box.AllowButton, () => box.LastSubmit);
            Expect(box.Allowed && box.StatusText == pinAnswer.Message && box.AskLine == answer.Message && !box.Controls.OfType<Label>().Any(l => l.Text == answer.Message),
                $"[{language}] The PIN typed while waiting lets the child in, and the waiting text goes away.");
            ExpectFits(box, language, "after the PIN");

            var noteTexts = PopupHost.Program.ReadSignInPinTexts(SignInPassStore.PromptArguments(language, bedtime: false, Now.AddMinutes(30))[13..], out _);
            using var later = new PopupHost.SignInPinForm(noteTexts, (_, _) => Task.FromResult(pinAnswer), () => Task.FromResult(answer));
            later.PerformLayout();
            Expect(later.AskButton == null && later.AskLine == noteTexts.AskNote, $"[{language}] After Not now there is only the note, no button.");
            ExpectFits(later, language, "with the note");
        }
    });

    private static void ExpectFits(Form box, string language, string when)
    {
        var controls = box.Controls.Cast<Control>().OrderBy(c => c.Top).ToList();
        foreach (var control in controls)
            Expect(control.Left >= 0 && control.Top >= 0 && control.Right <= box.ClientSize.Width && control.Bottom <= box.ClientSize.Height,
                $"[{language}] {when}: {control.GetType().Name} \"{control.Text}\" falls outside the box.");
        for (var i = 1; i < controls.Count; i++)
            Expect(controls[i].Top >= controls[i - 1].Bottom, $"[{language}] {when}: \"{controls[i].Text}\" overlaps \"{controls[i - 1].Text}\".");
        foreach (var label in box.Controls.OfType<Label>().Where(l => l.Text.Length > 0))
            Expect(label.GetPreferredSize(new Size(label.Width, 0)).Height <= label.Height, $"[{language}] {when}: \"{label.Text}\" is cut off.");
    }

    /// <summary>What the box sends when asking is what the service reads, and the box reads how long the wait is.</summary>
    public static Task AskMessagesReachTheService()
    {
        var request = JsonSerializer.Deserialize<ScreenTimeRequest>(PopupHost.PinClient.AskRequest(), ScreenTimeProtocol.Json)!;
        Expect(request.Command == "signin-ask" && request.Pin == "" && request.UserSid == "" && request.CallerProcessId == 0,
            "Asking sends only the command: the service knows who is calling from the pipe.");
        byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value, ScreenTimeProtocol.Json);
        var yes = Json(ScreenTimeReply.Success(new { untilUtc = Now.AddMinutes(5), secondsLeft = 297, message = "Ya se les preguntó." }));
        Expect(PopupHost.PinClient.ReadReply(yes, "x") == (true, "Ya se les preguntó.") && PopupHost.PinClient.SecondsLeft(yes) == 297,
            "The box reads the service's yes and how long the wait is.");
        Expect(PopupHost.PinClient.SecondsLeft(Json(ScreenTimeReply.Failure("No."))) == 0
               && PopupHost.PinClient.SecondsLeft(Json(ScreenTimeReply.Success(new { secondsLeft = 99999 }))) == 3600,
            "A refusal has no wait, and an odd one is kept within an hour.");
        return Task.CompletedTask;
    }

    /// <summary>The PC Time page answers a request straight away, says who is waiting, and is translated.</summary>
    public static Task DashboardAnswersTheRequest()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MonitorAndControl.csproj"))) root = Path.GetDirectoryName(root)!;
        var wwwroot = Path.Combine(root, "Web", "wwwroot");
        var script = File.ReadAllText(Path.Combine(wwwroot, "screen-time.js"));
        var start = script.IndexOf("function screenAskGrant", StringComparison.Ordinal);
        var end = script.IndexOf("// \"New programs need my OK\"", StringComparison.Ordinal);
        Expect(start > 0 && end > start, "The PC Time page has its request section.");
        var section = script[start..end];
        Expect(section.Contains("operation: 'grant-request'") && section.Contains("requestId: request.id") && section.Contains("passMinutes: minutes"),
            "Add N min answers that request (the service decides between bonus time and time signed in).");
        Expect(!section.Contains("bonusMinutes: (profile?.bonusMinutes"), "The alert's button no longer rewrites the whole rule.");

        var index = File.ReadAllText(Path.Combine(wwwroot, "index.html"));
        var tooltip = "The child asked for more PC time. Add minutes to approve it, or choose Not now.";
        Expect(index.Contains(tooltip), "The requests box explains the buttons.");
        var needed = Regex.Matches(section, @"\bt\('([^']+)'").Select(m => m.Groups[1].Value).Append(tooltip).Distinct().ToList();
        Expect(needed.Contains("{name} asked for more PC time and is waiting until {time}.") && needed.Count >= 6, "The request texts are found.");
        foreach (var language in new[] { "es", "de", "fr", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(wwwroot, "i18n", language + ".json")));
            foreach (var text in needed)
            {
                Expect(doc.RootElement.TryGetProperty(text, out var value) && !string.IsNullOrWhiteSpace(value.GetString()),
                    $"{language}.json has no translation for \"{text}\".");
                var vars = Regex.Matches(text, @"\{[a-z]+\}").Select(m => m.Value);
                Expect(vars.All(value.GetString()!.Contains), $"{language}.json drops a value from \"{text}\".");
            }
        }
        return Task.CompletedTask;
    }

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
