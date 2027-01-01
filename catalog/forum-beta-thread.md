# Draft: Emby Community beta thread (not posted)

**Title:** [Beta] ChapterDB: named chapters and Skip Intro / credits markers from a community database

Hi all,

We've built an Emby plugin for [ChapterDB](https://chapterdb.net), a community database of chapter names and intro/credits markers, and we'd like testers before we ask for a catalog listing.

**What it does**

- Adds named chapters, intro markers (Skip Intro) and credits markers to movies and episodes.
- Only fills items that have nothing; exact matches are applied automatically. Lower-confidence matches and replacements wait in a Review tab with a preview.
- Never overwrites Emby's own intro detection or chapters from your files. Every change can be restored.
- Runs after library scans and daily. Large libraries are spread over several days to stay within your ChapterDB allowance.
- Sends only the file's OpenSubtitles hash, size, runtime and provider IDs. No file names, no media, no telemetry.

**Install (beta):** download the zip from the releases page (link), copy `ChapterDB.Emby.dll` into your Emby `plugins` folder, restart, then open Dashboard → ChapterDB and paste an API key from chapterdb.net (free accounts work).

**Tested on** Emby Server 4.8.11, 4.9.1, 4.10.3 and the 4.11 beta, on Linux (Docker). Windows and NAS reports are especially welcome.

**Known limits:** Emby has no marker type for recaps or previews, so those are skipped. Emby's "Replace all metadata" removes chapters; the plugin puts its own back on the next sync.

Source (MIT): (link). Feedback, bugs and questions welcome here or on the issue tracker.
