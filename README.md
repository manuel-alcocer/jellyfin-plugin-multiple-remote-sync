# Multiple Remote Sync — Jellyfin plugin

[![Donate with PayPal](https://img.shields.io/badge/Donate-PayPal-00457C?logo=paypal&logoColor=white)](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2)

If this plugin is useful to you, you can support its development with a
[donation via PayPal](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2). Thank you!

Keep **your own Jellyfin servers** in sync — your home server and the one at your holiday home, a
backup server, or a new server you are moving to. Compare your **movies**, **TV shows** and **music** libraries
with the other server, see what is missing or different, and bring media over through a scheduled
download queue.

- Log in to your other server with a normal **username and password** (no API key needed).
- Define **synchronizations**: which libraries, where to download, when to compare and when to
  download, which kind of differences and which filter.
- Review the results with links to each item in the local and remote web clients, mark what you
  want, and let the queue download it inside the sync's time window — or right away.

Requires **Jellyfin 12.x**. The UI and the manual are available in **English** and **Spanish**; the UI follows
the Jellyfin display language.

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

## Documentation

- 📘 [User manual (English)](docs/MANUAL.en.md)
- 📗 [Manual de usuario (español)](docs/MANUAL.es.md)

![Mosaic view](docs/images/en/09-view-mosaic.png)

Highlights:

- Several local and remote libraries of the same type per sync; duplicates on the remote side are
  offered once (best copy).
- TV shows can be browsed by **series** (default), **seasons** or **episodes**, ticking whole series,
  seasons or single episodes.
- Music results can be browsed by **albums** (default), **artists** or **songs**, ticking whole
  albums or artists or single songs.
- **Details** (table) or **Mosaic** (posters and covers) layout.
- `# A…Z` letter bar, pagination and links to every item in both web clients.
- Server folder picker for custom destinations, with write check.
- Persistent queue with per-sync download windows, run-now, reorder, retry and `.bak` on replace.

## Building

Only Docker is needed (the build runs in the .NET 10 SDK image):

```sh
./build.sh                       # VERSION=1.2.3.4 ./build.sh for another version
```

Output: `dist/MultipleRemoteSync_<version>/` (folder to copy into `plugins/`) and
`dist/multiple-remote-sync_<version>.zip` (release asset).

### Releasing

Releases are automatic. On every push to `main`, the [Release workflow](.github/workflows/release.yml)
runs [semantic-release](https://semantic-release.gitbook.io/), which reads the
[Conventional Commits](https://www.conventionalcommits.org/) since the last tag:

| Commit message | Release |
|---|---|
| `fix: ...` | patch (1.1.0 → 1.1.1) |
| `feat: ...` | minor (1.1.0 → 1.2.0) |
| `feat!: ...` or a `BREAKING CHANGE:` footer | major (1.1.0 → 2.0.0) |
| `docs:`, `ci:`, `chore:`, `refactor:`, `test:` ... | no release |

When there is something to release it builds the plugin as version `X.Y.Z.0`, creates the GitHub
release `vX.Y.Z` with the zip and its notes, and commits the updated `manifest.json` so Jellyfin
offers the update. Pull requests only run the build.

## License

[GPL-3.0](LICENSE)
