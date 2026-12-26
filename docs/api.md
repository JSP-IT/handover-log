# Handover Log integration API and webhooks

Handover Log has two kinds of machine interfaces:

- the **versioned integration API** under `/api/v1`, for checklist apps, business calendars and other systems, with
  optional **webhook events**; this page describes them, and the OpenAPI 3.1 document
  ([`openapi.json`](openapi.json), served at `/api/v1/openapi.json`) is their exact reference;
- the **JSP-IT Business Suite endpoints** under `/api/suite`, which exist only with single sign-on (see the end of
  this page).

Both follow the [JSP-IT application interoperability standard](https://github.com/JSP-IT-Solutions-Group/.github/blob/main/docs/interoperability/README.md)
1.0.0 (see the README's *Interoperability* section for the areas and their tests). Nothing in this page needs
another JSP-IT app: any system that speaks HTTPS and JSON can use the API.

## Authentication

Every request except `GET /api/v1/openapi.json` needs `Authorization: Bearer <token>`, where the token is one of:

- **An API key.** An administrator creates it on *Administration → Integrations*, with read access or read and write
  access. The key (`hlk_…`) is shown once; the app stores only its SHA-256 hash. A key sees every team, and what it
  creates is recorded in the audit trail as "API key: *name*". Revoking a key takes effect at once.
- **A person's access token**, when single sign-on is configured (`OIDC_ISSUER`): a signed token of the identity
  provider whose audience contains the app's client id. The person has exactly their own permissions: an employee
  sees only the teams they belong to.

Without a valid token the answer is `401` with `WWW-Authenticate: Bearer`. A read-only key that tries to change
something gets `403 insufficient_scope`.

## Conventions

- JSON in UTF-8 with camelCase field names. Unknown request fields are ignored; clients must ignore unknown response
  fields too, because new ones can be added within `v1`.
- Ids are UUIDs that never change. The `url` fields point to the app's pages for people and need `PUBLIC_URL`.
- Timestamps are RFC 3339 in UTC (`2027-03-22T04:00:00Z`); days are `YYYY-MM-DD`.
- Lists are `{"items": [...], "nextCursor": "..."}`. Pass `nextCursor` back as `cursor`; it is `null` on the last
  page. `limit` is 1 to 100 (50 by default). The order is stable, so paging never skips or repeats an item.
- Errors are `{"error": "<code>", "message": "<text>", "detail": "<optional>"}`. The code is stable and never
  translated; the message follows `Accept-Language` (`fi` or `en`).
- Every answer has `Cache-Control: no-store`.
- **No personal data.** The representations carry no names, email addresses or free-text notes of people: who
  wrote, acknowledged or completed something is not included, only whether and when. Handover content (titles,
  sections, activities) is included, so write it as the team's working notes, not as notes about people.

## Endpoints

| Method and path | Access | What it does |
| --- | --- | --- |
| `GET /api/v1/openapi.json` | none | The OpenAPI 3.1 document |
| `GET /api/v1/teams` | read | Teams with their time zones and work areas |
| `GET /api/v1/templates` | read | Active handover templates and their sections |
| `GET /api/v1/handovers` | read | Handovers, latest shift end first; filters `team`, `status`, `from`, `to`, `q` |
| `GET /api/v1/handovers/{id}` | read | One handover with its sections, activities, follow-ups and amendments |
| `POST /api/v1/handovers` | write | Creates and submits a handover, for example from a completed checklist run |
| `GET /api/v1/follow-ups` | read | Follow-ups, open ones by default; filters `team`, `status`, `dueBy` |
| `POST /api/v1/follow-ups/{id}/complete` | write | Marks a follow-up done, with an optional note |
| `GET /api/v1/calendar` | read | Shifts and follow-up due days of up to 92 days, for business calendars |

### A checklist app hands over a completed run

```bash
curl -X POST https://handovers.example.com/api/v1/handovers \
  -H "Authorization: Bearer $HANDOVER_LOG_KEY" \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: checklists:run:7" \
  -d '{
        "team": "3f0c1d5e-0b51-4b38-9a1d-6f6b8a2f4c11",
        "title": "Closing round",
        "shiftStart": "2027-03-22T14:00:00Z",
        "shiftEnd": "2027-03-22T22:00:00Z",
        "priority": "high",
        "sections": [
          { "title": "Closing round", "kind": "checklist",
            "items": [ { "label": "Doors locked", "checked": true }, { "label": "Alarm armed", "checked": false } ] }
        ],
        "followUps": [ { "title": "Arm the alarm", "dueDate": "2027-03-23", "priority": "high" } ],
        "source": { "app": "business-checklists", "title": "Checklists", "url": "https://checklists.example.com/runs/7" }
      }'
```

The answer is `201 Created` with a `Location` header and the handover. It is submitted at once, so the next shift
sees it and acknowledges it in the app like any other; once acknowledged it cannot be changed, only amended.
With an API key the handover has no author: `source.title` (or the key's name) is shown instead. Follow-ups created
through the API belong to the whole team (no assignee). The shift may not start more than a day from now, and lasts at most 31 days.

### A business calendar reads a month

```bash
curl -H "Authorization: Bearer $HANDOVER_LOG_KEY" \
  "https://handovers.example.com/api/v1/calendar?from=2027-03-01&to=2027-03-31&tz=Europe/Helsinki"
```

Items of kind `shift` have `start` and `end`; items of kind `followup_due` have a `date`. Their `id`
(`handover:<uuid>` or `followup:<uuid>`) is stable, so a calendar can update its copy instead of duplicating it.

## Idempotent writes

The two `POST` endpoints accept an `Idempotency-Key` header. A value that does not match `^[A-Za-z0-9_.:-]{1,80}$`
answers `400 idempotency_key_invalid`.

- **Scope: the caller.** Keys are kept per caller: each API key, and each person with an access token, has keys of
  its own, so two callers never meet each other's keys. The key is not scoped to the endpoint.
- **Fingerprint: method, path and body.** With the key the app stores the SHA-256 of the method, the path (without
  the query string) and the exact bytes of the body. So the same key with another request answers
  `422 idempotency_key_reused`: another body (also the same JSON with other spacing), another endpoint, or the same
  endpoint for another follow-up. Use a new key for every operation.
- **Repeat.** The same key with the same method, path and body answers what the first request answered, with the
  header `Idempotent-Replayed: true`, without doing the work again. A `201 Created` is replayed as `200` (with the
  same body and `ETag`, without `Location`); other answers, also refusals such as `400`, `404` or `412`, are replayed
  with their own status.
- **Still running.** A key whose first request has not finished answers `409 idempotency_key_in_use`; retry after a
  moment. Two requests with one key at the same moment do the work once.
- **Failures.** If the first request fails on the server (a `5xx`), the key is forgotten at once, so a retry does
  the work. Requests refused before the key is looked at store nothing: `401`, `403`, a body over 1 MB (`413`) and
  an invalid key.
- **Lifetime.** A key is kept for 24 hours from its first request; after that the same key starts a new request.

Derive the key from the source record (such as `checklists:run:<run id>`) so that a retry after a restart is still
safe. Completing a follow-up that is already done answers `200` without a key too.

## Versions and concurrent changes

Handovers and follow-ups have a `version`, an integer that starts at 1 and grows with every change (an
acknowledgement, an amendment, a completed follow-up). The answers about one resource also send it as an entity
tag, `ETag: "<version>"`: `GET /api/v1/handovers/{id}`, the handover created by `POST /api/v1/handovers` and the
follow-up answered by `POST /api/v1/follow-ups/{id}/complete` (also when they are replayed). Lists carry the
`version` of each item in the body only.

`POST /api/v1/follow-ups/{id}/complete` accepts `If-Match` with the tag that was read, such as `If-Match: "2"`, a
list of tags, or `*` for any version. If the follow-up's current version is not among them, the answer is
`412 version_mismatch` and nothing changes: read the follow-up again and decide. The comparison is strong, as HTTP
requires for `If-Match`: a weak tag (`W/"2"`) or a version without quotes never matches. Without `If-Match` the
request works as before. `If-Match` is not used when a handover is created, because there is nothing to compare yet.

## Error codes

| Status | Codes |
| --- | --- |
| 400 | `validation`, `invalid_json`, `idempotency_key_invalid`, and the rules of handovers such as `team`, `title`, `shift`, `shift_future`, `work_area` |
| 401 | `unauthorized`, `invalid_token` |
| 403 | `insufficient_scope`, `forbidden` (also a person without access to the app) |
| 404 | `not_found` (also for what the caller may not see) |
| 409 | `conflict`, `followup_closed`, `idempotency_key_in_use` |
| 412 | `version_mismatch` (`If-Match` does not match the current version) |
| 413 | `too_large` (bodies over 1 MB) |
| 422 | `idempotency_key_reused` |
| 503 | `unavailable` (the identity provider cannot be reached to check a token) |

## Webhook events

Webhooks are **off by default**. An administrator adds an endpoint on *Administration → Integrations* and chooses
its events; only then does anything leave the app. Each event is a
[CloudEvents 1.0](https://github.com/cloudevents/spec/blob/v1.0.2/cloudevents/spec.md) event in JSON structured mode,
`POST`ed with `Content-Type: application/cloudevents+json`.

| Type | Subject | When |
| --- | --- | --- |
| `fi.jsp-it.handover-log.handover.submitted.v1` | handover id | A handover is submitted, in the app or through the API |
| `fi.jsp-it.handover-log.handover.acknowledged.v1` | handover id | The receiving shift acknowledges it |
| `fi.jsp-it.handover-log.handover.amended.v1` | amendment id | The author amends an acknowledged handover |
| `fi.jsp-it.handover-log.followup.assigned.v1` | follow-up id | A follow-up is given to a person |
| `fi.jsp-it.handover-log.followup.completed.v1` | follow-up id | A follow-up is marked done |
| `fi.jsp-it.handover-log.webhook.test.v1` | endpoint id | An administrator presses *Send a test event* |

`source` is `urn:jsp-it:handover-log:<installation id>`. `data` holds `handover` (the handover without its
content), `followUp` and `amendment` (or `null`), as described by the JSON Schemas (2020-12) in
[`events/`](events/). Like the API, events name no people. To get the content, read the handover through the API.

### Delivery

Deliveries follow [Standard Webhooks](https://github.com/standard-webhooks/standard-webhooks/blob/main/spec/standard-webhooks.md):

- headers `webhook-id` (the event id, the same on every retry), `webhook-timestamp` (seconds since the Unix epoch)
  and `webhook-signature`: `v1,` followed by the base64 of HMAC-SHA256 over `<webhook-id>.<webhook-timestamp>.<body>`,
  with the endpoint's secret. The secret is shown once, as `whsec_` followed by the base64 of 32 random bytes; the
  key is those bytes. *New secret* replaces it at once.
- HTTPS only, 10 seconds per attempt, redirects are not followed. Addresses in private, loopback and link-local
  networks are refused (also when a host name resolves to them), unless `Webhooks__AllowPrivateNetworks=true`
  allows private networks for an endpoint inside your own network.
- A `2xx` answer is a delivery. A `5xx` answer, a timeout or a connection failure is retried after about 5 s,
  1 min, 5 min, 30 min, 2 h, 6 h and 15 h (each ±20 %), so for about a day; then the delivery has failed. Other
  answers are not retried. `410 Gone` turns the endpoint off and cancels what was waiting for it.
- Events are delivered at least once and in no guaranteed order. Deduplicate on `webhook-id`; compare `time` or read
  the current state when order matters.
- The delivery log on the Integrations page shows every delivery of the last 30 days: time, event type, status,
  attempts and the last answer, never the secret.

### Verifying a delivery

```js
import crypto from "node:crypto";

// secret: the "whsec_..." value shown when the endpoint was created.
function verify(secret, headers, rawBody) {
  const key = Buffer.from(secret.replace(/^whsec_/, ""), "base64");
  const id = headers["webhook-id"], timestamp = headers["webhook-timestamp"];
  if (Math.abs(Date.now() / 1000 - Number(timestamp)) > 300) return false; // older than 5 minutes
  const expected = crypto.createHmac("sha256", key).update(`${id}.${timestamp}.${rawBody}`).digest("base64");
  return headers["webhook-signature"].split(" ").some((s) => {
    const [version, signature] = s.split(",");
    return version === "v1" && signature.length === expected.length
      && crypto.timingSafeEqual(Buffer.from(signature), Buffer.from(expected));
  });
}
```

Answer `2xx` quickly and do the work afterwards.

## JSP-IT Business Suite endpoints

With single sign-on configured, the app also implements integration contract 1 of the JSP-IT Business Suite: a
dashboard summary, an activity feed, an agenda, notifications, demo data and a whole-installation export and import. They accept
only a person's access token (not API keys), and answer `404` when single sign-on is off.

| Method and path | What it does |
| --- | --- |
| `GET /api/suite/summary` | Handovers to acknowledge, the person's open follow-ups, overdue follow-ups and drafts |
| `GET /api/suite/feed` | The person's day: follow-ups due, handovers and amendments that came on the day and wait for their acknowledgement, and as activity what they have acknowledged of these and their own handovers that others acknowledged |
| `GET /api/suite/agenda` | The person's open follow-ups by their due day, over a range of up to 92 days. With `scope=all` also the handovers and amendments that wait for their acknowledgement, on the day they came, until they are acknowledged. An unknown `scope` is ignored |
| `GET /api/suite/notifications` | What waits for the person, for the dashboard's bell: handovers and amendments to acknowledge, follow-ups given to them, and their follow-ups due soon or late, from `since` (RFC 3339; 30 days back without it) |
| `GET`, `POST`, `DELETE /api/suite/demo` | Whether demo data is present; add it (administrators); remove it. When it is present, `records` in the answer has the address of the example handover that the example data of Equipment Checkout refers to (`handover-evening`) |
| `GET /api/suite/export` | All the organisation's data as one versioned JSON document (administrators) |
| `GET`, `POST /api/suite/import` | Whether an import is possible; import an export into an empty installation (administrators) |

The start page, the numbers of the summary and the agenda with `scope=all` follow the same rule: what waits for the
person in handovers that they can open. "Handovers to acknowledge" counts the amendments to acknowledge too, as the
start page does, and the overdue follow-ups are the agenda's items with the tone `danger`. Follow-ups without a due
date are in the summary's number of open follow-ups but have no day in the agenda. Every item has `mine`, which is
always `true`, because the items are the person's own.

The provider of single sign-on also calls `POST /auth/oidc/backchannel-logout` with a signed `logout_token` in a form
(OpenID Connect Back-Channel Logout 1.0), when a person signs out there. It answers an empty `200`, also when the app has
no such session; `400` with `{"error": "invalid_request"}`; `503` with `{"error": "unavailable"}` when the provider's
keys cannot be fetched; and `404` without single sign-on.

Their error bodies carry `error` (a stable code, never translated) and `message` (in the language of
`Accept-Language`), as those of `/api/v1` do, with the statuses of the suite contract:

- The checks answer RFC 9457 problem details (`application/problem+json`) with `error` and `message` as extension
  members next to `type`, `title` (in English) and `status`: 401 `unauthorized` or `invalid_token` (with
  `WWW-Authenticate: Bearer`), 403 `forbidden` (no role in the app, or not an administrator), 400 `validation` (a
  parameter such as `date`, `from`, `to`, `tz` or `since`; the `title` says which) and 503 `unavailable` (the identity
  provider cannot be reached).
- The import answers the JSON objects of the suite contract, with `message` added: 400
  `{"error": "unsupported_format", "message": …}`, 400 `{"error": "invalid_document", "message": …, "detail": …}`
  (the `detail` in English says what is wrong) and 409 `{"error": "not_empty", "message": …, "blocking": {…}}`.
- Without single sign-on the endpoints do not exist and answer an empty `404`.

The export document keeps the equipment problems of each handover in `equipmentProblems` (the item in Equipment
Checkout, the kind, the note, who reported it and when, and the addresses of the item and of the report there, once
it has the report); the `urlRewrites` of an import move those addresses too. From version 0.4.0 it also keeps the
tasks each follow-up was sent as in `tasks` (the app's id and name, the task's id, address and title there, who sent
it and when, and the last known status), and the `urlRewrites` move the task addresses as well.

### Notifications

The kinds are `handover_to_acknowledge` (`warning`, `danger` for an urgent handover; id `handover:<id>`, the time of
submission), `amendment_to_acknowledge` (`warning`; `amendment:<id>`, the time of the amendment),
`follow_up_assigned` (`info`; `followup:<id>:assigned`, the time of submission or of the latest reassignment by
someone else), `follow_up_due` (`warning`; `followup:<id>:due`, the start of the day before the due day) and
`follow_up_overdue` (`danger`; `followup:<id>:overdue`, the start of the day after the due day). Days are in the
team's time zone. Every role can receive every kind, so `kinds` always lists all five. Each item links to the
handover's page.

### Suite bar

With single sign-on and `SUITE_URL`, the pages show the dashboard's bell and messages. The app's server calls the
dashboard's `GET /api/suite-bar` (at `SUITE_INTERNAL_URL`, or `SUITE_URL` without it) with the person's own access
token, kept in the server's memory as for Equipment Checkout, with a 3-second limit, and keeps the checked answer for
a minute per session. The pages get it from the open page's connection; for other clients the app has
`GET /suite-bar` (the session cookie; the checked answer, or `204` when there is no bar) and
`POST /suite-bar/messages/{id}/dismiss` (the session cookie and the antiforgery token; forwards the dismissal and
answers `204`, also when the dashboard cannot be reached). Both answer with `Cache-Control: no-store`.

### Calls to Equipment Checkout

With `SUITE_EQUIPMENT_URL` set to the internal address of Equipment Checkout (0.3.0 or later) and single sign-on on,
the app calls the equipment endpoints of the suite contract from the server, as the signed-in person, with the
person's own access token: `GET /api/suite/equipment?q=…&limit=20` to find an item and
`POST /api/suite/equipment/{id}/problems` with `Idempotency-Key: handover-log:equipment-problem:<problem uid>` to
report it. The access and refresh tokens stay in the server's memory, keyed by a random id in the session cookie;
they are refreshed shortly before they expire and discarded at sign-out. A restart forgets them, and the person is
asked to sign in again. Each call has a 5-second limit; the answers are checked before anything is stored.

### Calls to Business Checklists and Employee Onboarding

With `SUITE_TASK_URLS` set to the internal addresses of the apps that take tasks (for example
`http://checklists:3000,http://onboarding:8080`) and single sign-on on, the app uses the task endpoints of the suite
contract from the server, as the signed-in person, with the person's own access token kept as above:
`GET /api/suite/tasks/targets` of every address in parallel when someone chooses *Send as a task* on an open
follow-up, `POST /api/suite/tasks` with `Idempotency-Key: handover-log:followup:<follow-up id>:<app>` to create the
task, and `GET /api/suite/tasks?ids=…` (at most 50 ids per call) for its status. The status is asked when someone
who may work on the follow-ups opens a handover's page or the follow-up list, at most once a minute per task and only
for tasks that are not yet `done` or `cancelled`. A task that becomes `done` marks the follow-up done once, in the
name of the other app; a person who opens it again keeps it open. Each call has a 5-second limit; the answers are
checked before anything is stored, and nothing is stored when the task was not created.

## Versioning

`/api/v1` changes only compatibly: new endpoints, new optional request fields and new response fields. An
incompatible change would be `/api/v2`, served next to `v1` for a transition period. Event types carry their own
version (`.v1`); an incompatible change to an event's `data` is a new type sent next to the old one.
