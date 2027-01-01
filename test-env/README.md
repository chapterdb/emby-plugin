# End-to-end test environment

Runs real Emby Server in Docker against a mock ChapterDB API and synthetic media. Nothing here contacts chapterdb.net by default: the compose file points `chapterdb.net`, `www.chapterdb.net` and `api.chapterdb.net` at an unused loopback address inside the containers, so a misconfiguration fails instead of reaching production.

Requires Docker, Python 3.10+, ffmpeg and the .NET 8 SDK.

```
python make_media.py                        # synthetic 3-minute test videos + fixtures.json
dotnet build ../src/ChapterDB.Emby -c Release
mkdir -p plugin && cp ../src/ChapterDB.Emby/bin/Release/netstandard2.0/ChapterDB.Emby.dll plugin/
docker compose -p cdb-emby-test up -d mock emby410
python -I e2e.py http://127.0.0.1:18096 config-4.10   # 26 checks on a fresh config folder, writes e2e-results-<version>.json
python -I crash.py http://127.0.0.1:18096 config-4.10 cdb-emby-test-410   # kill Emby mid-sync, check recovery (after e2e.py)
python lifecycle.py . <path to a newer build of ChapterDB.Emby.dll> 0.2.0   # install / update / uninstall / reinstall (needs a container named cdb-emby-test-lifecycle, see the script)
docker compose -p cdb-emby-test --profile compat up -d   # Emby 4.8, 4.9 and 4.11 beta on ports 18097-18099
python -I bulk.py make 1000                 # 1,000 tiny unique synthetic movies in media-bulk/
cp <build>/ChapterDB.Emby.dll plugin-bulk/ && docker compose -p cdb-emby-test --profile bulk up -d mock embybulk
python -I bulk.py run http://127.0.0.1:18101 <label>   # allowance use over two syncs on a 500/month account
docker compose -p cdb-emby-test --profile compat --profile bulk down -v # clean up
```

| File | What |
| --- | --- |
| `make_media.py` | Generates synthetic movies and a three-episode show with ffmpeg test patterns and NFO files with made-up IDs (99xxxx). |
| `mock_chapterdb.py` | A small stand-in for the ChapterDB API (`/v1/keys/current`, `/v1/match`) that validates requests strictly and can simulate an exhausted allowance, an outage or throttling (`/__mock/mode`). |
| `emby_api.py` | Minimal Emby REST client: startup wizard, libraries, items, scheduled tasks. |
| `e2e.py` | The scenario checks: production hostnames blocked, no key, invalid key, API down, allowance exhausted, daily pacing (and that the allowance check is free), throttling, exact fill, existing chapters preserved, review, recap skipped, no repeat lookups, re-apply after "Replace all metadata", media unchanged, restart. Needs a fresh config folder (delete `config-<version>` first). |
| `crash.py` | Kills Emby with SIGKILL in the middle of a slow sync, starts it again and checks that every write is recorded with its backup and history, every lookup sent is counted, answered lookups are not repeated, nothing is applied twice, and the next sync finishes. |
| `bulk.py` | A large synthetic library (copies of one tiny video, each with a unique tail so each has its own fingerprint) to measure allowance use on a real server. |
| `lifecycle.py` | Install by copying the DLL, update by replacing it, uninstall, reinstall (restore state kept). |
| `ui/` | Playwright browser test of the plugin pages (key handling, Test connection, Review, Preview/Apply, Status, Restore) with screenshots: `cd ui && npm install && npx playwright install chromium && node uitest.js http://127.0.0.1:18096 shots` after `e2e.py` has run. Tested on Emby 4.8 and 4.10. |

The test user and the test API key are synthetic and only valid against the mock.
