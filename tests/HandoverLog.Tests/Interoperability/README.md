# Copies from the JSP-IT interoperability standard

Unchanged copies of files of the [JSP-IT application interoperability standard](https://github.com/JSP-IT-Solutions-Group/.github/blob/main/docs/interoperability/README.md), version **1.0.0**, from the repository `JSP-IT-Solutions-Group/.github` (commit `ac079ca`):

| File | Source | Used by |
| --- | --- | --- |
| `event.schema.json` | `docs/interoperability/schemas/event.schema.json` | `InteroperabilityTests.cs`: every event the app emits validates against it (JSON Schema 2020-12) |
| `common.schema.json` | `docs/interoperability/schemas/common.schema.json` | the same, through the `$ref`s of `event.schema.json` |
| `vacuum-ruleset.yaml` | `tests/interoperability/vacuum-ruleset.yaml` | the CI step that lints `docs/openapi.json` with vacuum |

The schemas have no `$id`; the tests give them their address in the standard's repository as the base URI, so that `event.schema.json` finds `common.schema.json`. Do not edit the copies: when the standard changes, copy the new files and update the version and commit above.
