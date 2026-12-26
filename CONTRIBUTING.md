# Contributing

Thank you for helping to improve Handover Log. Bug reports, translations, documentation and code are all welcome.

## Reporting issues

- Search the existing issues first.
- For bugs, describe what you did, what you expected and what happened, and include the version, browser, database
  (SQLite or PostgreSQL) and how you run the application. For time problems, include the team's time zone, the
  times you entered and what you expected; daylight-saving changes are a common source of surprises.
- Never include real handovers, employee information or API keys in issues or screenshots; use made-up content.
- Report security problems privately as described in [SECURITY.md](SECURITY.md), not in public issues.

## Development setup

Requirements: the [.NET 10 SDK](https://dotnet.microsoft.com/download), exactly the version in `global.json`.
Docker is optional (for the PostgreSQL tests and the image).

**Why the SDK is pinned:** the packages are restored in locked mode (`packages.lock.json`), and the SDK adds an
implicit package for the Blazor assets whose version follows the SDK. A different SDK would change that package
and fail the locked restore, on your machine, in CI and in the Docker build alike. To move to a newer SDK, change
the version in `global.json` and in the `Dockerfile`'s `sdk` image together, then update the lock files with
`dotnet restore HandoverLog.slnx --force-evaluate`. Dependabot does not propose SDK image updates for this reason.

```bash
dotnet run --project src/HandoverLog     # Development settings, with the sample data
```

Sign in as `admin@example.com`, `supervisor@example.com` or `oliver@example.com` with the password
`demo-password`. Delete `src/HandoverLog/handover-log.db` to start over.

## Before you open a pull request

```bash
dotnet build                                   # warnings are errors
dotnet format --verify-no-changes
dotnet test --solution HandoverLog.slnx
dotnet run scripts/check-licenses.cs
```

Run the tests on PostgreSQL as well when you change queries, triggers or the data model:

```bash
docker run -d --name handover-log-pg -e POSTGRES_PASSWORD=test -p 55433:5432 postgres:18-alpine
HL_TEST_PROVIDER=postgres HL_TEST_POSTGRES="Host=localhost;Port=55433;Username=postgres;Password=test" \
  dotnet test --solution HandoverLog.slnx
docker rm -f handover-log-pg
```

For changes to the user interface, take the screenshots again and check the accessibility of both themes:

```bash
npm install --no-save playwright-core axe-core
docker build -t handover-log:local .
docker run -d --name hl-en -p 3312:8080 -e Seed__SampleData=true -e App__DefaultLanguage=en handover-log:local
docker run -d --name hl-fi -p 3313:8080 -e Seed__SampleData=true -e App__DefaultLanguage=fi handover-log:local
node scripts/screenshots.mjs http://localhost:3312 http://localhost:3313
```

The English screenshots go to `docs/screenshots/` and the same views in Finnish to `docs/screenshots/fi/` with the
same file names. The sample data follows the time of day, so start both containers at the same time.

## Guidelines

The lasting rules of the application, for people and AI agents alike, are in
[.github/copilot-instructions.md](.github/copilot-instructions.md); [AGENTS.md](AGENTS.md) points there.

- **Workflow rules belong in `HandoverService`** and the permissions in `Actor.cs`, never only in the user
  interface, and need tests. What an acknowledged handover may still change is decided by the triggers in
  `Data/Triggers.cs`; changing them needs a new migration for both databases.
- **Times:** store UTC, convert with `ZoneClock`, and test both sides of a daylight-saving change.
- **Data model changes** need a migration for both SQLite and PostgreSQL (see the README). CI checks that the
  migrations match the model.
- **Texts:** add every new text to both `Localization/en.json` and `Localization/fi.json`. A test checks that the
  keys and placeholders match and that every key used in the code exists.
- **No inline styles or scripts:** the Content Security Policy blocks them. Use classes and the colour variables in
  `wwwroot/app.css`, so that the dark theme follows; keep the WCAG AA contrast in both themes.
- **Privacy:** do not log names, handover texts or email addresses; do not add people's names to the API or the
  webhook events; do not add external services, fonts or analytics.
- **API and events:** `/api/v1` and the `.v1` events change only compatibly. Update `docs/openapi.json`,
  `docs/api.md` and `docs/events/` with the code; tests check the OpenAPI paths and the event schemas against
  the code.
- **Dependencies:** only permissively licensed packages (see [docs/dependency-licenses.md](docs/dependency-licenses.md));
  `scripts/check-licenses.cs` runs in CI. Package versions are locked; run `dotnet restore --force-evaluate` after
  changing `Directory.Packages.props`.
- Update [CHANGELOG.md](CHANGELOG.md) under *Unreleased*.

## Releases

Maintainers update `VERSION`, move the *Unreleased* changelog entries under the new version, add
`.github/release-notes-vX.Y.Z.md`, and push a `vX.Y.Z` tag after the changes are merged. The release workflow
tests, builds the packages for each platform, publishes the GitHub release and the container image.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
