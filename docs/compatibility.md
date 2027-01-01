# Compatibility

Results for the released 0.2.0 DLL (SHA-256 `9901410b00241acc1896051ec1ef5fe62441eac27fe1f65254c4281a5bbfa3c4`), tested on 2027-01-01 against official `emby/embyserver` Docker images on Linux, using a local stub of the ChapterDB API. No test contacted the real ChapterDB API.

| Emby Server | Status | End-to-end (26) | Settings page (16) | Crash recovery (6) |
| --- | --- | --- | --- | --- |
| 4.8.11.0 | Supported | 26/26 | 16/16 | – |
| 4.9.1.90 | Supported | 26/26 | – | 6/6 |
| 4.10.3.0 (current stable) | Supported | 26/26 | 16/16 | 6/6 |
| 4.11.0.28 (beta) | Experimental: Emby may still change it | 26/26 | 16/16 | – |
| 4.7 and older | Not supported | – | – | – |

"–" means that suite wasn't run on that version. Install, update from 0.1.0, uninstall and reinstall passed 7/7 on 4.10.

**What the suites cover**

- End-to-end: matching, writing chapters and markers, the Review tab, undo, restore, allowance pacing and rate limits.
- Settings page: every setting and button in a real browser.
- Crash recovery: Emby is killed in the middle of writes, restores and lookups, then checked to see that nothing is lost, repeated or counted twice.

**1,000-item library on a free account (500 lookups a month):**

| Build | First run |
| --- | --- |
| 0.1.0 | Used all 500 lookups |
| 0.2.0 | Used 25 (that day's share), with 475 left for the rest of the month; a second run the same day used none |

**Platforms.** Only Linux (Docker) was tested. Windows, macOS and NAS installs load the same .NET Standard 2.0 DLL and should behave the same; reports are welcome in [issues](https://github.com/chapterdb/emby-plugin/issues).

**Emby apps.** Chapters show in every Emby app that shows chapters. Whether an app offers Skip Intro or skip credits depends on the app, not on the plugin.
