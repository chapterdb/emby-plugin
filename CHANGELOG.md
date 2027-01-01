# Changelog

All notable changes to this plugin. Versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

## 0.2.0 (beta)

First public release.

- **Allowance pacing.** Before each run the plugin reads the account's remaining allowance with a free check (`GET /v1/keys/current`) and, by default, uses an even daily share of what's left until the reset, so a large library no longer uses a month's free allowance in one night. A small backlog (up to a fifth of what's left that day) is done at once. Optional monthly budget for this server. A "Sync now without daily pacing" button, with a warning, for when you want it all at once. The reserve, the monthly budget and ChapterDB's own limits always apply.
- **Priorities.** New and changed files are looked up first (newest first), then unmatched files that are due, then items waiting for review, then re-checks of items that already have ChapterDB data (now every 60 days).
- **Saved answers.** Answers and fingerprints are kept on disk, so duplicate files and items Emby re-creates cost no lookup and no file read.
- **Automatic verified corrections.** When ChapterDB publishes a verified correction of a set the plugin applied, the plugin's own, unedited entries are updated (can be turned off). Unverified or approximate corrections, a different chapter set and entries someone edited wait in the Review tab.
- **History and undo.** Every change is recorded per item (the last 10) and the latest can be undone, including an approved replacement of your own edits. "Restore original" goes back to before the plugin's first change.
- Recovery: after an exhausted allowance the plugin resumes as soon as ChapterDB reports allowance again (reset or upgrade). Writes, restores and undos are journaled before Emby's list changes.

## 0.1.0

Internal review build, not published.

- Named chapters, intro markers and credits markers from ChapterDB for movies and TV episodes.
- Exact matches fill items that have no chapters or markers; lower-confidence matches and replacements wait in a Review tab with a preview.
- Existing chapters and Emby's own intro markers are never overwritten without approval; every change keeps the previous list, with restore per item or for everything.
- Sync after library scans, a daily scheduled task, and Sync now.
- Allowance-aware: shows remaining allowance, pauses until the reset when it runs out, honours rate limits with backoff, caps lookups per run, backs off on misses and never looks up items that already have everything.
- Re-applies its chapters without a new lookup after Emby's "Replace all metadata" removes them.
- Supports Emby Server 4.8.11 to 4.11 beta.
