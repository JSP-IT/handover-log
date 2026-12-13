Handover Log 0.3.0 takes part in the notifications and messages of the JSP-IT Business Suite dashboard. Everything is optional: without single sign-on and `SUITE_URL` the app works exactly as before.

## Added

- **Notifications for the dashboard's bell**: `GET /api/suite/notifications` tells the dashboard what waits for the person: handovers to acknowledge (to them, or to their team when there is no recipient), amendments to acknowledge, follow-ups given to them by someone else, and their open follow-ups that are due soon or late. Only teams the person sees count, and nothing they did themselves. Titles and kinds are in Finnish and English.
- **Suite bar**: next to the link back to the dashboard the top bar shows a bell with the number of unread notifications, which opens the dashboard's notification panel. The administrators' messages appear as notices under the top bar, with *Read more* and *Dismiss*; a dismissed message goes away in every app. The count is read aloud by screen readers, and both themes keep the app's own notice colours.
- **`SUITE_INTERNAL_URL`**: the dashboard's internal address for the suite bar's calls from the server, such as `http://portal:8080`. Without it the app calls `SUITE_URL`.

## Changed

- **Tokens on the server**: with single sign-on and `SUITE_URL`, the access and refresh tokens of a session are now kept in the server's memory (before, only with `SUITE_EQUIPMENT_URL`), never in the browser. The suite bar calls the dashboard with the person's own token, waits at most 3 seconds and keeps the answer for a minute. When the dashboard is down or slow, or the session has no token (a password sign-in, or a session from before a restart), there is no bell and no notice, and the pages work as before.

## Upgrading

No database changes. The bell and the messages need JSP-IT Business Suite 0.11.0 or later. In a suite installation, set `SUITE_INTERNAL_URL` to the dashboard's internal address (the suite's Compose file does this). People who are signed in when the new version starts see the bell after their next sign-in. Replace the image or the package and restart.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.3.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.3.0`.
