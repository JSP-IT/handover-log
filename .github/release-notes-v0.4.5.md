Handover Log 0.4.5 brings the example data of JSP-IT Business Suite in step with the other apps. If you do not use the example data, you do not need this version.

## Changed

- The example data that JSP-IT Business Suite adds is now about one example company in every app, with the same people, rooms and customers.

## Upgrading

Replace the image or the package and restart. No new settings and no database changes. JSP-IT Business Suite uses the image tag `:0.4`, so `docker compose pull && docker compose up -d` there brings this version.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.4.5-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.4.5` (or `:0.4`).
