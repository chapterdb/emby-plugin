# End-to-end test environment

Runs real Emby Server in Docker against a mock ChapterDB API and synthetic media. Nothing here contacts chapterdb.net: the compose file points `chapterdb.net`, `www.chapterdb.net` and `api.chapterdb.net` at an unused loopback address inside the containers, so a misconfiguration fails instead of reaching production.

Requires Docker, Python 3.10+, ffmpeg and the .NET 8 SDK.

```
python make_media.py                        # synthetic 3-minute test videos + fixtures.json
dotnet build ../src/ChapterDB.Emby -c Release
mkdir -p plugin && cp ../src/ChapterDB.Emby/bin/Release/netstandard2.0/ChapterDB.Emby.dll plugin/
docker compose -p cdb-emby-test up -d mock emby410
python e2e.py 4.10                          # 22 checks, writes e2e-results-4.10.json
python lifecycle.py . <path to a newer build of ChapterDB.Emby.dll>   # install / update / uninstall (needs a container named cdb-emby-test-lifecycle, see the script)
docker compose -p cdb-emby-test --profile compat up -d   # Emby 4.8, 4.9 and 4.11 beta on ports 18097-18099
docker compose -p cdb-emby-test --profile compat down -v # clean up
```

| File | What |
| --- | --- |
| `make_media.py` | Generates synthetic movies and a three-episode show with ffmpeg test patterns and NFO files with made-up IDs (99xxxx). |
| `mock_chapterdb.py` | A small stand-in for the ChapterDB API (`/v1/keys/current`, `/v1/match`) that validates requests strictly and can simulate an exhausted allowance, an outage or throttling (`/__mock/mode`). |
| `emby_api.py` | Minimal Emby REST client: startup wizard, libraries, items, scheduled tasks. |
| `e2e.py` | The scenario checks: no key, invalid key, API down, allowance exhausted, throttling, exact fill, existing chapters preserved, review, recap skipped, no repeat lookups, re-apply after "Replace all metadata", media unchanged, restart. |
| `lifecycle.py` | Install by copying the DLL, update by replacing it, uninstall. |
| `ui/` | Playwright browser test of the plugin pages (key handling, Test connection, Review, Preview/Apply, Status, Restore) with screenshots: `cd ui && npm install && npx playwright install chromium && node uitest.js http://127.0.0.1:18096 shots` after `e2e.py` has run. Tested on Emby 4.8 and 4.10. |

The test user and the test API key are synthetic and only valid against the mock.
