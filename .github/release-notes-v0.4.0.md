Handover Log 0.4.0 sends open follow-ups as tasks to other apps of JSP-IT Business Suite, Business Checklists and Employee Onboarding, and brings their status back. Everything is optional: without single sign-on and `SUITE_TASK_URLS` the app works exactly as before.

## Added

- **Send as a task**: an open follow-up of a submitted handover can be sent as a task to Business Checklists (a new one-off checklist) or to an onboarding in progress in Employee Onboarding. The task gets the follow-up's title, details, due date and person, and a link back to the handover. Anyone who may work on the follow-up may send it; the sending is in the handover's audit trail.
- **The status comes back**: the follow-up shows "Sent as a task to *app*: *title*" with a link to the task and its status (open, done or cancelled). The status is asked when someone opens the handover or the follow-up list, at most once a minute per task. When the task is done, the follow-up is marked done once, in the name of the other app; a person who opens it again keeps it open.
- **`SUITE_TASK_URLS`**: the internal addresses of the apps that take tasks, separated by commas, such as `http://checklists:3000,http://onboarding:8080`.
- **Export and import**: the suite export keeps the tasks of each follow-up in `tasks`, and the `urlRewrites` of an import move their addresses. A person's data export lists the follow-ups they sent as tasks.

## Safe by design

- Every call is made from the server with the signed-in person's own access token, which stays in the server's memory, so each app applies the person's own role there. Each call has a 5-second limit, and the answers are checked before anything is stored.
- Sending again to the same app gives the same task there, not a second one (`Idempotency-Key: handover-log:followup:<id>:<app>`). When an app cannot be reached, refuses or needs a new sign-in, the follow-up says why and nothing changes.

## Upgrading

The database gets one new table, added by the migrations at startup (SQLite and PostgreSQL). Sending needs app versions that offer the task endpoints of the suite; an older version answers that it does not offer them. In a suite installation, set `SUITE_TASK_URLS` to the internal addresses of Business Checklists and Employee Onboarding (the suite's Compose file does this). Replace the image or the package and restart.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.4.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.4.0`.
