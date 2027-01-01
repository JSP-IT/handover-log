Handover Log 0.5.2 makes one report of an equipment problem also when "Report" is pressed twice.

## Changed

- Customer Management, Project Management and Invoicing are known by their names in both languages.

## Fixed

- Two quick presses of "Report" on a handover made two reports of the same equipment problem, both also in Equipment Checkout. Now they make one, and the message about it stays in view.

## Upgrading

Take a backup first, as before every update. Then pull the new image and restart the container, or replace the application. No database changes and no new settings.

Business Suite 0.21.0 uses this version, and so does 0.20.0 after `docker compose pull && docker compose up -d`.

## Downloads

`handover-log-v0.5.2-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.5.2` (or `:0.5`).

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.
