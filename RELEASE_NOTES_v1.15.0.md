# Monitor & Control v1.15.0

## Highlights

- **Let them in with the PIN, at the PC.** At bedtime, or when the day's PC time is used up, the
  child's account is no longer signed out at once. If the remote PIN is set, a box appears on the
  child's desktop for 60 seconds with a PIN field and a choice of **15, 30, 60 or 120 minutes**.
  If you are there, type the PIN, pick the time and click **Allow**: the account stays signed in
  that long, with warnings 5 minutes and 1 minute before it ends. Otherwise it is signed out when
  the minute is up, as before. Until now, with nobody signed in to Windows there was no dashboard,
  so you had to sign in to your own account first to change the rule.
  - Same PIN and lockout as remote changes. **Allow** reacts only to a mouse click, so keys the
    child is pressing cannot send a guess, and a PIN that is too short is not counted.
  - Closing the box signs the account out at once. After a box ends without the PIN, signing in
    again within 3 minutes signs out at once.
  - **You get an alert every time the PIN lets an account in**, also with tamper alerts off.
    **PC Time** shows "Allowed with the PIN on the PC until ...", and so does the child's
    time-left icon.
  - The extra time is for bedtime and the daily PC time. App limits, the app schedule and
    homework mode still apply, and **Lock now** and breaks still lock the account.
- **Or the child asks, and you answer from your phone.** The same box has an **Ask for more
  time** button (mouse click only). You get an alert within about 10 seconds, and instead of being
  signed out the account waits **5 minutes** for your answer, with the PC locked (back to the
  sign-in screen, programs still open). Because the account stays signed in, the dashboard keeps
  answering your phone: tap **Add 15 min** or **Add 30 min** and enter the remote PIN, and the
  child signs in again and carries on. **Not now**, or no answer in 5 minutes, signs the account
  out as before, and the box offers to ask again only 30 minutes later.
  - **Add 15 / 30 / 60 min** for any PC time request now answers it straight away, after your
    approval, instead of filling in the form to save. With time left today it is bonus time; at
    bedtime or with the day's time used up (where bonus time did nothing) it is time signed in.
- **Phone alerts open the dashboard on your home network.** The link in an alert used the PC's
  Windows name, which a phone on the home Wi-Fi usually cannot resolve. When **Dashboard address
  for links** is empty, alerts now use the PC's IP address on the home network (for example
  `http://192.168.1.20:5000`), taken from the network adapter that leads to the router. Virtual
  adapters (Hyper-V, WSL, VirtualBox, VMware, Docker) are skipped. The field shows that address in
  grey; an address you type there is still used instead.
- **One minute before an app closes.** The warning before an app is closed for its limit now
  counts down 60 seconds instead of 30, to save a game or finish a message.

## Upgrade notes

- Run `MonitorAndControlSetup.exe` as administrator over the existing install. Your settings,
  limits and `appsettings.json` are kept.
- **The PIN box needs the remote PIN.** If you have not set one, open an Administrator prompt on
  the child PC and run `GameHost.exe --set-remote-pin` in the install folder. Without a PIN
  nothing changes: the account is signed out at once.
- **Answering from your phone needs the remote dashboard** (`EnableRemoteDashboard` in
  `appsettings.json`, as for the links in alerts) and a phone that reaches it: at home on the
  Wi-Fi, or through a VPN.
- **Type the PIN only in that box, and only when you are at the PC.** It is typed in the child's
  own session, so a program the child runs there could record it, and a fake box could ask for
  it. If you get an alert for a time you did not use the PIN, set a new one.
- **The 60-second warning:** a PC still on the old default of 30 seconds moves to 60 once. A value
  you chose in **Settings** is kept, and you can still change it there.
- **Alert links:** give the child PC a fixed address in your router (a DHCP reservation), so the
  links in older alerts keep working. The remote dashboard must be on for alerts to have a link.
- The programs and the installer are not code-signed, so Windows may show "Windows protected
  your PC" when Setup is run. Choose **More info > Run anyway**.
- Not yet verified on a real install: the PIN box appearing at bedtime and letting the account
  stay, and the locked wait after asking, with the answer from a phone. The automated tests cover
  the box (layout in five languages, keyboard, short PINs, asking, answers), the messages it sends
  to the service, the wait and when it locks, the stored time and its count, the request and its
  alert, the PC Time page, the address chosen for links, and the 60-second default.
