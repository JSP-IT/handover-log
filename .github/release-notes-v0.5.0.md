Handover Log 0.5.0 fits Business Suite 0.19.0: one language and one sign-out in the whole suite, the same link back in every header, and a more complete **Today** on the dashboard. Without the suite the app works as before, and it can also be isolated from all networks.

## Security

- **Signing out of Business Suite signs out here too.** Before, the app stayed signed in until its own session expired, so on a shared computer the next person got in. Now the sign-in service tells the app when a person signs out in the suite or in another app of it, or when an administrator ends their sessions there. The sessions of that browser end at once, and a page that is open within a minute. Other browsers, and sessions that started with a password, go on. The client at the sign-in service needs the new back-channel logout address; see the README.

## Added

- **Isolated mode**: with `ISOLATED_MODE=true` the app opens no outbound connections at all. It wins over the other settings: single sign-on, the suite features, email and webhooks are off, and people sign in with the app's own passwords. The log names the settings that are ignored, and administrators see a badge on every page and the reason in the settings. Webhook deliveries that already waited continue when the mode is turned off; the REST API and its keys keep working. If everybody has used single sign-on, the setup page gives an administrator a password with a code from the server's log.
- The example data that Business Suite adds has the evening shift handover about the broken tablet, which the example data of Equipment Checkout refers to, and tells the suite its address, so that the two can be linked.

## Changed

- The link back to Business Suite is always first in the header, also on a phone, and no longer in the menu. It always says **Business Suite**, the name the suite and its apps now use for it everywhere. On a phone it is on a row of its own above the app's name.
- In Finnish, this app and the others of Business Suite are called by their Finnish names everywhere, as here *Vuoronvaihto*. Earlier the names of the other apps were in English, for example where equipment problems are reported to *Lainausrekisteri* and follow-ups are sent as tasks to *Tarkistuslistat*. The sender of the emails is also called *Vuoronvaihto* for those who use Finnish, unless `Email__FromName` sets a name.
- The header fits the screen at every width: the menu is behind the menu button until all of it fits on one row.
- "Today" on the suite's dashboard shows a handover or an amendment that waits for your acknowledgement every day until it is acknowledged, not only on the day it came.
- The dashboard's number of handovers to acknowledge counts amendments too, as the start page does. The start page, the numbers and "Today" now follow the same rule.

## Fixed

- **The app follows the language chosen in Business Suite**, and the suite follows the language chosen in the app. An app opened from the suite's dashboard shows its first page in the language of the dashboard, a page opened from a bookmark or an email changes to it, and FI/EN here changes the language of the whole suite. The choice is saved for you, so emails follow it too. A page on which you have already typed something is not loaded again: the next page is in the new language.
- The start page no longer lists handovers and follow-ups of a team that you have left and that you cannot open.
- After changing the password in a session that came from single sign-on, signing out ends the session at the sign-in service too.
- Your account page fits the screen of a phone and no longer scrolls sideways.
- On a phone and a tablet the choice **All** of the follow-ups was cut away and could not be pressed, and the start and the end of a shift were partly on top of the next field.

## Upgrading

Take a backup first, as before every update. Then pull the new image and restart the container, or replace the application. The database is updated by itself at the start. `ISOLATED_MODE` is a new, optional setting; without it nothing changes.

Business Suite 0.19.0 uses this version. Update there the whole suite and run its `upgrade.sh`, which makes signing out reach every app; an older suite stays with version 0.4.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.5.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.5.0` (or `:0.5`).
