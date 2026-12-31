# Knowledge base history

## 2026-12-05

* **Update** (2026-12-05T19:50:00Z): [Storage and replication](systems/storage-and-replication.md) now says that an interrupted verification attempt keeps the last completed receipt (it no longer forces a full pass), while a non-transient rclone failure such as a real check difference still discards it, and that immutable copies match existing files by size because `check --download` reads the bytes afterwards.

* **Update** (2026-12-05T19:30:00Z): [Session lifecycle](architecture/session-lifecycle.md) gains a section on how `MedalProcess.IsRunning` recognizes Medal, including the new rule that Medal Sync's own `medal-sync*` processes are never Medal. One of them exiting during the check had stopped finish with "Medal reopened during replication".

## 2026-11-21

* **Update** (2026-11-21T23:15:53Z): Documented cloud journal providers, maintenance and migration in [library ownership](architecture/library-ownership.md), [session lifecycle](architecture/session-lifecycle.md) and [storage and replication](systems/storage-and-replication.md).

* **Update** (2026-11-21T07:00:00Z): Documented how [launch supervision](architecture/session-lifecycle.md) resumes an interrupted finish and how [Google Drive coordination](architecture/library-ownership.md) retries local initialization and reserves partially uploaded generation numbers.

## 2026-11-20

* **Update** (2026-11-20T03:47:39Z): Reviewed every draft against the code on `dev` and corrected it. [Session lifecycle](architecture/session-lifecycle.md) no longer claims that a failed finish sets `RecoveryRequired` (it keeps the current owned state; a stopped enrollment sets `RecoveryRequired`), and now covers the aborted-start path and the `BeginDrain`, `ResumeActive` and `CompleteUnchanged` transitions. [Library ownership and generations](architecture/library-ownership.md) gains the transition table from `Ownership.cs`, the status text for each state, the `abandon` rules, and exact descriptions of `FreshCoordinationRead` and generation staging. [Storage and replication](systems/storage-and-replication.md) corrects `StoragePromotion` (it renames a verified spike folder; it does not switch primaries), places `rclone check --download` in `ReplicaRemote`, and describes `ReplicationVerification`, `ReplicaAudit` and `ReplicaPrune` exactly. These three have a new `generated.at`. [Public source hygiene](policies/public-source-hygiene.md) had a wording fix only, and [Release and versioning](runbooks/release-and-versioning.md) needed no change. This was a self-review by `claude-code/claude-opus-5-5`, so no `verified` event was recorded; all concepts stay `status: draft` and unverified until a person reviews them.
* **Initialization** (2026-11-20T03:34:40Z): Created the bundle with [index](index.md), this log, and an index for each subdirectory. The bundle declares `okf_version: "0.3"`.
* **Creation** (2026-11-20T03:34:40Z): Generated [Session lifecycle](architecture/session-lifecycle.md), [Library ownership and generations](architecture/library-ownership.md), [Storage and replication](systems/storage-and-replication.md), [Release and versioning](runbooks/release-and-versioning.md) and [Public source hygiene](policies/public-source-hygiene.md) from the source and user documentation on `dev`. Author: `claude-code/claude-opus-5-5`. All concepts are `status: draft` with no `verified` events, so their trust tier is unverified until a person reviews them.
