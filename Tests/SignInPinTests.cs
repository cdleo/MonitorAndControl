using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Forms;
using MonitorAndControl.Data;
using MonitorAndControl.Models;
using MonitorAndControl.ScreenTime;
using MonitorAndControl.Services;

/// <summary>
/// "Let them in with the PIN" (at bedtime or with no PC time left, a box on the child's desktop for a minute), and
/// the longer warning before an app is closed.
/// </summary>
internal static class SignInPinTests
{
    private const string Sid = "S-1-5-21-1000000000-2000000000-3000000000-1001";
    private const string OtherSid = "S-1-5-21-1000000000-2000000000-3000000000-1002";

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static string TempDirectory() =>
        Path.Combine(Path.GetTempPath(), "MonitorAndControlTests", "signin-" + Guid.NewGuid().ToString("N"));

    /// <summary>A pass lasts as long as the parent chose, survives a restart of the service, and every unlock is counted.</summary>
    public static Task PassesLastTheirTimeAndAreCounted()
    {
        var directory = TempDirectory();
        try
        {
            var path = Path.Combine(directory, "signin-passes.json");
            var now = new DateTimeOffset(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);
            var store = new SignInPassStore(path);
            Expect(store.Until(Sid, now) == null && store.Status().TotalUnlocks == 0, "Nobody has a pass at first.");

            var unlock = store.Grant(Sid, "Leo", 30, now);
            Expect(unlock.UntilUtc == now.AddMinutes(30) && unlock.Minutes == 30 && unlock.Name == "Leo", "The pass ends after the minutes chosen.");
            Expect(store.Until(Sid, now.AddMinutes(29)) == now.AddMinutes(30), "The account may stay signed in until then.");
            Expect(store.Until(Sid, now.AddMinutes(30)) == null, "At the end of the pass it is over.");
            Expect(store.Until(OtherSid, now.AddMinutes(1)) == null, "A pass is only for the account it was given to.");

            var reloaded = new SignInPassStore(path);
            Expect(reloaded.Until(Sid, now.AddMinutes(10)) == now.AddMinutes(30), "A pass survives a restart of the service.");
            Expect(reloaded.Status().TotalUnlocks == 1 && reloaded.Status().Last?.UserSid == Sid, "The unlock is counted, for the parent's alert.");

            reloaded.Grant(OtherSid, "Ana", 15, now.AddMinutes(40));
            var later = reloaded.Grant(Sid, "Leo", 120, now.AddMinutes(50));
            Expect(later.UntilUtc == now.AddMinutes(170) && reloaded.Status().TotalUnlocks == 3, "Each unlock is counted.");
            Expect(reloaded.Until(OtherSid, now.AddMinutes(50)) == now.AddMinutes(55), "Another account's pass is kept.");

            foreach (var minutes in new[] { 0, 10, 45, 121, 240, -15 })
            {
                var refused = false;
                try { reloaded.Grant(Sid, "Leo", minutes, now); } catch (ArgumentOutOfRangeException) { refused = true; }
                Expect(refused, $"{minutes} minutes is not one of the choices.");
            }
            var notLocal = false;
            try { reloaded.Grant("S-1-5-18", "SYSTEM", 30, now); } catch (ArgumentException) { notLocal = true; }
            Expect(notLocal, "Only a local account can be given a pass.");

            File.WriteAllText(path, "{ broken");
            File.Delete(path + ".bak");
            Expect(new SignInPassStore(path).Until(Sid, now.AddMinutes(60)) == null, "A damaged file lets nobody in.");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        return Task.CompletedTask;
    }

    /// <summary>What the service puts on the box's command line is what the box shows, in every language.</summary>
    public static Task PromptArgumentsReachTheBox()
    {
        foreach (var language in ChildText.Languages)
            foreach (var bedtime in new[] { true, false })
            {
                var arguments = SignInPassStore.PromptArguments(language, bedtime);
                Expect(arguments.StartsWith("--signin-pin ", StringComparison.Ordinal) && !arguments[13..].Contains(' '),
                    "The box gets one argument after --signin-pin.");
                var texts = PopupHost.Program.ReadSignInPinTexts(arguments[13..], out var unavailable);
                Expect(texts.Heading == ChildText.Get(language, bedtime ? ChildText.ItIsBedtime : ChildText.PcTimeUsedUp), $"[{language}] The heading says why.");
                Expect(texts.Message == ChildText.Get(language, ChildText.PinPrompt) && texts.AllowText == ChildText.Get(language, ChildText.PinAllowButton),
                    $"[{language}] The box speaks the dashboard's language.");
                Expect(texts.CountdownTemplate.Contains("{seconds}") && texts.Seconds == SignInPassStore.PromptSeconds && texts.Seconds == 60,
                    $"[{language}] The box counts down the minute it waits.");
                Expect(texts.MinLength == RemotePinStore.MinLength && texts.TooShortText.Contains(RemotePinStore.MinLength.ToString()),
                    $"[{language}] The box knows how long the PIN is at least.");
                Expect(texts.Choices.Select(c => c.Minutes).SequenceEqual(SignInPassStore.MinuteChoices) && texts.DefaultMinutes == 30
                       && texts.Choices.All(c => c.Text == ChildText.Minutes(language, c.Minutes)),
                    $"[{language}] The box offers the service's choices.");
                Expect(unavailable == ChildText.Get(language, ChildText.PinUnavailable), $"[{language}] The box can say when the PIN cannot be checked.");
            }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The box fits in every language, never takes keys as a press of Allow, does not send a PIN that is too short
    /// (it would only use up attempts), and shows what the service answered.
    /// </summary>
    public static Task SignInPinBoxOnlyAMouseClickSends() => RunOnStaThread(() =>
    {
        foreach (var language in ChildText.Languages)
        {
            var arguments = SignInPassStore.PromptArguments(language, bedtime: false);
            var texts = PopupHost.Program.ReadSignInPinTexts(arguments[13..], out _);
            var sent = new List<(string Pin, int Minutes)>();
            var answer = (Ok: false, Message: ChildText.Get(language, ChildText.PinWrong, 4));
            using var box = new PopupHost.SignInPinForm(texts, (pin, minutes) =>
            {
                sent.Add((pin, minutes));
                return Task.FromResult(answer);
            });
            box.PerformLayout();

            var controls = box.Controls.Cast<Control>().OrderBy(c => c.Top).ToList();
            foreach (var control in controls)
                Expect(control.Left >= 0 && control.Top >= 0 && control.Right <= box.ClientSize.Width && control.Bottom <= box.ClientSize.Height,
                    $"[{language}] {control.GetType().Name} \"{control.Text}\" falls outside the box.");
            for (var i = 1; i < controls.Count; i++)
                Expect(controls[i].Top >= controls[i - 1].Bottom, $"[{language}] \"{controls[i].Text}\" overlaps \"{controls[i - 1].Text}\".");
            foreach (var label in box.Controls.OfType<Label>().Where(l => l.Text.Length > 0))
                Expect(label.GetPreferredSize(new Size(label.Width, 0)).Height <= label.Height, $"[{language}] \"{label.Text}\" is cut off.");
            var button = box.AllowButton;
            var needed = TextRenderer.MeasureText(button.Text, button.Font);
            Expect(needed.Width <= button.Width && needed.Height <= button.Height, $"[{language}] \"{button.Text}\" does not fit on the button.");
            Expect(box.MinutesBox.SelectedItem as string == ChildText.Minutes(language, 30), $"[{language}] 30 minutes is chosen at first.");

            Expect(!button.CanSelect, $"[{language}] Allow must not take the keyboard focus.");
            box.PinBox.Text = "483920";
            button.PerformClick(); // Enter, Space and mnemonics end up here
            Expect(sent.Count == 0 && box.LastSubmit == null, $"[{language}] A key must not send the PIN.");

            void Click()
            {
                typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(button, new object[] { EventArgs.Empty });
                box.LastSubmit!.GetAwaiter().GetResult();
            }

            box.PinBox.Text = "48392";
            Click();
            Expect(sent.Count == 0 && box.StatusText == texts.TooShortText, $"[{language}] A PIN that is too short is not sent (it would count as a wrong attempt).");

            box.PinBox.Text = "483920";
            box.MinutesBox.SelectedIndex = 2;
            Click();
            Expect(sent.Count == 1 && sent[0] == ("483920", 60), $"[{language}] A click sends the PIN and the time chosen.");
            Expect(box.StatusText == answer.Message && box.PinBox.Text == "" && box.PinBox.Enabled && button.Enabled && !box.Allowed,
                $"[{language}] A wrong PIN is said, the field is cleared and the parent can try again.");
            var statusLabel = box.Controls.OfType<Label>().First(l => l.Text == answer.Message);
            Expect(statusLabel.GetPreferredSize(new Size(statusLabel.Width, 0)).Height <= statusLabel.Height
                   && statusLabel.Bottom <= box.ClientSize.Height, $"[{language}] The answer is shown in full.");

            answer = (true, ChildText.Get(language, ChildText.PinAllowed, "23:30"));
            box.PinBox.Text = "483920";
            Click();
            Expect(sent.Count == 2 && box.Allowed && box.StatusText == answer.Message, $"[{language}] The right PIN lets the account stay and says until when.");
            box.PinBox.Text = "483920";
            Click();
            Expect(sent.Count == 2, $"[{language}] Once allowed, nothing more is sent.");
        }
    });

    /// <summary>The box reads the service's answer (and does not trust an empty one).</summary>
    public static Task PinBoxReadsTheServiceAnswer()
    {
        byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var ok = PopupHost.PinClient.ReadReply(Json(new { ok = true, error = (string?)null, data = new { untilUtc = DateTimeOffset.UtcNow, message = "Listo." } }), "x");
        Expect(ok == (true, "Listo."), "A yes from the service is read with its message.");
        var wrong = PopupHost.PinClient.ReadReply(Json(new { ok = false, error = "PIN incorrecto. Intentos restantes: 4.", data = (object?)null }), "x");
        Expect(wrong == (false, "PIN incorrecto. Intentos restantes: 4."), "A refusal is read with its reason.");
        var odd = PopupHost.PinClient.ReadReply(Json(new { ok = "true", error = 3 }), "No disponible");
        Expect(odd == (false, "No disponible"), "Anything else is a refusal.");

        // What the box sends is what the service reads; the calling process can only come from the pipe.
        var request = JsonSerializer.Deserialize<ScreenTimeRequest>(PopupHost.PinClient.Request("483920", 60), ScreenTimeProtocol.Json)!;
        Expect(request.Command == "signin-pin" && request.Pin == "483920" && request.PassMinutes == 60, "The service reads the box's message.");
        var forged = JsonSerializer.Deserialize<ScreenTimeRequest>("{\"command\":\"signin-pin\",\"callerProcessId\":4242,\"CallerProcessId\":4242}", ScreenTimeProtocol.Json)!;
        Expect(forged.CallerProcessId == 0, "A message cannot say which process it comes from.");

        // The service tells the box how many attempts are left before a lockout.
        var directory = TempDirectory();
        try
        {
            var store = new RemotePinStore(Path.Combine(directory, "remote-pin.json"));
            store.Set("correct horse 42");
            var now = new DateTimeOffset(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);
            var left = Enumerable.Range(0, 5).Select(i => store.Verify("guess" + i, now)).ToList();
            Expect(left.Take(4).Select(r => r.AttemptsLeft).SequenceEqual(new[] { 4, 3, 2, 1 }) && left[4].Status == RemotePinStatus.Locked,
                "Each wrong PIN says how many attempts are left; the fifth locks.");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        return Task.CompletedTask;
    }

    /// <summary>The time-left icon says until when a parent let the child stay.</summary>
    public static Task TimeLeftShowsThePass()
    {
        var now = new DateTimeOffset(2026, 12, 26, 22, 0, 0, TimeSpan.Zero);
        var until = now.AddMinutes(30);
        var view = TimeLeftReport.Build(0, null, true, null, null, Array.Empty<(string, long, long)>(), now, "es", until);
        var line = ChildText.Get("es", ChildText.PinPassUntilLine, $"{ParentClock.ToRuleTime(until):HH:mm}");
        Expect(view.Lines.Contains(line) && view.Tooltip.Contains(line.TrimEnd('.')), "The icon shows the extra time from the parent.");
        var over = TimeLeftReport.Build(0, null, true, null, null, Array.Empty<(string, long, long)>(), until.AddMinutes(1), "es", until);
        Expect(!over.Lines.Contains(line), "An ended pass is not shown.");
        return Task.CompletedTask;
    }

    /// <summary>60 seconds between the warning and the app closing, also on a PC that still has the old 30.</summary>
    public static async Task KillDelayDefaultIsSixtySeconds()
    {
        Expect(new AppConfig().KillDelaySeconds == 60, "A new configuration waits 60 seconds.");
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MonitorAndControl.csproj"))) root = Path.GetDirectoryName(root)!;
        using (var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json"))))
            Expect(settings.RootElement.GetProperty("KillDelaySeconds").GetInt32() == 60, "The shipped appsettings.json waits 60 seconds.");

        string NewPath() => Path.Combine(Path.GetTempPath(), "MonitorAndControlTests", $"{Guid.NewGuid():N}.db");
        using (var fresh = new UsageDatabase(NewPath()))
            Expect(await fresh.GetKillDelayAsync() == 60, "Without a setting the delay is 60 seconds.");

        using (var old = new UsageDatabase(NewPath()))
        {
            await old.SetKillDelayAsync(30);
            await old.MoveToNewKillDelayDefaultAsync();
            Expect(await old.GetKillDelayAsync() == 60, "A PC on the old default of 30 seconds moves to 60.");
            await old.SetKillDelayAsync(30);
            await old.MoveToNewKillDelayDefaultAsync();
            Expect(await old.GetKillDelayAsync() == 30, "Only once: a parent who chooses 30 afterwards keeps it.");
        }

        using (var chosen = new UsageDatabase(NewPath()))
        {
            await chosen.SetKillDelayAsync(45);
            await chosen.MoveToNewKillDelayDefaultAsync();
            Expect(await chosen.GetKillDelayAsync() == 45, "A delay the parent chose is kept.");
        }
    }

    /// <summary>Phone alerts link to the PC's address on the home network, not to a Windows name the phone cannot resolve.</summary>
    public static Task AlertLinksUseTheHomeNetworkAddress()
    {
        LanAddress.Candidate Nic(string ip, System.Net.NetworkInformation.NetworkInterfaceType type, string name, bool gateway) =>
            new(System.Net.IPAddress.Parse(ip), type, name, gateway);
        var ethernet = System.Net.NetworkInformation.NetworkInterfaceType.Ethernet;
        var wifi = System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211;

        var typical = new[]
        {
            Nic("172.27.48.1", ethernet, "vEthernet (Default Switch) Hyper-V Virtual Ethernet Adapter", false),
            Nic("169.254.10.20", ethernet, "Ethernet 2 Realtek PCIe GbE", false),
            Nic("100.101.102.103", ethernet, "Tailscale Tailscale Tunnel", false),
            Nic("192.168.1.20", wifi, "Wi-Fi Intel(R) Wi-Fi 6 AX201", true),
            Nic("172.20.160.1", ethernet, "vEthernet (WSL) Hyper-V Virtual Ethernet Adapter", false),
        };
        Expect(LanAddress.Choose(typical)?.ToString() == "192.168.1.20", "The Wi-Fi card that leads to the router wins over virtual adapters and VPNs.");

        var wiredAndVirtualGateway = new[]
        {
            Nic("192.168.56.1", ethernet, "Ethernet 3 VirtualBox Host-Only Ethernet Adapter", true),
            Nic("10.0.0.15", ethernet, "Ethernet Intel(R) Ethernet Connection", true),
        };
        Expect(LanAddress.Choose(wiredAndVirtualGateway)?.ToString() == "10.0.0.15", "A real network card wins over a virtual one.");

        Expect(LanAddress.Choose(new[] { Nic("169.254.3.4", ethernet, "Ethernet", false), Nic("127.0.0.1", ethernet, "Loopback", false) }) == null,
            "Without a usable address the PC's name is used instead.");
        Expect(LanAddress.Find("192.168.1.77") == "192.168.1.77", "When the dashboard listens on one address only, links use it.");
        var found = LanAddress.Find("0.0.0.0");
        Expect(found == null || System.Net.IPAddress.TryParse(found, out _), "On this PC an address is found, or none.");

        var config = new AppConfig { EnableRemoteDashboard = true, DashboardBindAddress = "192.168.1.77", DashboardPort = 5000 };
        Expect(PushSender.AutomaticBase(config) == "http://192.168.1.77:5000", "The alert link is built from that address.");
        Expect(PushSender.BuildLink(PushSender.AutomaticBase(config)!, "screen-time") == "http://192.168.1.77:5000/index.html#screen-time", "It opens the right page.");
        Expect(PushSender.AutomaticBase(new AppConfig { EnableRemoteDashboard = false }) == null, "A dashboard only reachable on the PC gets no link.");

        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MonitorAndControl.csproj"))) root = Path.GetDirectoryName(root)!;
        var help = "The address your phone uses to reach this dashboard, for example http://192.168.1.20:5000. Alerts link to it. Leave empty to use this PC's address on the home network (shown in grey).";
        Expect(File.ReadAllText(Path.Combine(root, "Web", "wwwroot", "index.html")).Contains(help), "The settings page explains the empty field.");
        foreach (var language in new[] { "es", "de", "fr", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Web", "wwwroot", "i18n", language + ".json")));
            Expect(doc.RootElement.TryGetProperty(help, out var text) && text.GetString()!.Contains("192.168.1.20"), $"{language}.json translates the explanation.");
        }
        return Task.CompletedTask;
    }

    /// The dashboard address for links sat below "Save phone notifications", and "Save Settings" (which says it saves
    /// everything on the page) left it out: a parent who typed a Tailscale address and pressed Save Settings lost it.
    public static Task BothSaveButtonsKeepTheLinkAddress()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MonitorAndControl.csproj"))) root = Path.GetDirectoryName(root)!;
        var wwwroot = Path.Combine(root, "Web", "wwwroot");
        var index = File.ReadAllText(Path.Combine(wwwroot, "index.html"));
        var saveButton = index.IndexOf("id=\"push-save\"", StringComparison.Ordinal);
        foreach (var field in new[] { "push-provider", "push-dashboard-url", "push-new-apps", "push-heartbeat-url" })
        {
            var at = index.IndexOf($"id=\"{field}\"", StringComparison.Ordinal);
            Expect(at > 0 && at < saveButton, $"The {field} field comes before its save button.");
        }

        var extras = File.ReadAllText(Path.Combine(wwwroot, "extras.js"));
        var saver = extras.IndexOf("async function savePushSettings()", StringComparison.Ordinal);
        Expect(saver >= 0 && extras.IndexOf("dashboardUrl: pushEl('dashboard-url').value", saver, StringComparison.Ordinal) > saver,
            "One function saves the phone notification fields, the link address among them.");

        var dashboard = File.ReadAllText(Path.Combine(wwwroot, "dashboard.js"));
        var handler = dashboard.IndexOf("getElementById('settings-save').addEventListener", StringComparison.Ordinal);
        var handlerEnd = dashboard.IndexOf("\n});", handler, StringComparison.Ordinal);
        Expect(handler >= 0 && handlerEnd > handler && dashboard[handler..handlerEnd].Contains("await savePushSettings()"),
            "Save Settings saves the phone notification fields too.");

        const string failed = "Settings saved, but not the phone notifications: {error}";
        Expect(dashboard.Contains(failed), "Save Settings says when the phone notifications were not saved.");
        foreach (var language in new[] { "es", "de", "fr", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(wwwroot, "i18n", language + ".json")));
            Expect(doc.RootElement.TryGetProperty(failed, out var text) && text.GetString()!.Contains("{error}"), $"{language}.json translates that message.");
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
