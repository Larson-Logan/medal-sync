# Privacy policy

Effective when published. This policy covers the Medal Sync Windows application
and its installer, in every released version. Medal Sync is free, open-source
software. It is an independent project, not made by or affiliated with Medal,
Ascent or any storage provider.

## Summary

- The project runs no servers for your data. It has no accounts, analytics,
  advertising or automatic crash reports, and the maintainers never receive
  your clips, library, settings or sign-ins from the app.
- Your clips and library records go only to the storage you configure.
- The app contacts GitHub to check for and download updates.

## What is stored, and why

**On your PC.** Medal Sync keeps its settings, a random device ID, a device name
made from your Windows computer and user names, library backups, session records
and logs in your user profile, normally `%USERPROFILE%\.medal-sync`. It uses
them to run, verify and recover the library. It reads Medal's local database and
changes its library records and capture-folder setting. Clips and caches are kept
in the folders you choose.

**On shared storage you configure.** Depending on the storage mode, this can hold:

- your clip media;
- library snapshots and history, including clip titles, file references and
  other library records;
- ownership records with the library ID, your Medal account ID, device IDs and
  names, and times. These decide which PC may use the library.

Optional cloud copies hold clip media only. Medal logins, full Medal databases
and storage credentials are not copied to shared storage. Ascent mode copies
the files in your Ascent recordings folder and a library marker to the server
folder you choose.

## What is sent, and to whom

- **Your SMB server or NAS**, if you configure one, receives the data above.
- **Google Drive, OneDrive, Dropbox or another rclone remote**, if you configure
  one, receives the data above. Its own terms and privacy policy apply to what
  it holds and to the network requests it receives.
- **GitHub** receives update checks and update downloads. These carry no
  settings, account details or credentials, but GitHub sees your IP address and
  ordinary request details. See the
  [GitHub privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

Medal and Ascent are separate applications with their own privacy policies.

## Sign-ins and credentials

SMB access uses the login Windows already has. For cloud storage you sign in on
the provider's own page in your browser, through rclone, so Medal Sync never
receives your password. The resulting access tokens are stored on your PC in the
rclone credential file. rclone uses them to transfer files. In cloud mode Medal
Sync also reads the access token to call the provider's API for ownership
records. Tokens go only to the provider that issued them. Anyone who can read
the credential file can use them, so keep that file private.

## Security

Transfers to Google Drive, OneDrive, Dropbox and GitHub use HTTPS. For SMB and
other rclone remotes, protection in transit depends on how you set them up.
Medal Sync does not add its own encryption to clips, library records or the
credential file. Access is controlled by your Windows account, your server and
your provider. Report vulnerabilities as described in [SECURITY.md](SECURITY.md).

## Diagnostics

Logs stay on your PC. `medal-sync diagnostics` creates a support summary only
when you run it, leaves out paths, names, clips, credentials and logs, and sends
nothing. Anything you choose to post in a GitHub issue is public.

## Retention, deletion and removal

- Data stays until you remove it. Deleting a clip in Medal does not by itself
  delete copies on shared storage or in the cloud.
- `medal-sync primary prune`, `replica prune`, `purge-trash` and `retention`
  remove old copies and history after you review them. See the
  [storage guide](docs/storage.md).
- Uninstalling removes the program but keeps your settings, logs, backups,
  recordings and shared library.
- To remove everything, finish and exit Medal Sync, uninstall it, then delete
  its folder in your user profile, your cache and local copies, and the library
  folders on your server or cloud storage. Keep any clips you want first.
- To end cloud access, revoke rclone's access in your provider's account
  settings and delete the credential file. Files already stored there remain
  until you delete them.

The maintainers hold none of this data, so they cannot retrieve or delete it
for you.

## Your choices

You choose the storage mode, folders, providers and optional copies. Local
storage mode without cloud copies keeps clips and library records on your PC.
Installing betas is off unless you turn it on.

## Changes and contact

Changes to this policy are published in this file, and its history is public in
the repository. For questions,
[open an issue](https://github.com/Larson-Logan/medal-sync/issues/new/choose)
without including private data.
