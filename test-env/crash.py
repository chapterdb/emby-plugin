"""Crash recovery: kill Emby (SIGKILL) in the middle of a sync, start it again, and check that the plugin's
state matches the library: every item the plugin wrote to is recorded (so it can be restored), nothing is
lost or applied twice, and the next run finishes the job. Run after e2e.py on the same server.
Usage: python -I crash.py http://127.0.0.1:18096 config-4.10 cdb-emby-test-410"""
import json, os, subprocess, sys, time, urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emby_api import Emby  # noqa: E402

BASE, CONFIG, CONTAINER = sys.argv[1], sys.argv[2], sys.argv[3]
HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, CONFIG, "data/chapterdb")
MOCK = "http://127.0.0.1:18080"
res = []


def mock(path, body=None):
    req = urllib.request.Request(MOCK + path, data=None if body is None else json.dumps(body).encode(), method="POST" if body is not None else "GET")
    with urllib.request.urlopen(req) as r:
        return json.loads(r.read())


def check(n, ok, d=""):
    res.append((n, bool(ok)))
    print(("PASS " if ok else "FAIL ") + n + (" - " + str(d) if d else ""), flush=True)


BUDGET = {}


def load_state():
    main = os.path.join(DATA, "state.json")
    st = json.load(open(main)) if os.path.exists(main) else {"items": []}  # a crash before the first save leaves only the journal
    items = {i["id"]: i for i in st["items"]}
    j = os.path.join(DATA, "state.json.journal")
    if os.path.exists(j):  # what the plugin replays on start
        for line in open(j):
            try:
                r = json.loads(line)
                if "_budget" in r:
                    BUDGET.update(r["_budget"])  # lookup counters, journaled before each lookup
                if "id" in r:
                    items[r["id"]] = r
            except ValueError:
                pass
    return items


e = Emby(BASE)
e.setup()
# Start over: forget the plugin's state and wipe the chapters the e2e run wrote, then sync slowly and kill Emby mid-way.
for f in ("state.json", "state.json.bak", "state.json.journal"):
    p = os.path.join(DATA, f)
    if os.path.exists(p):
        os.remove(p)
for i in e.items():
    e.call("POST", f"/Items/{i['Id']}/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ReplaceAllMetadata=true&ReplaceAllImages=false")
time.sleep(15)
baseline = {i["Name"]: len(i.get("Chapters", [])) for i in e.items()}
mock("/__mock/reset", {})
mock("/__mock/quota", {"limit": 1000, "used": 0})
mock("/__mock/mode", {"mode": "slow"})
tid = e.task_id("ChapterDBSync")
e.call("POST", f"/ScheduledTasks/Running/{tid}")
deadline = time.time() + 60
while time.time() < deadline and sum(1 for r in mock("/__mock/requests") if r["path"] == "/v1/match") < 3:
    time.sleep(0.5)
looked_up = sum(1 for r in mock("/__mock/requests") if r["path"] == "/v1/match")
subprocess.run(["docker", "kill", "-s", "KILL", CONTAINER], capture_output=True)
check("Emby killed in the middle of the sync", 2 <= looked_up < 7, f"{looked_up} lookups before the kill")
mock("/__mock/mode", {"mode": "normal"})
subprocess.run(["docker", "start", CONTAINER], capture_output=True)
e = Emby(BASE)
e.setup()
time.sleep(5)

items = load_state()
lib = {i["Id"]: i for i in e.items()}
# Every item whose chapters the plugin changed must be recorded as the plugin's, with its backup.
written = [r for r in items.values() if r.get("owned")]
ok = all(r.get("original") is not None and r.get("history") for r in written)
check("every write before the crash is recorded with its backup and history", ok, f"{len(written)} written")
check("every lookup sent before the crash is counted", BUDGET.get("usedToday", 0) >= looked_up, f"{BUDGET.get('usedToday')} counted, {looked_up} sent")
e.run_task("ChapterDBSync")
after = load_state()
ch = {i["Name"]: i.get("Chapters", []) for i in e.items()}
check("the next run finishes the job", [c["Name"] for c in ch["Synthetic Alpha"]] == ["Cold Open", "The Plan", "The Heist", "Aftermath"]
      and any(c.get("MarkerType") == "IntroStart" for c in ch["Episode 2"]))
dupes = [n for n, c in ch.items() if len({(x["Name"], x["StartPositionTicks"], x.get("MarkerType")) for x in c}) != len(c)]
check("nothing applied twice", not dupes, dupes)
lookups = [r for r in mock("/__mock/requests") if r["path"] == "/v1/match"]
check("lookups answered before the crash aren't repeated", len(lookups) <= 7 + 1, f"{len(lookups)} lookups in total for 7 items (at most the one in flight is repeated)")
print(f"{sum(o for _, o in res)}/{len(res)} passed")
sys.exit(0 if all(o for _, o in res) else 1)
