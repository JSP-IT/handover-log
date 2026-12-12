Handover Log 0.2.0 reports equipment problems noted in a handover to Equipment Checkout, another app of JSP-IT Business Suite. The integration is optional: without its setting the app works exactly as before.

## Added

- **Equipment problems**: a handover's page has an *Equipment problems* card. Find the item in Equipment Checkout, mark it broken or missing, write a note, optionally take it out of use there, and report it. The handover links to the item and to the report, and Equipment Checkout's item page links back to the handover.
- **Nothing is lost**: the problem is stored with the handover first and then reported as the signed-in person. When Equipment Checkout cannot be reached, refuses the report or needs the person to sign in again, the problem stays with the reason and a *Try again* button. Every try sends the same `Idempotency-Key`, so a problem is never reported twice.
- **Also after acknowledgement**: anyone who can open a submitted handover may report a problem, also when the handover has been acknowledged and locked. Each report is in the handover's audit trail.
- **`SUITE_EQUIPMENT_URL`**: the internal address of Equipment Checkout. The card appears only with it and single sign-on; problems stored earlier stay visible, read only, if the setting is removed.
- **Export and import**: the suite export keeps the problems of each handover in `equipmentProblems`, with the item and report addresses, and the `urlRewrites` of an import move those addresses. A person's data export lists the problems they reported.

## Changed

- **Tokens on the server**: with `SUITE_EQUIPMENT_URL`, the access and refresh tokens of a single sign-on session are kept in the server's memory, never in the browser. They are refreshed shortly before they expire and discarded at sign-out; after a restart the person is asked to sign in again before reporting.
- **Language change**: changing the language keeps the session's single sign-on details, so signing out still ends the session at the provider too.

## Upgrading

The database gets one new table, added by the migrations at startup (SQLite and PostgreSQL). Reporting needs Equipment Checkout 0.3.0 or later; with an older version the card says that the version does not offer it, and the problem stays in the handover. To turn it on in a suite installation, set `SUITE_EQUIPMENT_URL` to Equipment Checkout's internal address, such as `http://equipment:8080`. Replace the image or the package and restart.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.2.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.2.0`.
