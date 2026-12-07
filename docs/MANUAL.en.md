# Multiple Remote Sync manual

*[Versión en español](MANUAL.es.md)*

[![Donate with PayPal](https://img.shields.io/badge/Donate-PayPal-00457C?logo=paypal&logoColor=white)](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2) If you find the plugin useful, you can support it with a [donation](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2).

Multiple Remote Sync is a Jellyfin plugin for keeping **your own Jellyfin servers** in sync: for
example your home server and the one at your holiday home, a backup server, or a new server you are
moving to. It compares your **movies**, **TV shows** and **music** libraries with those on your other server,
shows what is missing or different, and downloads what you choose through a queue that works during
the hours you set.

The interface is available in **English** and **Spanish** and follows the display language set in
Jellyfin.

- [Installation](#installation)
- [Concepts](#concepts)
- [1. Credentials](#1-credentials)
- [2. Creating a synchronization](#2-creating-a-synchronization)
- [3. The synchronization card](#3-the-synchronization-card)
- [4. Viewing results and marking items for download](#4-viewing-results-and-marking-items-for-download)
- [5. The transfer queue](#5-the-transfer-queue)
- [How items are matched](#how-items-are-matched)
- [Where files are saved](#where-files-are-saved)
- [FAQ](#faq)

## Installation

You need **Jellyfin 12.x** and an administrator account.

**From the plugin repository (recommended)**

1. *Dashboard → Plugins → Repositories → +* and add:
   `https://raw.githubusercontent.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/main/manifest.json`
2. Install **Multiple Remote Sync** from the *Catalog* and restart Jellyfin.

**Manually**

Download `multiple-remote-sync_<version>.zip` from the
[releases](https://github.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/releases),
extract it into `<jellyfin config>/plugins/MultipleRemoteSync_<version>/` and restart Jellyfin.

The plugin appears in the dashboard side menu as **Multiple Remote Sync**. Install it on the server
that should receive the media; the other server needs nothing installed.

> **Time zone:** schedules use the server's local time. The official Jellyfin Docker image runs in
> UTC unless you set `TZ` (e.g. `TZ=Europe/Madrid`).

## Concepts

| Concept | What it is |
|---|---|
| **Credential** | URL, username and password of your other Jellyfin server. |
| **Synchronization** | Which libraries to compare, where to download, when to compare and download, which differences matter and which filter applies. You can have as many as you want as long as they differ in something. |
| **Comparison** | Reads the libraries on both sides and classifies every item. |
| **Queue** | Pending downloads. One item at a time, only inside the sync's download window (or when you force it). |

## 1. Credentials

![Credentials](images/en/01-credentials.png)

Press **+ New credential** and enter a name, the URL of the other server, username and password.
The login is tested when saving.

- No API key is needed: the plugin logs in as a normal user.
- The remote user needs the **Allow media downloading** permission.
- The password is stored in the plugin configuration so it can log in again when a session expires.
- **Test** checks access again. A credential used by a sync cannot be deleted.

## 2. Creating a synchronization

Press **+ New synchronization**. The form has six steps:

![Synchronization editor](images/en/02-editor.png)

**1 · Credential and libraries**

- Choose the credential and the **type** (movies, TV shows or music).
- Tick **one or more local libraries** and **one or more remote libraries** of that type. All
  libraries on each side are merged and compared with each other:
  - an item in *any* of your local libraries counts as "already have it";
  - an item found in several remote libraries is offered **once**, using the best copy.
- The name is optional; when empty it is built from the library names.

**2 · Where to download**

- **Into the library**: missing items are downloaded into the chosen library folder, and
  "Different" or "Same" items **replace** your local file (optionally keeping the old one as `.bak`).
- **Into another folder**: everything goes there and your library is untouched. Clicking the field
  opens a server folder picker:

![Folder picker](images/en/03-folder-picker.png)

  - **Suggestions**: `/media`, your library folders and the alternate folders already in use.
  - Click a folder to enter it and **⬆** to go up. You can also type a path and press Enter.
  - **Create** makes a new folder inside the current one.
  - **Use this folder** checks that Jellyfin can write there before accepting it.

**3 · Schedules**

- **Comparison**: days and time of the automatic comparison (can be disabled).
- **Downloads**: days and a *from–to* window. If "to" is earlier than "from", the window ends the
  next day (e.g. 23:00–06:00).

**4 · Kinds of differences** you are interested in (**All** ticks or unticks every kind):

| Kind | Meaning |
|---|---|
| Only remote | You don't have it. |
| Different | You have it, but the file differs (resolution, codec, bitrate, size…). |
| In alternate folder | Already downloaded into a folder outside the library. |
| Same | You have an identical copy. |
| Only local | Only you have it (informational, nothing is downloaded). |

The kinds you tick are the tabs you see in **View**, the counts on the sync card and what
*Automatically queue…* queues. What you don't tick is neither shown nor downloaded.

**5 · Filter**: text (title, series, artist, album, file name), year range, minimum resolution (movies and TV shows),
lossless only (music) and, for "Different", only when the remote copy is better.

**6 · Accept**: with *Automatically queue…*, everything matching the kinds and filter is queued after
each comparison. Otherwise you choose in **View** what to download.

Saving a new synchronization starts its first comparison.

## 3. The synchronization card

![Synchronization card](images/en/04-sync-card.png)

Each synchronization shows a summary (credential, destination, next schedules, kinds, filter, last
comparison result and queued items) and these buttons:

| Button | Action |
|---|---|
| **Compare now** | Runs the comparison right away. |
| **Download now** | Downloads this sync's queued items now, ignoring the window. |
| **View** | Opens the result of the last comparison. |
| **Edit** | Change any parameter. |
| **Delete** | Asks for a second click to confirm; also removes its queued items. |

## 4. Viewing results and marking items for download

At the top there are **tabs** for each kind of difference with their counts, the **All # A … Z**
letter bar and a search box.

- With no letter selected everything is shown, in pages of 100. Clicking a letter shows only what
  starts with it (accents are ignored; digits and symbols go under `#`). Letters with no items are dimmed.
- Every item has **↗ Local** and **↗ Remote** links that open it in a new tab, so you can check it
  before marking it.
- **Details** shows the list as a table with the media information of both copies; **Mosaic** shows
  a grid of posters and covers (taken from your server, or from the other one when you don't have the
  item). Click a picture to tick it. The choice is remembered in your browser.

![Mosaic view](images/en/09-view-mosaic.png)

- Tick what you want and press **Mark for download**. Ticks are kept when you change page, letter or
  mode; the button shows how many items are ticked in the tab.

### Music: albums, artists or songs

For music syncs, **View by** chooses the grouping (default **Albums**):

![Albums view](images/en/05-view-albums.png)

- **Albums**: one row per album with artist, year, number of songs and a quality summary. Ticking
  the album ticks all its songs; **▸** expands it to tick or untick single songs. When only some are
  ticked, the album checkbox is shown as partially checked.
- **Artists**: one row per artist, expanding into its albums, and each album into its songs.

![Artists view](images/en/06-view-artists.png)

- **Songs**: the full list of songs, one per row.

![Songs view](images/en/07-view-songs.png)

In *Albums* the letter is the album name's; in *Artists* and *Songs*, the artist's.

### TV shows: series, seasons or episodes

TV show syncs work the same way with **View by** **Series** (default), **Seasons** or **Episodes**:
tick a whole series, expand it into its seasons and each season into its episodes (shown as
`S01E02 · Title`). The letter is always the series name's. In *Mosaic*, series and seasons show their
poster and episodes their still image.

![Series view](images/en/10-view-series.png)

![Seasons in mosaic](images/en/11-view-seasons.png)

## 5. The transfer queue

![Queue](images/en/08-queue.png)

- The header shows how many items are queued and how much is left to download, in GiB.
- Items are downloaded **one at a time**. Items queued by a sync wait for its window
  (*Waiting for window*).
- Per item: **▲ ▼** to reorder, **Run now** (ignores the window), **Cancel**, **Retry** (if it
  failed) and **Remove**.
- Global: **Pause/Resume**, **Run the whole queue now** and **Clear finished**.
- *When replacing, keep the old file as .bak*: keeps the file being replaced.
- *Scan libraries when the queue finishes*: Jellyfin picks up the downloads when done.
- **Alternate folders**: "another folder" destinations are remembered and scanned when comparing
  (by file name and size). Items found there are shown as *In alternate folder* and never downloaded
  automatically again. The ✕ stops taking a folder into account.

The queue is stored on disk and survives restarts. Files are written as `*.rcpart` while
downloading and moved into place when complete.

## How items are matched

- **Movies**: TMDb id, then IMDb id, then title + year.
- **TV shows**: the episode's TVDb, TMDb or IMDb id, then series (by its TVDb, TMDb or IMDb id, or by
  name) + season + episode number, then series + season + episode title.
- **Music**: MusicBrainz track or recording id, then album artist + album + disc + track number,
  then album artist + album + title.
- Matched items with a different resolution, codec, bitrate, container or size are **Different**.
  **Remote better** is set for higher resolution, higher bitrate, or lossless versus lossy.

## Where files are saved

- Movies: `<folder>/<remote movie folder, or "Name (Year)">/<remote file name>`
- TV shows: `<folder>/<remote series folder>/<remote season folder>/<remote file name>`, or
  `<folder>/<Series>/Season NN/<remote file name>` when the remote path doesn't show them.
- Music: `<folder>/<Album Artist>/<Album>/<remote file name>`

## FAQ

**Downloads don't start.** Check whether the queue is paused, whether the item is *Waiting for
window* (use *Run now* or *Download now*), and whether the server time is what you expect (`TZ`).

**Permission error while downloading.** The user Jellyfin runs as must be able to write to the
destination folder. The folder picker checks this before accepting a folder.

**"An identical synchronization already exists".** Two syncs must differ in something (libraries,
destination, schedules, kinds or filter). The name doesn't count.

**How do I change the language?** The plugin uses the display language of your Jellyfin user
(*Settings → Display → Display language*). Spanish variants show the Spanish UI; any other language
shows English.

**Security.** The plugin API is restricted to administrators. Remote passwords are stored in the
plugin configuration XML; protect your Jellyfin config folder.
