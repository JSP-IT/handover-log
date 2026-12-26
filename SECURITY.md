# Security policy

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Report them privately through GitHub's
[private vulnerability reporting](https://github.com/JSP-IT/handover-log/security/advisories/new) for this
repository. Include the affected version, a description and, if possible, steps to reproduce. Do not include real
handovers or employee information.

We aim to acknowledge reports within 5 business days and will agree on a fix and disclosure timeline with you.

## Supported versions

| Version | Supported |
| --- | --- |
| 0.4.x | Yes |
| < 0.4 | No |

## Scope

Of particular interest: authentication or authorization bypass (including an employee reading the handovers of
another team, acknowledging a handover for someone else or their own, or reaching administration), changing an
acknowledged handover, an amendment or the audit trail without a trace, session fixation or theft, cross-site
request forgery, cross-site scripting (including through handover texts, template names or PDF and CSV reports),
CSV formula injection, SQL injection, API key or webhook secret disclosure, server-side request forgery through
webhook endpoints, personal data that remains after the retention period or appears in the API, webhooks, logs or
error messages, and denial of service through a single request.

## How the application protects handovers and personal data

- **Authentication:** every page except sign-in, first-run setup and the health check requires a signed-in user.
  Passwords are hashed with PBKDF2 (ASP.NET Core Identity's password hasher) and must be at least 10 characters.
  After five failed sign-ins the account is locked for 15 minutes, and sign-in and setup posts are rate limited per
  IP address. With single sign-on (`OIDC_ISSUER`), sign-in uses the OpenID Connect authorization code flow with
  PKCE, `state` and `nonce`; ID tokens are checked for their signature, issuer, audience, expiry and nonce, and the
  suite and API endpoints accept only signed access tokens whose audience includes the application's client.
- **Sessions:** an encrypted, `HttpOnly`, `SameSite=Strict` cookie (`Secure` with `Security__SecureCookies=true`;
  `SameSite=Lax` with single sign-on, because the session starts on the provider's redirect back). Changing the
  password or role, or deactivating the account, ends the other sessions, also in open pages.
  Signing out at the single sign-on provider ends the sessions that came from there (OpenID Connect Back-Channel Logout).
  `POST /auth/oidc/backchannel-logout` needs no cookie, because the provider's signed logout token is the authorization:
  its signature, issuer, audience, times and event are checked, and an ID token or an access token is refused. The body
  is limited to 64 KB, and a token with an unknown key cannot make the application fetch the provider's keys repeatedly.
- **Authorization:** checked on the server for every action. Employees see the handovers of their own teams and
  drafts only of their own; nobody acknowledges their own handover; only the author edits a handover, and only
  until it is acknowledged. Administration requires the supervisor or administrator role.
- **Integrity:** database triggers (SQLite and PostgreSQL) refuse changes to the content of an acknowledged
  handover, to amendments and to the audit trail, also from programs that bypass the application. Concurrent edits
  and acknowledgements are detected with a version number.
- **Integration API:** API keys are 256-bit random values shown once and stored as SHA-256 hashes; a key is read
  only or read and write, and can be revoked at once. Answers are never cached and contain no names or email
  addresses of people.
- **Webhooks:** off until an administrator adds an endpoint. Only `https` addresses; loopback, link-local,
  multicast and (unless `Webhooks__AllowPrivateNetworks=true`) private addresses are refused, also when a host
  name resolves to them at delivery time; redirects are not followed; 10-second timeout. Secrets are 256-bit random
  values shown once and stored encrypted with ASP.NET Core Data Protection. Payloads contain no names, email
  addresses or notes.
- **Calls to other suite apps:** with single sign-on and `SUITE_URL` (the suite bar), `SUITE_EQUIPMENT_URL` or
  `SUITE_TASK_URLS`, the session's access and refresh tokens stay in the server's memory, never in the browser or the
  logs, and are discarded at sign-out. The answers of the dashboard, Equipment Checkout, Business Checklists and
  Employee Onboarding are checked before use, their texts are shown escaped and only their `http` and `https` links
  are kept.
- **Browser protections:** antiforgery tokens on forms, a strict Content Security Policy without inline scripts or
  styles, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin` and
  `Cache-Control: no-store` for signed-in pages, reports and the API.
- **Data minimization:** retention periods delete old handovers and audit entries; logs contain ids and counts
  only; email notifications carry the title, team, shift and a link, never the handover's notes.
- **Container:** a chiseled image without a shell or package manager, running as a non-root user.

## Operating it securely

- Serve the application over HTTPS through a reverse proxy, and set `Security__SecureCookies=true` and
  `Security__TrustedProxies` (or `Security__TrustedNetworks`).
- Keep the data volume (database and `keys`) private and backed up.
- Never enable `Seed__SampleData` in production: the sample users have a published password.
- Give each integration its own API key with the least access it needs, and revoke keys that are no longer used.
- Keep the image up to date; Dependabot proposes updates to the .NET packages and the base images.
