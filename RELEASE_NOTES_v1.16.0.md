# Monitor & Control v1.16.0

## Highlights

- **The child asks for more PC time, and you answer from your phone.** At bedtime, or when the
  day's PC time is used up, the box from 1.15.0 now also has an **Ask for more time** button for
  the child. It reacts only to a mouse click.
  - Pressing it sends you an alert within about 10 seconds. The alert says whether it is bedtime
    or the day's time is used up, and until when you can answer.
  - Instead of being signed out, the account waits **5 minutes** for your answer. Meanwhile the PC
    is locked: back to the sign-in screen, with the child's programs still open. Because the
    account stays signed in, the dashboard keeps answering your phone.
  - Tap **Add 15 min** or **Add 30 min** in the alert and enter the remote PIN. The child signs in
    again, carries on, and is told until when.
  - **Not now**, or no answer within 5 minutes, signs the account out as before. After that the
    box offers to ask again only 30 minutes later.
  - The box stays open during the wait, counting down, so a parent at the PC can still type the
    PIN. The PC locks again a few seconds after each sign-in until you answer.
- **Add 15 / 30 / 60 min answers a PC time request straight away.** In **PC Time** and in the
  alert, adding time for a request now only asks for your approval. Before, it filled in the form
  and you had to save it. While the child still has time today it is bonus time. At bedtime, or
  with the day's time used up (where bonus time did nothing), it lets the account stay signed in
  that long, as the PIN at the PC does. A request that is waiting shows until when.
- **Time from your phone is not reported as the PIN typed on the PC.** You still get an alert for
  every time the PIN is typed on the PC, and the usual alert for a remote change when you add time
  from the phone.

## Upgrade notes

- Run `MonitorAndControlSetup.exe` as administrator over the existing install. Your settings,
  limits and `appsettings.json` are kept.
- **Asking needs the remote PIN.** Without it there is no box, and the account is signed out at
  once, as before. To set one, open an Administrator prompt on the child PC and run
  `GameHost.exe --set-remote-pin` in the install folder.
- **Answering from your phone needs the remote dashboard** (`EnableRemoteDashboard` in
  `appsettings.json`, as for the links in alerts) and a phone that reaches it: at home on the
  Wi-Fi, or through a VPN.
- PC time request alerts follow the same switch as before (`TimeRequestAlertsEnabled`).
- The programs and the installer are not code-signed, so Windows may show "Windows protected
  your PC" when Setup is run. Choose **More info > Run anyway**.
- Not yet verified on a real install: the locked wait after asking, the answer from a phone, and
  the sign-out after Not now or no answer. The automated tests cover:
  - the wait and when it locks;
  - the request and its alert;
  - time from the phone and how it adds up;
  - the box in five languages (asking only on a click, then the wait);
  - the message to the service;
  - the PC Time page and its translations.
