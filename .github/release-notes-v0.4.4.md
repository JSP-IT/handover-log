Handover Log 0.4.4 fixes a security problem in the sign-in. Updating is recommended for everyone whose installation others can reach.

## Security

- A sign-in link whose return address had a tab after the first slash could send the person to another site after a genuine sign-in, because browsers leave the tab out of an address. Return addresses with control characters now lead to the start page. The link gave no access to the application or its data.

## Changed

- MailKit and MimeKit 5.1.1, which send the email notifications.

## Upgrading

Replace the image or the package and restart. No new settings and no database changes. JSP-IT Business Suite uses the image tag `:0.4`, so `docker compose pull && docker compose up -d` there brings this version.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.4.4-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.4.4` (or `:0.4`).
