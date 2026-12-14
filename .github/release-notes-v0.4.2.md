The example data no longer repeats the same handover every day, so nobody has the same follow-up open twice.

## Fixed

- **Varied example handovers:** each reception and warehouse shift takes turns between three kinds of handover, so the latest handovers are about different matters. Before, `oliver@example.com` had "File a claim for the damaged pallet" open for two days in a row. A follow-up that a person already has open is marked done when the next one comes. The amendment "Pallet count corrected" is on a handover about the damaged pallet, not on a facilities handover. The same applies to the suite's example data.
- **Finnish shift name:** the reception's 07:00–15:00 shift of the Finnish example data is a day shift ("Päivä", "Päivävuoro: ...") like in English, not a morning shift ("Aamu", "Aamuvuoro: ...").
- **Outgoing deliveries:** the "Outgoing deliveries" section of the example warehouse handovers is about outgoing deliveries (before, for example, "Temperatures normal.").
- The README screenshots are retaken in English and Finnish.

## Update

Nothing changes in the database or the settings. Replace the image or the package and restart. Example data added before stays as it is; remove it and add it again to get the new one.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.4.2-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.4.2`.
