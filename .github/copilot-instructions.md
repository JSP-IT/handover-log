# Instructions for Copilot and other AI agents

Handover Log is a self-hosted web application for shift and responsibility handovers: ASP.NET Core 10 and Blazor
Server, Entity Framework Core with SQLite or PostgreSQL. The code is in `src/HandoverLog`.

## Build and test

```bash
dotnet build                                   # warnings are errors
dotnet format --verify-no-changes
dotnet test --solution HandoverLog.slnx        # SQLite; HL_TEST_PROVIDER=postgres for PostgreSQL
dotnet run scripts/check-licenses.cs
```

See [CONTRIBUTING.md](../CONTRIBUTING.md) for the rest. CI runs the same steps.

## Rules that stay

- **Works alone.** Handover Log must work fully without JSP-IT Business Suite, single sign-on or any other
  application. Every integration is optional, off until it is set, and hidden when it is off.
- **Operating modes.** Standalone, Server, Isolated and Suite-integrated are supported. Do not add an offline or local
  mode, a PWA, a sync engine or a command-line tool without a decision of the maintainers in an issue.
- **Data.** The app owns handovers, follow-ups, teams, templates and the audit trail. No shared database and no
  two-way synchronization with other applications: keep a link and, at most, the last known status of their records.
- **Between applications.** Equipment problems and tasks go one way, by a person's action, with that person's own
  token and a stable `Idempotency-Key`; store first, then send, and keep the reason when it fails.
- **Outbound connections.** Every HTTP client comes from `IHttpClientFactory`, so that
  `src/HandoverLog/Suite/OutboundGate.cs` refuses it when `ISOLATED_MODE=true`; never write `new HttpClient()`. Email
  goes only through `IEmailTransport`, which isolated mode replaces with `RefusingTransport`, and webhooks are neither
  queued nor sent. Add a new outbound setting to the list in `Suite/SuiteSettings.cs`.
- **Nothing else goes out.** No telemetry, analytics, CDNs or web fonts, and no names or email addresses in the log.
- **Sign-in.** Never weaken it. Permissions are checked on the server. The setup page opens only when nobody can
  administer the app, and with data in it only with the code from the server's log (`Auth/SetupCode.cs`).
- **Do not promise.** The README and the texts tell only what the code does; an integration is not mentioned before it
  exists.
- **User interface.** Every text is in both `Localization/en.json` and `fi.json`. Keep it usable with a keyboard and a
  screen reader, and check the light and the dark theme. No inline styles or scripts: the Content Security Policy
  blocks them.
- **Handovers.** An acknowledged handover is locked, also by database triggers (`Data/Triggers.cs`); corrections are
  amendments. The rules are in `HandoverService` and the permissions in `Handovers/Actor.cs`.
- **API and events.** `/api/v1` and the `.v1` events change only compatibly, and carry no names or email addresses.

## In the same change

- Tests for the new behaviour, and a line under *Unreleased* in `CHANGELOG.md` for the people who use the app.
- The README's *Operating Modes and Deployment Options* and *Integrations with other JSP-IT applications* when a mode,
  a setting or an integration changes.
- The suite's compatibility table and registry (`internal/modules` in
  [jsp-business-suite](https://github.com/JSP-IT/jsp-business-suite)) in a pull request there.

Commit messages are plain English sentences in the imperative, **without** `Co-authored-by` or AI attribution lines.

## Common rules of the suite's applications

- [New app checklist](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/new-app-checklist.md)
- [Operating modes](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/operating-modes.md)
- [Data ownership](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/data-ownership.md)
- [Integration contract](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md)
