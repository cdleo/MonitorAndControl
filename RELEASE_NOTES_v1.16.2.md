# Monitor & Control v1.16.2

## Fixes

- **The dashboard address for alert links was not saved by Save Settings.** In **Settings**, the
  **Dashboard address for links** field sat below the **Save phone notifications** button, and the
  **Save Settings** button at the bottom of the page left it out while still saying
  "Settings saved." A parent who typed an address there, for example a Tailscale address to answer
  alerts away from home, lost it, and alerts kept linking to the PC's address on the home network.
  - The phone notification buttons now sit below all of that section's fields: the dashboard
    address for links, new program alerts and the "PC went quiet" check-in address.
  - **Save Settings** now saves the phone notification settings too. If they cannot be saved, for
    example because the ntfy topic is missing, it says so and shows the reason next to the
    **Save phone notifications** button, instead of "Settings saved."

## Upgrade notes

- Run `MonitorAndControlSetup.exe` as administrator over the existing install. Your settings,
  limits and `appsettings.json` are kept.
- An address typed in that field with 1.16.1 and saved only with **Save Settings** was not kept:
  type it again after upgrading and save.
- The programs and the installer are not code-signed, so Windows may show "Windows protected
  your PC" when Setup is run. Choose **More info > Run anyway**.
- Not yet verified in a browser: the new button order and **Save Settings** saving the phone
  notification settings. The automated tests check the page, the scripts and the translations.
