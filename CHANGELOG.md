# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.5.2] - 2027-01-01

### Changed

- Customer Management, Project Management and Invoicing are known by their names in both languages.

### Fixed

- Two quick presses of "Report" on a handover made two reports of the same equipment problem, both also in Equipment
  Checkout. Now they make one, and the message about it stays in view.

## [0.5.1] - 2026-12-26

### Fixed

- When a person opened the dashboard of Business Suite for the very first time, the dashboard could show an error for Handover Log, because several requests
  tried to add the same new user at once. Now one of them adds the user and the others use it.

## [0.5.0] - 2026-12-26

### Security

- **Signing out of Business Suite signs out here too.** Before, the app stayed signed in until its own session
  expired, so on a shared computer the next person got in. Now the sign-in service tells the app when a person signs out
  in the suite or in another app of it, or when an administrator ends their sessions there. The sessions of that browser end at
  once, and a page that is open within a minute. Other browsers, and sessions that started with a password, go on. The
  client at the sign-in service needs the new back-channel logout address; see the README.

### Added

- **Isolated mode**: with `ISOLATED_MODE=true` the app opens no outbound connections at all. It wins over the other
  settings: single sign-on, the suite features, email and webhooks are off, and people sign in with the app's own passwords. The log names the settings that are
  ignored, and administrators see a badge on every page and the reason in the settings. Webhook deliveries that already waited continue when the mode is turned off; the REST API and its keys keep working. If everybody has used single
  sign-on, the setup page gives an administrator a password with a code from the server's log.
- The example data that Business Suite adds has the evening shift handover about the broken tablet, which the
  example data of Equipment Checkout refers to, and tells the suite its address, so that the two can be linked.

### Changed

- The link back to Business Suite is always first in the header, also on a phone, and no longer in the menu. It
  always says **Business Suite**, the name the suite and its apps now use for it everywhere. On a phone it is on a
  row of its own above the app's name.
- In Finnish, this app and the others of Business Suite are called by their Finnish names everywhere, as here
  *Vuoronvaihto*. Earlier the names of the other apps were in English, for example where equipment problems are reported
  to *Lainausrekisteri* and follow-ups are sent as tasks to *Tarkistuslistat*. The sender of the emails is also called
  *Vuoronvaihto* for those who use Finnish, unless `Email__FromName` sets a name.
- The header fits the screen at every width: the menu is behind the menu button until all of it fits on one row.
- "Today" on the suite's dashboard shows a handover or an amendment that waits for your acknowledgement every day until
  it is acknowledged, not only on the day it came.
- The dashboard's number of handovers to acknowledge counts amendments too, as the start page does. The start page, the
  numbers and "Today" now follow the same rule.

### Fixed

- **The app follows the language chosen in Business Suite**, and the suite follows the language chosen in the app. An
  app opened from the suite's dashboard shows its first page in the language of the dashboard, a page opened from a
  bookmark or an email changes to it, and FI/EN here changes the language of the whole suite. The choice is saved for you,
  so emails follow it too. A page on which you have already typed something is not loaded again: the next page is in the
  new language.
- The start page no longer lists handovers and follow-ups of a team that you have left and that you cannot open.
- After changing the password in a session that came from single sign-on, signing out ends the session at the sign-in
  service too.
- Your account page fits the screen of a phone and no longer scrolls sideways.
- On a phone and a tablet the choice **All** of the follow-ups was cut away and could not be pressed, and the start and
  the end of a shift were partly on top of the next field.

## [0.4.5] - 2026-12-26

### Changed

- The example data that JSP-IT Business Suite adds is now that of the example company the suite's apps share: the
  handovers are written by the same people as in the other apps. The sample data of `Seed:SampleData` is as before.

## [0.4.4] - 2026-12-25

### Security

- A sign-in link whose return address had a tab after the first slash could send the person to another site after signing in, because browsers leave the tab out. Return addresses with control characters now lead to the start page.

### Changed

- Updated MailKit (and MimeKit) to 5.1.1. No visible changes.

## [0.4.3] - 2026-12-18

### Changed

- Updated MailKit (and MimeKit) to 5.1.0 and the dotnet-ef tool to 10.0.16. No visible changes.

## [0.4.2] - 2026-12-14

### Fixed

- The sample data and the suite's demo data no longer repeat the same handover every day. Each reception and
  warehouse shift takes turns between three kinds of handover, so the latest handovers are about different matters
  and nobody has the same follow-up open twice (before, `oliver@example.com` had "File a claim for the damaged
  pallet" open for two days in a row). A follow-up that a person already has open is marked done when the next one
  comes. The amendment "Pallet count corrected" is on a handover about the damaged pallet, not on a facilities
  handover. The README screenshots are retaken in English and Finnish.
- The reception's 07:00–15:00 shift of the Finnish sample data is a day shift ("Päivä", "Päivävuoro: ...") like in
  English, not a morning shift ("Aamu", "Aamuvuoro: ...").
- The "Outgoing deliveries" section of the sample warehouse handovers is about outgoing deliveries (before, for
  example, "Temperatures normal." or "Alarm reviewed; the door seal needs checking.").

## [0.4.1] - 2026-12-13

### Fixed

- The sample data and the suite's demo data give every warehouse employee something to do at any hour of the day.
  The people of a team take turns so that the same person wrote the latest handover (`oliver@example.com` always
  has it to acknowledge), the follow-ups of a handover go to the next in turn, and every warehouse shift leaves a
  follow-up. Before, at some hours the sample warehouse employee had nothing waiting, and two tests failed between
  12:00 and 13:00 UTC.

## [0.4.0] - 2026-12-13

Open follow-ups go as tasks to Business Checklists and Employee Onboarding, apps of JSP-IT Business Suite, and their
status comes back.

### Added

- *Send as a task* on an open follow-up of a submitted handover, with single sign-on and `SUITE_TASK_URLS`: the
  targets of every configured app (a new one-off checklist in Business Checklists, the onboardings in progress in
  Employee Onboarding), asked in parallel as the signed-in person; the task gets the follow-up's title, details, due
  date and person (by email address) and a link back to the handover. Sent with
  `Idempotency-Key: handover-log:followup:<follow-up id>:<app>`, so sending again gives the same task. In the audit
  trail as `followup.sent_as_task`.
- The follow-up shows "Sent as a task to *app*: *title*" with a link to the task and its status (open, done or
  cancelled). The status is asked with `GET /api/suite/tasks?ids=` when someone who may work on the follow-ups opens
  a handover or the follow-up list, at most once a minute per task and only while the task is not done or
  cancelled. A done task marks the follow-up done once, in the name of the other app (shown as the one who completed
  it); reopening it keeps it open.
- `SUITE_TASK_URLS`, the internal addresses of the apps that take tasks, separated by commas. The single sign-on
  tokens of a session are kept in the server's memory also with it.
- The suite export and import keep the tasks of each follow-up (`tasks`), and `urlRewrites` move their addresses.
  A person's data export lists the follow-ups they sent as tasks.

## [0.3.0] - 2026-12-13

Notifications and messages of the JSP-IT Business Suite dashboard (integration contract 1).

### Added

- `GET /api/suite/notifications` for the dashboard's bell and notification panel: handovers to acknowledge,
  amendments to acknowledge, follow-ups given to the person by someone else, and the person's open follow-ups that
  are due soon (from the day before the due day) or late (from the day after it). Stable ids, times that change only
  when something needs attention again, labels and titles in Finnish and English, only teams the person sees and
  nothing the person did themselves. `since` (RFC 3339) defaults to 30 days back; an invalid value gives 400.
- The suite bar, with single sign-on and `SUITE_URL`: a bell next to the link back to the dashboard with the number
  of unread notifications (in words for screen readers, announced politely when it grows) that opens the dashboard's
  notification panel, and the administrators' messages as notices under the top bar with *Read more* and *Dismiss*.
  It is loaded from the server after the page has appeared, with a 3-second limit, kept for a minute per session
  and refreshed every five minutes while the page is visible. On any failure there is no bell and no notice.
- `SUITE_INTERNAL_URL`, the dashboard's internal address for the suite bar's calls (`SUITE_URL` without it).
- `GET /suite-bar` and `POST /suite-bar/messages/{id}/dismiss` (session cookie, antiforgery token) for other clients
  of the suite bar.

### Changed

- The access and refresh tokens of a single sign-on session are kept in the server's memory also when `SUITE_URL` is
  set (before, only with `SUITE_EQUIPMENT_URL`), for the suite bar's calls with the person's own token.
- The page's main content can take the focus, so dismissing a notice moves the focus there.

## [0.2.0] - 2026-12-12

Equipment problems of a handover go to Equipment Checkout, an app of JSP-IT Business Suite.

### Added

- An *Equipment problems* card on a handover's page: find an item in Equipment Checkout, mark it broken or missing,
  write a note, optionally take it out of use there, and report it. The problem is stored with the handover first
  and then reported as the signed-in person, with an `Idempotency-Key` per problem; the handover links to the item
  and to the report. When Equipment Checkout cannot be reached, refuses the report or asks the person to sign in
  again, the problem stays with the reason and a *Try again* button that sends the same report. Anyone who can open
  a submitted handover may report, also after it has been acknowledged. Each report is in the audit trail.
- `SUITE_EQUIPMENT_URL`, the internal address of Equipment Checkout (0.3.0 or later). The card is there only with it
  and single sign-on; without them the app works as before, and problems stored earlier stay visible, read only.
- The access and refresh tokens of a single sign-on session are kept in the server's memory for these calls, only
  with `SUITE_EQUIPMENT_URL`: the session cookie holds a random id, the tokens are refreshed shortly before they
  expire (one refresh per session at a time) and discarded at sign-out.
- The suite export and import keep the equipment problems (`equipmentProblems` of each handover, with the item and
  report addresses, which `urlRewrites` move), and a person's data export lists the problems they reported.

### Changed

- Changing the language keeps the session's single sign-on details, so signing out still ends the session at the
  provider too.

## [0.1.2] - 2026-12-11

Conformance with version 1.0.0 of the JSP-IT application interoperability standard.

### Added

- `ETag` with the version on a handover and on the answers of both writes of the integration API; completing a
  follow-up accepts `If-Match` and answers `412 version_mismatch` when the follow-up changed in between.
- `Email__Password_FILE` reads the SMTP password from a file (for example a Docker secret), like
  `OIDC_CLIENT_SECRET_FILE`.
- An *Interoperability* section in the README: the areas of the standard the app adopts and the tests of each.
- Tests that check every emitted event against the standard's event schema, and every example of the OpenAPI
  document against its schema; a CI step that lints the OpenAPI document with the standard's rules.

### Changed

- The error answers of the JSP-IT Business Suite endpoints (`/api/suite`) now carry a stable `error` code and a
  translated `message`, as the API does: problem details where they were used before, and `{"error", "message"}`
  (with `detail` where there is one) from the import. The HTTP statuses are unchanged.
- The OpenAPI document describes every schema and the `ETag`, `If-Match` and `Idempotent-Replayed` headers.

### Fixed

- The API documentation now says what an `Idempotency-Key` covers: it belongs to the caller, not to one endpoint,
  and the same key with another method, path or body answers `422 idempotency_key_reused`.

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

[Unreleased]: https://github.com/JSP-IT/handover-log/compare/v0.5.2...HEAD
[0.5.2]: https://github.com/JSP-IT/handover-log/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/JSP-IT/handover-log/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/JSP-IT/handover-log/compare/v0.4.5...v0.5.0
[0.4.5]: https://github.com/JSP-IT/handover-log/compare/v0.4.4...v0.4.5
[0.4.4]: https://github.com/JSP-IT/handover-log/compare/v0.4.3...v0.4.4
[0.4.3]: https://github.com/JSP-IT/handover-log/compare/v0.4.2...v0.4.3
[0.4.2]: https://github.com/JSP-IT/handover-log/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/JSP-IT/handover-log/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/JSP-IT/handover-log/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/JSP-IT/handover-log/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/JSP-IT/handover-log/compare/v0.1.2...v0.2.0
[0.1.2]: https://github.com/JSP-IT/handover-log/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/JSP-IT/handover-log/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/JSP-IT/handover-log/releases/tag/v0.1.0
