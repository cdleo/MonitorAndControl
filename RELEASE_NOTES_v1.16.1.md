# Monitor & Control v1.16.1

## Fixes

- **The box stayed open, and the PC kept locking, after you gave time.** When the child had asked
  for more PC time from the end-of-time box and you answered with bonus minutes in the **PC Time**
  form, the request was closed but the 5-minute wait went on. At bedtime, where bonus time does
  nothing, the box stayed on the child's screen with no way to close it, the PC locked again a few
  seconds after each sign-in, and the account would have been signed out when the wait ran out.
  - Bonus minutes saved in the form now answer a waiting child like **Add 15 min** does: the wait
    ends and the box closes.
  - With the day's time used up, the minutes are bonus time, as before. At bedtime the account may
    stay signed in that many minutes instead, and the child is told until when. Any number of
    minutes works there, not only 15, 30, 60 or 120.
  - The child is told "your parent added N minutes" only when they can use them. Before, the message
    also appeared at bedtime, where those minutes changed nothing.
- **The box closes whenever it is no longer needed.** If the account gets time again in any other
  way (time from your phone, a change to the rules, control turned off), the service closes the box
  at once. Before, it could stay up until its countdown ended, because the box has no close button.
  After the PIN is typed in the box it still shows "Allowed until ..." for a few seconds.

## Upgrade notes

- Run `MonitorAndControlSetup.exe` as administrator over the existing install. Your settings,
  limits and `appsettings.json` are kept.
- The programs and the installer are not code-signed, so Windows may show "Windows protected
  your PC" when Setup is run. Choose **More info > Run anyway**.
- Not yet verified on a real install: answering a waiting child with bonus minutes at bedtime, and
  the box closing. The automated tests cover the time given from the form (any number of minutes,
  and only the box's choices at the PC).
