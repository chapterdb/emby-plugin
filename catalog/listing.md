# Emby plugin catalog listing (draft, not submitted)

Every field of the plugins.emby.tv "Packages" form, filled in. Field names follow Emby's guide
([Getting your plug-in in the catalog](https://dev.emby.media/doc/plugins/dev/Getting-your-plug-in-in-the-catalog.html)).
The process is in [SUBMISSION.md](SUBMISSION.md).

## Package

| Field | Value |
| --- | --- |
| Name | ChapterDB |
| GUID | `6f3c5a1e-2b7d-4c3e-9a51-c4d8e0b7f213` (the plugin's `Id` in `Plugin.cs`) |
| Short Description | Named chapters and Skip Intro / credits markers from ChapterDB.net for your movies and episodes. |
| Overview | The HTML below. |
| Website | https://github.com/chapterdb/emby-plugin |
| Thumb Image | `thumb.png` (640×360, 16:9; also embedded in the DLL) |
| Preview Image | `preview.png` (the plugin's Status tab) |
| Target System | Server |
| Package Type | Userinstalled |
| Category | Metadata |
| Tile Color | `#211D18` (the thumbnail's background) |
| Target File Name | `ChapterDB.Emby.dll` |
| Premium Plug-in | No (unticked). The plugin is free. |
| Feature ID / Price / Registration Information | Empty (not a premium plugin) |

### Overview (HTML)

```html
<p><b>ChapterDB</b> is a community database of chapter names and intro/credits markers for movies and TV episodes.
This plugin looks up the items in your library and adds:</p>
<ul>
<li><b>Named chapters</b>, so you can jump straight to a scene;</li>
<li><b>Intro markers</b> for Skip Intro;</li>
<li><b>Credits markers</b>, so Emby apps know when the episode ends.</li>
</ul>
<p>It's careful with your library. Chapters are only added to items that have none, and only exact matches are applied
automatically. Anything less certain, and any replacement of existing chapters, waits for your approval in a Review tab
with a preview of exactly what would change. Emby's own intro detection is never overwritten. The last 10 changes to each
item are kept in its history and can be undone one at a time, and you can restore any item, or everything, to what it had before.</p>
<p>It's light on your ChapterDB allowance: it spreads lookups over your billing period, looks up new files first,
and never looks up files that already have everything it adds.</p>
<p>Lookups send only the file's OpenSubtitles hash, size and runtime, plus the TMDB/TVDB/IMDb/AniList IDs Emby has.
No file names, paths or media are sent, and there is no telemetry. Requires a free or paid ChapterDB account and an API key.</p>
<p>Open source (MIT): <a href="https://github.com/chapterdb/emby-plugin">github.com/chapterdb/emby-plugin</a></p>
```

## Version

| Field | Value |
| --- | --- |
| Version | `0.2.0.0` (must match the DLL's assembly version; check with the file's properties or `Dashboard → Plugins`) |
| Version Class | Beta |
| Description | See below. |
| Required Version | `4.8.11.0` (the oldest version tested; built against the 4.8.10 SDK) |
| DLL | `ChapterDB.Emby.dll` from the release zip (check its SHA-256 against the release's `.sha256` file) |

### Description (changelog)

- First catalog release.
- Named chapters, intro and credits markers from ChapterDB; exact matches fill empty items, everything else waits for review with a preview.
- Spreads lookups over the billing period and looks up new files first, so a free account isn't used up in one night.
- Applies verified corrections to its own unedited entries (can be turned off); history of the last 10 changes per item, undone one at a time; restore originals.
- Tested on Emby Server 4.8.11, 4.9.1, 4.10.3 and 4.11 beta.
