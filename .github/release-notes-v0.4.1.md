The example data now gives every warehouse employee something to do at any hour of the day.

## Fixed

- **Example data at any hour:** the people of a team take turns so that the same person writes the latest handover, the follow-ups of a handover go to the next person in turn, and every warehouse shift leaves a follow-up. Before, at some hours the sample warehouse employee (`oliver@example.com`) had nothing to acknowledge and no open follow-up, and two tests failed between 12:00 and 13:00 UTC. The same applies to the suite's example data.

## Update

Nothing changes in the database or the settings. Replace the image or the package and restart. Example data added before stays as it is; remove it and add it again to get the new one.

See the [changelog](https://github.com/JSP-IT/handover-log/blob/main/CHANGELOG.md) for details.

## Downloads

`handover-log-v0.4.1-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/handover-log:0.4.1`.
