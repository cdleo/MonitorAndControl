using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Windows.Forms;
using MonitorAndControl.Web;

internal static class LanguageAndPopupTests
{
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

    private static readonly string WwwRoot = Path.Combine(FindRepoRoot(), "Web", "wwwroot");

    public static Task PublicAssetsAreTheLoginPagesAndTranslations()
    {
        foreach (var path in new[] { "/login.html", "/quick.html", "/favicon.ico", "/i18n/es.json", "/I18N/ES.JSON", "/i18n/ru.json" })
        {
            if (!DashboardServer.IsPublicAsset(path))
                throw new InvalidOperationException($"{path} must be served without signing in.");
        }

        foreach (var path in new[] { "/index.html", "/dashboard.js", "/", "/i18n/", "/i18n/.json", "/i18n/xx.json",
                     "/i18n/es.json.bak", "/i18n/es.html", "/i18n//es.json", "/i18n/es/../../index.json", "/i18n.json" })
        {
            if (DashboardServer.IsPublicAsset(path))
                throw new InvalidOperationException($"{path} must need a signed-in session.");
        }

        return Task.CompletedTask;
    }

    public static Task LoginPageAndLanguageErrorsAreTranslated()
    {
        var login = File.ReadAllText(Path.Combine(WwwRoot, "login.html"));
        var markup = login[..login.IndexOf("<script>", StringComparison.Ordinal)];
        var needed = Regex.Matches(markup, @"\sdata-i18n[^>]*>([^<]+)<").Select(m => m.Groups[1].Value.Trim())
            .Concat(Regex.Matches(login, @"tr\('([^']+)'").Select(m => m.Groups[1].Value))
            // Errors the server sends to the login page in English.
            .Concat(new[] { "Login failed.", "Invalid admin password.", "Admin password is too long.", "Admin password has not been set locally yet." })
            .Append("Could not save the language. Try again.")
            .Distinct()
            .ToList();
        if (needed.Count < 12)
            throw new InvalidOperationException($"Expected the login page's texts, found only {needed.Count}.");

        foreach (var language in new[] { "es", "de", "fr", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(WwwRoot, "i18n", language + ".json")));
            var missing = needed.Where(text => !doc.RootElement.TryGetProperty(text, out var value) || string.IsNullOrWhiteSpace(value.GetString())).ToList();
            if (missing.Count > 0)
                throw new InvalidOperationException($"{language}.json has no translation for: {string.Join(" | ", missing)}");
        }

        return Task.CompletedTask;
    }

    public static Task WarningPopupShowsEveryLineInFull() => RunOnStaThread(() =>
    {
        foreach (var (seconds, reason, detail) in new[]
        {
            (30, "Límite diario alcanzado", "Tiempo permitido hoy: 120 min. Se restablece a las 0:00."),
            (0, "Fuera del horario permitido", "Revisa el horario del panel para la próxima hora permitida."),
            (120, "Límite diario alcanzado para todos los juegos de simulación",
                "Tiempo permitido hoy: 120 min. Se restablece a las 0:00. Si necesitas más tiempo, pídeselo a tu padre o a tu madre."),
        })
        {
            using var popup = new PopupHost.WarningPopup("Microsoft Flight Simulator 2024 & Extras", seconds, "", "", reason, detail,
                "Cerrando {app} en {seconds} segundos...", "{app} se cerró.", "Cerrando...");
            popup.PerformLayout();
            var labels = LabelsIn(popup).OrderBy(l => BoundsIn(popup, l).Top).ToList();
            if (labels.Count != 3)
                throw new InvalidOperationException($"Expected 3 lines in the popup, found {labels.Count}.");

            int previousBottom = 0;
            foreach (var label in labels)
            {
                var bounds = BoundsIn(popup, label);
                int needs = label.GetPreferredSize(new Size(label.Width, 0)).Height;
                if (needs > label.Height)
                    throw new InvalidOperationException($"\"{label.Text}\" needs {needs} px but has {label.Height} px: it would be cut off.");
                if (bounds.Top < previousBottom || bounds.Bottom > popup.ClientSize.Height || bounds.Right > popup.ClientSize.Width)
                    throw new InvalidOperationException($"\"{label.Text}\" overlaps another line or falls outside the popup.");
                previousBottom = bounds.Bottom;
            }

            // The countdown line must also hold the text it switches to at the end.
            var countdown = labels[1];
            string original = countdown.Text;
            countdown.Text = "Cerrando...";
            if (countdown.GetPreferredSize(new Size(countdown.Width, 0)).Height > countdown.Height)
                throw new InvalidOperationException("The closing text would be cut off.");
            countdown.Text = original;
        }
    });

    private static IEnumerable<Label> LabelsIn(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => child is Label label ? new[] { label } : LabelsIn(child));

    private static Rectangle BoundsIn(Control root, Control control)
    {
        var bounds = control.Bounds;
        for (var parent = control.Parent; parent != null && parent != root; parent = parent.Parent)
            bounds.Offset(parent.Location);
        return bounds;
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
