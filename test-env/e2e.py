"""End-to-end scenarios against a running test Emby (docker-compose.yml) and the mock ChapterDB API.
Usage: python -I e2e.py http://127.0.0.1:18096 config-4.10   -> prints a results table, exits 1 on failure."""
import hashlib, json, os, subprocess, sys, time, urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emby_api import Emby  # noqa: E402

BASE, CONFIG = sys.argv[1], sys.argv[2]
HERE = os.path.dirname(os.path.abspath(__file__))
MOCK = "http://127.0.0.1:18080"
KEY = "cdb_test_emby_key_0001_synthetic"
results = []


def mock(path, body=None):
    req = urllib.request.Request(MOCK + path, data=None if body is None else json.dumps(body).encode(), method="POST" if body is not None else "GET")
    with urllib.request.urlopen(req) as r:
        return json.loads(r.read())


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + (" - " + detail if detail else ""), flush=True)


def chapters(e):
    return {i["Name"]: [(c["Name"], c.get("MarkerType"), c["StartPositionTicks"] // 10**7) for c in i.get("Chapters", [])] for i in e.items()}


def media_digest():
    h = hashlib.sha256()
    for root, _, files in sorted(os.walk(os.path.join(HERE, "media"))):
        for f in sorted(files):
            p = os.path.join(root, f)
            h.update(p.encode())
            with open(p, "rb") as fh:
                h.update(hashlib.sha256(fh.read()).digest())
    return h.hexdigest()


def write(rel, text):
    p = os.path.join(HERE, CONFIG, rel)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, "w") as f:
        f.write(text)


def state():
    with open(os.path.join(HERE, CONFIG, "data/chapterdb/state.json")) as f:
        return json.load(f)


def last_log():
    with open(os.path.join(HERE, CONFIG, "logs/embyserver.txt"), encoding="utf-8", errors="replace") as f:
        return [l for l in f if "ChapterDB: Scan:" in l][-1].strip()


def requests_count():
    return len(mock("/__mock/requests"))


def lookups_count():
    return sum(1 for r in mock("/__mock/requests") if r["path"] == "/v1/match")


def clear_state():
    for f in ("state.json", "state.json.bak", "state.json.journal"):
        p = os.path.join(HERE, CONFIG, "data/chapterdb", f)
        if os.path.exists(p):
            os.remove(p)


e = Emby(BASE)
info = e.setup()
check("server reachable", info, "Emby " + info["Version"])
e.ensure_libraries()
e.wait_scan(7)
plugins = e.call("GET", "/Plugins")
check("plugin loaded", any(p["Name"] == "ChapterDB" for p in plugins), next((p["Name"] + " " + p["Version"] for p in plugins if p["Name"] == "ChapterDB"), "missing"))

# The production service must be unreachable from the test servers.
cname = {"config-4.10": "cdb-emby-test-410", "config-4.8": "cdb-emby-test-48", "config-4.9": "cdb-emby-test-49", "config-4.11": "cdb-emby-test-411"}[CONFIG]
etc_hosts = subprocess.run(["docker", "exec", cname, "cat", "/etc/hosts"], capture_output=True, text=True).stdout.split("\n")
pinned = {n: l.split()[0] for l in etc_hosts if l.strip() and not l.startswith("#") for n in l.split()[1:] if n.endswith("chapterdb.net")}
check("production ChapterDB is blocked (its names resolve to 127.0.0.9)",
      set(pinned) == {"chapterdb.net", "www.chapterdb.net", "api.chapterdb.net"} and set(pinned.values()) == {"127.0.0.9"}, str(pinned))

before_media = media_digest()
# Fresh state for a repeatable run.
clear_state()
write("plugins/configurations/ChapterDB.json", json.dumps({"serverUrl": "http://mock:8000"}))
mock("/__mock/reset", {})
mock("/__mock/quota", {"limit": 1000, "used": 0})

# 1. No key: nothing is sent.
write("data/chapterdb/credentials.json", "{}")
e.run_task("ChapterDBSync")
check("no key: no requests", requests_count() == 0)

# 2. Invalid key: one request, run stops, library untouched.
write("data/chapterdb/credentials.json", json.dumps({"apiKey": "cdb_wrong_key_000000000000"}))
snap = chapters(e)
e.run_task("ChapterDBSync")
check("invalid key: stops after one request", requests_count() == 1, last_log()[-160:])
check("invalid key: library unchanged", chapters(e) == snap)

# 3. API down: retries with backoff, then stops; library untouched.
write("data/chapterdb/credentials.json", json.dumps({"apiKey": KEY}))
mock("/__mock/reset", {})
mock("/__mock/mode", {"mode": "down"})
t0 = time.time()
e.run_task("ChapterDBSync")
n = requests_count()
check("API down: gives up after 4 attempts with backoff", n == 4 and time.time() - t0 > 10, f"{n} requests in {time.time() - t0:.0f}s")
check("API down: library unchanged", chapters(e) == snap)

# 4. Allowance exhausted: one request, run paused, nothing changed; the pause holds on the next run.
mock("/__mock/reset", {})
mock("/__mock/mode", {"mode": "exhausted"})
e.run_task("ChapterDBSync")
st = state()
check("allowance exhausted: stops after one request (the free allowance check)", requests_count() == 1 and lookups_count() == 0)
check("allowance exhausted: paused until reset with a clear message", st.get("pausedUntil") and "monthly API allowance" in (st.get("pausedReason") or ""), (st.get("pausedReason") or "")[:120])
e.run_task("ChapterDBSync")
check("allowance exhausted: paused run makes no lookups", lookups_count() == 0, f"{requests_count()} allowance checks")
check("allowance exhausted: library unchanged", chapters(e) == snap)

# 4b. Pacing: 30 requests left, 20 days to the reset -> today's share is 2 of the 7 items, newest first.
# Preview-only mode, so nothing is written and step 5 starts from the same library.
clear_state()
write("plugins/configurations/ChapterDB.json", json.dumps({"serverUrl": "http://mock:8000", "mode": "ReviewEverything"}))
mock("/__mock/reset", {})
mock("/__mock/quota", {"limit": 500, "used": 470})
e.run_task("ChapterDBSync")
st = state()
check("pacing: only today's share is used", lookups_count() == 2 and "today's share" in (st["lastRun"].get("stopped") or ""),
      f"{lookups_count()} lookups; {(st['lastRun'].get('stopped') or '')[:110]}")
check("pacing: the allowance check itself is free", mock("/__mock/state")["used"] == 472)
e.run_task("ChapterDBSync")
check("pacing: a second run the same day makes no lookups", lookups_count() == 2)

# 5. Normal run.
write("plugins/configurations/ChapterDB.json", json.dumps({"serverUrl": "http://mock:8000"}))
clear_state()  # as if the allowance had reset
mock("/__mock/reset", {})
mock("/__mock/quota", {"limit": 1000, "used": 0})
mock("/__mock/mode", {"mode": "throttle-once"})  # a short 429 first: must be waited out, not fatal
e.run_task("ChapterDBSync")
ch = chapters(e)
check("short rate limit is retried", requests_count() == 9 and lookups_count() == 7, f"{requests_count()} requests (allowance check + 1 retry + 7 lookups)")
check("exact match fills an empty movie", [c[0] for c in ch["Synthetic Alpha"]] == ["Cold Open", "The Plan", "The Heist", "Aftermath"])
check("embedded chapters are preserved", ch["Synthetic Beta"][:2] == [("Disc Chapter One", "Chapter", 0), ("Disc Chapter Two", "Chapter", 60)]
      and [c for c in ch["Synthetic Beta"] if c[1] != "Chapter"] == [("Credits", "CreditsStart", 170)], str(ch["Synthetic Beta"]))
check("approximate match is not applied (review)", ch["Synthetic Gamma"] == [] and any(i["status"] == "Review" for i in state()["items"]))
check("no match leaves the item alone", ch["Synthetic Delta"] == [])
ep = ch["Episode 1"]
check("episode gets intro and credits markers", ("Intro", "IntroStart", 20) in ep and ("Intro End", "IntroEnd", 50) in ep and ("Credits", "CreditsStart", 140) in ep)
check("recap is skipped (no Emby marker type)", not any(c[0] == "Recap" for c in ch["Episode 3"]))

# 6. Second run: nothing due, no requests.
mock("/__mock/reset", {})
e.run_task("ChapterDBSync")
check("second run makes no requests", requests_count() == 0, last_log()[-140:])

# 7. Emby 'Replace all metadata' wipes markers -> re-applied without a lookup.
ep1 = next(i for i in e.items("Episode") if i["Name"] == "Episode 1")
e.call("POST", f"/Items/{ep1['Id']}/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ImageRefreshMode=FullRefresh&ReplaceAllMetadata=true&ReplaceAllImages=false")
time.sleep(8)
after_refresh = chapters(e)["Episode 1"]
e.run_task("ChapterDBSync")
again = chapters(e)["Episode 1"]
check("refresh wiped markers -> re-applied without a lookup", requests_count() == 0 and again == ep,
      f"after refresh: {len(after_refresh)} entries; after sync: {len(again)}; requests {requests_count()}")

# 8. Media files never change.
check("media files unchanged (read-only mount, byte-identical)", media_digest() == before_media)

# 9. Restart: state survives, still no requests.
subprocess.run(["docker", "restart", cname], capture_output=True, check=True)
e = Emby(BASE)
e.setup()
time.sleep(5)
mock("/__mock/reset", {})
e.run_task("ChapterDBSync")
check("after restart: state kept, no requests", requests_count() == 0 and chapters(e)["Synthetic Alpha"] == ch["Synthetic Alpha"])

failed = [r for r in results if not r[1]]
print(f"\n{len(results) - len(failed)}/{len(results)} passed on Emby {info['Version']}")
with open(os.path.join(HERE, f"e2e-results-{info['Version']}.json"), "w") as f:
    json.dump([{"check": n, "pass": ok, "detail": d} for n, ok, d in results], f, indent=1)
sys.exit(1 if failed else 0)
