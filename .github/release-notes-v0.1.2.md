Handover Log 0.1.2 follows version 1.0.0 of the [JSP-IT application interoperability standard](https://github.com/JSP-IT-Solutions-Group/.github/blob/main/docs/interoperability/README.md). The README's new *Interoperability* section lists the areas the app adopts and the tests of each.

## Added

- **Versions as ETags**: a handover and the answers of both writes of the integration API carry `ETag: "<version>"`. Completing a follow-up accepts `If-Match` and answers `412 version_mismatch`, with nothing changed, when someone changed the follow-up in between.
- **`Email__Password_FILE`**: the SMTP password can be read from a file, for example a Docker secret, like `OIDC_CLIENT_SECRET_FILE`.
- **Checks against the standard**: every emitted webhook event is validated against the standard's event schema, every example of the OpenAPI document against its schema, and CI lints the OpenAPI document with the standard's rules.

## Changed

- **Errors of the JSP-IT Business Suite endpoints** now carry a stable `error` code and a `message` in the caller's language, like the rest of the API. The HTTP statuses are unchanged. The import still answers `{"error"}` (with `detail` where there is one) and adds `message`; the other suite endpoints answer problem details with `error` and `message`.
- **OpenAPI document**: every schema has a description, and the `ETag`, `If-Match` and `Idempotent-Replayed` headers are described.

## Fixed

- **Idempotency documentation**: an `Idempotency-Key` belongs to the caller, not to one endpoint. The same key with another method, path or body answers `422 idempotency_key_reused`. The behaviour is unchanged; the documentation said otherwise.

## Upgrading

No database changes. A suite or an integration that reads the error answers of `/api/suite` keeps working: the statuses and the existing fields are the same, and the new `error` and `message` fields are added. Replace the image or the package and restart.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.1.2-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.1.2`.
