"""A stand-in for the ChapterDB API, for testing the Emby plugin without touching production.

Implements the two endpoints the plugin uses (GET /v1/keys/current, POST /v1/match) with the same
status codes, headers and strict request validation as chapterdb.net, over synthetic fixtures.
Control endpoints (no key needed, localhost only):
  POST /__mock/mode   {"mode": "normal" | "exhausted" | "down" | "throttle-once" | "slow"}  (slow: 2 s per lookup)
  GET  /__mock/requests  every request body received, to verify what the plugin transmits
  GET  /__mock/state     allowance used and limit (GET /v1/keys/current costs nothing, like chapterdb.net)
  POST /__mock/quota  {"limit": 500, "used": 470}
  POST /__mock/reset     (keeps the quota)
Run inside the test compose network (see docker-compose.yml); only 127.0.0.1 is published on the host.
"""
import json, re, sys, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

KEY = "cdb_test_emby_key_0001_synthetic"
FIXTURES = json.loads((Path(__file__).parent / "fixtures.json").read_text())["items"]
LOCK = threading.Lock()
STATE = {"mode": "normal", "requests": [], "used": 0, "limit": 1000}
MATCH_FIELDS = {"hash_algo", "file_hash", "file_size", "duration_ms", "title", "include_pending", "allow_approximate",
                "language", "fallback", "include_translations"}
TITLE_FIELDS = {"media_type", "tmdb_id", "tvdb_id", "anilist_id", "imdb_id", "season", "episode", "name", "year",
                "episode_tvdb_id", "episode_tmdb_id", "episode_imdb_id"}
RESET = int(time.time()) + 20 * 86400


def chapters_for(fx):
    if fx["kind"] == "movie":
        if fx["tmdb_id"] == 990001:
            return [c("Cold Open", 0), c("The Plan", 40_000), c("The Heist", 95_000), c("Aftermath", 150_000)]
        if fx["tmdb_id"] == 990002:
            return [c("Prologue", 0), c("Act Two", 90_000), {"start_ms": 170_000, "end_ms": 180_000, "name": "Credits", "kind": "credits"}]
        if fx["tmdb_id"] == 990003:
            return [c("Beginning", 0), c("Middle", 60_000), c("End", 120_000)]
        return None
    out = [c("Previously", 0), c("Part One", 50_000), c("Part Two", 100_000),
           {"start_ms": 20_000, "end_ms": 50_000, "name": "Intro", "kind": "intro"},
           {"start_ms": 140_000, "end_ms": 150_000, "name": "Credits", "kind": "credits"}]
    if fx["episode"] == 3:
        out.append({"start_ms": 0, "end_ms": 18_000, "name": "Recap", "kind": "recap"})
    return out


def c(name, ms):
    return {"start_ms": ms, "end_ms": None, "name": name, "kind": "chapter"}


class Handler(BaseHTTPRequestHandler):
    server_version = "mock-chapterdb/1.0"

    def log_message(self, fmt, *args):
        sys.stderr.write("%s %s\n" % (self.command, self.path))

    def send(self, code, body, headers=None):
        data = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        for k, v in (headers or {}).items():
            self.send_header(k, str(v))
        self.end_headers()
        self.wfile.write(data)

    def quota(self):
        return {"X-RateLimit-Limit": STATE["limit"], "X-RateLimit-Remaining": max(0, STATE["limit"] - STATE["used"]),
                "X-RateLimit-Reset": RESET, "X-RateLimit-Window": "month"}

    def body(self):
        n = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(n).decode() if n else ""

    def do_GET(self):
        if self.path == "/__mock/requests":
            return self.send(200, STATE["requests"])
        if self.path == "/__mock/state":
            return self.send(200, {"used": STATE["used"], "limit": STATE["limit"], "mode": STATE["mode"]})
        if self.path == "/v1/keys/current":
            if not self.auth():
                return
            return self.send(200, {"username": "synthetic-tester", "key_name": "Emby test key", "scopes": ["read"]}, self.quota())
        self.send(404, {"detail": "Not Found"})

    def auth(self):
        key = self.headers.get("X-API-Key")
        with LOCK:
            STATE["requests"].append({"path": self.path, "ua": self.headers.get("User-Agent"),
                                      "capabilities": self.headers.get("X-ChapterDB-Capabilities"), "key_ok": key == KEY})
        if key != KEY:
            self.send(401, {"detail": "Invalid API key"})
            return False
        mode = STATE["mode"]
        if mode == "down":
            self.send(503, {"detail": "Service unavailable"})
            return False
        if mode == "exhausted" or (self.path == "/v1/match" and STATE["used"] >= STATE["limit"]):
            self.send(429, {"detail": "Monthly API allowance used up; it resets on the 1st at 00:00 UTC"},
                      {**self.quota(), "X-RateLimit-Remaining": 0, "Retry-After": 3600, "X-RateLimit-Scope": "month"})
            return False
        if mode == "slow" and self.path == "/v1/match":
            time.sleep(2)
        if mode == "throttle-once":
            STATE["mode"] = "normal"
            self.send(429, {"detail": "Rate limit exceeded"}, {"Retry-After": 1, "X-RateLimit-Scope": "minute"})
            return False
        return True

    def do_POST(self):
        raw = self.body()
        if self.path == "/__mock/mode":
            STATE["mode"] = json.loads(raw)["mode"]
            return self.send(200, {"mode": STATE["mode"]})
        if self.path == "/__mock/quota":
            q = json.loads(raw)
            STATE.update(limit=int(q.get("limit", STATE["limit"])), used=int(q.get("used", 0)))
            return self.send(200, {"limit": STATE["limit"], "used": STATE["used"]})
        if self.path == "/__mock/reset":
            STATE.update(mode="normal", requests=[], used=0)
            return self.send(200, {"ok": True})
        if self.path != "/v1/match":
            return self.send(404, {"detail": "Not Found"})
        if not self.auth():
            return
        try:
            body = json.loads(raw)
        except ValueError:
            return self.send(422, {"detail": "invalid JSON"})
        with LOCK:
            STATE["requests"][-1]["body"] = body
            STATE["used"] += 1
        extra = set(body) - MATCH_FIELDS
        title = body.get("title") or {}
        if extra or (set(title) - TITLE_FIELDS) or not re.fullmatch(r"[0-9a-fA-F]{16}", str(body.get("file_hash", ""))) \
                or not isinstance(body.get("duration_ms"), int) or body["duration_ms"] <= 0:
            return self.send(422, {"detail": f"validation error (extra={sorted(extra)})"})

        tmdb = title.get("tmdb_id")
        if isinstance(tmdb, int) and 980000 <= tmdb < 990000:
            # The bulk library (bulk.py): 3 in 10 synthetic titles have chapters.
            if tmdb % 10 >= 3:
                return self.send(404, {"detail": "No chapters for this file"}, {**self.quota(), "X-ChapterDB-Match-Reason": "no_release"})
            return self.send(200, {"match": "exact", "confidence": "exact", "content": "descriptive", "scale": 1.0, "target_compatibility": None,
                                   "source_revision": 1, "source": {"id": tmdb}, "chapter_set": {"id": tmdb, "status": "verified"},
                                   "chapters": [c("Start", 0), c("Middle", 10_000), c("End", 20_000)]}, self.quota())
        fx = next((f for f in FIXTURES if f["hash"] == body["file_hash"]), None)
        confidence = "exact"
        if fx is None and title and body.get("allow_approximate"):
            fx = next((f for f in FIXTURES if f["kind"] == title.get("media_type") and
                       f.get("tmdb_id") == title.get("tmdb_id") and f["kind"] == "movie"), None)
            confidence = "high_confidence"
        if fx is not None and fx.get("tmdb_id") == 990003:
            confidence = "high_confidence"  # Gamma: the catalogue only knows another release of it
        chapters = chapters_for(fx) if fx else None
        if not chapters:
            return self.send(404, {"detail": "No chapters for this file"},
                             {**self.quota(), "X-ChapterDB-Match-Reason": "no_release", "X-ChapterDB-Next-Check": 7 * 86400})
        set_id = 5000 + FIXTURES.index(fx)
        self.send(200, {"match": "exact" if confidence == "exact" else "runtime", "confidence": confidence,
                        "content": "descriptive", "scale": 1.0, "target_compatibility": None, "source_revision": 1,
                        "source": {"id": set_id}, "chapter_set": {"id": set_id, "status": "verified"},
                        "chapters": chapters}, self.quota())


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 18080
    print(f"mock ChapterDB on :{port}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()
