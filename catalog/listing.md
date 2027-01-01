# Emby plugin catalog listing (draft, not submitted)

| Field | Value |
| --- | --- |
| Name | ChapterDB |
| Plugin GUID | `6f3c5a1e-2b7d-4c3e-9a51-c4d8e0b7f213` |
| Assembly | `ChapterDB.Emby.dll` (netstandard2.0, single file, no bundled dependencies) |
| Version | 0.1.0.0 |
| Minimum Emby Server | 4.8.11 (built against SDK 4.8.10) |
| Tested | 4.8.11.0, 4.9.1.90, 4.10.3.0, 4.11.0.28 beta |
| Category | Metadata |
| Thumbnail | `thumb.png` (640×360; also embedded in the DLL) |
| Price | Free (uses a free or paid ChapterDB account) |
| License / source | MIT, public repository (link to add) |
| Support | forum thread (link to add) and the repository's issue tracker |

## Short description

Named chapters and Skip Intro / credits markers from ChapterDB.net for your movies and episodes.

## Full description

ChapterDB is a community database of chapter names and intro/credits markers for movies and TV episodes. This plugin looks up the items in your library and adds:

- **Named chapters** so you can jump straight to a scene;
- **Intro markers** for Skip Intro;
- **Credits markers** so Emby apps know when the episode ends.

It's careful with your library. Chapters are only added to items that have none, and exact matches are applied automatically. Anything less certain, and any replacement of existing chapters, waits for your approval in a Review tab, with a preview of exactly what would change. Emby's own intro detection is never overwritten. Every change keeps the previous chapters so you can restore an item or everything.

Lookups send only the file's OpenSubtitles hash, size and runtime, plus the TMDB/TVDB/IMDb/AniList IDs Emby has. No file names, paths or media are sent, and there is no telemetry. It needs a free or paid ChapterDB account and API key.

## Changelog for 0.1.0

First release. See CHANGELOG.md.

## Submission steps (for the maintainer, once approved)

1. Post the beta thread (`forum-beta-thread.md`) in the Emby Community **Plugins** forum and collect feedback.
2. Ask Emby staff (currently via private message to the catalog maintainer) for a developer ID on plugins.emby.tv.
3. Upload the DLL with the GUID, thumbnail, description, version and changelog above.
4. Emby announced on 2026-12-23 that catalog plugins will get app-store-style review; check the current requirements before submitting.
