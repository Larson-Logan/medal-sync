# Versions and schemas

Medal Sync tracks three kinds of version: the program's release version, the
`format` number inside each file it writes, and the Medal database schema it
supports. They change independently. This page says what each one means and
when it changes.

## Release version

Releases use `MAJOR.MINOR.PATCH.NN` and are tagged `vMAJOR.MINOR.PATCH.NN`,
for example `v1.3.0.02`. Both programs, setup, the portable ZIP and
`release.json` carry the full version.

- `MAJOR.MINOR.PATCH` is `VersionPrefix` in `Directory.Build.props`, the only
  part a person edits.
- `NN` is a two-digit hotfix counter that the
  [release workflow](releases.md#github-pipeline) sets. Every merge to `main`
  is released: a merge that changes `VersionPrefix` starts at `.00`, and every
  later merge adds one (`.01`, `.02`, and so on; after `.99` comes `.100`).
  Local builds use `.00`.

Releases up to 1.2.0 had no counter, and their update checks only recognize
three-part tags. So the first release after 1.2.0, `v1.3.0`, was a one-time
three-part bridge built with the updater that understands both formats; it
counts as `.00`, and its hotfixes continue at `.01`. See the
[release process](releases.md) for how a merge becomes a release.

| Part | Raised when |
| --- | --- |
| `MAJOR` | A PC on the new version can no longer share a library with a PC on the previous major version, a documented file `format` changes, a documented command or option is removed, or a documented output field changes meaning. Required when a promotion includes a breaking (`type!:`) pull request. |
| `MINOR` | New commands, options, settings or output fields; newly supported Medal builds or schemas; behavior changes that keep existing configurations and libraries working. Required when a promotion includes a `feat` pull request. |
| `PATCH` | Fixes and documentation only, with no new options or fields. |
| `NN` | Automatically, for each merge to `main` that does not change `VersionPrefix`. |

Only stable tags count. Automatic update checks ignore drafts, prereleases and
any tag that is not exactly `v` followed by three numbers without leading
zeros, optionally followed by a two-digit (or longer) counter, unless the PC
opted in to [betas](#betas). The installed
version is compared numerically, so `1.10.0.00` is newer than `1.9.0.00`,
`1.3.0.10` is newer than `1.3.0.09`, and `1.3.0.00` is newer than `1.3.0`. An
installed beta is offered the release it leads up to, or any newer one: a PC on
`1.3.1.02-beta.3` is offered `1.3.1.02`. `medal-sync version` prints the
installed version together with the supported Medal schema.

Undocumented output is not a contract. For example, `status --json` printed the
raw ownership journal before 1.1.0; it now prints the documented status
document, so that change shipped in a minor release.

### Betas

Every merge to `dev` is also published as a beta of the release that promoting
`dev` would publish next. Betas use `MAJOR.MINOR.PATCH.NN-beta.N` and are tagged
`vMAJOR.MINOR.PATCH.NN-beta.N`, for example `v1.3.1.02-beta.3`:

- `MAJOR.MINOR.PATCH.NN` is that next release. `MAJOR.MINOR.PATCH` is
  `VersionPrefix` on `dev`, raised as far as `dev`'s pull request titles need
  (a breaking `type!:` title raises MAJOR, a `feat` title MINOR), exactly as
  the [promotion check](releases.md#promote-dev-to-main) will require it. `NN`
  is one more than the highest counter already released for it, or `.00` when
  it has none yet. Betas never raise `NN` themselves.
- `N` counts the betas of that release from 1. Once it is released, the next
  merge to `dev` starts the betas of the release after it, again at `beta.1`.

So after `v1.3.1.01`, merges to `dev` publish `v1.3.1.02-beta.1`,
`v1.3.1.02-beta.2` and so on; promoting `dev` then releases `v1.3.1.02`, and
the next merge to `dev` publishes `v1.3.1.03-beta.1`. Merging a `feat` pull
request to `dev` moves the betas to `v1.4.0.00-beta.1` at once, and they keep
counting when the release is prepared and `VersionPrefix` becomes `1.4.0`. A beta sorts before
its release, as in [Semantic Versioning](https://semver.org/#spec-item-11).

Betas are GitHub prereleases and are never marked Latest, so update checks
ignore them unless a PC opts in with `"betaUpdates": true` in its
[configuration](configuration.md#top-level-fields). An opted-in PC is offered
whichever is newer, the latest beta or the latest release. The programs, setup,
portable ZIP and `release.json` carry the full beta version; Windows file
version properties hold only the four numbers. Setup treats a beta as the
release it leads up to, so that release installs over it. The portable updater
refuses beta packages. To try a single beta without opting in, download its
setup from the [Releases page](https://github.com/Larson-Logan/medal-sync/releases). See
[beta releases](releases.md#beta-releases) for how they are built.

## File formats

Every JSON file Medal Sync writes has a top-level `format` number. All current
files are format `1`. A reader that finds a different number refuses the file
instead of guessing; it never rewrites or upgrades a file it does not
understand. Adding optional fields keeps the same format. Removing a field,
renaming it or changing what it means needs a new format and a major release.

### Shared library (server or local coordination folder)

All PCs that share a library read these, so a new format here also needs every
PC to update before the next switch.

| File | Contents |
| --- | --- |
| `library.json` | Library identity: library ID, Medal account ID, creation time and creating PC. |
| `journal.json` | Ownership journal: state, owner, session, committed generation and revision. |
| Generation `manifest.json` | One immutable generation: parent, session, PC, Medal app and recorder builds, Medal schema version and fingerprint, file hashes, row counts and the Medal Sync version that wrote it. |
| Generation `library.json` | Canonical snapshot of the shared Medal tables, with the schema version and fingerprint it was read from. |
| Generation `assets.json` | Media present on primary storage, and media the library references but that is missing. |
| Handoff requests | A PC asking the owner to finish its session. |

Cloud mode uses the same generation files under `.medal-sync/LIBRARY_ID/generations/`.
Its format `1` journal is addressed by `cloudJournalId`. Google Drive stores
it in the file's `description` metadata. OneDrive and Dropbox store it in
the file's contents. The provider's ETag or revision controls conditional
writes. The journal contains `identity`, `journal`, `requests`, `storageFolderId`,
`captureFolder` and `headManifestHash`. SHA-256 binds the committed head to its
verified manifest. An optional `retentionHash` binds the pruned ancestry
record, and `migrationDigest` identifies the review that moved the library.

Update every PC before using the new providers, cloud maintenance or
migration. Older versions refuse the new ownership states and cloud journal
fields. `MAINTENANCE` retains the committed generation and carries the
operator, command and expiry. `MIGRATING` holds a library during transfer,
and `MIGRATED` permanently retires the source journal.

### This PC only

| File | Contents |
| --- | --- |
| `config.json` | Storage, cache, replica and mount settings. Every field is listed in the [configuration reference](configuration.md). |
| `device.json` | This PC's identity and display name. Never shared. |
| `replication/pending.json` | Optional cloud copies waiting for a retry. |
| `replication/storage-check.json` | The latest `storage check` result for each rclone remote, without rclone's error text. |
| `desktop-status.json` | Progress the supervisor publishes for the tray. |
| `setup-layout.json` | Marker that the programs were installed by Windows setup. |
| Enrollment, refresh and recovery receipts | Reviewed plans and evidence kept while an operation is in progress. |

### Command output

| Command | Document |
| --- | --- |
| `status --json` | Status for scripts. Fields are listed under [status for scripts](getting-started.md#status-for-scripts). |
| `diagnostics` | Support summary (`kind` `medal-sync-diagnostic-summary`). Unavailable parts read `unavailable: ERRORTYPE`; tokens are new for each export. See the [command reference](commands.md#check-this-pc-read-only). |
| `history list --json`, `history diff --json` | Generation history and change counts. See [library history](storage.md#library-history). |
| `release.json` in the portable ZIP | Version, runtime and per-file SHA-256 hashes. See [package verification](updates.md#package-verification). |

Later versions of a format only add fields, so scripts should ignore fields they
do not recognize and check `format` before reading anything else.

## Medal database schema

Medal Sync reads Medal's own library database, whose schema Medal controls. A
supported schema is identified by three values, all of which must match:

| Value | Where it comes from | Supported |
| --- | --- | --- |
| `user_version` | SQLite `PRAGMA user_version` | `4`, `5` or `6` |
| Counter definitions version | `content_counts.__defsVersion` | `3` for schemas 4 and 5, `4` for schema 6 |
| Schema fingerprint | SHA-256 of the normalized schema objects | One per supported version, from Medal 2643.583.1, 2649.702.1 and 2650.738.1 |

`medal-sync version` and `compatibility --json` report the schema found on this
PC and whether it is supported. A Medal update that changes any of the three
values is refused before launch and before publishing: ownership and cache stay
on the PC until a Medal Sync release adds the new schema. Supporting a new
schema is a minor release; dropping one is a major release.

Each generation records the schema of its snapshot. A schema 5 PC can restore
a schema 4 generation or audit an interrupted session against it. Older rows
start with an empty `storyboard_path`. Medal updates arrive on different days on
different PCs, so a PC whose Medal still uses schema 4 can also start from a
schema 5 generation. It restores the rows without `storyboard_path`, and when it
publishes, each clip it kept carries the storyboard path the shared generation
had, so the next generation is still schema 5 and nothing is lost. The same
applies once Medal migrates that PC, while its new column is still entirely
empty. Schema 6 adds local indexes and derives its tag tables from clip
metadata. Its shared fields are the same as schema 5. Finishing an existing
schema 5 library from a schema 6 PC keeps the shared snapshot in schema 5, so
older Medal Sync builds can still read it. Restoring into a schema 6 database
rebuilds the local tag tables using Medal's triggers. `history diff` refuses to
compare generations from different schemas. Enrollment allows PCs to run
different Medal app and recorder versions only when their supported schemas match exactly; see
[requirements and limits](getting-started.md#requirements-and-limits) and
[Medal updates and compatibility](getting-started.md#medal-updates-and-compatibility) for the
automatic update policy and its native-backup limitations.
