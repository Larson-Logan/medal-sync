# Changelog

## Unreleased

## 1.9.0 — 2027-01-01

- Medal Sync is now in the Windows Package Manager. Install it with `winget install LarsonLogan.MedalSync`, and update it with your other apps through `winget upgrade`. Each stable release is submitted to winget automatically. See [install with winget](docs/updates.md#install-with-winget).
- In Ascent mode with `--replaces-medal`, signing in to Windows now starts Ascent through Medal Sync, as it started Medal before. Until now sign-in started only the status app and assumed Ascent would start itself, so Ascent stayed closed whenever its own startup entry was off in Settings > Apps > Startup. Medal Sync starts it only when it is not already running and its own entry is not on, with Ascent's own settings, such as opening minimized. See [Ascent mode](docs/ascent.md).
- Watching a session no longer stops while Medal keeps recording when the library marker on the clip drive briefly cannot be read, for example during a short storage outage. The `launch` window or tray session ended, and the session finished only at the next launch. A read error now counts as an unknown drive status, like a timed-out status request, and is reported only if it repeats.
- A database backup that fails partway (a full disk, a failed integrity check) is now removed instead of left with a valid backup name. Before, it was offered first when recovering from a backup and counted toward the backups kept, so it could push out a good one.
- **Check for updates** reports the real reason a download failed, such as a failed SHA-256 check, even when antivirus briefly holds the partial file, and finds an earlier verified download even when another download folder cannot be read.
- A clip saved to the clip drive while a switch to another PC was being verified is no longer lost. Finish stopped the drive and then removed its cache even when the cache still held files that had not uploaded yet. Finish now keeps ownership and the cache, and uploads those files before the switch.
- Launch now waits, as it does for a busy server, when another PC is briefly holding the coordination lock, instead of stopping with an error. In the `launch` window, a failure to open a link to the session that is already running is reported and watching carries on, and Ctrl+C stops watching cleanly.
- Restoring a library now always checks, under the write lock, that Medal did not write to the library while the backup ran. Before, session restores and enrollment skipped that check, so a clip saved during the backup could be missing from the backup and then removed by the restore.
- Handoff requests that have expired are removed without ever losing a newer request from the same PC. A failure partway used to leave the request set aside, so the other PC's switch request disappeared.
- In cloud mode, a PC joining while another PC commits a generation lists the history again instead of reporting it missing, and a refused answer from the cloud drive no longer counts as an outage when finishing.
- Dropbox journals recognize a stale-revision conflict in the form Dropbox actually returns, so a handoff race keeps the newer journal instead of stopping with an error that needs action.
- A cloud copy deferred while the PC clock ran fast stays pending after the clock is corrected, instead of being dropped from the retry list.
- Generation history stops at a pruned generation whose recorded parent is itself, instead of looping forever.
- The retention review warns when a media refresh backup holds clip versions this PC kept before the refresh, which may be their only copy.
- **Check for updates** removes partial downloads left by a crash more than a day ago, so their folders no longer pile up.
- The configuration wizard's Cancel button and Escape key can no longer close it while it is signing in, getting a journal ID or checking the configuration, and a cancelled Windows shutdown lets it work again. Unexpected errors in the wizard and the tray are now logged instead of shown in WinForms' crash dialog. Starting or stopping sign-in startup from the tray reports a Windows shell error instead of closing the tray.
- Medal's startup entry is read correctly when it is written without quotes and with arguments such as `--hidden`, both by Medal Sync and by `set-medal-startup.ps1`.
- A failed first install no longer leaves Medal Sync locked for the rest of the Windows session, and `set-medal-sync-exclusions.ps1` plans a `.stignore` named twice (once relative, once absolute, or in another case) only once.
- Library metadata nested deeper than 64 levels no longer breaks review, reconciliation or relocation after a snapshot accepted it. Snapshots that list a table twice and Ascent sync state without its file list are now refused as invalid instead of being half-read.
- Diagnostic summaries no longer redact their own words, such as `cloud` or `medal`, when a cloud target happens to have that name.
- Add a [privacy policy](PRIVACY.md) covering what Medal Sync stores and sends, and correct the sign-in guide: in cloud mode Medal Sync reads the provider's access token from the credential file.
- Each winget submission now uses the same tested manifests, with separate per-user and all-users installs and a privacy policy link.

## 1.8.0 — 2026-12-12

- Betas now carry the version they lead up to. Once `dev` holds a new feature, its betas are numbered for the next minor release, such as 1.8.0.00-beta.1, instead of a hotfix of the last release that could never ship, such as 1.7.0.01-beta.8. PCs with `betaUpdates` are offered the renumbered betas as usual, because they sort after the old ones.
- Ascent mode, for PCs that record with [Ascent](https://www.ascent.gg/) instead of Medal. Ascent lists your clips on every PC you sign in to but keeps each video on the PC that recorded it. `medal-sync ascent sync` copies the recordings folder to a server folder and back, verifying each file by SHA-256 before it appears, and never deletes or overwrites a clip. Clips removed on one side wait for an explicit `ascent removals` review. The status app syncs in the background every ten minutes once Ascent has stopped writing. With `--replaces-medal`, signing in to Windows no longer opens Medal and the status app stops refilling the Medal local copy. See [Ascent mode](docs/ascent.md).
- Support Medal library schema 6, introduced by Medal 2650.738.1. Sessions interrupted by the update can finish and release the library. Existing schema 5 libraries stay readable on other PCs, and updated PCs rebuild Medal's tag indexes when restoring.
- **Check for updates** can upgrade an all-users installation in Program Files again. Setup always stopped with "Cannot verify that Medal Sync is Ready. Cancel setup, quit Medal normally and finish any pending session, then run setup again." even when Medal Sync was Ready. Setup checks readiness as you, the signed-in user, but saved that result in its administrator-only temporary folder, where your account may read but not write. The result now goes to your own temporary folder and is removed afterwards. Per-user installations and setup started from an administrator terminal were not affected. If the readiness result cannot be saved, the check now fails with that reason instead of stopping unexpectedly.
- Launch no longer stops with "Medal records to 'D:\Medal\Clips\', not M:\Clips. Set Medal's clip folder first." in server or local mode. Medal opened without Medal Sync can be left recording into the local copy behind the clip drive, and the drive is not there to pick in Medal's settings until a session starts. Launch now points Medal's clip folder back at the drive after a verified database backup, as cloud mode already did. Only that one setting changes; every other device setting is kept.
- The configuration wizard no longer accepts a persistent local copy inside or above the current one once it holds clips, such as its `Clips` folder. The clip drive shows the local copy folder itself, so that choice made Medal look for every clip one level off. Choose the same folder, or an empty folder elsewhere.
- Saved configurations no longer include values Medal Sync computes from your settings, such as `mountRemote`, `mountedCapture` and `expandedRclonePath`. They went stale beside the settings they came from, and versions that do not know them refuse the file. Existing files still load.
- Handoffs no longer read your whole clip library back every time. Verification was always-full by default, so each switch read every clip (tens of GB on a large library) from both the local copy and the server. Now each handoff copies and byte-checks only new or changed clips and size-checks the rest. A full read-back still runs at least every 50 handoffs or 30 days, and always after a missing or failed check. Set `replication.fullVerifyEveryHandoffs` to `1` to keep the old behavior; a value already in your configuration is kept.
- A PC whose Medal has not received the latest update yet no longer stops with "The snapshot was taken from a different Medal schema than this PC's. Update Medal on both PCs to the same version first." Medal rolls updates out gradually, so its updater can honestly say it is up to date on one PC while the other PC already runs the newer build. A schema 4 PC now starts from a schema 5 library, and when it publishes, every clip it kept keeps its storyboard path, so the PC that updated first loses nothing. When Medal later migrates the lagging PC, its library is still recognized, including when Medal updates itself in the middle of a session and starts filling storyboards for new clips.
- Finish no longer stops with "Medal reopened during replication" while Medal is closed. Medal Sync's own programs (`medal-sync`, `medal-sync-launch` and setup) start with "Medal", and one that exited during the check, such as a status or update check, was taken for Medal. The session stayed on the PC until another finish attempt.
- Verification before handoff wastes far less time. An interrupted finish (a shutdown, a reboot, Medal reopening, a storage outage) no longer throws away the last verification evidence: the retry reads back only new or changed clips instead of the whole library. A full verification that was due stays due until it completes. A check that finds a real difference on the server, such as a missing clip, still makes the next attempt copy and verify everything. Each copy also no longer hashes every clip on both sides before the byte check that reads them anyway, which roughly halves a full verification. With `conflictPolicy: version`, copies still compare hashes.
- Launch verifies downloads in a temporary folder before moving them into the persistent local copy. A failed transfer or verification leaves the clip missing so the next launch retries it.
- Idle prefetch works with direct recording, waits for a minute without input and checks both library markers before and after downloading. Cleanup preserves unrelated files in the staging folder.
- Cloud retries copy only the targets in the preview. An interrupted finish keeps pending copies and their last attempt times even if a target name changed capitalization.

## 1.7.0 — 2026-12-04

- Support Medal library schema 5, introduced by Medal 2649.702.1. Sessions interrupted by the update can finish against the previous generation. Medal Sync preserves and verifies storyboard files and can restore schema 4 generations on updated PCs.
- With a persistent local copy, `replication.recordDirectly` lets a PC record into its local folder without a virtual drive, including after migrating the library to cloud storage. Shared clip paths stay compatible with other PCs. See [direct recording configuration](docs/configuration.md#replication-local-copy-and-cloud-copies).
- The configuration wizard explains each field in plainer words, says which ones to leave empty or at their defaults, and adds a **Learn more** link under every field. Each link opens that field's section of a new [field-by-field guide](docs/configuration.md#configuration-wizard-field-by-field). In cloud mode, **Get ID** reserves a new library's cloud journal ID without a terminal.
- The AI agent setup prompt in [getting started](docs/getting-started.md#optional-let-an-ai-agent-set-it-up-for-you) now asks what you want in plain words, chooses the storage mode and folders itself, and completes the setup: folders, cloud sign-in, configuration, a library backup, creating or joining the library and, optionally, starting Medal at sign-in. It asks for your yes before each step that changes the library, your clips or Medal's startup.
- Start Medal at sign-in again after Windows shut down before the session finished. Sign-in still finishes the interrupted session first, and leaves the library released only when another PC asked for it.
- Finish at Windows shutdown no longer tries to restart the clip drive, which always failed with `rclone exited with code -1073741502` (0xC0000142). A stopped drive whose cache holds only read copies (such as the library marker) now verifies and releases the library. If clips are still unsent, finish returns Pending at once, with no Windows error popup, and the next sign-in uploads them.
- Run retention, primary and replica cleanup, and persistent-media refresh in cloud mode. A maintenance lease holds the library until the reviewed work completes (#249).
- Migrate a server-mode or cloud library to Google Drive with its retained generations, media and device identities. The migration can resume after an interruption (#250).
- Share a library without an SMB server using OneDrive or Dropbox. Each provider must prove it rejects stale ownership writes (#252).
- Installed apps lists Medal Sync without the version in its name, as the winget manifest declares it. The version stays in its own column.
- A persistent local copy, cloud mode and cloud copies no longer refuse a library whose clips use Medal's newer keyboard overlay files (`Temp\InputActions\*.kbm.jsonl.zst.enc`), which stopped launch with "A library reference points to private state instead of media". These overlays are now copied and verified like the older `.json` ones. An optional overlay that cannot be copied safely, such as a stale path in an earlier capture folder, is left out instead of refusing the library, as the asset check already treats it. Clips, thumbnails and film reels keep the strict check.

## 1.6.0 — 2026-11-21

- Publish verified library changes while Medal stays open. If Windows shuts down before releasing ownership, a second PC can use the last synced library after confirming the first PC is powered off.
- Sign in to Google Drive, OneDrive or Dropbox from the configuration wizard (**Cloud sign-in**) and sign in again from the status panel when the storage check reports an expired sign-in, without a terminal. `medal-sync storage sign-in` runs the bundled rclone on a private copy of the credential file and saves it only after the storage check passes; the wizard never saves a configuration whose remote failed (#253).
- Download clips another PC published into this PC's persistent local copy while it is idle and does not own the library, newest first, so the next launch starts sooner. Files are staged, byte-checked against primary storage and the generation's recorded size, then moved in without replacing anything; input, a launch, Medal, low space or a newer generation stop it. `medal-sync prefetch` previews it; `replication.prefetchWhileIdle: false` turns it off (#254).
- Add `primary prune` and `primary purge-trash`, a reviewed two-step cleanup of clips deleted in Medal that are still on primary storage (SMB, local or rclone). Files any kept generation references are protected, an unreadable generation refuses the review, apply moves files into a trash folder under the writer lock while every PC is Ready, and an unreachable primary exits 3 (#248).
- Add `mount.recordingBufferHoldSeconds` for server mode without a persistent local copy: while a game records, Medal's replay-buffer segments stay on this PC until Medal deletes them, while saved clips still upload after the normal write-back delay. Everything is released when recording stops and before finish drains uploads (#201).
- Show a Windows notification when this PC's finish reaches Ready, when a finish needs you, and when a cloud copy or sign-in check needs attention, once per state change. Clicking it opens the status panel; **Show notifications** in the tray menu turns them off (#247).
- Keep the PC awake (system, not display) while a finish uploads and verifies, during idle sync and while `replicate retry --apply` transfers, so a PC left alone after quitting Medal does not sleep with unpublished clips. Released at Ready, on refusals, while waiting for storage and when Medal reopens. `keepAwakeWhileFinishing: false` turns it off (#246).
- Cloud verification keeps its receipts when rclone refreshes an OAuth token (#221).
- The clip-drive limit now throttles local and SMB write-back. It also caps reads of clips that are not cached (#222).
- Windows uninstall asks you to restore Medal's startup entries before removing a launcher they still use (#239).

- Launch keeps retrying an interrupted session's handoff. If Medal reopens during the drain, launch verifies the clip drive and resumes supervision (#214, #215).
- Google Drive initialization can resume after a partial local write. A finish resuming publication skips generation numbers already used by interrupted cloud uploads (#217, #219).
- A persistent-media refresh can retry an interrupted backup when the reviewed local file is still intact. Legacy startup recovery keeps the session login when its cache is inaccessible (#224, #225).

- Launch waits when a switch request cannot be sent and ignores Google Drive switch requests dated more than five minutes ahead (#216, #220).
- Launch and finish tell users when Google Drive sign-in needs attention. `finish` returns exit 3 when it cannot reach the journal. Google Drive rate limits are treated as temporary (#218, #223, #228).
- The free-space monitor warns again if a disk becomes unreadable after briefly reconnecting (#226).
- Enrollment and its recovery command no longer mistake a tray status check for another running operation (#229).
- Tray guide, configuration and update failures open the status panel and stay visible through refreshes. Exit refusals clear when the library returns to Ready (#234).

- `init` previews leave the device identity untouched. Maintenance also recognizes a pending library that an earlier preview left with an identity (#243).
- The configuration wizard refuses an orphaned setup record before saving a new configuration. Damaged historical manifests no longer block its device-name advice (#242, #235).
- The tray and `status --json` report pending Google Drive setup without polling Drive. The tray shows Waiting for storage when a journal read fails because storage is unreachable (#232, #233).
- `relocate` copies and repoints keyboard overlays with their clips. If the Medal library changes during copying, relocation preserves the latest database and asks for a new review (#236, #237).
- Windows setup refuses an older beta over a newer beta or its stable release and still allows repairs and upgrades (#241).

- `enroll recover --rollback` is accepted again; it was refused as an unknown
  option, so an interrupted enrollment could not be rolled back (#227).
- Launch no longer leaves a copy of Medal's native backup database in
  `Backups\native-identity` after every inspection. Copies kept by a failed
  inspection, and those left by earlier versions, are pruned to the newest
  three (#240).
- Upload settled clips to primary storage and replicas while the owning PC is
  idle, and prepare an uncommitted library checkpoint for finish to reuse.
  The tray shows All clips uploaded; quit and shutdown reuse verified media
  instead of copying it again. Recording and user activity pause idle work;
  outages keep ownership and local clips for retry. Clip-drive uploads default
  to 2 MiB/s while Medal runs (#212).
- Setup, uninstall and Check for updates no longer refuse because another PC
  holds the library. Setup changes only this PC's programs, so it now refuses
  only an active process, a retained session login or a session this PC holds,
  and still refuses when the journal cannot be read (#211).
- When another PC's upload has not changed for 30 minutes, the status, launch
  message and handoff wait window say that PC may be off, asleep or signed out,
  and to turn it on and sign in so it finishes, instead of saying it is still
  uploading. It keeps the library either way (#211).
- Refuse out-of-date switch requests and generation retention records from
  server storage. A stale request warns without interrupting recording;
  history, numbering and retention wait for a fresh record (#194).
- Download only missing cloud history generations and verify cached files
  against Drive checksums. Failed downloads clean up their scratch folders,
  and verification failures pause repeated status-view transfers (#195).

- Remove published beta releases superseded by a stable release after stable
  publication. Keep their Git tags so beta numbers stay increasing, and retain
  every draft, stable release and beta of a newer version (#197).
- Check for releases in the background at launch and reuse successful answers
  for a day, so slow or offline update checks no longer delay opening Medal.
  Explicit Check for updates still contacts GitHub directly (#198).
- Setup, uninstall and Check for updates no longer refuse on a PC that saved
  the configuration wizard but has not run `init` or `enroll` yet. Without a
  device identity it cannot own the library; a retained session, recovery
  evidence or session cache still refuses (#188).
- Running `init --apply` again after an interrupted first attempt in server
  or local mode now completes this PC's own unfinished library instead of
  refusing a non-empty folder. A folder left by another PC, a different
  library or an edited initialization is still refused unchanged, an existing
  library marker is never replaced, and opening an unfinished library now says
  so instead of suggesting the share is unreachable (#191).
- A storage failure while marking a prepared session Active now gives the
  start back in the same run (stopping the clip drive) and reports Waiting for
  storage or Blocked, instead of exiting with the drive mounted. Failing to
  remove this PC's own switch request no longer stops Medal from starting; the
  request expires by itself (#192).
- The release workflow tests run the bash steps with Git for Windows' bash and
  never the WSL launcher; without a usable bash they are skipped locally and
  fail in CI (#196).
- Create or join a library from the configuration wizard after saving settings,
  using the existing init/enroll previews and explicit confirmation. Skipped
  setup can be resumed through Configure; interrupted ownership still shows
  recovery status (#200).
- Give each PC an optional display name in the wizard or `deviceLabel` setting.
  Labels do not change its identity or the copied-profile guard. Status suggests
  a label when another PC has published under the same name (#199).
- Document how a persistent local copy keeps unreferenced replay-buffer files
  off primary storage, including the disk-space trade-off and Medal's memory
  buffer option (#201).
- Decode Git text as UTF-8 when checking promotion changelog headings on Windows.

## 1.5.0 — 2026-11-14

- The status view no longer says "Unknown / unreachable" on a PC that is not
  set up yet. Without a configuration it says so and points to Configure; with
  a configuration but before this PC's first command, it shows the library's
  real state, as `medal-sync status` does (#189).
- Check for updates no longer gives up on the setup download after five
  minutes in total. A slow connection that keeps delivering can finish; only
  a connection that delivers nothing for a minute, or Cancel, stops it (#190).
- Ignore a saved pause for an out-of-date journal copy when it ends later
  than any pause can last, as after the PC's clock was corrected backwards.
  It no longer blocks Medal Sync from reading the journal until then (#193).
- Stop trusting an out-of-date copy of the server journal. Windows can keep
  returning the old file after another PC replaces it, which left a PC waiting
  for a session that had already ended and could let a stale "Ready" start a
  second session. Journal reads are now checked against the folder listing;
  an older copy is refused (launch waits for storage), and every Medal Sync
  process on that PC stops reading it for a while so Windows fetches it again.
- Let cloud-mode `history list` and `history diff` download committed history
  when this PC's local history cache does not exist yet. An absent cache no
  longer reports the cloud library as offline; provider failures still refuse
  or wait, and reading history never changes ownership (#181).
- Preserve this PC's beta update preference when saving unrelated changes in
  the configuration wizard (#180).
- Explain the Windows SmartScreen warning for the unsigned installer in the
  README, getting started, installation guide and website, with a one-line
  PowerShell check of the download's SHA-256.
- Add a quick start and a "which mode should I pick?" list to the top of
  getting started.
- Prepare publishing to winget: a manifest generator for the first submission
  and a workflow that submits each later stable release.
- Python tests that run PowerShell are skipped when `pwsh` is not installed,
  except on GitHub Actions.
- Keep aborted-start recovery evidence and session logins when the cache disk
  is disconnected, inaccessible or cannot be inspected. Retention now requires
  a confirmed empty cache or a readable immediate parent proving it absent,
  and rechecks before removal, including interrupted retention trash (#182).

## 1.4.0 — 2026-11-05

- Use less CPU, memory and disk activity while Medal Sync runs:
  - The status view no longer reopens the library on every refresh. In Google
    Drive mode each refresh, every 5 seconds even with the panel closed,
    started rclone twice and made three Drive requests; it now makes one Drive
    request and starts nothing. In server mode it reads half as many files
    from the share.
  - The clip drive and cloud copies run rclone with `--use-mmap`, so upload
    and playback buffers go back to Windows as soon as a transfer ends.
  - Medal Sync's own code is precompiled, so every command, launch and status
    view starts with about a third less CPU. The download grows by about 2 MB.
  - The status heartbeat, written every 5 seconds during a session, is no
    longer forced to disk each time. Final results still are.
  - The once-a-minute check of Medal's shortcuts skips shortcut files that
    have not changed since they were last found correct.

- Change the Medal Sync icon from violet to charcoal and white to match Medal,
  with a thin lighter rim so it stays visible on dark taskbars. Tray status
  dots keep their colors.
- Handle two PCs being on at the same time more gracefully:
  - Medal starting at sign-in on one PC no longer sends a switch request to the
    PC that has the library, so that PC is not told to quit Medal just because
    another PC was turned on. Opening Medal yourself still asks. The sign-in
    launcher passes the new `launch --no-switch-request`.
  - Choosing **Wait and open when ready** reuses the request the launch just
    sent, so the other PC gets one notice instead of two.
  - While Medal is open, the status panel on the PC that has the library names
    every PC waiting for it, so a later notice cannot hide the request. A PC
    drops off as soon as it stops waiting. A PC never asks itself to switch.
  - When the other PC has already quit Medal and is only uploading, the
    launch message, the waiting window and the status panel say it hands off by
    itself, instead of asking you to quit Medal there.
- Add an explicit wait for another PC to hand off the library. Opening Medal
  while another PC owns it now offers **Wait and open when ready** (No is the
  default), with Cancel and a 15-minute limit; `launch --wait-for-handoff
  SECONDS` does the same for scripts. The wait keeps one switch request, shows
  the owner and whether that status is current, and backs off between checks.
  Only a released journal starts Medal, through the normal acquisition and
  launch checks; an unreachable server is never taken as a release. Cancel,
  timeout or Windows shutdown withdraws only that wait's request and starts
  nothing. A plain launch still returns at once (#32).
- Let a PC with existing clips `enroll` into a library whose primary is an
  rclone remote, such as `onedrive:MedalSync`, including cloud mode. Previously
  it could only set its own records aside with `launch --replace-local-library`.
  The preview reviews the same lossless union and also checks for conflicts on
  the primary and in this PC's local copy. If the primary is unreachable it
  waits (exit 3) and changes nothing. Apply copies into the persistent local
  copy, restores the union and hands the still-owned session to the normal
  finish. Only that finish uploads and verifies every clip, publishes the union
  and releases the library; an outage there is the usual pending wait.
  `enroll recover` continues, rolls back or finishes it (#95).
- Show the last cloud-copy check in text/JSON status, the status panel and
  privacy-filtered diagnostics. Failed and incomplete checks include recovery
  guidance; warnings clear after a passing check or a later verified handoff
  for that target. An incomplete check keeps earlier unresolved damage visible.
- Add **Retry cloud copies** to the status panel while Ready with optional
  copies pending. Progress and results stay visible, cancellation keeps copies
  pending, and closing the panel keeps the guarded retry running.
- Allow reviewed cleanup and trash purges of required cloud copies. Referenced
  and recent files remain protected. Applying cleanup invalidates this PC's
  receipt before moving files so its next handoff verifies the full copy again.
- Fix an interrupted `enroll --apply` (Ctrl+C, a closed window, a crash or a
  reboot) being given back as an aborted launch at the next start, which then
  suggested `launch --replace-local-library` and would have dropped this PC's
  own clips from Medal. Enrollment now marks the ownership it holds; launch and
  finish refuse to release it and name the review folder and `apply.json`.
  `enroll recover --out DIR` continues the enrollment from where it stopped,
  reusing verified copies, or with `--rollback` puts back this PC's original
  library and capture folder and gives the library back (#105).
- Fix one failed SSD cache delete after a successful handoff leaving a session
  login that blocked Windows setup, the configuration wizard and the portable
  updater for good. A finished session's login now moves to
  `finished-sessions/SESSION/` beside a receipt naming the committed generation
  before anything is deleted, so a leftover blocks nothing. The next launch or
  finish retries the cleanup, and so does `recover-start --session SESSION
  --apply`. A login without that receipt still blocks setup (#104).
- Fix the backup that `launch --replace-local-library` promises being deleted
  after about ten ordinary handoffs, together with the never-shared clips it
  held. That backup, and the ones `repair` and `relocate` take, now go to
  `Backups/kept-library-TIME-ID/`, which the automatic prune never touches.
  Only a reviewed `retention` removes them, as a new kind it lists and warns
  about (#106).
- Fix the portable updater refusing every configured install with
  `Medal Sync check failed: status --json.` It now checks readiness with
  `setup check`, as Windows setup does, before it takes the session lock, so
  `-Apply`, `-Uninstall -Apply` and `-Install -Apply` over retained state work
  again from any installed version. It still refuses while Medal or supervision
  runs, a session login is retained, or the library is not Ready (#98).
- Say to exit the status view, instead of to quit Medal, when the status view is
  the only thing keeping setup, uninstall or the portable updater from running
  (#109).
- Fix the status panel saying **Recording / Active** whenever Medal was open.
  It now says **Recording** only while Medal writes its replay buffer for a
  game, and **Medal open** otherwise, with a purple tray dot instead of red.
  `medal-sync status` says **Active (Medal open)**. If Medal keeps its replay
  buffer in memory, the panel always shows **Medal open**.
- Make switching PCs after quitting Medal much faster. The check that every
  library file is on the server looked up each file separately, several
  network round trips per file; with about 1,200 files that took around
  100 seconds. It now lists each server folder once and takes a few seconds.
  Any file a listing does not show is still checked directly before it is
  reported missing.
- Make clips open and play without long waits or stalls from a share. rclone
  hashed the whole clip over the network each time Medal opened it (and again
  on seeks that reopen it); the clip drive now identifies files by size and
  time instead (`--vfs-fast-fingerprint`). New configurations also keep played
  clips cached for an hour instead of five minutes (`mount.cacheMaxAgeSeconds`);
  existing configurations keep their value.
- Publish a beta for every merge to `dev`, as a GitHub prerelease of the next
  release, tagged `vMAJOR.MINOR.PATCH.NN-beta.N` (for example
  `v1.3.1.02-beta.1`). Betas are built and tested like releases but never
  marked Latest. Update checks offer them only on a PC that opts in with
  `"betaUpdates": true` in its configuration. A PC running a beta is offered
  the release it leads up to once it is published, and setup installs that
  release over the beta.

## 1.3.1.05 — 2026-11-01

- Add **Start Medal at sign-in** to the Medal Sync tray menu, and
  `medal-sync startup [--apply | --restore]`, so an installed copy can start
  Medal through Medal Sync whenever you sign in. Before this, only the
  portable `set-medal-startup.ps1` could do it, which needs PowerShell 7 and
  is not included in setup. It shows what will change and asks first, and it
  saves Medal's original entries in the same file the script uses, so either
  one can turn it off again. It needs a configuration first, and it reports,
  without changing, Windows' own Startup apps switch.

## 1.3.1.04 — 2026-11-01

- Fix an older portable copy starting at sign-in after installing with setup,
  so the status panel showed the old version after a restart. An installed
  copy now always owns Medal's startup entry, `medal://` handler and Medal
  shortcuts, and repoints any left on another launcher. This happens as soon
  as the installed launcher or status panel runs, not only after the next
  supervised session.

## 1.3.1.03 — 2026-11-01

- Fix **Check for updates** closing without a message as soon as the setup
  download began. The download progress window was updated from background
  threads, which Windows refused, and the update process crashed. Only the
  update window's own thread now touches it.

## 1.3.1.02 — 2026-11-01

- The configuration wizard shows only the fields the chosen storage mode uses,
  with a short explanation and example under each, and ignores values left in
  hidden fields. A new setup fills in the signed-in Medal account ID (with a
  **Detect** button to retry), and folder and file fields have **Browse...**
  buttons. Review, confirmation and save checks are unchanged.

## 1.3.1.01 — 2026-11-01

- Add Google Drive cloud mode for cross-PC library handoff without an SMB
  server. Each PC records to a persistent local copy; media and immutable
  library generations verify in Drive before ownership is released through
  conditional API metadata updates. Includes journal ID allocation, native
  configuration, interrupted initialization recovery, competing-start tests
  and a real rclone/WinFsp cloud handoff scenario. Live provider acceptance
  remains a separate opt-in test with a disposable synthetic collection.
- **Check for updates** now installs the update for you. One confirmation
  downloads the verified setup (or reuses a saved verified download). If Medal
  is open, an update window waits for you to quit Medal and for uploads to
  finish, then the status app closes and setup upgrades the same folder
  unattended and reopens the status panel. Medal is never closed for you.
  Cancel keeps the installer for later. Download folders for already installed
  versions are cleaned up.

## 1.3.1 — 2026-10-31

- Documentation validation now checks local Markdown section anchors, including
  same-page links, duplicate headings and explicit HTML anchors.
- Fixed: new configurations use control port 53684 so the clip drive leaves
  rclone's browser sign-in port free for renewed cloud credentials. Configuration
  validation warns existing setups using 53682 to change it once Ready.
- Fixed: transient SSD cache cleanup trouble keeps finish supervision running.
  Failed upload retries now appear in status and the tray with storage guidance;
  a queue entry still failing after 15 minutes needs action and retries with backoff.
- Fixed: simultaneous status and cloud-operation checks no longer mistake each
  other for a running session and cancel an otherwise safe cloud operation.
- Fixed: editing configuration in the setup wizard preserves required cloud
  copies. Targets can be explicitly required or optional, and Review calls out
  requirement changes and added or removed targets.
- Fixed: the setup wizard opens valid fractional session limits and displays
  hundredths of an hour. Saved numbers outside a control's display range show
  guidance and are preserved unless edited.
- Fixed: clips played from the server over a VPN or another network no longer
  stall a few seconds in with video lagging behind audio. The clip drive now
  fetches up to 256 MiB ahead of the player into the SSD cache instead of
  16 MiB, and `mount.bandwidthLimitMiB` and `mount.finishBandwidthLimitMiB`
  limit uploads only (`--bwlimit 5Mi:off`); before, they also capped playback.
- Update checks now offer to run the verified installer, close the status app
  and exit the updater so Windows setup can replace the installed version.
  Deferred or failed installation keeps the download available for retrying.
  The status panel and tray menu now have **Exit Medal Sync**, with guidance
  when Medal or a library operation is still active.
- Fixed: Medal shortcuts keep Medal's default icon when the launcher repairs
  them, including pinned taskbar shortcuts without an explicit icon path.
- Fixed: cloud-copy cleanup refuses duplicate or case-conflicting paths,
  unsafe names, links and malformed listing entries with an actionable message
  before writing a review or changing the copy.
- Fixed: `replica purge-trash` lists only the trash subtree once and deletes
  exactly the batches it reports as deleting, using the same set for its final
  count. A missing trash folder is empty; batches reported as kept stay kept.

## 1.3.0 — 2026-10-30

- Every merge to `main` now publishes a release automatically, tagged
  `vMAJOR.MINOR.PATCH.NN`. `NN` is a hotfix counter: `.00` when the merge
  changes the version in `Directory.Build.props`, then `.01`, `.02` and so on.
  Update checks, the portable updater and setup compare the counter
  numerically and still recognize earlier three-part versions. This release
  is tagged with three parts, `v1.3.0`, so 1.2.0 and earlier can still find
  it. Update 1.2.0 and earlier to it before the first hotfix is published;
  after that, those versions no longer see updates and need the newest setup
  downloaded from the Releases page once. Releases are published through the private
  `medal-sync-release` GitHub App, the only non-administrator allowed to
  create `v*` tags.
- Setup can add `medal-sync` to PATH, so the CLI runs from any new terminal.
  The option is off by default. It appends the program folder's `bin`
  directory to the system or user PATH, which also exposes the bundled
  `rclone` after any copy already on PATH. Clearing it on upgrade or repair
  removes only an entry setup added; uninstall removes the entry for the
  deleted folder.
- Check cloud copies on demand with `replica verify [--target NAME] [--apply]`.
  It reads back every file of the committed generation while Ready, never
  copies, replaces or deletes, and records per-target results (counts only) in
  `replica history`. Incomplete attempts never replace the last complete result.
  Missing or different files invalidate that target's incremental receipt and
  queue an optional target for `replicate retry`.
- Clean up unreferenced files and old version history at an optional cloud copy
  with a reviewed `replica prune --target NAME --out FILE`, then
  `replica prune --in FILE --apply`. Apply holds the journal writer lock, refuses
  any change since the review and only moves files into `.medal-sync-trash/`;
  `replica purge-trash` deletes old trash separately. Referenced and recent
  files are never planned.
- Remove old generations and this PC's old recovery folders with a reviewed
  `retention --out FILE`, then `retention --in FILE --apply`. The head, recent
  ancestors, recent generations, each PC's latest generation and the
  highest-numbered folder are kept. `generations/retention.json` records what
  was removed, so numbers are never reused and `history list` shows removed
  ranges instead of damage. Update every PC to 1.3.0 before applying.
- Fixed: invalidating a cloud copy's verification receipt no longer fails when
  no receipt was ever written.
- Fixed: rclone commands no longer wait on an invisible password prompt. The
  runner disables prompts and closes stdin so encrypted configs fail promptly
  through the existing configuration guidance.

## 1.2.0 — 2026-10-29

- Retry pending optional cloud copies while Ready with
  `replicate retry [--target NAME] [--apply]`. Preview first, then copy and
  verify the committed generation without taking ownership. Launch, shutdown,
  configuration changes and a changed journal cancel the retry; unfinished
  targets stay pending. Status and the tray show progress and the result.
- Optional incremental replication verification reads back only new or changed
  media, checking unchanged files for presence and size. Private receipts are
  bound to the library, source, destination, settings, credentials and each
  file's size and modification time. Missing, damaged or failed receipts force
  a full pass. `replication.fullVerifyEveryHandoffs` defaults to 1 (always full);
  raise it up to 100 to opt in, with a full pass at least every
  `fullVerifyEveryDays` (default 7, at most 30). Same-size corruption of unchanged
  media can go undetected until the scheduled full pass. Progress and finish
  results report planned file and byte read-back counts.
- Routine Medal app and recorder updates no longer require an exact version
  pair in Medal Sync. Readable version metadata, the exact supported schema,
  stopped-process checks, native-backup integrity/sidecar/lineage checks and
  verified handoff still apply. Individually reviewed builds are identified
  separately in compatibility reports; schema-compatible future builds continue
  automatically without a version-change warning. A future change to native
  backup behavior that retains the same schema cannot be guaranteed compatible.
- Native installations now repair Medal's overwritten per-user startup hooks
  when the user previously opted into that integration. They retain its existing
  launcher target; setup alone still does not opt users in or migrate shortcuts.
- `SUPPORT.md` now asks for a `diagnostics` summary in reports. The exporter
  was checked on a real Windows PC with an active library; its preview held no
  paths, names or IDs and saved nothing.
- Add `diagnostics [--out FILE]`, a privacy-safe summary to share when asking
  for help. It reports versions, schema compatibility, installation and
  storage mode, coarse free space, ownership state and refusal codes, built
  only from allowlisted fields. Library IDs, PCs and cloud copies become
  per-export tokens; paths, names, remotes, clips, configuration, credentials,
  logs and error messages are left out, and every value is checked against
  this PC's private values before it is shown. It works without configuration
  or storage, prints a preview, and saves the same summary to a new file only
  with `--out`. Nothing is uploaded.
- Add read-only `storage check [--json]`, which checks each rclone remote's
  sign-in before you record: the credential file opens without a prompt and
  one short listing or marker read succeeds. Each remote is reported as OK,
  offline, sign in again (naming the `rclone config reconnect` command),
  configuration problem, folder missing, marker missing or another library.
  Launch runs the same check before taking ownership; outages are ignored and
  problems show as a notice in the status panel and `status`. Set the optional
  `replication.credentialCheck` to `"REFUSE"` to keep Medal closed while an
  rclone primary or required target needs attention (default `"WARN"`).
- Limit the clip drive's upload speed with `mount.bandwidthLimitMiB` while
  Medal runs and `mount.finishBandwidthLimitMiB` after it exits (both optional,
  1 to 10000 MiB/s, unlimited by default), so uploads over a VPN do not compete
  with the game. The limit switches through rclone's control API; a failed
  switch is reported and never blocks recording or finishing. `mount-plan`
  shows the `--bwlimit` flag.
- Work now lands on a new default `dev` branch, which may be briefly broken.
  Only `dev` merges into `main`, after every Windows suite passes, so `main`
  always works and is the only branch releases are built from. Branch and tag
  rulesets are kept in `.github/rulesets` and applied with
  `scripts/setup-github-rulesets.ps1`.
- `public-source.json` now records which Windows CI suites each file affects.
  Pull requests into `dev` run only those suites, so a documentation change
  runs none and a unit-test change runs only the unit tests.
  `python scripts/update-source-manifest.py --affected origin/dev` shows what a
  branch needs.
- Releases no longer need a hand-made release or tag. Merging a version bump to
  main builds, verifies and attests that commit and creates one draft release
  targeting it. Publishing the draft creates the tag.
- Each release has a milestone titled with its version. Merged pull requests
  and the issues they close join the next release's milestone automatically,
  and publishing a release closes it. A Medal Sync project board with Board,
  Triage, Releases and Pull requests views tracks planned and active work; see
  [maintainer triage](docs/triage.md#project-board).
- New [command reference](docs/commands.md) and
  [configuration reference](docs/configuration.md) list every command, exit
  code, `config.json` field, default and limit in one place.

## 1.1.0 — 2026-10-29

- Release downloads carry a GitHub build provenance attestation. Check that a
  setup EXE or ZIP was built from the tagged source with
  `gh attestation verify FILE --repo Larson-Logan/medal-sync`.
- Lower background CPU, memory and disk use. While Medal runs, the supervisor
  re-checks the Medal process it already found instead of listing every process
  each poll, and rewrites the private status file only when status changes or
  every 5 seconds (was 2). The tray reads status every 5 seconds while its panel
  is closed (every second while open). Reading and checking a library snapshot
  is about twice as fast with a third of the allocations, and a snapshot no
  longer keeps a serialized copy of the library in memory. File hashes reuse a
  pooled buffer.
- Medal Sync has its own icon on its program, shortcuts, uninstall entry and
  windows. The notification-area icon replaces the generic Windows icons and
  shows a colored dot for the current state (green Ready, red recording, blue
  working, gray waiting, amber attention needed). The icon is drawn by
  `scripts/generate-icon.py`.
- Warn while recording when the cache's disk or the persistent copy's disk runs
  low on space, again when it reaches the `mount.minFreeGiB` reserve, and when
  space returns. Folders on one disk share a notice; hysteresis and a 30-minute
  quiet period prevent repeats; a disk that cannot be measured is reported as
  unknown. Checks run in the background so a slow disk cannot delay
  supervision. The warning level defaults from the reserve and can be set with
  the optional `mount.spaceWarningGiB`.
- Add read-only `history list` and `history diff`. The list follows the
  committed head's ancestry, marks generations left by abandoned switches as
  uncommitted and reports damaged or missing history as incomplete. The diff
  counts added, removed and changed clips, deletion records and changed fields
  between two generations of the same schema; per-clip titles and paths are
  written only to a new file named with `--out`.
- `status --json` now prints a documented, versioned status document (format 1)
  instead of the raw ownership journal: the tray's phase and next step,
  `safeToSwitch`, the journal without device IDs, switch requests with their
  age, pending cloud copies and the last verification time. When storage is
  unreachable it still prints this document, with exit code 3. `status` no
  longer looks up Medal or creates this PC's identity.
- A finish that fails at primary storage or a required replica is retried with
  backoff (30 seconds up to 10 minutes) instead of every few seconds, so a
  conflict or full quota no longer restarts copy and verification continuously.
  Failures that waiting cannot fix (sign-in rejected, missing credential file,
  unreadable rclone configuration, conflicting file, full quota, failed
  verification) are reported as *Action needed* with the cause and the next
  step, instead of *Waiting for storage* or "unreachable or busy". Launch still
  starts Medal when every clip is local, and warns that the handoff will need
  the fix.
- Handoff requests older than six hours no longer prompt the owner PC. `status`
  marks them as old, and the owner's next session removes them without ever
  deleting a newer request from the same PC. Each new request notifies once.
- A log write that fails (full disk, a file held by another program) no longer
  ends session supervision while Medal runs. Unwritten lines are kept and
  written later; several Medal Sync processes can now share and rotate the log
  safely. When supervision stops while Medal is open, the launcher shows its
  message as a passive notice instead of a dialog that takes focus.

- Tighten command-line checks. A repeated option, or an option given another
  option as its value (`--reason --apply`), is now a usage error that names it.
  Session, device and library IDs must be exactly 32 lowercase hex characters
  with nothing after them, so `recover-start` reports a usage error instead of
  crashing on an ID ending in a newline. `capacity` rejects zero, negative, NaN,
  infinite and oversized numbers as usage errors.
- `status --json` exits 3 with `{"storage":"unreachable",...}` when the shared
  storage or journal cannot be reached, as plain `status` does, so scripts can
  tell an outage from a refusal.
- `abandon` previews now refuse exactly when `--apply` would: on a Ready
  library, a mistyped session ID or a blank reason.
- Clip drive health messages name the folder the drive actually serves (the
  local copy when one is set) instead of the primary storage.
- Measure free space on the disk that actually holds the cache and persistent
  copy, so disks mounted inside folders, `subst` letters and second letters for
  one disk are budgeted correctly. Refuse a FAT/FAT32 cache or persistent copy
  (files of 4 GiB or more do not fit), and a cache on a network drive, RAM disk
  or optical drive, in the setup wizard and before recording; `inventory` lists
  each storage disk, its file system and any problem.
- Report an unplugged cache or persistent-copy disk as *Waiting for storage*
  instead of an error, and refuse a first download that would leave less than
  the minimum free space before copying anything.
- Accept every rclone remote name rclone allows, including spaces, dots, `+`
  and `@`, and absolute server folders such as `sftp-home:/srv/media/Medal`.
  The setup wizard now accepts an rclone primary and checks its credential
  file, and `inventory` no longer reports an rclone primary as unreachable.
- Retry an atomic state-file replacement for about a second and a half when
  an antivirus scanner, indexer or sync client briefly holds the file, on local
  disks and SMB shares.
- Add an optional copy-and-paste agent prompt to the setup guide. It lets a
  coding agent gather this PC's details, ask the remaining questions and
  prepare a validated `config.json`, stopping before library creation,
  enrollment or startup changes.
- Retain stopped aborted-start logins separately from unfinished sessions, keeping
  unverified cache bytes intact so recovered startup failures no longer block setup.
  `finish` recovers STARTING without launching; `recover-start` previews and
  explicitly retains older orphan logins only when their cache is absent or empty.
- Harden rclone primaries: cap listing output, refuse unsafe, linked or
  duplicate remote file names, refuse a reparse-point SMB marker, keep
  pending-replica evidence when a later target fails, and fix `config create`
  and configuration review for rclone primaries. Add a cloud primary example
  config and real-rclone integration checks.
- Allow primary media storage on a named rclone remote (OneDrive, Google Drive,
  Dropbox, S3-compatible, or a personal server over SFTP/WebDAV) as well as an
  SMB share. An rclone primary records to `localCopyRoot`; the ownership
  journal stays on the server. `storage init-primary` prepares an empty primary
  so primaries can be switched.
- Hydrate only clips the primary holds; clips held only by this PC upload and
  verify at finish. Launch starts offline when every clip is already local.
- Make cloud replicas best-effort by default: an offline or failing replica is
  recorded in `replication/pending.json` and retried on the next finish while
  handoff continues. Set `"required": true` on a target to keep it blocking.
- Report storage outages as a calm "Waiting for storage" state with backoff
  retries instead of an unknown or error state. Ownership and media stay on the PC.
- Report missing or null library IDs as invalid configuration, with a field
  diagnostic and controlled refusal instead of an unhandled exception.
- Add an exact preview/apply workflow for stale persistent local media. Show
  matches to retained server history separately from unknown local changes,
  preserve replaced bytes, and retain ownership until interrupted refreshes
  resume and verify the whole reviewed file set.
- Add a native configuration wizard with local/SMB storage, optional persistent
  copies and cloud replicas, exact configuration review and explicit saving.
  Existing setups retain their identity and require Ready; changes receive a
  verified backup and atomic replacement. Enrollment remains a separate review.
- Fix `mount-plan` refusing its own `<session>` placeholder. The plan is
  validated with a sample session ID, then shown with the placeholder and a
  quoted rclone path when it contains spaces.
- Add a native tray status panel with supervisor progress, available upload
  counts, required replica, confirmation time and safe finish retry. Stale or
  unreachable status is explicit; closing the view leaves supervision intact.
- Keep repeated background notices in the status panel without taking focus.
  Windows setup includes a Medal Sync Status shortcut.
- Retain ownership when an aborted startup cannot verify that its mount stopped,
  and retry cleanup on the owning PC.
- Recheck the library after final server verification and mount shutdown before
  publishing or releasing ownership; serialize live repair and relocation with
  the session supervisor.
- Hand off intentional empty-library generations to PCs with older committed
  entries, retaining backups and refusing unshared local changes without review.
- Refuse audit and repair checkpoints from another account or an incompatible
  schema before planning changes.
- Refuse Windows device names, malformed UNC roots and separators inside appended
  path segments before accessing or replicating media.
- Keep authenticated rclone control requests on reviewed loopback endpoints,
  refuse redirects and bound status responses; failures retain unknown state.
- Audit direct and transitive NuGet dependencies during restore and fail builds
  for reported vulnerabilities at every severity.

## 1.0.0 — 2026-10-28

- Fresh Medal build/schema checks before launch and publication, with automatic
  update warnings during sessions and a configuration-independent
  `compatibility --json` report. Incompatible updates retain ownership and cache
  while uploads drain. Reviewed updates publish their current build versions.
- Enrollment permits different reviewed compatible Medal app builds with the
  pinned recorder and an identical supported schema. Version files are read
  independently, and changed counter columns report unsupported schemas.
- Native update shortcut checks stable releases before configuration and offers
  a cancelable setup download with size and SHA-256 verification.
- Setup explains install, repair and upgrade actions, repairs damaged CLI files
  using the registered version, and guards against accidental program relocation.
- The bundled uninstaller explains retained data and rechecks readiness after
  confirmation. Native integration checks its EXE, log and Windows registration.
- Portable changes block native setup and library startup, refuse native program
  layouts, and accept stable release tags with or without the `v` prefix.
- Unconfigured desktop launches show the expected configuration location and
  setup guidance before probing Medal. Sign-in launches exit quietly until setup.
- Reopening an already supervised Medal window no longer waits for a release
  check. Busy-session messages explain that upload and verification must finish.
- First-launch Medal links travel through the guarded startup, replacing delayed
  background forwarding. Repeated sign-in launches do not reopen Medal or display
  busy-session dialogs.
- Windows process-start failures explain how to retry while retaining the session
  and cache. Invalid sync exclusion entries and oversized cache durations report
  configuration errors instead of crashing.
- Expanded GitHub issue forms for bugs, features, setup questions and documentation.
- Public support, contribution and moderation guidance, with maintainer triage
  labels and a pull request template that records validation and recovery behavior.
- Grouped monthly minor/patch dependency updates, integration-project coverage
  and label-based generated release notes.

## 0.4.0 — 2026-10-27

- Verified native-backup compatibility for Medal 2644.591.1 with recorder
  2643.3040.1; unknown app/recorder pairs remain refused.

- Native setup bundles pinned rclone and its license, and offers the pinned
  WinFsp MSI for all-users installation. Dependency downloads are verified.
- Local mode supports a persistent collection and cloud replicas without SMB.
- Optional replica versioning preserves prior destination files before updates;
  configurable bandwidth limits support slower connections.
- Reproducible integration tests run real rclone transfers, cancellation/retry,
  real WinFsp mounts, sequential synthetic PCs and uniquely identified native setup.

- Generic `MedalSync` code namespace and profile-based defaults, with existing
  configurations, identities and compatibility mutexes retained.
- Optional persistent local recording storage with verified upload to SMB.
- Required OneDrive, Dropbox and Google Drive media replicas through named
  rclone remotes, exact file lists and byte verification before handoff.
- Replica failures, conflicts and shutdown interruption retain ownership and
  media; successful verification produces a private receipt.
- Setup storage guidance, WinFsp detection, per-user installation selection
  and an offline guide available from the Start menu.
- Expanded storage documentation, GitHub overview and credential-file hygiene.

## 0.3.0 — Unreleased

- Native Windows setup EXE with a Program Files destination, Start menu and
  optional desktop shortcuts, in-place upgrades and Installed apps uninstallation.
- Writable per-user state stays separate from program files; existing physical
  profile and AppData configurations are retained without copying identities.
- Setup verifies running applications and library readiness before installation,
  and prevents new library operations while installation or uninstall is open.
- Machine-wide installation owns its shortcuts and preserves existing portable
  Medal startup integration. It never automatically closes Medal or reboots.
- GitHub releases publish the standard setup EXE alongside the advanced portable ZIP.

## 0.2.0 — Unreleased

- Versioned Windows x64 packages with manifests and SHA-256 checksums.
- One shared version for both self-contained executables.
- GitHub CI for pull requests and main; tagged builds create draft releases.
- Installer, updater and uninstaller with backups and recovery receipts.
- Automatic public GitHub release checks on desktop launch.
- Public source export, generic examples and contributor guides.
- Unconfigured inventory no longer probes a developer's server address.

## 0.1.0

Initial companion with SSD-cached storage, serial library handoff, guarded
database restore, removal review, Windows launcher and shutdown handling.
