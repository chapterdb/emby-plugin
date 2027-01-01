# Draft: Emby Community beta thread (not posted)

Forum: Emby Community → Plugins. Post only after the repository and release are public.

**Title:** [Beta] ChapterDB: named chapters and Skip Intro / credits markers from a community database

Hi all,

We've built an Emby plugin for [ChapterDB](https://chapterdb.net), an independently collected, community database of chapter names and intro/credits markers. It's free and open source (MIT), and we'd like testers before we ask for a catalog listing. It's a public beta made by ChapterDB, not by Emby: it isn't in the Emby plugin catalog yet, Emby hasn't reviewed it, and it's installed by hand (below).

**What it does**

- Adds named chapters, intro markers (Skip Intro) and credits markers to movies and episodes.
- Matches your exact release (by file fingerprint), so a director's cut and a theatrical cut get their own chapters. Sets confirmed by independent contributors are marked as verified.
- Only fills items that have nothing, and only exact matches are applied automatically. Lower-confidence matches and replacements wait in a Review tab with a preview.
- Never overwrites Emby's own intro detection or chapters from your files. The last 10 changes to each item are kept in its history and can be undone one at a time, and you can restore any item or everything to what it had before.
- Applies verified ChapterDB corrections to its own entries if nobody edited them (you can turn this off); anything uncertain waits for you.
- Spreads lookups over your ChapterDB billing period and looks up new files first, so a big library doesn't use a free account's monthly allowance in one night.
- Sends only the file's OpenSubtitles hash, size, runtime and provider IDs. No file names, no media, no telemetry.

**Install (beta):** download `chapterdb-emby-0.2.0.zip` from https://github.com/chapterdb/emby-plugin/releases, check its SHA-256, copy `ChapterDB.Emby.dll` into your Emby `plugins` folder, restart Emby, then open Dashboard → ChapterDB and paste an API key from chapterdb.net (free accounts work). Full instructions: https://github.com/chapterdb/emby-plugin/blob/main/docs/installation.md

**Tested on** Emby Server 4.8.11, 4.9.1, 4.10.3 and the 4.11 beta, on Linux (Docker). Windows and NAS reports are especially welcome.

**Known limits:** Emby has no marker type for recaps or previews, so those are skipped. Emby's "Replace all metadata" removes chapters; the plugin puts its own back on the next sync without using your allowance. Whether an Emby app shows Skip Intro depends on the app.

**Your ChapterDB allowance:** lookups use your ChapterDB account's API allowance (free and paid plans differ), enforced by ChapterDB's servers. The plugin doesn't change that; it just tries not to waste it. Spreading lookups doesn't add any: on the free plan (500 a month), up to about 100 files missing chapters are done the first night, 1,000 take about two months, and 10,000 take well over a year. Files that already have chapters cost nothing.

**About AI:** ChapterDB uses a locally hosted AI model to help review the chapter names in new submissions; verification comes from independent contributors agreeing on the same timings ([AI Transparency Policy](https://chapterdb.net/legal/ai-transparency)). The plugin itself does no AI processing.

Source (MIT): https://github.com/chapterdb/emby-plugin. Feedback, bugs and questions welcome here or on the issue tracker: https://github.com/chapterdb/emby-plugin/issues
