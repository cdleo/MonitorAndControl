# Monitor & Control v1.14.0

## Highlights

- **Ask for more time on an app.** When an app reaches its daily limit, the warning has an
  **Ask for more time** button. You get an alert with **Add 15 min**, **Add 30 min** and
  **Not now**, and the request appears at the top of the **Limits** page. The child is told your
  answer, and the app opens again at once when you add time. The button reacts to the mouse only
  (a key pressed in a game cannot press it), stays up for 20 seconds after the app is closed, and
  comes back when the child opens the app again (at most every 2 minutes). After **Not now** the
  child cannot ask about that app again for 30 minutes. Turn it off on the Limits page.
- **Messages to the child in your language.** Everything the child sees now uses the language
  chosen in **Settings**: PC time warnings, breaks, bedtime, asking for more PC time and the
  answers, new programs, blocked websites, homework mode and the time-left icon. Before, only the
  limit warning was translated. The child is now also told when you add PC time (the message
  "You will be told if they add time" promised it).
- **The dashboard keeps your language.** The login page and every browser start in the saved
  language. Before, the dashboard often fell back to English and remembered it.
- **You stay signed in.** The dashboard sign-in now lasts 30 days, across DeviceMon restarts and
  Windows accounts. Before, you had to sign in again every time someone signed in to Windows.
  **Logout** ends it everywhere.

## Fixes

- **"Failed to fetch" after a child's session ended.** Every signed-in Windows account runs its
  own DeviceMon, but only one can serve the dashboard. When that account was signed out (for
  example when its PC time ran out), the others never took over. They now try again every
  10 seconds. With nobody signed in to Windows there is still no dashboard.
- **Limit warning cut off.** The window had a fixed size: a long app name or a translated text cut
  the countdown, and the line with the allowance and reset time was never visible. The window now
  fits its text at any display scaling.
- **Uninstalling leaves the browsers unrestricted.** `GameHost.exe --uninstall` and
  `uninstall-watchdog.ps1` now remove the website blocks, the allow-list and the forced
  SafeSearch / YouTube Restricted Mode that DeviceMon put in Chrome, Edge, Brave and Firefox.
  Policies that were there before stay.

## Security

- **New installs keep the dashboard on this PC only.** The default `appsettings.json` turned the
  remote dashboard on for the whole network before a password was set. It now listens on
  `127.0.0.1`; turn remote access on after setting the password. Setup keeps your existing
  `appsettings.json`, so an installed PC keeps its current setting.
- **App and process names are escaped correctly in the dashboard.** A program with a crafted
  name could run script in the parent's dashboard when a button next to it was clicked.

## Runtime: .NET 10

- .NET 8 stopped getting security fixes on 10 November 2026. All programs now run on .NET 10
  (LTS). Setup installs the .NET 10 Desktop Runtime and ASP.NET Core 10 Runtime when missing.
- **Upgrade a PC on 1.13.1 or older once with `MonitorAndControlSetup.exe`.** The quiet updater
  and `install.ps1` do not install runtimes, and without them DeviceMon and GameHost do not start.

## Upgrade notes

- Run `MonitorAndControlSetup.exe` as administrator over the existing install; your settings and
  `appsettings.json` are kept.
- **Email and Telegram alerts from another Windows account:** the email password and the Telegram
  token are encrypted for the Windows account that saved them, so a DeviceMon in another account
  cannot send through them. ntfy alerts work from every account.
- The programs and the installer are not code-signed, so Windows may show "Windows protected
  your PC" when Setup is run. Choose **More info > Run anyway**.
- Not yet verified on a real install: switching between Windows accounts, the "Ask for more time"
  button and its alerts on a phone. The automated tests cover the request, the sign-in, the port
  takeover, the translations and the warning's layout.
