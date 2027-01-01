# Privacy

The plugin talks to one service: the ChapterDB address in its settings (`https://chapterdb.net` by default). It has no telemetry, analytics, crash reporting or update checks, and never uploads media files or parts of them.

## What is sent, and why

| Request | When | Data sent | Why |
| --- | --- | --- | --- |
| `GET /v1/keys/current` | You press **Test connection**, and once at the start of a sync that has files to look up (or while paused after the allowance ran out, to see whether it has reset) | Your API key (header) and the plugin version (User-Agent) | Shows which account and scopes the key has; reads the remaining allowance and reset time so the sync can pace itself. Doesn't count against the allowance. |
| `POST /v1/match` | A sync looks up a movie or episode | Your API key (header); the file's OpenSubtitles hash (16 hex characters computed from the file size and the first and last 64 KB); the file size in bytes; the runtime in milliseconds; the media type (movie/episode); the TMDB, TVDB, IMDb and AniList IDs Emby has for the item or its series; season and episode numbers; your chosen language, review options and the plugin version (User-Agent) | Finds the chapters for this exact file, or for the same title. |

Never sent: file names, folder paths, titles, your Emby server name or address, Emby user names, watch history, IP addresses of your devices, or any other library data. ChapterDB receives your server's public IP address as part of any internet connection, like any web request.

ChapterDB's handling of this data is described in its privacy policy at [chapterdb.net/legal/privacy](https://chapterdb.net/legal/privacy). Lookups count against your account's API allowance.

## What is stored on your server

| File (in Emby's data folders) | Contents |
| --- | --- |
| `data/chapterdb/credentials.json` | Your API key. Separate from the plugin settings so it isn't included when settings are shared or backed up with Emby's configuration; set to owner-only permissions where the system allows. Deleted when you remove the key or uninstall. |
| `plugins/configurations/ChapterDB.json` | Your settings. No secrets. |
| `data/chapterdb/state.json` (+ `.bak`, `.journal`) | Per item: Emby's item ID and display name, the file's fingerprint, size and modification time (to notice replaced files), lookup status and messages, the next check date, the ChapterDB set it applied or suggests (including its chapter names and times), and a copy of the chapter list before the plugin changed it (for restore). The plugin's change history for the item (the last 10 changes, each with the list before it, for undo). Saved ChapterDB answers by request key (fingerprint, size, runtime, IDs), and saved fingerprints by file path, size and date (so a file isn't read twice). Also the last sync's summary, the allowance ChapterDB last reported and this server's lookup counts for the billing period. Stays on your server. |

## Consent

Nothing is sent until you save an API key. Optional lookups that cost more allowance (offering chapters for items that already have them) are off by default.
