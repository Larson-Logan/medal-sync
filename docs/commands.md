# Command reference

Medal Sync installs two programs in its `bin` folder:

- `medal-sync-launch.exe` is the desktop launcher. The Start menu shortcuts,
  the status tray and Medal's startup entry use it. It has no console window.
- `medal-sync.exe` is the command-line companion. Use it to configure, check
  and recover a library. `medal-sync --help` prints a short summary.

The examples assume `$cli` names `medal-sync.exe` in the folder you chose in
setup, as in [getting started](getting-started.md#plan-configuration-before-using-live-data).
If you selected **Add medal-sync to PATH** in setup, you can type `medal-sync`
in any terminal opened after setup instead.

## How commands behave

- **Preview, then apply.** A command that changes anything prints what it
  would do and changes nothing until you repeat it with `--apply`.
- **Strict options.** An unknown option, a repeated option or an option the
  command does not use is a usage error. Nothing is guessed or ignored.
- **No overwriting.** Files named with `--out` must not exist yet. Commands
  never replace a configuration, snapshot, review or report.
- **Medal must be quit** for `init`, `enroll`, `repair`, `relocate`,
  `refresh-media` and `promote`. Quit it normally from its tray icon.
- **One at a time.** Commands that change state refuse while the supervisor or
  another state-changing command is running.
- **Blocked during setup.** While Windows setup or uninstall is open, every
  command except `version`, `setup check` and `diagnostics` refuses.
- **Windows only**, except `version`, `config create`, `config validate`,
  `snapshot`, `dry-run-restore`, `audit`, `repair` and `capacity`, which also
  run elsewhere for testing.

### Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Done, or the check passed. |
| `1` | Refused or blocked. Nothing unsafe was done; the reason is on standard error. |
| `2` | Usage error, such as a missing or unknown option. |
| `3` | Waiting: storage or the server could not be reached, or work is still pending. Try again later. |

### Where settings are read from

Commands use the Medal Sync user data folder (the *state root*). It holds
`config.json`, `device.json`, logs, backups and session receipts. The first
of these that applies is used:

1. A portable installation whose parent folder of `bin` already holds
   `config.json` and `device.json` uses that folder. Windows setup
   installations skip this step.
2. `%USERPROFILE%\.medal-sync`, if it holds `config.json` or `device.json`.
3. `%LOCALAPPDATA%\MedalSync`, if it holds either file.
4. `%LOCALAPPDATA%\LarsonServer\MedalSync`, if it holds either file.
5. Otherwise `%USERPROFILE%\.medal-sync`, for a new setup.

`inspect` reports the state root it resolved. An unconfigured desktop launch
shows it too.

## Desktop launcher

| Command | What it does |
| --- | --- |
| `medal-sync-launch.exe` | Checks storage and ownership, starts Medal, supervises the session and hands off after Medal exits. Waits up to 20 seconds for the server. Offers the configuration wizard when Medal Sync is not set up. |
| `medal-sync-launch.exe --at-sign-in` | The same, as used by Medal's startup entry. Waits up to 2 minutes for the server, and exits quietly when Medal Sync is not set up. When another PC owns the library it sends no switch request, so that PC is not interrupted. |
| `medal-sync-launch.exe medal://...` | Opens a Medal link through the same checks, or passes it to the running session. |
| `medal-sync-launch.exe --configure` | Opens configuration or resumes pending library setup. After saving a new configuration, offers the existing init/enroll preview and a separate explicit confirmation. |
| `medal-sync-launch.exe --status` | Opens the status panel. |
| `medal-sync-launch.exe --tray` | Starts the status icon without opening the panel. |
| `medal-sync startup [--apply \| --restore]` | Previews, turns on or turns off starting Medal through Medal Sync at sign-in (the tray menu's **Start Medal at sign-in**). Turning it on needs a configuration and saves Medal's original entries first. See [getting started](getting-started.md). |
| `medal-sync-launch.exe --check-updates` | Checks for a newer release, downloads and verifies setup, then offers to exit the status app and run the installer. See [updates](updates.md#upgrade-and-repair). |

## Check this PC (read-only)

| Command | What it does |
| --- | --- |
| `version` | Prints the Medal Sync version and the supported Medal schema. |
| `compatibility [--json]` | Checks the installed Medal app, recorder and database schema. Works before configuration. Exit 1 means a check failed or could not run. |
| `inspect [--json]` | Inventory of this PC: Medal versions and account ID, schema support, capture folder, drives and free space, whether the clip drive letter is free, startup entries, Syncthing folders, rclone and WinFsp, server reachability and the state root. Lists anything that blocks setup. |
| `diagnostics [--out FILE]` | Prints a small summary for support: Medal Sync, Windows, Medal and schema versions, rclone and WinFsp presence, storage mode, coarse free space, ownership state and refusal codes. Library IDs, PCs and cloud copies become tokens such as `library-1`, `pc-2` and `target-1`, which are new for each export. Paths, names, remotes, clips, configuration files, credentials, logs and error messages are never included. Works without configuration or storage. `--out` saves exactly the summary shown to a new file; nothing is uploaded. Review it before sharing. |
| `config validate --config FILE` | Checks a configuration file's syntax and paths. It does not contact Medal or storage. |
| `capacity --bitrate MBPS --hours H --free-gb GB [--reserve-gb GB]` | Works out whether a session of `H` hours at `MBPS` megabits per second fits in `GB` gigabytes of free space, keeping a reserve (default 20 GiB). Exit 1 means it does not fit. |
| `mount-plan` | Prints the rclone mount command Medal Sync will use, without credentials. |
| `storage sign-in --remote NAME [--provider drive\|onedrive\|dropbox] [--rclone-config FILE]` | Creates the named rclone remote (with `--provider`) or signs it in again, through the provider's page in the default browser. Works on a private copy of the credential file and replaces it only after the storage check passes for that remote; a sign-in cancelled at any point before that, or a failed one, changes nothing. Defaults to the configured `replication.rcloneConfigPath`, otherwise a private file in Medal Sync's state folder. Refuses while a session or another sign-in runs on this PC, and holds the session lock until it finishes, so no session starts meanwhile. Exit 1 when not signed in. |
| `storage check [--json]` | Checks every rclone remote in the configuration (an rclone primary and each cloud target): the credential file exists and opens without a prompt, and one short listing or marker read succeeds. Reports each as OK, offline, sign in again, configuration problem, folder missing, marker missing or another library, with the next step. Never writes to a destination. Exit 1 means one needs you; exit 3 means the only problem is an outage. See [check sign-in before recording](storage.md#check-sign-in-before-recording). |
| `setup check [--uninstall] [--state-root DIR] [--out FILE]` | Checks that programs are stopped and the library is Ready. `--uninstall` also checks that Medal's startup entries do not point to the installed launcher. Setup runs this for you. |

## Check the library (read-only)

| Command | What it does |
| --- | --- |
| `status [--json]` | Who owns the library, the current phase and whether it is safe to switch PCs. The JSON fields are listed under [status for scripts](getting-started.md#status-for-scripts). |
| `history list [--json] [--limit N] [--before N]` | Published generations, newest first. `--limit` is 1 to 1000 (default 20). See [library history](storage.md#library-history). |
| `history diff --from N --to M [--json] [--out FILE]` | Counts changes between two generations. `--out` writes per-clip titles and paths to a new private file. |
| `snapshot export --out FILE [--db DB]` | Writes the library tables to a new file. It contains clip titles and paths: keep it private. |
| `snapshot verify --in FILE` | Checks a snapshot file and whether its schema is supported. |
| `dry-run-restore [--in FILE] [--db DB]` | Restores a snapshot (or the current library) into a disposable copy and verifies the result. The live database is only read. |
| `audit --checkpoint FILE [--db DB] [--json]` | Compares the library with an earlier snapshot and flags clips that lost their paths or disappeared without a deletion record. Exit 1 means it found some. |

`--db` names a `medal-ACCOUNT.db` file to use instead of the signed-in Medal
library, for example a copy.

## Set up a library

| Command | What it does |
| --- | --- |
| `config create ... --out FILE [--apply]` | Previews, then creates, a new configuration file. Options are listed below. |
| `storage cloud-id --remote NAME:FOLDER --rclone-config FILE [--rclone-path FILE]` | Reserves a journal ID on the direct Google Drive, OneDrive or Dropbox remote and prints it. Reuse it on every PC. OneDrive and Dropbox create an uninitialized file in the selected folder. |
| `storage migrate --to-cloud --remote NAME:FOLDER --cloud-journal-id ID --out FILE` | Reviews moving a server or cloud library to Google Drive. The private review lists retained generations, media and known PCs. See [migration](storage.md#migrate-an-existing-library-to-google-drive). |
| `storage migrate --in FILE --apply` | Applies or resumes the review while holding the source library. Verifies history and media, retires the old journal and updates this PC's configuration. |
| `storage migrate --in FILE --rollback` | Releases the original library before retirement. Keeps any staged destination files. |
| `init [--apply]` | Creates a new shared library from this PC as generation 0. Every clip must already be on primary storage; cloud mode instead uploads and verifies the persistent local copy first. Only for a new library; never run it against an existing journal. |
| `enroll --out DIR [--apply]` | Adds this PC to an existing library. The preview writes a review of the merged library to `DIR`; apply uses that exact review. With an rclone primary, files go to the persistent local copy and apply ends by running `finish`, which uploads, verifies and publishes; exit 3 means the primary is unreachable (see [enroll into an rclone primary](storage.md#enroll-a-pc-with-existing-clips-into-an-rclone-primary)). |
| `enroll recover --out DIR [--rollback] [--apply]` | Handles two cases. See [enrollment recovery](#enrollment-recovery). |
| `storage init-primary [--apply]` | Marks a new, empty primary folder or rclone remote for this library, so you can [switch primaries](storage.md#switch-primaries). Needs `replication.localCopyRoot` and a Ready library. |
| `prefetch [--apply]` | Previews, or with `--apply` downloads, the clips the newest committed generation references that this PC's persistent local copy lacks, newest first, while this PC is idle and does not own the library. Never takes ownership or replaces a local file. The status app runs it in the background. Exit 3 when it stopped early. See [download new clips in the background](storage.md#download-new-clips-in-the-background). |
| `replicate retry [--target NAME] [--apply]` | Previews pending optional cloud copies of the committed generation while Ready. `--apply` copies and verifies from this PC's persistent copy, otherwise primary storage, without taking ownership. Launch, shutdown or a changed journal/configuration cancels unfinished work. Exit 3 means canceled or still pending. See [retry cloud copies](storage.md#retry-cloud-copies-while-ready). |
| `replica verify [--target NAME] [--apply]` | Previews, then reads back every file of the committed generation at each cloud copy while Ready. Never copies, replaces or deletes. Exit 1 means missing or different files, 3 incomplete. See [check cloud copies](storage.md#check-cloud-copies-on-demand). |
| `replica history [--target NAME] [--json]` | Shows past checks per cloud copy: counts only, the last complete and last passing result. Read-only. |
| `replica prune --target NAME --out FILE [--grace-days N] [--history-older-than D]` | Reviews unreferenced media and, if asked, old version history at an optional or required cloud copy. Writes a private review file; referenced files are protected. |
| `replica prune --in FILE --apply` | Moves exactly the reviewed files into the copy's `.medal-sync-trash` folder. Refuses if anything changed since the review. A required copy loses this PC's incremental receipt so its next handoff reads every referenced file back. See [clean up a cloud copy](storage.md#clean-up-a-cloud-copy). |
| `primary prune --out FILE [--grace-days N]` | Reviews clips deleted in Medal that are still on primary storage: clip media no kept generation references, older than the grace period (default 14 days). Any unreadable generation refuses the review. See [clean up deleted clips on primary storage](storage.md#clean-up-deleted-clips-on-primary-storage). |
| `primary prune --in FILE --apply` | With every PC Ready and the writer lock held, moves exactly the reviewed files into `.medal-sync-trash` on primary storage. Refuses if anything changed since the review; deletes nothing. Exit 3 when primary storage is unreachable. |
| `primary purge-trash [--older-than D] [--apply]` | Permanently deletes primary-storage trash batches whose files were moved at least `D` days ago (default 7). |
| `replica purge-trash --target NAME [--older-than D] [--apply]` | Lists only the trash subtree once at an optional or required copy. With `--apply`, permanently deletes exactly the batches marked `deleting`, whose files were moved at least `D` days ago (default 7). A nonempty required-copy purge drops this PC's incremental receipt too. |
| `retention --out FILE [--keep N] [--keep-days D] [--grace-days G]` | Reviews old generations and this PC's old recovery folders to remove. Read-only. |
| `retention --in FILE --apply` | Removes the reviewed folders under the writer lock or a cloud maintenance lease. See [retention](storage.md#retention). |

### `config create` options

| Option | Meaning |
| --- | --- |
| `--account-id ID` | Your numeric Medal account ID, from `inspect`. Required. |
| `--new-library` or `--library-id ID` | Exactly one. Use `--library-id` with the existing ID when adding another PC. |
| `--cache-root DIR` | Local SSD folder for the clip drive's cache. Required. |
| `--remote PATH` | Primary storage: a UNC share, a named rclone remote and folder, or in local mode a local folder. Required. |
| `--coordination-root PATH` | UNC journal share in server mode (required). Local/cloud modes default to `coordination` in the state root; in cloud mode this is only a history cache. |
| `--storage-mode server\|local\|cloud` | Default `server`. Cloud mode provides [handoff without SMB](storage.md#cloud-mode-without-a-server) on Google Drive, OneDrive and Dropbox. |
| `--cloud-journal-id ID` | Required in cloud mode. Allocate once with `storage cloud-id`; use the same ID on every PC. |
| `--capture-folder PATH` | Folder Medal records into on the clip drive. Default `M:\Clips`. |
| `--rclone-path FILE` | rclone executable. Defaults to the bundled copy beside `medal-sync.exe`. |
| `--device-label NAME` | Optional display name for this PC, up to 64 printable characters on one line. Keeps its device ID and copied-profile guard unchanged. |
| `--local-copy-root DIR` | Keep a persistent local copy of the collection. |
| `--cloud-remote NAME:FOLDER` | Add one cloud copy. Needs `--rclone-config`. Add more in the JSON. |
| `--rclone-config FILE` | rclone credential file for cloud copies or an rclone primary. |
| `--replica-conflicts stop\|version` | What to do when a cloud copy already has a different file. Default `stop`. |
| `--sync-folder ID [--sync-pattern PATTERN]` | A Syncthing folder that must ignore the clip folder. Default pattern `/Videos/Clips`. |
| `--spike` | Create a test configuration for a disposable folder whose name contains `spike`. |

Each option maps to a field in `config.json`; see the
[configuration reference](configuration.md).

## Run and finish sessions

| Command | What it does |
| --- | --- |
| `launch [--wait-for-server SECONDS] [--wait-for-handoff SECONDS \| --no-switch-request] [--medal-link URL] [--replace-local-library]` | Starts Medal through Medal Sync and supervises it until it exits, then hands off. `--wait-for-server` is 0 to 600 seconds. Without `--wait-for-handoff`, launch returns at once (exit 3) when another PC owns the library, after sending that PC a switch request unless `--no-switch-request` is given (the sign-in launcher uses it). With it (1 to 3600 seconds), launch keeps one switch request and checks back until that PC releases the library, then starts normally; timeout, Ctrl+C or Windows shutdown withdraws only that request and starts nothing. The desktop launcher normally runs this for you. |
| `finish [--accept-library-changes]` | Finishes this PC's interrupted session: drains uploads, verifies storage, publishes and releases ownership. Exit 3 means storage is still unavailable. `--accept-library-changes` approves the clip removals that finish listed; review them first. |

### Enrollment recovery

`enroll recover --out DIR` previews; add `--apply` with Medal quit to act. It
handles two cases, and refuses anything else without changing it:

- **An interrupted `enroll --apply`.** The process was stopped (Ctrl+C, closed
  window, crash or reboot) or failed while this PC held the library for the
  enrollment. Launch and finish refuse to give that ownership back and name
  `DIR`. `apply.json` there says where it stopped: `prepared`, `copying`,
  `copied`, `restored`, `capture-configured` or, with an rclone primary,
  `handing-off`. Without `--rollback`, recovery finishes the enrollment: copies
  already on the server (or, with an rclone primary, in the local copy) with
  the same bytes are reused, then the merged library is restored and published.
  With an rclone primary it is handed to `finish` instead of published. With
  `--rollback`, it puts back this PC's original library and capture folder and
  gives the library back. Files already copied stay where they are. Once an
  rclone-primary enrollment has handed its session to finish (`handed-off`),
  recovery cannot roll it back; with `--apply` it runs that finish. An
  apply that stopped at `prepared` never took the library; prepare a fresh
  preview in a new folder instead. Never use `launch --replace-local-library`
  for this; it would drop this PC's own clips from Medal.
- **Medal's native backup put the pre-enrollment shared library back** after
  enrollment published, while this PC still holds its draining session.
  Recovery restores the merged library and this PC's original device settings.
  Run `finish` afterwards.

`launch --replace-local-library` is only for a PC whose Medal library has
changes that were never shared, usually because Medal was opened without Medal
Sync. Launch refuses such a library and names this option. Keep a copy first
with `snapshot export`; the replacement also keeps a backup of the whole
database in `Backups/kept-library-TIME-ID/` under this PC's state root, and
prints its path. Ordinary launch backups are pruned to the newest 10; kept
backups, from this option, `repair` and `relocate`, are never removed
automatically. Only a reviewed [retention](storage.md#retention) removes them.

## Recover

Read [recovery rules](getting-started.md#recovery-rules) before using these.

| Command | What it does |
| --- | --- |
| `recover-start --session ID [--apply]` | Keeps the login of an orphaned older session when its cache is empty, or removes the leftover cache and login of a finished session whose cleanup failed. |
| `refresh-media --out FILE` | Reviews differences between the persistent local copy and primary storage. See [review and refresh persistent local media](storage.md#review-and-refresh-persistent-local-media). |
| `refresh-media --in FILE --apply [--accept-unknown-media]` | Applies that exact review, keeping a backup of every replaced file. |
| `repair --checkpoint FILE [--db DB] [--apply]` | Puts back clips Medal dropped since a snapshot, when their files still exist. Takes a database backup first and keeps it until a reviewed retention removes it. |
| `relocate --from DIR [--config FILE] [--apply]` | Copies library files left outside the capture folder, verifies them and repoints the library. Missing optional overlays are reported in the preview and their paths are cleared on apply. The originals and a database backup are kept. With cloud mode, relocate to the persistent local copy before initializing its journal. |
| `abandon --session ID --reason TEXT [--apply]` | Gives up a session whose PC is lost and returns the library to the last published generation. Unpublished clips stay on that PC and must be reconciled by hand. |

## Ascent mode

For PCs that record with Ascent instead of Medal. See [Ascent mode](ascent.md).

| Command | What it does |
| --- | --- |
| `ascent init --local-root DIR --remote PATH [--replaces-medal] [--apply]` | Sets up Ascent mode on this PC, creating a new library in the server folder or joining the one it holds. `--replaces-medal` opens Ascent instead of Medal at sign-in. |
| `ascent status` | Shows what a sync would copy and what waits for review. |
| `ascent sync [--apply] [--when-quiet]` | Copies new clip files both ways, verified. Never deletes or overwrites. |
| `ascent removals --out FILE` / `--in FILE --apply [--restore]` | Reviews and applies removals: remaining copies go to `.medal-sync-trash`, or are copied back. |

## Test mounting before using live data

| Command | What it does |
| --- | --- |
| `spike start\|status\|stop --config FILE` | Mounts a disposable test folder whose name contains `spike`, using the real mount code. It never touches the journal, the library database or Medal's settings. |
| `promote --spike-config FILE --config FILE --server-ignore FILE [--apply]` | Verifies a stopped spike folder and renames it for production use on the same share. |
