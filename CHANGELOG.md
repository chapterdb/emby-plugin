# Changelog

All notable changes to this plugin. Versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

## 0.1.0 (beta)

First release.

- Named chapters, intro markers and credits markers from ChapterDB for movies and TV episodes.
- Exact matches fill items that have no chapters or markers; lower-confidence matches and replacements wait in a Review tab with a preview.
- Existing chapters and Emby's own intro markers are never overwritten without approval; every change keeps the previous list, with restore per item or for everything.
- Sync after library scans, a daily scheduled task, and Sync now.
- Allowance-aware: shows remaining allowance, pauses until the reset when it runs out, honours rate limits with backoff, caps lookups per run, backs off on misses and never looks up items that already have everything.
- Re-applies its chapters without a new lookup after Emby's "Replace all metadata" removes them.
- Supports Emby Server 4.8.11 to 4.11 beta.
