# Ascent mode

[Ascent](https://www.ascent.gg/) is a game recorder that can replace Medal. It keeps your clip list in your Ascent
account, so every PC you sign in to lists the same clips, but the video files stay on the PC that recorded them.
Another PC shows "The source file is not on this PC" until the file is there.

Ascent mode makes Medal Sync copy the files in Ascent's recordings folder to a server folder and back, so every PC has
every clip. It does not use Medal's library, journal or clip drive, and it works whether or not you still use Medal.

## How it keeps clips safe

- **Copy only.** A sync copies new files in both directions. It never deletes a file and never replaces one that is
  already there.
- **Verified copies.** Each file is written to a hidden `.medal-sync-partial` folder on the other side, read back and
  compared by SHA-256 with the bytes read from the source, and only then renamed into place. Ascent and your other PC
  never see a partial file.
- **Finished files only.** A file still being recorded or imported is skipped: it must be unchanged for the settle
  time (two minutes by default) and not open for writing. In the background, the status app waits until nothing in the
  recordings folder has changed for the settle time.
- **Removals are reviewed.** When a clip you synced before is gone from one side, sync neither copies it back nor
  deletes the other copy. `ascent removals` lists those clips; accepting moves the remaining copy to a
  `.medal-sync-trash` folder on that side instead of deleting it.
- **Conflicts are left alone.** Two different files with the same name are reported and neither is touched.
- **Library markers.** `ascent init` writes a hidden `.medal-sync-ascent` file with the library ID into both folders. A
  sync refuses a folder whose marker is missing or belongs to another library, and an unreachable server is a wait,
  never a removal.

Files and folders whose name starts with a dot (such as Ascent's `.importing` staging folder), `desktop.ini` and
`Thumbs.db` are never copied.

## Set it up

1. In Ascent, open **Settings** and set the recordings folder, for example `D:\Ascent`. Use the same folder on every PC.
2. Create an empty folder for it on the server, for example `\\server\Data\Media\Videos\Ascent`. If the server share
   is also synced by Syncthing, exclude that folder there, as you would the Medal clip folder.
3. Preview, then set up Ascent mode on the first PC:

   ```powershell
   medal-sync ascent init --local-root D:\Ascent --remote \\server\Data\Media\Videos\Ascent --replaces-medal
   ```

   Add `--apply` to save it. With `--replaces-medal`, signing in to Windows opens Ascent through Medal Sync instead
   of Medal, and the status app starts and keeps the files moving. Ascent starts with its own settings, so turn on its
   open-minimized setting to keep it in the tray. If Ascent's own startup entry is on in Settings > Apps >
   Startup, Windows starts it and Medal Sync leaves it alone. Medal Sync's startup entry (**Start Medal at sign-in**
   in the status app) must stay on. Leave `--replaces-medal` out if you still use Medal on that PC.
4. Run `medal-sync ascent sync` to preview the first copy, then `medal-sync ascent sync --apply`.
5. On each other PC, run the same `ascent init` with that PC's recordings folder. It joins the library the server
   folder belongs to.

The settings are saved in `ascent.json` in the Medal Sync folder (`%USERPROFILE%\.medal-sync` for most installations);
which files each PC has synced is in `ascent-sync-state.json` next to it. Copy activity is logged to
`logs\ascent-sync*.log`. The optional `settleSeconds` setting (30 to 3600) changes the settle time.

## Day to day

The status app runs `ascent sync --apply --when-quiet` every ten minutes in the background at low priority, so new
clips reach the server soon after you record them and appear on your other PCs the next time their status app runs.
You can also run it yourself at any time.

| Command | What it does |
| --- | --- |
| `ascent status` | Shows the last completed sync and what a sync would copy, skip or hold for review. |
| `ascent sync [--apply] [--when-quiet]` | Previews or copies new files both ways. `--when-quiet` waits (exit code 3) while Ascent is writing. |
| `ascent removals --out FILE` | Writes a review of clips removed on one side that are still on the other. |
| `ascent removals --in FILE --apply [--restore]` | Applies that exact review: moves each remaining copy to `.medal-sync-trash`, or with `--restore` copies it back. A review that no longer matches changes nothing. |

To delete a clip everywhere, delete it in Ascent, run `ascent removals --out review.json`, check the list and apply it.
Empty the `.medal-sync-trash` folders yourself once you are sure.
