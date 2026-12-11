Handover Log 0.1.1 is a security update of the .NET packages. No other changes.

## Security

- **Microsoft.Bcl.Cryptography 10.0.16**: the version that MailKit brings in, 10.0.2, has a denial of service vulnerability ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg), CVE-2026-128145). It is now pinned to the fixed version.
- **ASP.NET Core and Entity Framework Core 10.0.16** packages.
- **.NET 10.0.16 runtime** in the container images and the downloadable packages, which fixes the same vulnerability in the runtime and [GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53) (CVE-2026-136568) in ASP.NET Core.

## Upgrading

No settings or database changes. Replace the image or the package and restart.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.1.1-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.1.1`.
