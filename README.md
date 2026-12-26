# Handover Log

[![CI](https://github.com/JSP-IT/handover-log/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/JSP-IT/handover-log/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/JSP-IT/handover-log)](https://github.com/JSP-IT/handover-log/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)
![Blazor](https://img.shields.io/badge/Blazor-Server-512bd4)

> **Part of [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite)**: JSP-IT business apps as one self-hosted suite, with single sign-on, a shared dashboard and one Docker Compose setup. Handover Log also works on its own, as described below.

A self-hosted application for **shift and responsibility handovers** in small businesses (in Finnish:
**Vuoronvaihto**). The person ending a shift writes down the situation, what was **done and what is still open**,
and the **follow-ups** someone has to take care of, on a structured template. The next shift **acknowledges** it
explicitly, and from then on the handover is **locked**: corrections are added as documented **amendments**, and
everything is kept in a **searchable history** with an **audit trail**. PDF and CSV reports, optional email,
Finnish and English. In Finnish the app is called *Vuoronvaihto*.

Handover Log records handovers between shifts; it does not plan the shifts themselves. Runs on your own server
with SQLite or PostgreSQL. No paid services, external APIs or telemetry.

![Inbox: a handover waiting for acknowledgement, the person's follow-ups and the team's latest shifts](docs/screenshots/home.png)

> **Status: v0.4.5** (example data). The complete handover workflow, templates, follow-ups, amendments, history,
> reports, email, retention, single sign-on, the JSP-IT Business Suite endpoints (with equipment problems to
> Equipment Checkout and follow-ups as tasks in other suite apps), and a versioned integration API
> with webhooks, following version 1.0.0 of the JSP-IT interoperability standard (see
> [Interoperability](#interoperability)). See the [changelog](CHANGELOG.md).

## Contents

- [Features](#features)
- [Screenshots](#screenshots)
- [What it is not](#what-it-is-not)
- [Quick start](#quick-start)
- [How a handover works](#how-a-handover-works)
- [Operating Modes and Deployment Options](#operating-modes-and-deployment-options)
- [Integrations with other JSP-IT applications](#integrations-with-other-jsp-it-applications)
- [Roles](#roles)
- [Time zones](#time-zones)
- [Configuration](#configuration)
- [Single sign-on and JSP-IT Business Suite](#single-sign-on-and-jsp-it-business-suite)
- [Integration API and webhooks](#integration-api-and-webhooks)
- [Interoperability](#interoperability)
- [Privacy and retention](#privacy-and-retention)
- [Security](#security)
- [Backup and restore](#backup-and-restore)
- [Architecture](#architecture)
- [Development](#development)
- [License](#license)

## Features

- **Teams and work areas:** each team (reception, warehouse, facilities, …) has its members, its own time zone if
  needed, and work areas such as "Cold storage" or "Lobby".
- **Structured templates:** sections of free text or checklists, with guidance for the writer and required
  sections, for every team or for one team. A handover keeps the sections it was written with, even when the
  template changes later.
- **Done and outstanding:** activities marked done or still open, side by side, and **priorities** (normal, high,
  urgent) and **status** (draft, awaiting acknowledgement, acknowledged) shown everywhere as clear badges.
- **Follow-ups:** responsibilities with a person, a priority and a due date, which the team marks done, reassigns
  or cancels. Overdue ones stand out; each person sees their own on the inbox.
- **Explicit acknowledgement:** the recipient (or any member of the team) confirms "I have read it and take over",
  with an optional note. The acknowledgement records the person and the time, and is refused if the handover
  changed after it was opened.
- **No silent changes:** an acknowledged handover cannot be edited, not even by an administrator or directly in the
  database (triggers refuse it). Corrections are **amendments** with a reason, shown with the original and
  acknowledged on their own.
- **History and search:** every handover in order, the latest shift first, filtered by team, work area, status,
  priority, dates, open follow-ups and words.
- **Reports:** a PDF of one handover or of a filtered list, and CSV files of handovers and follow-ups (in Finnish
  with semicolons, in English with commas, so that spreadsheets open them as columns).
- **Email (optional):** a submitted handover to its recipient or team, the acknowledgement to the author, an
  amendment to the person who acknowledged, and an assigned follow-up to its person. Each user can turn them off.
- **Audit trail:** every change with its time and person; it cannot be edited.
- **Integrations:** a versioned API (`/api/v1`, OpenAPI 3.1) for checklist apps and business calendars, and signed
  webhook events; single sign-on (OpenID Connect) and the JSP-IT Business Suite dashboard endpoints.
- **Privacy:** minimal personal data, configurable retention periods, per-person data export.
- **Finnish and English**, responsive on phones, tablets and desktops, keyboard and screen reader friendly.
- **Light and dark:** follows the device's setting; printed pages, PDFs and emails stay light.

## Screenshots

| | |
| --- | --- |
| ![A handover awaiting acknowledgement: sections, checklist, done and outstanding activities, follow-ups and the acknowledgement box](docs/screenshots/handover-acknowledge.png) | ![An acknowledged, locked handover with an amendment waiting for acknowledgement](docs/screenshots/handover-amended.png) |
| **Acknowledging** a handover | A **locked** handover with an **amendment** |
| ![The new handover form with the warehouse template's sections and checklist](docs/screenshots/handover-new.png) | ![History search for "pallet" with status and priority badges](docs/screenshots/history.png) |
| **Writing** a handover from a template | **History** and search |
| ![Follow-ups of every team, overdue ones first](docs/screenshots/follow-ups.png) | ![Editing a template: text and checklist sections](docs/screenshots/admin-template.png) |
| **Follow-ups** | **Templates** (supervisors) |
| ![Audit log](docs/screenshots/admin-audit.png) | ![Integrations: API keys and webhooks](docs/screenshots/admin-integrations.png) |
| **Audit log** (administrators) | **Integrations** (administrators) |
| ![Dark theme: inbox](docs/screenshots/home-dark.png) | ![Dark theme: a handover to acknowledge](docs/screenshots/handover-dark.png) |
| **Dark theme**: inbox | **Dark theme**: acknowledging |
| ![Finnish user interface: inbox](docs/screenshots/home-fi.png) | ![Finnish user interface: a handover with an amendment](docs/screenshots/handover-fi.png) |
| **Finnish**: inbox | **Finnish**: a locked handover |

<img src="docs/screenshots/mobile-handover.png" alt="A handover on a phone" width="300"> <img src="docs/screenshots/follow-ups-fi-dark.png" alt="Follow-ups in Finnish in the dark theme" width="520">

## What it is not

Handover Log is a general record-keeping tool for ordinary business shifts: reception, warehouse, facilities,
cleaning, IT support and the like. It is **not a certified industrial safety, emergency or medical handover
system**, and it is not designed, tested or approved for patient handovers, process safety, alarm handling or any
use where a missing or late record could endanger people. Use the systems and procedures that your sector
requires for those.

It also does not plan shifts, track working hours or replace a ticketing system: it records what one shift hands
over to the next.

## Quick start

### Docker (recommended)

```bash
git clone https://github.com/JSP-IT/handover-log.git
cd handover-log
docker compose up -d
```

Open http://localhost:8080. On the first visit the application asks you to create the administrator account. Then
add teams and their work areas under **Administration → Teams**, people under **Users**, and adjust the
templates under **Templates**.

The database (`handover-log.db`) and the keys that protect the sign-in cookies and the webhook secrets are stored in
the `data` volume. The container runs as a non-root user in a minimal ("chiseled") image without a shell, and has a
health check.

Ready-made images for `linux/amd64` and `linux/arm64` are published with each release as
`ghcr.io/jsp-it/handover-log:<version>` (for example `0.4.5`, or `0.4` for the latest 0.4 release).

To use PostgreSQL instead of SQLite:

```bash
POSTGRES_PASSWORD=change-me docker compose -f compose.yaml -f compose.postgres.yaml up -d
```

### Sample data

To try the application with fictional data, start it with `SAMPLE_DATA=true`:

```bash
SAMPLE_DATA=true DEFAULT_LANGUAGE=en docker compose up -d
```

This adds three teams (Reception, Warehouse and Facilities) with work areas, two templates, an administrator, a
supervisor, six employees and a week of handovers: acknowledged ones, ones waiting for acknowledgement, open and
overdue follow-ups, a draft of the shift in progress and two amendments. Sign in as `admin@example.com`,
`supervisor@example.com` or `oliver@example.com` (a warehouse employee with a handover to acknowledge and an open
follow-up at any hour) with the password `demo-password`. The sample data is added only to an empty database; never
enable it in production.

### From a release

Every [release](https://github.com/JSP-IT/handover-log/releases) has self-contained packages for Linux (x64 and
Arm64), Windows (x64) and macOS (Apple silicon). They include the .NET runtime, so nothing else needs to be
installed. Check the download against `SHA256SUMS`, unpack it and run:

```bash
./HandoverLog --urls http://0.0.0.0:8080       # Windows: HandoverLog.exe --urls http://0.0.0.0:8080
```

The SQLite database is created in the working directory. Put the application behind a reverse proxy (Caddy, nginx,
IIS) that terminates HTTPS, and see [Configuration](#configuration). On Linux, the system ICU library (`libicu`) is
needed for the Finnish formats; it is installed on most distributions.

### From source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download), exactly the version in `global.json`.

```bash
dotnet run --project src/HandoverLog        # Development settings, with the sample data
```

## How a handover works

1. **Write.** *New handover* opens the team's template with the shift already filled in (it ended at the last
   quarter hour and lasted eight hours). Fill in the sections, tick the checklist, list what was done and what is
   still open, and add follow-ups with a person and a due date. Choose a **recipient**, or leave it to the whole
   team. *Save draft* keeps it to yourself; *Submit for acknowledgement* hands it over. Until it is acknowledged,
   the author can still correct it; every change is recorded.
2. **Acknowledge.** The handover appears in the recipient's (or the team's) inbox, and optionally in their email.
   They read it and press **I have read it and take over**, with an optional note. If the author changed the
   handover after it was opened, the acknowledgement is refused, so that nobody acknowledges a text they have not
   seen; if two people acknowledge at the same moment, one acknowledgement counts.
3. **Locked.** From now on the handover cannot be changed. If something was wrong or missing, the author (or a
   supervisor) adds an **amendment** with a reason; the original stays as it was, and the amendment waits for its
   own acknowledgement.
4. **Follow up.** Follow-ups live on after the handover: the team marks them done (with a note), reassigns them or
   cancels them, on the inbox, the handover or the *Follow-ups* page.
5. **Find it again.** *History* searches every handover; *Download PDF* and *Download CSV* give the same list as a
   report. The audit log shows every step with its time and person.

## Operating Modes and Deployment Options

Handover Log works on its own: it needs no other JSP-IT application, no single sign-on and no service on the internet.
By default it runs as a server with its own user accounts.

| Mode | Support | In this app |
| --- | --- | --- |
| Standalone | Supported | The default. Teams, templates, handovers and follow-ups are all in this one application. |
| Server | Supported | The only way it runs. The shift that leaves and the shift that comes use the same installation. |
| Local | Not supported | Handovers are never kept in the browser. On one's own computer it still runs as a server. |
| Offline | Not supported | A handover is written, read and acknowledged with a live connection to the server. |
| Isolated | Supported **from the next release** | `ISOLATED_MODE=true`: no connection leaves the application. Single sign-on, the suite features, email and webhooks are off; the whole handover workflow, reports and the [integration API](#integration-api-and-webhooks) work. |
| Headless | Not supported | There is no command-line tool. Other systems can create and read handovers through the integration API, but the server runs the same way. |
| Suite-integrated | Supported | Single sign-on, the dashboard's views and bell, equipment problems and follow-ups as tasks. |

| | |
| --- | --- |
| Needs a server | Yes: a container, or a package for Linux, Windows or macOS |
| Internet | Not needed to run; only for downloading the application, or when you set a provider, mail server or webhook receiver that is there |
| Local network | Browsers must reach the server; the server must reach other services only when you have set them |
| Sign-in | Own accounts with a password, [single sign-on](#single-sign-on-and-jsp-it-business-suite), or both; API keys for other systems |
| Where the data is | SQLite file `/data/handover-log.db` in the `data` volume, or your PostgreSQL database |
| Data this app owns | Handovers with their acknowledgements and amendments, follow-ups, teams, templates and the audit trail |
| Synchronization | None. The status of a follow-up sent as a task is asked when somebody looks at it |
| Backup and restore | [Copy the volume, or `pg_dump` and the volume](#backup-and-restore) |

### When something is not available

| Away | What happens |
| --- | --- |
| The application's server | Nobody can use the application: the server draws the pages. A browser that loses the connection says so and tries to connect again; what was typed but not saved can be lost. |
| The single sign-on provider | Nobody can start a new single sign-on session. Sessions that are open go on, and password sign-in works unless `AUTH_LOCAL_LOGIN=false`. |
| The suite's dashboard | No bell and no administrators' messages, and the link to the dashboard does not open. Everything else works. |
| Equipment Checkout | The problem stays on the handover with the reason and a *Try again* button. |
| Business Checklists or Employee Onboarding | The follow-up stays open and shows why it was not sent, or the last known status of its task. |
| The mail server | The handover is saved as usual; the message is not sent and not tried again. |
| A webhook receiver | The event is tried again for about a day, and the *Integrations* page shows the log. |

### Examples

**Alone, for one warehouse.** `docker compose up -d`, create the administrator, add the teams and people. New
handovers wait in each person's inbox, so email is not needed.

**In JSP-IT Business Suite.** The suite's Compose file sets everything. With your own provider and Equipment Checkout,
give the settings to this application's `compose.yaml`:

```bash
PUBLIC_URL=https://handovers.example.com OIDC_ISSUER=https://auth.example.com/realms/jsp-suite \
OIDC_CLIENT_SECRET=... SUITE_EQUIPMENT_URL=http://equipment:8080 docker compose up -d
```

**Isolated: no connections out, also when settings are left behind.**

```bash
ISOLATED_MODE=true docker compose up -d
```

No email or webhook is sent, and none is put in the queue, so turning the mode off sends no backlog. Webhook deliveries
that waited already when the mode was turned on stay as they are and go on when it is turned off.

The log names the settings that are ignored, never their values. Administrators see the badge *Isolated* on every page
and the reason in the settings. People sign in with the application's own passwords, also when
`AUTH_LOCAL_LOGIN=false`. If everybody has used single sign-on and no administrator has a password, the sign-in page
leads to the setup page, which asks for a code from the server's log (`docker compose logs app`). Give the administrator's
email address there: the person gets a password, keeps their data, and can give the others a password under **Users**.
The code changes at every start, and the page closes when an administrator can sign in.

**Limitations.** One organisation per installation. Emails that wait in memory are lost when the server restarts;
webhook deliveries are in the database and are not. Isolated mode is about the server's own connections: a person can
still open a link that leads elsewhere, and a system with an API key can still call this application. How the modes work
in the whole suite: [Operating modes](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/operating-modes.md).

## Integrations with other JSP-IT applications

Every integration is optional, and Handover Log works fully without them.

| Application | Integration | Data exchanged | Requirements |
| --- | --- | --- | --- |
| [Equipment Checkout](https://github.com/JSP-IT/equipment-checkout) 0.3.0 or later | [Reports broken or missing equipment](#equipment-problems-to-equipment-checkout) | Out: the problem, a note and a link to the handover. In: the equipment found by search, and the report's link | Single sign-on and `SUITE_EQUIPMENT_URL` here |
| [Business Checklists](https://github.com/JSP-IT/business-checklists), [Employee Onboarding](https://github.com/JSP-IT/employee-onboarding) | [Sends a follow-up as a task](#follow-ups-as-tasks-in-other-apps) | Out: the title, details, due date, person's email address and a link. In: the task's link and status | Single sign-on and `SUITE_TASK_URLS` here |
| [Business Calendar](https://github.com/JSP-IT/business-calendar), [Meeting Minutes](https://github.com/JSP-IT/meeting-minutes) | Shows the person's follow-ups among other dates | Out: the person's own open follow-ups by due day | Single sign-on here; `SUITE_AGENDA_URLS` in the other app |
| [Dashboard of the suite](https://github.com/JSP-IT/jsp-business-suite) | Summary, "Today", bell, example data, moving to another installation | Out: the person's numbers, handovers to acknowledge, follow-ups, and an administrator's export. In: example data and an import | Single sign-on and `PUBLIC_URL` here |
| Dashboard of the suite | [Bell and administrators' messages](#notifications-and-messages-in-the-suite) in the top bar | In: the number of unread notifications and the messages. Out: a dismissed message | Single sign-on and `SUITE_URL` here |
| Any other system | [Integration API and webhooks](#integration-api-and-webhooks), PDF and CSV files | Out: handovers, follow-ups, calendar and events. In: a handover, or a completed follow-up | An API key; a webhook address |

- **A cracked tablet.** The evening shift notes in the handover that a tablet's screen has cracked, finds the tablet in
  the card *Equipment problems* and reports it, taken out of use. Equipment Checkout stops lending it, and its report
  leads back to the handover.
- **A repair to arrange.** The morning shift reads "Order a check of the cold room door seal" and sends the follow-up to
  Business Checklists. When the checklist there is done, the follow-up here is marked done the next time somebody opens
  it.
- **What is due this week.** Business Calendar shows a person's follow-ups next to bookings and contract dates. It only
  reads them; a follow-up is changed here.

**Setting up.** [Single sign-on](#single-sign-on-and-jsp-it-business-suite) first, then the addresses in
[Configuration](#configuration). A feature without its address is hidden. In JSP-IT Business Suite all is set for you.

**Sign-in and roles.** Calls between the suite's applications are made with the signed-in person's own access token, so
each application applies the role that the person has there. API keys are only for the integration API.

**Who owns the data.** Handovers and follow-ups belong to Handover Log, equipment and its reports to Equipment
Checkout, and tasks to the application that got them. Each keeps only a link and the last known status of the other's
record. There is no shared database and no two-way synchronization.

**When the other end is away or isolated.** Nothing is lost: see
[When something is not available](#when-something-is-not-available). Sending again uses the same key, so it never makes
a second report or task. When this application is isolated, the buttons for the other applications are hidden, links
that were saved earlier stay, and the other applications say that they cannot reach Handover Log.

**Limitations.** A follow-up that is changed after sending is not sent again. No system outside the suite has been
tested with the API or the webhooks yet. Who uses whom in the whole suite:
[App connections](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/app-connections.md).

## Roles

| | Employee | Supervisor | Administrator |
| --- | --- | --- | --- |
| Write handovers for own teams; edit own until acknowledged | ✓ | ✓ (every team) | ✓ (every team) |
| Acknowledge handovers of own team (or addressed to them) | ✓ | ✓ (any) | ✓ (any) |
| See handovers and follow-ups | Own teams | Every team | Every team |
| Amend an acknowledged handover | Own | Any | Any |
| Work on follow-ups | Own teams' | Any | Any |
| Reports (PDF, CSV) | What they see | ✓ | ✓ |
| Manage teams, work areas and templates | | ✓ | ✓ |
| Manage users and settings, see the audit log, manage integrations | | | ✓ |

Nobody acknowledges their own handover. The rules are checked on the server for every action, not only hidden in
the user interface. An administrator cannot remove their own administrator rights, and the last active
administrator cannot be removed. Changing a user's role or deactivating them ends their sessions. With single
sign-on, the provider decides the roles; see [below](#single-sign-on-and-jsp-it-business-suite).

## Time zones

The organisation has a time zone (default `Europe/Helsinki`, in *Settings*), and a team can have its own, for
example a support team in another country. Shift times are entered and shown in the team's zone and stored in UTC;
reports and emails show them in the same zone. Daylight-saving changes are handled explicitly: a night shift
across the change lasts the hours it really lasted, a time that does not exist (03:00–03:59 on the last Sunday of
March in Finland) is refused, and a time that happens twice means its first occurrence. The integration API uses
UTC.

## Configuration

Settings come from `appsettings.json` or environment variables (`__` separates the levels, for example
`ConnectionStrings__Default`). The Compose file maps the most common ones to short variable names.

| Setting | Default | Meaning |
| --- | --- | --- |
| `Database__Provider` | `sqlite` | `sqlite` or `postgres`. |
| `ConnectionStrings__Default` | `Data Source=handover-log.db` | SQLite file (`/data/handover-log.db` in Docker), or a PostgreSQL connection string such as `Host=db;Database=handover_log;Username=…;Password=…`. |
| `Database__Migrate` | `true` | Apply database migrations at startup. |
| `App__DefaultLanguage` | `fi` | Language before sign-in and for new users: `fi` or `en`. |
| `Seed__SampleData` | `false` | Add the fictional sample data to an empty database. |
| `Security__SecureCookies` | `false` | Set to `true` when the application is served over HTTPS. |
| `Security__SessionMinutes` | `480` | Sign-in session length (sliding). |
| `Security__SignInAttemptsPerMinute` | `10` | Sign-in and setup form posts allowed per minute from one IP address. |
| `Security__TrustedProxies` | | Comma-separated IP addresses of reverse proxies whose `X-Forwarded-For` and `X-Forwarded-Proto` are trusted. |
| `Security__TrustedNetworks` | | Comma-separated address ranges (CIDR) of trusted reverse proxies, for example `172.16.0.0/12` for a container network. |
| `DataProtection__KeysPath` | (`/data/keys` in Docker) | Where the keys that protect the cookies and the webhook secrets are kept. Must persist across restarts. |
| `Webhooks__AllowPrivateNetworks` | `false` | Allow webhook endpoints in private networks (10/8, 172.16/12, 192.168/16, …), for a receiver inside your own network. Loopback and link-local addresses stay refused. |
| `Email__Host`, `Email__Port` | , `587` | SMTP server. Email is off while `Host` or `From` is empty. |
| `Email__Security` | `Auto` | `Auto`, `StartTls`, `SslOnConnect` or `None`. |
| `Email__Username`, `Email__Password` | | SMTP credentials, if the server needs them. |
| `Email__Password_FILE` | | A file that holds the SMTP password, such as a Docker secret, used when `Email__Password` is empty. It is read at the start and trimmed; a file that cannot be read stops the start. |
| `Email__From`, `Email__FromName` | | Sender of the notifications. Without a name it is *Handover Log*, or *Vuoronvaihto* for those who use Finnish. |
| `Email__AppUrl` | | Public address of the application, used for links in emails, and as `PUBLIC_URL` unless that is set. |
| `PUBLIC_URL` | (`Email__AppUrl`) | The address people use, for example `https://handovers.example.com`. Needed with `OIDC_ISSUER`; also the base of the `url` fields of the API and the webhooks. |
| `ISOLATED_MODE` | `false` | `true`: the application opens no outbound connections at all, whatever the other settings say (single sign-on, the suite features, email and webhooks are off). Any other value than `true` or `false` stops the start. See [Operating Modes](#operating-modes-and-deployment-options). |
| `OIDC_ISSUER` | | Single sign-on provider, for example `https://auth.example.com/realms/jsp-suite`. Turns single sign-on on. |
| `OIDC_CLIENT_ID` | `handover-log` | The application's client id at the provider. |
| `OIDC_CLIENT_SECRET` | | The client secret (or `OIDC_CLIENT_SECRET_FILE`, a file that holds it). |
| `OIDC_PROVIDER_NAME` | | Name on the sign-in button. |
| `AUTH_LOCAL_LOGIN` | `true` | `false` turns off password sign-in, the setup page and password changes when single sign-on is on. |
| `SUITE_URL` | | Address of the JSP-IT Business Suite dashboard, linked first in the header at every screen width. With single sign-on, the header also gets the suite bar; see [below](#notifications-and-messages-in-the-suite). |
| `SUITE_INTERNAL_URL` | (`SUITE_URL`) | The dashboard's internal address for the suite bar's calls from the server, for example `http://portal:8080`. |
| `SUITE_EQUIPMENT_URL` | | Internal address of Equipment Checkout (0.3.0 or later), for example `http://equipment:8080`. With single sign-on, a handover's page then reports broken and missing equipment there; see [below](#equipment-problems-to-equipment-checkout). |
| `SUITE_TASK_URLS` | | Internal addresses of the apps that take tasks, separated by commas, for example `http://checklists:3000,http://onboarding:8080`. With single sign-on, an open follow-up can then be sent as a task to Business Checklists or Employee Onboarding; see [below](#follow-ups-as-tasks-in-other-apps). |

In the application, *Administration → Settings* holds the organisation name, its time zone and the retention
periods.

### SQLite or PostgreSQL

SQLite is the default and needs nothing else: one file, with write-ahead logging, fine for a team of tens of
people. PostgreSQL (tested with version 18) suits a larger organisation or an existing database server: set
`Database__Provider=postgres` and `ConnectionStrings__Default`, or use `compose.postgres.yaml`. Both have their own
migrations, applied at startup, and the whole test suite runs on both. The rules that lock acknowledged handovers
and the audit trail are database triggers on both.

Behind a reverse proxy with HTTPS, set `Security__SecureCookies=true` and `Security__TrustedProxies` to the proxy's
address (or `Security__TrustedNetworks` to its network).

## Single sign-on and JSP-IT Business Suite

The application can sign people in through an OpenID Connect provider such as Keycloak, Microsoft Entra ID or any
other standard provider. Register it at the provider as a confidential client with:

- redirect URI `PUBLIC_URL/auth/oidc/callback`, post-logout redirect URI `PUBLIC_URL/`;
- PKCE (`S256`) and the scopes `openid profile email`;
- the person's roles for the client in the claim `resource_access.<client id>.roles` (Keycloak's client roles):
  `employee`, `supervisor` or `admin`. With several roles the most privileged one counts.

Then set `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` and `PUBLIC_URL`. The sign-in page gets a single
sign-on button.

- **People and roles.** At each sign-in the application finds the person's user by the provider's subject, or
  links an existing user with the same email address if the provider has verified it, or creates a new user. The
  name, email address and role come from the provider at every sign-in. A person without any of the roles gets no
  access, and a user deactivated in the application stays out.
- **Single sign-on only.** With `AUTH_LOCAL_LOGIN=false` there is no password sign-in and no setup page; people
  and roles are managed at the provider.
- **Signing out elsewhere** ends the application's session too: OpenID Connect Back-Channel Logout. Set the client's
  back-channel logout URL at the provider to `/auth/oidc/backchannel-logout` at an address of the application that the
  provider reaches, for example `http://handovers:8080/auth/oidc/backchannel-logout`, and have the session id (`sid`) sent
  with it. When the person signs out, or an administrator ends their session at the provider, the application refuses the
  cookies of that session at once, and a page that is open ends within a minute. Other browsers and password sessions go
  on. The application remembers an ended session for at least 30 days and at least as long as its cookies live. If it does not answer
  when the provider calls, its session lasts until it expires. Without single sign-on the address answers 404.
- **Suite endpoints.** With single sign-on on, the application implements integration contract 1 of
  [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md): a dashboard
  summary (handovers to acknowledge, the person's open and overdue follow-ups, drafts), the "Today" feed and the
  agenda (follow-ups due, handovers to acknowledge, acknowledgements and amendments), the notifications of the
  dashboard's bell, removable demo data, and an export and import of all the data for moving to another
  installation. They accept only the provider's access
  tokens for the application's client; see [docs/api.md](docs/api.md#jsp-it-business-suite-endpoints). They are
  covered by automated tests against the contract with a simulated provider.

### Notifications and messages in the suite

With single sign-on and `SUITE_URL`, Handover Log takes part in the suite dashboard's notifications (JSP-IT Business
Suite 0.11.0 or later):

- **Notifications endpoint.** `GET /api/suite/notifications` tells the dashboard's bell what waits for the person:
  handovers to acknowledge (to them, or to their team when there is no recipient), amendments to handovers they
  acknowledged or received, follow-ups given to them by someone else, and their open follow-ups that are due soon
  (from the day before the due day) or late (from the day after it, in the team's time zone). Only teams the person
  sees count, and nothing they did themselves. The dashboard keeps what has been read or dismissed.
- **Suite bar.** The top bar shows a bell with the number of unread
  notifications; it opens the dashboard's notification panel. The administrators' messages appear as notices under
  the top bar, with *Read more* and *Dismiss*, which hides the message in every app. Handover Log asks the dashboard
  from its server after the page has appeared (`SUITE_INTERNAL_URL`, or `SUITE_URL` without it), with the person's own
  access token, which stays on the server; the answer is kept for a minute and refreshed every five minutes while the
  page is open. When the dashboard is down, slow (3-second limit) or the session has no token (a password sign-in, or
  a session from before a restart), there is no bell and no notice, and everything else works as before.
- **One language.** Handover Log is in the language the person has chosen in the suite. The dashboard's link
  (`/auth/oidc/login?next=...&lang=fi`) decides the first page, and a page opened in another way follows the `language`
  of the suite bar: it is saved for the person and the page is loaded again once, unless the person has already typed
  something (then the next page is in the new language). FI/EN in the top bar changes the language here at once and
  tells the dashboard (`PUT /api/suite-bar/language`, at most 3 seconds), so that the other apps follow; if that fails,
  the session keeps its own language. An administrator who changes another person's language changes it only here.

### Equipment problems to Equipment Checkout

In a suite installation, Handover Log can report a broken or missing item noted in a handover to
[Equipment Checkout](https://github.com/JSP-IT/equipment-checkout). It needs single sign-on, Equipment Checkout
**0.3.0 or later**, and `SUITE_EQUIPMENT_URL` set to Equipment Checkout's internal address (for example
`http://equipment:8080` in the suite's Compose file). Without the setting the feature is hidden and Handover Log
works fully on its own.

- A handover's page gets an *Equipment problems* card: find the item, choose *broken* or *missing*, write a note,
  tick *Take out of use in Equipment Checkout* if it must not be lent, and report. Anyone who can open a submitted
  handover may report, also after it has been acknowledged; the report is in the handover's audit trail.
- The call is made from the server as the signed-in person, with their own access token, so Equipment Checkout
  applies their own role there (`user` or `admin` may report). The tokens stay in the server's memory, refreshed
  shortly before they expire and discarded at sign-out; after a restart the person signs in again before reporting.
- The problem is stored first and then reported with `Idempotency-Key: handover-log:equipment-problem:<uid>`. The
  handover links to the item and to the report there, and the report links back to the handover. When Equipment
  Checkout cannot be reached (5-second limit), refuses the report (its own message is shown) or needs a new sign-in,
  the problem stays with the reason and a *Try again* button that sends the same report. An older Equipment
  Checkout answers that it does not offer the report.
- The suite export and import keep the problems (`equipmentProblems`), and `urlRewrites` move their addresses. The
  demo data has no equipment problems: a linked problem needs a report that exists in Equipment Checkout.

### Follow-ups as tasks in other apps

In a suite installation, an open follow-up can be sent as a task to
[Business Checklists](https://github.com/JSP-IT/business-checklists) (a new one-off checklist) or to an onboarding
in progress in [Employee Onboarding](https://github.com/JSP-IT/employee-onboarding), and its status comes back. It
needs single sign-on, apps that offer the suite's task endpoints, and `SUITE_TASK_URLS` set to their internal
addresses (for example `http://checklists:3000,http://onboarding:8080` in the suite's Compose file). Without the
setting the button is hidden and Handover Log works fully on its own.

- *Send as a task* on an open follow-up lists where the task can go in each app, as the signed-in person sees it
  there. Anyone who may work on the follow-up may send it; the task gets the follow-up's title, details, due date
  and person (by email address), and a link back to the handover. The sending is in the handover's audit trail.
- The call is made from the server as the signed-in person, with their own access token, so each app applies their
  own role there. The follow-up is sent with `Idempotency-Key: handover-log:followup:<id>:<app>`: sending it again to
  the same app gives the same task there, not a second one.
- The follow-up then shows "Sent as a task to *app*: *title*", with a link to the task and its status (open, done
  or cancelled). The status is asked when someone opens the handover or the follow-up list, at most once a minute
  per task. When the task is done, the follow-up is marked done, once, in the name of the other app; a person who
  opens it again keeps it open. A cancelled task only shows its status.
- When an app cannot be reached (5-second limit), refuses (no role there) or needs a new sign-in, the follow-up shows
  why and nothing changes; sending can be tried again.
- The suite export and import keep the links (`tasks` of a follow-up), and `urlRewrites` move their addresses. The
  demo data has no sent follow-ups: a link needs a task that exists in the other app.

## Integration API and webhooks

Other systems can work with handovers through a versioned API under `/api/v1`, described in OpenAPI 3.1 at
`/api/v1/openapi.json` and in [docs/api.md](docs/api.md):

- **Checklist apps** create a submitted handover from a completed checklist run (`POST /api/v1/handovers`, with
  `Idempotency-Key` for safe retries), read follow-ups and mark them done.
- **Business calendars** read the shifts and follow-up due dates of a range of days (`GET /api/v1/calendar`) with
  stable ids.
- Teams, templates and the handover history are readable with paging.

Callers authenticate with an **API key** that an administrator creates under *Administration → Integrations* (read
or read and write; shown once, stored only as a hash), or, with single sign-on, with a person's access token.
**Webhooks** are off until an administrator adds an endpoint: then signed CloudEvents
(`handover.submitted`, `handover.acknowledged`, `handover.amended`, `followup.assigned`, `followup.completed`) are
delivered with [Standard Webhooks](https://www.standardwebhooks.com/) signatures, retried for about a day and
logged for 30 days. The API and the events carry no names or email addresses of people. The event schemas are in
[docs/events](docs/events/).

Handovers and follow-ups carry a `version`, sent as `ETag`; completing a follow-up accepts `If-Match` and answers
`412 version_mismatch` when someone changed it in between. The API, the events and the suite endpoints follow the
JSP-IT interoperability standard; see [below](#interoperability) for what is covered and by which tests. No other
application has been connected to the API yet.

## Interoperability

Handover Log adopts areas 1–10 of the
[JSP-IT application interoperability standard](https://github.com/JSP-IT-Solutions-Group/.github/blob/main/docs/interoperability/README.md),
version **1.0.0**:

- **API:** the OpenAPI 3.1 document [docs/openapi.json](docs/openapi.json), served at `/api/v1/openapi.json`, and
  [docs/api.md](docs/api.md).
- **Events:** the list of event types in [docs/api.md](docs/api.md#webhook-events), and a JSON Schema of each type
  and its `data` in [docs/events](docs/events/).
- The copies of the standard's schemas and lint rules that the tests use are in
  [tests/HandoverLog.Tests/Interoperability](tests/HandoverLog.Tests/Interoperability/).

| Area | In Handover Log | Tests |
| --- | --- | --- |
| 1. Independent deployment | Its own SQLite or PostgreSQL database; works fully with every integration setting empty, and with `ISOLATED_MODE=true` nothing leaves it; settings from environment variables, secrets also from files (`OIDC_CLIENT_SECRET_FILE`, `Email__Password_FILE`); `linux/amd64` and `linux/arm64` images with OCI labels. It calls another app only with `SUITE_EQUIPMENT_URL` (Equipment Checkout, with a time limit and nothing lost when it is down), `SUITE_TASK_URLS` (Business Checklists and Employee Onboarding, likewise) and, for the suite bar, the dashboard with `SUITE_URL` (3-second limit, no bar when it is down); webhooks are sent in the background. | `SingleSignOnWithPasswordsTests.Without_an_issuer_the_app_behaves_as_before`, `SuiteSettingsTests`, `IsolatedModeTests`, `SuiteBarTests`, `EmailSettingsTests`, `WebhookDeliveryTests.Nothing_is_queued_or_sent_without_an_enabled_endpoint`, and the Docker job of CI |
| 2. Versioned REST APIs and OpenAPI | `/api/v1` described in OpenAPI 3.1; errors with `error` and `message` (on `/api/suite` too); `{"items", "nextCursor"}` lists; `ETag`, and `If-Match` with `412 version_mismatch`; `Cache-Control: no-store`; unknown request fields ignored. | `ApiTests`, `OpenApiExampleTests` (every example of the document against its schema), `SuiteEndpointTests`, and the CI step that lints the document with vacuum and the standard's ruleset |
| 3. Identifiers | App id `handover-log`; a random installation id created at the first start; UUIDs for resources and events; people matched by email in an import. | `InteroperabilityTests` (`id`, `source`, `type` and `subject` against `common.schema.json`), `SuiteExportDataTests` (ids kept in a round trip) |
| 4. Optional OpenID Connect | Authorization code flow with PKCE, `state` and `nonce`; linking by `sub`, then by verified email; bearer tokens for the API with the person's own permissions; `AUTH_LOCAL_LOGIN`. | `SingleSignOnTests`, `SsoLinkingTests`, `SsoIdentityTests`, `SuiteSettingsTests` |
| 5. Events and webhooks | CloudEvents 1.0 (`fi.jsp-it.handover-log.<entity>.<action>.v1`) with Standard Webhooks signatures; off by default; retries for about a day; a delivery log. | `InteroperabilityTests` (every emitted event against the standard's `event.schema.json` and its type's schema), `WebhookSignatureTests` (the standard's test vectors), `WebhookDeliveryTests`, `EventSchemaTests` |
| 6. Idempotency and retries | `Idempotency-Key` on both `POST` endpoints, per caller, with a fingerprint of the method, path and body; `Idempotent-Replayed: true` on a repeat. An equipment problem is reported to Equipment Checkout with a key of its own, and *Try again* sends the same key and body; a follow-up is sent as a task with `handover-log:followup:<id>:<app>`. | `ApiTests.A_checklist_app_creates_a_handover_once_per_idempotency_key`, `ApiTests.Requests_at_the_same_moment_with_one_key_create_one_handover`, `IdempotencyStoreTests`, `FollowUpTaskTests.Sending_again_to_the_same_app_gives_the_same_task_and_another_app_gets_its_own` |
| 7. Data import and export | The whole installation as `handover-log-suite-export` (`formatVersion` 1) through the suite endpoints; each person's data as JSON; CSV files in each language's convention; PDF only for reading. | `SuiteExportDataTests`, `SuiteEndpointTests.The_suite_moves_the_data_to_an_empty_app`, `HttpTests.Personal_data_export_contains_only_the_signed_in_user`, `ReportTests` |
| 8. Finnish and English | Every page, email, PDF, CSV heading and API message in both; the page's `lang` follows its language; dates and numbers with the platform's locale data. | `LocalizationTests` (the keys of both languages), `HttpTests.The_signed_in_users_language_wins_over_the_browsers`, `ReportTests`, and the Finnish messages checked in `ApiTests` and `SuiteEndpointTests` |
| 9. Accessibility and user interface | The standard's target WCAG 2.2 AA, in the light and dark themes; the link to the suite with `SUITE_URL`, and the suite bar's bell (its count in words for screen readers) and notices (the severity in words, the app's own notice colours); a translated explanation for a person without access. | `SingleSignOnTests.People_without_access_are_refused_with_a_translated_page_and_no_session`; `scripts/screenshots.mjs` checks the main pages with axe-core (WCAG 2.1 A and AA rules, both themes), run before a release, not in CI |
| 10. Security, privacy and tenant isolation | One organisation per installation (no tenants); permissions checked on the server for every request; webhook addresses checked against server-side request forgery; keys hashed and secrets encrypted, never logged or exported; retention periods. | `PermissionTests`, `ProtectionTests`, `HttpTests` (security headers, cookies, CSRF), `WebhookSignatureTests.Only_https_addresses_of_allowed_networks_are_accepted`, `WebhookDeliveryTests.Keys_and_secrets_are_shown_once_and_never_stored_exported_or_audited_in_plain_text`, `RetentionTests` |

Limits: the examples of the OpenAPI document are validated against its schemas, but the answers of the running app
are checked field by field in `ApiTests`, not against those schemas. No other application has been connected to
the API or the webhooks yet. The accessibility check is automated, not an audit.

## Privacy and retention

Handover Log stores what handovers need: users' names, email addresses, roles, language and password hashes; the
handovers, their follow-ups, amendments and equipment problems, and who wrote, acknowledged, completed and reported
them, and the links to the tasks that follow-ups were sent as. With `SUITE_URL`, `SUITE_EQUIPMENT_URL` or
`SUITE_TASK_URLS`, the single sign-on tokens of a session are held in the server's memory only, for as long as the
session lasts.

- **Minimal data:** there are no fields for phone numbers, addresses or other personal details, and the forms ask
  writers not to record sensitive personal data. Logs contain ids and counts, never handover text, names or email
  addresses. The API, webhooks and emails carry no handover notes.
- **Retention:** once a day, handovers whose shift ended longer ago than the retention period (default 730 days,
  30–3650) are deleted with their sections, activities, follow-ups, amendments and equipment problems, unless they
  still have open follow-ups; audit entries are deleted after their own period (default 1095 days). Webhook deliveries are kept for
  30 days and idempotency keys for a day. Set the periods under *Administration → Settings*.
- **Access and portability:** each user can download their data as JSON in *My account*; administrators can do
  the same for any user. With single sign-on, the suite export moves all the data to another installation.
- **Deletion:** a user who appears in no handover can be deleted; others are deactivated (they can no longer sign
  in), and can be deleted once retention has removed their records.
- **No external services:** no analytics, fonts or scripts from other servers. Email goes only through the SMTP
  server you configure; webhooks only to the endpoints an administrator adds.

## Security

- Every page except sign-in, first-run setup and the health check requires signing in. Administration pages
  require the supervisor or administrator role (HTTP 403 otherwise).
- Passwords are hashed with ASP.NET Core Identity's PBKDF2 hasher and must be at least 10 characters. After five
  failed sign-ins the account is locked for 15 minutes; sign-in and setup are rate limited per IP address.
- Sessions use an encrypted `HttpOnly`, `SameSite=Strict` cookie (`Lax` with single sign-on). Changing the
  password or role, or deactivating an account, ends its other sessions, also in open browser tabs. Signing out at the
  single sign-on provider ends the sessions that came from there.
- Forms are protected against cross-site request forgery; every input is validated on the server. A strict
  Content Security Policy (no inline scripts or styles), `X-Frame-Options: DENY` and other security headers are
  sent with every response, and signed-in pages and reports are not cached.
- Acknowledged handovers, amendments and the audit trail are protected by database triggers, also against changes
  that bypass the application.
- API keys and webhook secrets are random 256-bit values shown once; keys are stored as SHA-256 hashes, secrets
  encrypted with ASP.NET Core Data Protection. Webhooks go only to `https` addresses, never to loopback, link-local
  or (by default) private networks, and do not follow redirects.
- See [SECURITY.md](SECURITY.md) for reporting vulnerabilities.

## Backup and restore

**SQLite (Docker):** stop the application and copy the volume, or take a copy while it runs:

```bash
docker compose stop app
docker run --rm -v handover-log_data:/data -v "$PWD":/backup alpine tar czf /backup/handover-log-data.tar.gz -C /data .
docker compose start app
```

Restore by extracting the archive into an empty volume and starting the application. Keep the `keys` folder with
the database: without it, people need to sign in again, and webhook endpoints need a new secret (*New secret* on
the Integrations page).

**PostgreSQL:** back up the database with `pg_dump` and restore it with `pg_restore` as usual, and back up the
`data` volume (the keys) too:

```bash
docker compose -f compose.yaml -f compose.postgres.yaml exec db pg_dump -U handover_log -Fc handover_log > handover-log.dump
```

Test a restore now and then. A restored database is migrated to the current version at startup.

## Architecture

- **ASP.NET Core 10 and Blazor** (interactive server rendering) in one process; sign-in pages are plain
  server-rendered forms. No JavaScript framework; the only scripts are Blazor's own.
- **Entity Framework Core 10** with SQLite or PostgreSQL. Each database has its own migrations
  (`src/HandoverLog/Migrations`), applied at startup; `Data/Triggers.cs` holds the locking triggers.
- `Handovers/HandoverService.cs` enforces every rule of the workflow; `Handovers/Actor.cs` the permissions;
  `Handovers/ZoneClock.cs` converts between local time and UTC.
- `Reports/` writes the PDFs (with [PDFsharp-MigraDoc](https://www.pdfsharp.com/)) and the CSV files;
  `Email/EmailNotifier.cs` sends notifications in the background with [MailKit](https://github.com/jstedfast/MailKit).
- `Integration/` has the `/api/v1` endpoints, API keys, idempotency, and the webhook outbox and dispatcher;
  `Suite/` has single sign-on and the JSP-IT Business Suite endpoints.
- Texts are in `Localization/fi.json` and `en.json`; a test checks that both languages have the same keys.

## Development

```bash
dotnet build                                   # warnings are errors; analyzers and code style are enforced
dotnet format --verify-no-changes
dotnet test --solution HandoverLog.slnx        # SQLite
HL_TEST_PROVIDER=postgres HL_TEST_POSTGRES="Host=localhost;Port=55433;Username=postgres;Password=…" \
  dotnet test --solution HandoverLog.slnx      # PostgreSQL (each test creates and drops its own database)
dotnet run scripts/check-licenses.cs           # licences of all NuGet packages
```

The tests cover the permissions, acknowledgement and its races, amendments, the database locks, time zones and
daylight saving, concurrency, both languages, the PDF and CSV reports, email, retention, single sign-on, the suite
endpoints, the API and the webhooks. `scripts/screenshots.mjs` takes the screenshots from two sample-data
containers and checks the pages with axe-core (WCAG 2.1 AA, including contrast) in the light and dark themes.

After changing the data model, add a migration for both databases:

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/HandoverLog --context SqliteHandoverDbContext --output-dir Migrations/Sqlite
dotnet ef migrations add <Name> --project src/HandoverLog --context PostgresHandoverDbContext --output-dir Migrations/Postgres
```

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE) © 2026 JSP-IT. The licences of the dependencies, and of the Lato font embedded in the PDF reports
(SIL Open Font License), are listed in [docs/dependency-licenses.md](docs/dependency-licenses.md).

Handover Log is also offered as the JSP-Product™ solution JSP-HandoverLog™.
