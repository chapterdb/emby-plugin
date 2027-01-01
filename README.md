# ChapterDB for Emby

Adds named chapters and Skip Intro / credits markers from [ChapterDB](https://chapterdb.net) to the movies and TV episodes in your Emby Server library.

- **Safe by default.** Chapters are added only to items that have none. Existing chapters (from the disc, the file, or your own edits) are never replaced without your approval, and Emby's own intro detection is never overwritten. Chapters the plugin wrote itself are kept up to date when ChapterDB publishes a corrected version, unless someone has edited them since.
- **Preview and restore.** Lower-confidence matches wait in a Review tab where you see exactly what would change. The plugin keeps the list an item had before it first changed it (and before any replacement you approve), so you can restore any item or everything.
- **Light on your allowance.** Files that already have everything the plugin is set to add cost nothing. Each file is looked up once, misses back off over days, and large libraries are spread over several runs.
- **Private.** The plugin never uploads media. Each lookup sends the file's fingerprint, size, runtime and the TMDB/TVDB/IMDb/AniList IDs Emby has for it. See [PRIVACY.md](PRIVACY.md).

> **Status: beta (0.1.0).** It works on the Emby versions listed below and is being prepared for the Emby plugin catalog. It isn't in the catalog yet.

![Settings page](docs/images/01-settings.png)

## Requirements

- Emby Server **4.8.11 or newer**. Tested on 4.8.11.0, 4.9.1.90, 4.10.3.0 and 4.11.0.28 (beta).
- A free or paid ChapterDB account and an API key with the `read` scope ([chapterdb.net → Account → API keys](https://chapterdb.net/account)).

## Install

Until the plugin is in the Emby catalog, install it by copying one file:

1. Download `chapterdb-emby-<version>.zip` from the [Releases](../../releases) page and check its SHA-256 against the `.sha256` file next to it.
2. Unzip it and copy `ChapterDB.Emby.dll` into Emby's `plugins` folder:
   - Windows: `%AppData%\Emby-Server\programdata\plugins`
   - Linux: `/var/lib/emby/plugins`
   - Docker: `/config/plugins`
   - Synology/QNAP and others: the `plugins` folder inside Emby's data folder (Dashboard → About shows the data path).
3. Restart Emby Server.
4. Open **Dashboard → ChapterDB** (under *Advanced* in the menu).

Full steps: [docs/installation.md](docs/installation.md).

## Set up

1. Paste your API key, press **Save**, then **Test connection**. You should see your ChapterDB username and your remaining allowance.
2. Leave "When to change your library" on **Fill empty items with exact matches (recommended)**, or choose **Preview only** to approve every change yourself.
3. Press **Sync now**, or wait: a sync runs after each library scan and once a day (Dashboard → Scheduled Tasks → ChapterDB).

Every setting is explained in [docs/configuration.md](docs/configuration.md).

| Review | Preview | Status & restore |
| --- | --- | --- |
| ![Review tab](docs/images/02-review.png) | ![Preview dialog](docs/images/03-preview-dialog.png) | ![Status tab](docs/images/04-status.png) |

## What works, what doesn't

| | |
| --- | --- |
| **Working** | Named chapters; intro markers (Skip Intro); credits markers; exact matches applied automatically to empty items; lower-confidence matches and replacements held for review; preview, dismiss, restore one, restore all; automatic sync after library scans and daily; manual sync; per-library and movie/episode selection; allowance display and automatic pause when the allowance runs out; re-applying markers after "Replace all metadata" wipes them (no extra lookup). |
| **Experimental** | Emby 4.11 beta (tested, but Emby may still change it). |
| **Not supported by Emby** | Recap and preview segments (Emby has no marker type for them; they are skipped and counted). Locking chapters against Emby's "Replace all metadata" (Emby has no chapter lock; the plugin re-applies its own entries on the next sync instead). |
| **Not included** | Submitting chapters to ChapterDB from Emby; chapter thumbnails (Emby generates those itself); telemetry (none). |
| **Planned** | See [CHANGELOG.md](CHANGELOG.md) and the issue tracker. |

Whether Emby apps show a **Skip Intro** button depends on the Emby app and, for some apps, Emby Premiere. The plugin only writes the markers.

## Allowance and membership

ChapterDB accounts have a monthly API allowance (free and paid tiers differ; see [chapterdb.net/account/usage](https://chapterdb.net/account/usage)). The plugin:

- makes one lookup per file that is missing chapters or markers; files that already have every enabled kind cost nothing (turn off intro or credits markers if you only want chapters);
- checks applied files again after 30 days and misses after 1, 3, 7, 14 and 30 days (or when ChapterDB says to);
- stops at 500 lookups per run by default, so a big library is spread over several days;
- stops and pauses until the reset date when the allowance runs out, and says so on the Status tab.

Rough numbers are in [docs/how-it-works.md](docs/how-it-works.md#api-usage).

## Uninstall

Before uninstalling, open **Status & restore** and press **Restore all** if you want the plugin's chapters removed: chapters it wrote are ordinary Emby chapters and stay otherwise. Then remove the plugin in **Dashboard → Plugins**. Uninstalling deletes the saved API key; the restore data stays in Emby's data folder (`data/chapterdb`) so a reinstall can still restore.

## Build from source

```
dotnet test tests/ChapterDB.Emby.Core.Tests -c Release
dotnet build src/ChapterDB.Emby -c Release
```

The DLL is in `src/ChapterDB.Emby/bin/Release/netstandard2.0/`. An end-to-end test environment with Emby in Docker, a mock ChapterDB API and synthetic media is in [test-env](test-env/README.md).

## Support and contributing

Bugs and ideas: the issue tracker. Security problems: see [SECURITY.md](SECURITY.md). Contributions: [CONTRIBUTING.md](CONTRIBUTING.md).

## License

MIT, see [LICENSE](LICENSE). Emby is a trademark of Emby LLC; this plugin is not made or endorsed by Emby. The Emby SDK is referenced at build time and is not included in the release.
