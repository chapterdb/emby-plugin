# How it works

## Architecture

```
Emby Server
 ├─ Scheduled task "Sync chapters from ChapterDB" (daily 03:30, Sync now, after library scans)
 │    └─ SyncEngine (Core)
 │         ├─ EmbyLibrary ── reads movies/episodes, file size, runtime, provider IDs, chapters
 │         │                  writes chapters through Emby's IItemRepository.SaveChapters
 │         ├─ ChapterPlanner ─ decides what may be written, what must wait for review
 │         ├─ ChapterDbClient ─ POST /v1/match (HTTPS, API key header, rate limits, backoff)
 │         └─ StateStore ──── data/chapterdb/state.json: per-item status, backups, schedule
 └─ Plugin pages (Emby's built-in plugin UI): settings, Review, Status & restore
```

`ChapterDB.Emby.Core` has no Emby dependency and holds all of the decision logic, so it is unit-tested without Emby. The Emby project adapts it to Emby's library, tasks and UI. Both compile into a single DLL.

## What a sync does, per item

1. **Skip** items that are not local files (streams, .strm shortcuts), have no runtime yet, or aren't in the selected libraries.
2. **Group the item's current entries**: named chapters, intro markers, credits markers. Each group is *empty*, *owned* (exactly what the plugin wrote last time) or *foreign* (from the file, Emby, or a person).
3. **Nothing to add?** If every enabled group is already foreign and "offer for items that already have chapters" is off, no lookup is made.
4. **Re-apply without a lookup** if the plugin's own entries were removed (for example by "Replace all metadata").
5. **Look up** only when the item is due (new, changed file, or scheduled re-check). The file's fingerprint is computed by reading 128 KB.
6. **Decide**:
   - exact or confirmed-compatible match + the group is empty, or holds the plugin's own unedited entries from an older revision → written (in the recommended mode);
   - anything else (likely/possible matches, replacing foreign entries) → Review;
   - no match → re-check later (1, 3, 7, 14, 30 days, or ChapterDB's hint). If ChapterDB says the applied set is gone, the plugin's unedited entries are replaced by the earlier list; other miss reasons leave them alone.
7. **Write** by merging: groups the plugin doesn't touch are kept entry for entry, chapter images at unchanged positions are kept, and the list before the first change (and before any approved replacement) is saved for restore.

Recaps and previews are counted but not written: Emby has no marker type for them. Unknown marker types from newer Emby versions are kept untouched.

## Safety rules

- Foreign entries are replaced only after an administrator presses **Apply** in the Review preview.
- Emby's own intro markers count as foreign, so they are never overwritten.
- If someone edits an item after the plugin wrote to it, later ChapterDB revisions and restores leave it alone (restore can be forced).
- A restored or dismissed item is not changed again until ChapterDB publishes a new revision.
- Only one sync runs at a time; Review and restore actions wait up to 5 seconds for a running sync and otherwise ask you to retry.
- The backup and ownership of each change are appended to a journal on disk before Emby's chapters change. The state file is replaced atomically with a backup copy; a corrupt file is set aside and never copied over the backup, and an unreadable one stops the sync instead of starting from scratch.

## API usage

Every lookup is one `POST /v1/match`. **Test connection** uses `GET /v1/keys/current`; ChapterDB doesn't count it as a chapter lookup.

| Situation | Lookups |
| --- | --- |
| Item already has chapters and markers (or every enabled kind) | 0 |
| Item missing chapters or markers, first sync | 1 |
| Same file in two places (identical fingerprint and IDs) | 1 for both |
| Applied item, later syncs | 1 every 30 days (to pick up corrections) |
| No match | 1 after 1, 3, 7, 14, then every 30 days, or when ChapterDB's hint says |
| Item restored after "Replace all metadata" | 0 |
| Item in Review | 1 every 7 days while it waits |
| File replaced (size or date changed) | 1 |

**Example.** A library of 3,000 movies and 20,000 episodes where 60% already have chapters and intro markers: the first sync needs about 9,200 lookups, spread over about 19 days at 500 per daily run (more often if libraries are scanned). Afterwards, roughly (matched ÷ 30 + unmatched on their back-off schedule) a day; if half matched, about 150–300 a day in the first month and about 150 a day later.

**Allowances.** ChapterDB accounts have a monthly allowance; the free plan is much smaller than the example above, so on a free account a big library is filled over several months and the plugin pauses each month when the allowance is used up, resuming at the reset. Lower **Lookups per run**, limit libraries, or set **Keep this many requests of your allowance unused** to share an account with other tools. Current allowances are on [chapterdb.net/membership](https://chapterdb.net/membership).

**Limits and errors.** Requests are spaced at least 250 ms apart. On `429` the plugin waits for `Retry-After` and retries (up to 60 s, 5 times); if the monthly or daily allowance is used up it stops and pauses until the reset time. On server errors or timeouts it backs off 2, 4 and 8 s (with jitter) and gives up for this run after 4 tries. An invalid key stops the sync after the first request.
