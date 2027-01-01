"""Allowance use on a real Emby server with a large synthetic library (default 1,000 movies).
Generates tiny copies of one synthetic video, each made unique (so each has its own fingerprint), with NFO files
carrying made-up TMDB IDs 980000+. The mock answers 3 in 10 with chapters. Compares the first night of a build
against the mock's monthly allowance of 500 requests.
Usage:
  python -I bulk.py make 1000
  docker compose -p cdb-emby-test --profile bulk up -d mock embybulk
  python -I bulk.py run http://127.0.0.1:18101 <label>     (with test-env/plugin-bulk/ChapterDB.Emby.dll = the build to test)
"""
import json, os, shutil, subprocess, sys, time, urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from emby_api import Emby  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
MEDIA = os.path.join(HERE, "media-bulk", "movies")
CONFIG = os.path.join(HERE, "config-bulk")
DATA = os.path.join(CONFIG, "data", "chapterdb")
MOCK = "http://127.0.0.1:18080"
KEY = "cdb_test_emby_key_0001_synthetic"


def mock(path, body=None):
    req = urllib.request.Request(MOCK + path, data=None if body is None else json.dumps(body).encode(), method="POST" if body is not None else "GET")
    with urllib.request.urlopen(req) as r:
        return json.loads(r.read())


def make(n):
    base = os.path.join(HERE, "media-bulk", "base.mkv")
    os.makedirs(MEDIA, exist_ok=True)
    if not os.path.exists(base):
        subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=64x36:rate=5:duration=30",
                        "-c:v", "libx264", "-preset", "ultrafast", "-crf", "45", "-metadata", "comment=chapterdb-emby synthetic bulk media", base], check=True)
    data = open(base, "rb").read()
    for i in range(n):
        tmdb = 980000 + i
        name = f"Bulk Title {i:05d}"
        d = os.path.join(MEDIA, f"{name} (2010) [tmdbid={tmdb}]")
        os.makedirs(d, exist_ok=True)
        p = os.path.join(d, f"{name} (2010).mkv")
        if not os.path.exists(p):
            with open(p, "wb") as f:
                f.write(data + b"CDBBULK" + i.to_bytes(8, "little"))  # unique tail: a different fingerprint per file
        with open(os.path.join(d, f"{name} (2010).nfo"), "w") as f:
            f.write(f"<?xml version='1.0' encoding='utf-8'?><movie><title>{name}</title><year>2010</year><tmdbid>{tmdb}</tmdbid>"
                    f"<uniqueid type='tmdb' default='true'>{tmdb}</uniqueid></movie>")
    print(f"{n} files in {MEDIA}")


def run(base, label):
    e = Emby(base)
    e.setup()
    if not any(f["Name"] == "Bulk" for f in e.call("GET", "/Library/VirtualFolders")):
        opts = {"LibraryOptions": {"PathInfos": [{"Path": "/media/movies"}], "EnableRealtimeMonitor": False, "EnableChapterImageExtraction": False,
                                   "DownloadImagesInAdvance": False, "MetadataSavers": [],
                                   "TypeOptions": [{"Type": "Movie", "MetadataFetchers": [], "ImageFetchers": []}]}}
        e.call("POST", "/Library/VirtualFolders?name=Bulk&collectionType=movies&refreshLibrary=true", opts)
    n = len([d for d in os.listdir(MEDIA)])
    t0 = time.time()
    e.wait_scan(n, timeout=3600)
    print(f"library scanned: {n} items ({time.time() - t0:.0f}s)", flush=True)
    plugin = next((p for p in e.call("GET", "/Plugins") if p["Name"] == "ChapterDB"), None)
    # Wipe chapters an earlier build wrote so every build starts from the same library.
    with_chapters = [i for i in e.items("Movie") if i.get("Chapters")]
    for i in with_chapters:
        e.call("POST", f"/Items/{i['Id']}/Refresh?Recursive=false&MetadataRefreshMode=FullRefresh&ReplaceAllMetadata=true&ReplaceAllImages=false")
    left = len(with_chapters)
    end = time.time() + 600
    while left and time.time() < end:
        time.sleep(10)
        left = sum(1 for i in e.items("Movie") if i.get("Chapters"))
    for f in ("state.json", "state.json.bak", "state.json.journal"):
        p = os.path.join(DATA, f)
        if os.path.exists(p):
            os.remove(p)
    os.makedirs(os.path.join(CONFIG, "plugins", "configurations"), exist_ok=True)
    with open(os.path.join(CONFIG, "plugins", "configurations", "ChapterDB.json"), "w") as f:
        json.dump({"serverUrl": "http://mock:8000", "minIntervalMs": 100}, f)
    os.makedirs(DATA, exist_ok=True)
    with open(os.path.join(DATA, "credentials.json"), "w") as f:
        json.dump({"apiKey": KEY}, f)
    subprocess.run(["docker", "exec", "cdb-emby-test-bulk", "sh", "-c", "chown -R $(stat -c %u:%g /config/plugins) /config/data/chapterdb"], capture_output=True)
    mock("/__mock/reset", {})
    mock("/__mock/mode", {"mode": "normal"})
    mock("/__mock/quota", {"limit": 500, "used": 0})
    rows = []
    for night in (1, 2):
        t0 = time.time()
        before = mock("/__mock/state")["used"]
        e.run_task("ChapterDBSync", timeout=3600)
        used = mock("/__mock/state")["used"] - before
        reqs = len(mock("/__mock/requests"))
        st = json.load(open(os.path.join(DATA, "state.json")))
        last = st.get("lastRun") or {}
        applied = sum(1 for i in e.items("Movie") if i.get("Chapters"))
        mem = subprocess.run(["docker", "stats", "--no-stream", "--format", "{{.MemUsage}}", "cdb-emby-test-bulk"], capture_output=True, text=True).stdout.strip()
        rows.append({"build": label, "plugin": plugin and plugin["Version"], "items": n, "run": night, "allowance_used": used,
                     "allowance_left": mock("/__mock/state")["limit"] - mock("/__mock/state")["used"], "requests_total": reqs,
                     "items_with_chapters": applied, "seconds": round(time.time() - t0), "state_kb": os.path.getsize(os.path.join(DATA, "state.json")) // 1024,
                     "emby_memory": mem, "stopped": (last.get("stopped") or "")[:160], "leftover_chapters_before": left})
        print(json.dumps(rows[-1]), flush=True)
    out = os.path.join(HERE, f"bulk-results-{label}.json")
    json.dump(rows, open(out, "w"), indent=1)


if __name__ == "__main__":
    if sys.argv[1] == "make":
        make(int(sys.argv[2]))
    else:
        run(sys.argv[2], sys.argv[3])
