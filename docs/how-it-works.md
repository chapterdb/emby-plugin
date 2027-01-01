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
5. **Queue a lookup** only when the item is due (new, changed file, or scheduled re-check). Queued items are ordered: new or changed files (newest first), unmatched files that are due, items in Review, then re-checks of applied items.
6. **Check the allowance** (once per sync, free) and work out this sync's share (see [API usage](#api-usage)). Items beyond the share wait for the next sync.
7. **Look up** the queued items in order. The file's fingerprint is computed by reading 128 KB and saved by path, size and date, so it isn't read again. An answer saved earlier for the same fingerprint, size, runtime and IDs is reused until it is due for a re-check.
8. **Decide**:
   - exact or confirmed-compatible match + the group is empty → written (in the recommended mode);
   - a new revision of the set already applied, verified, exact, and the group still holds the plugin's own unedited entries → updated (if automatic corrections are on);
   - anything else (likely/possible matches, unverified or approximate corrections, a different set, a revision of entries someone edited, replacing foreign entries) → Review;
   - no match → re-check later (1, 3, 7, 14, 30 days, or ChapterDB's hint). If ChapterDB says the applied set is gone, the plugin's unedited entries are replaced by the earlier list; other miss reasons leave them alone.
9. **Write** by merging: groups the plugin doesn't touch are kept entry for entry, chapter images at unchanged positions are kept. The list before the plugin's first change is kept for **Restore original** (for an approved replacement of someone's edits, those edits become the original of the groups replaced), and the list before each change is recorded in the item's history for **Undo**.

Recaps and previews are counted but not written: Emby has no marker type for them. Unknown marker types from newer Emby versions are kept untouched.

## Safety rules

- Foreign entries are replaced only after an administrator presses **Apply** in the Review preview.
- Emby's own intro markers count as foreign, so they are never overwritten.
- If someone edits an item after the plugin wrote to it, later ChapterDB revisions and restores leave it alone (restore and undo can be forced). A new revision of edited entries is offered in Review as a conflict.
- A restored, undone or dismissed item is not changed again until ChapterDB publishes a new revision.
- Only one sync runs at a time; Review and restore actions wait up to 5 seconds for a running sync and otherwise ask you to retry.
- The backup, history entry and ownership of each change (write, restore, undo) are appended to a journal on disk before Emby's chapters change. The state file is replaced atomically with a backup copy; a corrupt file is set aside and never copied over the backup, and an unreadable one stops the sync instead of starting from scratch.

## API usage

Every lookup is one `POST /v1/match` and uses one request of the account's allowance. The allowance check before each sync and **Test connection** use `GET /v1/keys/current`, which ChapterDB doesn't count against the allowance; the plugin reads the remaining allowance and reset time from its `X-RateLimit-*` headers.

| Situation | Lookups |
| --- | --- |
| Item already has chapters and markers (or every enabled kind) | 0 |
| Item missing chapters or markers, first sync | 1 |
| Same file in two places, or an item Emby re-created (identical fingerprint and IDs) | 1 for all, while the saved answer is current |
| Applied item, later syncs | 1 every 60 days (to pick up corrections), or sooner if ChapterDB's hint says |
| No match | 1 after 1, 3, 7, 14, then every 30 days, or when ChapterDB's hint says |
| Item restored after "Replace all metadata" | 0 |
| Item in Review | 1 every 7 days while it waits |
| File replaced (size or date changed) | 1 |

**Pacing.** Each sync may use: the remaining allowance ChapterDB reported, minus the reserve; at most this server's monthly budget minus what it used this period; and, with spreading on, today's share: what's available divided evenly by the days left until the reset, fixed at the day's first sync. If everything waiting fits in a fifth of what was available that morning, the sync does it all at once instead. A scheduled sync is also capped by **Lookups per run**. "Sync now without daily pacing" skips only the daily share and the per-run cap.

**Example: free account (500 lookups a month).** Simulated over January and February with one sync a night, the shipped defaults and a library where 3 in 10 files have chapters (the simulation runs the plugin's own sync code against a fake API; see the review package):

| Library | 0.1.0: first night | 0.2.0: first night | 0.1.0: different files looked up by day 59 | 0.2.0 |
| --- | --- | --- | --- | --- |
| 10 | 10 | 10 | 12 | 12 |
| 100 | 100 | 100 | 102 | 102 |
| 1,000 | 500 (allowance gone) | 17 | 500 | 1,000 |
| 10,000 | 500 (allowance gone) | 17 | 500 | 1,000 |
| 20,000 | 500 (allowance gone) | 17 | 500 | 1,000 |

With 0.1.0, a free account on a library of 1,000 or more used the month's allowance on the first night and then re-checked the same early misses each month; files added later waited for the next month. With 0.2.0 the allowance lasts the month, every month reaches new files, and files added mid-month are looked up within days (the same night on libraries up to 1,000 files; on 20,000 files, within 24 days at a free account's 17 a day).

**Allowances.** On a free account a big library is filled over several months; a paid plan's larger allowance fills it sooner. Limit libraries, set a monthly budget, or set **Keep this many requests of your allowance unused** to share an account with other tools. Current allowances are on [chapterdb.net/membership](https://chapterdb.net/membership).

**Limits and errors.** Requests are spaced at least 250 ms apart. On `429` the plugin waits for `Retry-After` and retries (up to 60 s, 5 times); if the monthly or daily allowance is used up it stops and pauses until the reset time. On server errors or timeouts it backs off 2, 4 and 8 s (with jitter) and gives up for this run after 4 tries. An invalid key stops the sync after the first request.
