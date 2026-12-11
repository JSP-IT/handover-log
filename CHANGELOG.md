# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.1] - 2026-12-11

A security update.

### Security

- The ASP.NET Core, Entity Framework Core and `System.Security.Cryptography.Pkcs` packages are updated to 10.0.16,
  and the `Microsoft.Bcl.Cryptography` package that MailKit brings in is pinned to 10.0.16: 10.0.2 has a denial of
  service vulnerability ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg),
  CVE-2026-128145). The container images and the downloadable packages include the .NET 10.0.16 runtime, which
  also fixes it and [GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53) (CVE-2026-136568).

## [0.1.0] - 2026-12-09

The first release: shift and responsibility handovers with explicit acknowledgement, for small businesses.

### Added

- Teams with members, work areas and their own time zone; handover templates with text and checklist sections,
  guidance and required sections, for every team or one team.
- Handovers: drafts, submission to a recipient or the whole team, completed and outstanding activities, priority
  and status badges, and follow-ups with a person, a priority and a due date.
- Explicit acknowledgement with an optional note, refused if the handover changed after it was opened. An
  acknowledged handover is locked, also by database triggers; corrections are documented amendments with a reason,
  acknowledged on their own.
- Inbox, searchable chronological history, a follow-up list, and the history of each handover.
- PDF reports of one handover or a filtered list, and CSV files of handovers and follow-ups.
- Optional email notifications through your own SMTP server, which each user can turn off.
- An audit trail of every change, which cannot be edited.
- Roles: employee, supervisor and administrator; password sign-in with lockout and rate limiting; CSRF protection,
  a strict Content Security Policy and server-side validation of every input.
- Configurable retention of handovers and audit entries, and a JSON export of each person's data.
- Optional single sign-on (OpenID Connect) and the JSP-IT Business Suite integration contract 1: summary, feed,
  agenda, demo data, and export and import.
- A versioned integration API (`/api/v1`, OpenAPI 3.1) for checklist apps and business calendars, with API keys,
  idempotent writes and paging, and optional signed webhook events (CloudEvents, Standard Webhooks) with retries
  and a delivery log.
- Finnish and English user interface; light and dark theme that follows the device's setting.
- SQLite by default, PostgreSQL supported; migrations for both.
- Docker image (chiseled, non-root, with a health check), Compose files, self-contained release packages, and
  fictional sample data.

[Unreleased]: https://github.com/JSP-IT/handover-log/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/JSP-IT/handover-log/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/JSP-IT/handover-log/releases/tag/v0.1.0
