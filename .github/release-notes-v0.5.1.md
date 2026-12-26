Handover Log 0.5.1 fixes an error that a new person could meet in Business Suite. If you use the app without the suite, you do not need this version.

## Fixed

- When a person opened the dashboard of Business Suite for the very first time, the dashboard could show an error for Handover Log, because several requests tried to add the same new user at once. No data was lost, and the next load of the page worked.

## Upgrading

Replace the image or the package and restart. No new settings and no database changes. Business Suite 0.19 uses the image tag `:0.5`, so `docker compose pull && docker compose up -d` there brings this version.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.5.1-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.5.1` (or `:0.5`).
