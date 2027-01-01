# Updates and release

## Proving that artifacts did not change

`tools/file-fingerprint.py save <list> [folder]` before work that must leave `artifacts/` alone and `check <list> [folder]` after it read every byte of every file again and name each changed, missing and added file. Nothing is cached or assumed from sizes or dates. It replaces hashing the folder with `shasum` one file at a time (21 GB: about 8 seconds instead of 82 on the development Mac) and writes the same hashes. It is a development aid; the update manifest, its signature and the package checks are unchanged. After editing it, run `tools/file-fingerprint.py selftest`.

## Overview

Current-state guide — see [review baseline](../architecture.md).

Separate Updater entry point delegates installation to Infrastructure; discovery and coordination are in Application. Signed manifests, package and file hashes, safe extraction, installation recovery and rollback protect updates. Portable Windows x64 packaging and existing local-test labels distinguish development artifacts from published releases. Never modify published artifacts, include user data or expose signing keys. Consult latest release records rather than historical version references.

**Helpers in the package.** Besides the automatic-refresh helpers the package holds the two helpers for the backup and restore of the operational data ([operational-data-backup.md](../operational-data-backup.md)). `release-content-rules.json` requires them. They are PowerShell only and use no code of the app; a test compares the database version they know with the latest migration.

**Closing for an update (2026-12-29, released in RC.18).** `ApplicationUpdatesViewModel` saves through `IUpdateRestartHost`, starts the updater and calls `CloseForUpdateAsync`; false means that something could not be saved and the app stays open. It remembers the request it started and asks `IUpdateOutcomeStore` and the clock whether that updater still waits (`UpdaterPatience`, the same three minutes as `UpdateInstaller.AppExitTimeout`), so that a retry never starts a second one. See [updater-unsaved-text-protection.md](../updater-unsaved-text-protection.md).

**Not Now (2026-12-29, released in RC.18).** `IUpdateInstallLauncher.TryCancel` writes `requests/install-<id>.cancelled` (`UpdatePaths.CancellationFile`). `UpdateInstaller` waits for the app in steps of `PollInterval` for at most three minutes by the clock, ends with `cancelled` when the file exists, and looks a last time after the app has closed and before its first change. The view model starts another updater only after the cancelled one recorded its end. Cancelling needs an updater of RC.18 or later. Record: [RC.18 final corrections](../rc18-final-corrections.md).

**Signing key location.** The signing tool (`tools/update-signing`) refuses a private key inside a Git working tree, both in `generate-key` and in `sign`, before it reads the key. It checks every folder above the file, for the path as given and for the place it leads to once every link in it is followed. Until 2026-12-25 only `generate-key` checked, so a key moved or copied into a repository later was accepted. The tool cannot recognize a cloud-synced folder, a bare repository, or a further copy or hard link of the key elsewhere; keeping the key out of these stays the owner's responsibility. A key that has ever been in a repository or a cloud folder should be treated as exposed and rotated, even after it was moved. Tests: `ReleaseSigningAndLocalStateTests`, with disposable keys only.

## Evidence and detailed implementation records

- [phase23d-github-updater.md](../phase23d-github-updater.md)
- [release-strategy.md](../release-strategy.md)
- [release-manifest.md](../release-manifest.md)
- [releases/rc14-release-readiness.md](../releases/rc14-release-readiness.md) (latest published release record at the review baseline)
- [releases/rc15-release-preparation.md](../releases/rc15-release-preparation.md) (RC.15 published 2026-11-28 as a prerelease, §21; updater, signing tool, trusted key and manifest format unchanged since RC.14)
- [releases/rc16-release-preparation.md](../releases/rc16-release-preparation.md) (RC.16 published 2026-12-12 UTC as a prerelease, §21; owner-confirmed RC.15 → RC.16 Windows in-app update, §22; release closed, §23; updater, signing tool, trusted key and manifest format unchanged since RC.15)
- [releases/rc17-release-preparation.md](../releases/rc17-release-preparation.md) (RC.17 published 2026-12-25 as a prerelease, §10; owner-confirmed RC.16 → RC.17 Windows update, §11; closed, §12; updater, trusted key and manifest format unchanged since RC.16; the signing tool now refuses a key inside a Git folder)
- [releases/rc18-release-preparation.md](../releases/rc18-release-preparation.md) (RC.18 published 2026-12-30 as a prerelease, §9; owner-confirmed RC.17 → RC.18 Windows update, §10; closed, §11; trusted key and manifest format unchanged since RC.17)
- [releases/rc19-release-preparation.md](../releases/rc19-release-preparation.md) (RC.19 published 2027-01-01 as a prerelease, §9; owner-confirmed RC.18 → RC.19 Windows update, §10; closed, §11; trusted key and manifest format unchanged since RC.18)
