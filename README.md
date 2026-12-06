# Multiple Remote Sync — Jellyfin plugin

Compare your **movies** and **music** libraries with libraries on other Jellyfin servers, see what
is missing or different, and bring media over through a scheduled download queue.

- Log in to remote servers with a normal **username and password** (no API key needed).
- Define **synchronizations**: which libraries, where to download, when to compare and when to
  download, which kind of differences and which filter.
- Review the results with links to each item in the local and remote web clients, mark what you
  want, and let the queue download it inside the sync's time window — or right away.

Requires **Jellyfin 12.x**. The UI is in Spanish.

## Installation

### From the plugin repository (recommended)

1. In Jellyfin: *Dashboard → Plugins → Repositories → +* and add
   `https://raw.githubusercontent.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/main/manifest.json`
2. Install **Multiple Remote Sync** from the *Catalog* and restart Jellyfin.

### Manually

Download `multiple-remote-sync_<version>.zip` from the
[releases](https://github.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/releases), extract it into
`<jellyfin config>/plugins/MultipleRemoteSync_<version>/` and restart Jellyfin.

The plugin page appears in the dashboard side menu as **Multiple Remote Sync**.

## Usage

1. **Credentials**: add one per remote server / user (name, URL, username, password). The login
   is tested when saving. The remote user needs the *Allow media downloading* permission.
2. **New synchronization**:
   1. credential, type (movies or music) and one or more local and remote libraries of that type.
      All local libraries are compared as a whole against all remote ones: an item in any local
      library counts as present, and an item found in several remote libraries is offered once
      (the best copy),
   2. destination: the library itself (missing items are downloaded into it and differing items
      replace the local file) or another folder (everything goes there, the library is untouched),
   3. schedules: automatic comparison (days + time) and download window (days + from/to; it may
      cross midnight),
   4. kinds of differences: only remote, different, in alternate folder, same, only local,
   5. filter: text, year range, minimum resolution (movies), lossless only (music), "remote is better",
   6. optionally queue everything that matches automatically after each comparison.

   Any number of syncs can exist as long as they differ in some parameter.
3. Each sync has **Compare now**, **Download now** (its queued items, ignoring the window),
   **View**, **Edit** and **Delete**. *View* shows the last comparison with links to open every item
   in the local or remote web client; tick items and press *Mark for download*.

## How it works

- **Matching**: movies by TMDb/IMDb id, then title + year. Music by MusicBrainz track/recording id,
  then album artist + album + disc + track number, then album artist + album + title.
  Items that match but differ (resolution, codec, bitrate, container, size) are flagged, and
  "remote is better" is set for higher resolution, higher bitrate or lossless vs lossy.
- **Queue**: persistent, one transfer at a time, survives restarts; it can be paused, reordered,
  cancelled, retried and forced to run now. Files are written as `*.rcpart` and moved into place
  when complete; replacements can keep the old file as `*.bak`. A library scan is queued when the
  queue becomes empty.
- **Alternate folders**: custom destinations are remembered and scanned when comparing (by file
  name + size); items found there are reported as "in alternate folder" and never downloaded
  automatically again.
- **Folder picker**: the "other folder" field opens a server folder browser with suggestions (library folders, alternate folders), lets you create folders and checks Jellyfin can write there.
- **View**: `# A…Z` letter bar and pages of 100 items; selections are kept across pages and letters.
- **Destinations**: movies go to `<folder>/<remote movie folder or "Name (Year)">/<remote file name>`,
  music to `<folder>/<Album Artist>/<Album>/<remote file name>`.
- **Time zone**: schedules use the server's local time. The official Docker image runs in UTC unless
  you set `TZ` (e.g. `TZ=Europe/Madrid`).
- **Security**: the API is admin only. Remote passwords are stored in the plugin configuration XML
  (needed to log in again when a session expires); protect your Jellyfin config directory.

## Building

Only Docker is needed (the build runs in the .NET 10 SDK image):

```sh
./build.sh                       # VERSION=1.2.3.4 ./build.sh for another version
```

Output: `dist/MultipleRemoteSync_<version>/` (folder to copy into `plugins/`) and
`dist/multiple-remote-sync_<version>.zip` (release asset).

### Releasing

```sh
VERSION=1.0.1.0 ./build.sh
scripts/add-release-to-manifest.py 1.0.1.0 "What changed"
gh release create v1.0.1.0 dist/multiple-remote-sync_1.0.1.0.zip --title v1.0.1.0 --notes "What changed"
git commit -am "Release 1.0.1.0" && git push
```

## License

[GPL-3.0](LICENSE)
