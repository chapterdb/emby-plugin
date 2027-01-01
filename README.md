# ChapterDB for Emby

Adds named chapters and Skip Intro / credits markers from [ChapterDB](https://chapterdb.net) to the movies and TV episodes in your Emby Server library.

- **Safe by default.** Chapters are added only to items that have none. Existing chapters (from the disc, the file, or your own edits) are never replaced without your approval, and Emby's own intro detection is never overwritten. Chapters the plugin wrote itself are kept up to date when ChapterDB publishes a corrected version, unless someone has edited them since.
- **Preview, history and undo.** Lower-confidence matches wait in a Review tab where you see exactly what would change. The last 10 changes to each item are kept in its history and can be undone one at a time, newest first; **Restore original** puts back what the item had before the plugin first changed it, for one item or everything.
- **Verified corrections.** When ChapterDB publishes a verified correction of a set the plugin applied, the plugin updates its own, unedited entries (you can turn this off). Unverified or approximate corrections, a different chapter set and anything you edited wait for your approval.
- **Light on your allowance.** The plugin spreads lookups over your billing period instead of using a month's free allowance in one night, looks up new and unmatched files first, and never looks up files that already have everything it is set to add. Answers are saved, so duplicates and re-created items cost nothing.
- **Private.** The plugin never uploads media. Each lookup sends the file's fingerprint, size, runtime and the TMDB/TVDB/IMDb/AniList IDs Emby has for it. See [PRIVACY.md](PRIVACY.md).

> **Status: public beta (0.2.0).** Install it manually from the Releases page (below). It is not in the official Emby plugin catalog yet and is not endorsed by Emby.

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

| Review | Preview | Status & restore | History |
| --- | --- | --- | --- |
| ![Review tab](docs/images/02-review.png) | ![Preview dialog](docs/images/03-preview-dialog.png) | ![Status tab](docs/images/04-status.png) | ![History dialog](docs/images/05-history-dialog.png) |

## What works, what doesn't

| | |
| --- | --- |
| **Working** | Named chapters; intro markers (Skip Intro); credits markers; exact matches applied automatically to empty items; verified corrections of the plugin's own entries; lower-confidence matches, other corrections and replacements held for review; preview, dismiss, per-item history and undo, restore original (one or all); allowance pacing over the billing period, monthly budget, priorities for new and unmatched files, saved answers; automatic sync after library scans and daily; manual sync (paced, or without daily pacing after a warning); per-library and movie/episode selection; allowance display, pause when the allowance runs out and automatic resume after the reset; re-applying markers after "Replace all metadata" wipes them (no extra lookup). |
| **Experimental** | Emby 4.11 beta (tested, but Emby may still change it). |
| **Not supported by Emby** | Recap and preview segments (Emby has no marker type for them; they are skipped and counted). Locking chapters against Emby's "Replace all metadata" (Emby has no chapter lock; the plugin re-applies its own entries on the next sync instead). |
| **Not included** | Submitting chapters to ChapterDB from Emby; chapter thumbnails (Emby generates those itself); telemetry (none). |
| **Planned** | See [CHANGELOG.md](CHANGELOG.md) and the issue tracker. |

Whether Emby apps show a **Skip Intro** button depends on the Emby app and, for some apps, Emby Premiere. The plugin only writes the markers.

## Allowance and membership

The plugin is free and open source. Lookups use the hosted ChapterDB API, which is governed by your ChapterDB account's allowance (free and paid tiers differ; see [chapterdb.net/account/usage](https://chapterdb.net/account/usage)). The plugin has no special access and no exemption from those limits. It:

- checks your remaining allowance before each sync with a request that doesn't count against it;
- by default uses an even daily share of what's left until your allowance resets, so a large library is filled over the billing period instead of in one night (a small backlog, up to a fifth of what's left that day, is done at once);
- looks up new and changed files first, then unmatched files that are due, then re-checks;
- makes one lookup per file that is missing chapters or markers; files that already have every enabled kind cost nothing, and saved answers serve duplicate and re-created items;
- checks applied files again after 60 days and misses after 1, 3, 7, 14 and 30 days (or when ChapterDB says to);
- lets you set a monthly budget for this server and a reserve to leave unused;
- pauses when the allowance runs out and resumes by itself as soon as ChapterDB reports allowance again.

**Sync now without daily pacing** (Status tab) ignores today's share once, after a warning that says how much it can use. The reserve, the monthly budget and ChapterDB's limits still apply.

Rough numbers are in [docs/how-it-works.md](docs/how-it-works.md#api-usage).

### How long the first pass takes

Pacing spreads your allowance over the billing period. It doesn't increase it: a month still has exactly your plan's number of lookups, whether they are used in one night or over 30 days. The first pass needs one lookup per file that is missing chapters or markers. Files that already have them cost nothing. New files always go first, so once the first pass is done they are normally found within a few days.

On the **Free plan (500 lookups a month)** the first pass takes roughly:

| Files missing chapters | First pass |
| --- | --- |
| up to about 100 | the first night |
| 500 | about a month |
| 1,000 | about 2 months |
| 5,000 | about 10 months |
| 10,000 | about 20 months |
| 20,000 | about 40 months |

Re-checks of files ChapterDB doesn't have yet also use lookups, so real times are a little longer. A paid plan with a larger allowance is proportionally faster. **Sync now without daily pacing** only spends the same allowance sooner.

## Known limitations

- **Emby:**
  - Emby has no marker type for recaps or previews, so those segments are skipped.
  - Emby's "Replace all metadata" removes chapters; the plugin puts its own back on the next sync.
  - Whether an app shows Skip Intro depends on the app.
- **History** keeps the last 10 changes per item. **Restore original** always works, whatever the history holds.
- **A crash during a chapter write, followed by a change before Emby restarts.** If Emby stops in the split second while the plugin writes an item's chapters, and that item's chapters are then changed before the plugin looks at it again (by you, a metadata refresh or another plugin), the plugin can't tell whether its write was saved. It then assumes it was:
  - the item shows as updated by ChapterDB;
  - its backup and history are kept, so **Undo** and **Restore original** still work;
  - the plugin treats those entries as edited by someone else, so it never changes them without your approval.

  Nothing is lost or overwritten. The only effect is that the item may not get ChapterDB's chapters until you apply them from Review.
- **Crash between saves.** A crash at the exact moment the state file is saved can replay a few seconds of older records on the next start. Chapters in Emby aren't affected, and at most a lookup or two is repeated.
- **Platforms.** It was tested on Linux (Docker). Windows, macOS and NAS installs should behave the same but haven't been tested yet; reports are welcome.
- **State file.** It lives in Emby's data folder and grows with the library: about 0.5 MB per 1,000 items, or 7 MB at 20,000.

More: [Compatibility](docs/compatibility.md) · [Troubleshooting](docs/troubleshooting.md) · [Privacy](PRIVACY.md)

## Uninstall

Before uninstalling, open **Status & restore** and press **Restore all originals** if you want the plugin's chapters removed: chapters it wrote are ordinary Emby chapters and stay otherwise. Then remove the plugin in **Dashboard → Plugins**. Uninstalling deletes the saved API key; the restore data stays in Emby's data folder (`data/chapterdb`) so a reinstall can still restore.

## Build from source

```
dotnet test tests/ChapterDB.Emby.Core.Tests -c Release
dotnet build src/ChapterDB.Emby -c Release
```

The DLL is in `src/ChapterDB.Emby/bin/Release/netstandard2.0/`. An end-to-end test environment with Emby in Docker, a mock ChapterDB API and synthetic media is in [test-env](test-env/README.md).

## Support and contributing

Bugs and ideas: [GitHub issues](https://github.com/chapterdb/emby-plugin/issues/new/choose) (see [Troubleshooting](docs/troubleshooting.md#reporting-a-problem) for what to include). Wrong chapters for a title: report them on chapterdb.net. Security problems: see [SECURITY.md](SECURITY.md). Contributions: [CONTRIBUTING.md](CONTRIBUTING.md).

## License

MIT, see [LICENSE](LICENSE). Copyright (c) 2026-2027 ChapterDB contributors. Emby is a trademark of Emby LLC; this plugin is not made or endorsed by Emby. The Emby SDK is referenced at build time and is not included in the release.
