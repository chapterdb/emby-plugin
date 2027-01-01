# Changelog

All notable changes to this plugin. Versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

## 0.2.1 (beta)

- **Update notice.** The settings page says when a newer ChapterDB plugin is available: "Update available: ChapterDB x.y.z", what's new, and how to update (download the ZIP from chapterdb.net/integrations/downloads or GitHub, replace the DLL, restart Emby). The log says it once per new version. The plugin reads the public release list `https://chapterdb.net/downloads/plugins.json` with a plain GET (no API key, no identifiers) at most once a day at the start of a scheduled sync and when the settings page opens (at most once an hour), in the background. Offline or on any error nothing happens; old versions keep working.
- **Upgrade offer when the allowance runs out.** When ChapterDB stops lookups because the allowance is used up, newer servers say which plan comes next. The plugin logs it once per sync and shows it on the settings page (allowance section) and the Status tab until a sync no longer hits the limit. The link is kept only when it points at chapterdb.net or your ChapterDB server. Older servers: nothing changes, and there are no extra requests.
- The allowance section shows the server's plans on one line (API units a month per plan, from the public `GET /v1/membership`, no API key, cached for an hour) with a "Compare plans" link.

## 0.2.0 (beta)

First public release.

- **Allowance pacing.** Before each run the plugin reads the account's remaining allowance with a free check (`GET /v1/keys/current`) and, by default, uses an even daily share of what's left until the reset, so a large library no longer uses a month's free allowance in one night. A small backlog (up to a fifth of what's left that day) is done at once. Optional monthly budget for this server. A "Sync now without daily pacing" button, with a warning, for when you want it all at once. The reserve, the monthly budget and ChapterDB's own limits always apply.
- **Priorities.** New and changed files are looked up first (newest first), then unmatched files that are due, then items waiting for review, then re-checks of items that already have ChapterDB data (now every 60 days).
- **Saved answers.** Answers and fingerprints are kept on disk, so duplicate files and items Emby re-creates cost no lookup and no file read.
- **Automatic verified corrections.** When ChapterDB publishes a verified correction of a set the plugin applied, the plugin's own, unedited entries are updated (can be turned off). Unverified or approximate corrections, a different chapter set and entries someone edited wait in the Review tab.
- **History and undo.** The last 10 changes to each item are recorded and can be undone one at a time, newest first, including an approved replacement of your own edits and a restore. "Restore original" goes back to before the plugin's first change; for entries you edited and then approved a replacement of, it brings back your edits.
- If ChapterDB doesn't report the allowance, pacing assumes the Free plan's 500 lookups a month instead of spending freely.
- Recovery: after an exhausted allowance the plugin resumes as soon as ChapterDB reports allowance again (reset or upgrade). Writes, restores and undos are journaled before Emby's list changes; a write interrupted by a crash is detected on the next look at the item and redone or kept as Emby has it. Each lookup is journaled with the allowance count, so a crash neither repeats it nor forgets it was spent.
- **Reproducible build.** The release DLL contains no local file paths, and building the tagged source with .NET SDK 8.0.426 on Windows gives the same file, byte for byte, as the published one. Linux and macOS builds differ only in five build-identity fields (see CONTRIBUTING.md).

## 0.1.0

Internal review build, not published.

- Named chapters, intro markers and credits markers from ChapterDB for movies and TV episodes.
- Exact matches fill items that have no chapters or markers; lower-confidence matches and replacements wait in a Review tab with a preview.
- Existing chapters and Emby's own intro markers are never overwritten without approval; each change keeps the previous list in the history, with restore per item or for everything.
- Sync after library scans, a daily scheduled task, and Sync now.
- Allowance-aware: shows remaining allowance, pauses until the reset when it runs out, honours rate limits with backoff, caps lookups per run, backs off on misses and never looks up items that already have everything.
- Re-applies its chapters without a new lookup after Emby's "Replace all metadata" removes them.
- Supports Emby Server 4.8.11 to 4.11 beta.
