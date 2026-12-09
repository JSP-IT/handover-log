First release of Handover Log (Finnish: Vuoronvaihto), a self-hosted application for shift and responsibility handovers in small businesses. The person ending a shift records the situation, what was done and what is still open, and the follow-ups; the next shift acknowledges it explicitly, and the handover is then locked. Finnish and English.

## Highlights

- **Structured handovers**: teams and work areas, templates with text and checklist sections, completed and outstanding activities, priorities and status badges.
- **Follow-ups**: responsibilities with a person, a priority and a due date, which the team completes, reassigns or cancels; overdue ones stand out.
- **Explicit acknowledgement**: "I have read it and take over", with the person, the time and an optional note, refused if the handover changed after it was opened.
- **No silent changes**: acknowledged handovers, amendments and the audit trail are locked by database triggers; corrections are documented amendments, acknowledged on their own.
- **History and reports**: a searchable chronological history, PDF reports and CSV files.
- **Optional email** through your own SMTP server.
- **Privacy and security**: employee, supervisor and administrator roles, configurable retention, per-person data export, account lockout, rate limiting, CSRF protection and a strict Content Security Policy. No external services or telemetry.
- **Integrations**: optional single sign-on (OpenID Connect), the JSP-IT Business Suite endpoints, a versioned API (`/api/v1`, OpenAPI 3.1) for checklist apps and business calendars, and optional signed webhook events.
- **Light and dark** theme that follows the device's setting.
- **Self-hosted**: Docker image and Compose setup; SQLite by default, PostgreSQL supported.

Handover Log is a general record-keeping tool; it is not a certified industrial safety, emergency or medical handover system.

## Getting started

```bash
git clone https://github.com/JSP-IT/handover-log.git
cd handover-log
docker compose up -d
```

Open http://localhost:8080 and create the administrator account. Start with `SAMPLE_DATA=true` to try it with sample data (sign in as `admin@example.com`, `supervisor@example.com` or `oliver@example.com` with the password `demo-password`). See the [README](https://github.com/JSP-IT/handover-log#readme) for configuration, PostgreSQL, single sign-on, the API and backups.

## Downloads

`handover-log-v0.1.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.1.0`.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.
