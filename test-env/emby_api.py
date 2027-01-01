"""Tiny Emby REST helper for the test environment (stdlib only)."""
import json, time, urllib.error, urllib.request

AUTH = 'Emby UserId="", Client="chapterdb-emby-tests", Device="tests", DeviceId="cdb-emby-tests", Version="1.0"'
USER, PASSWORD = "admin", "synthetic-test-password"


class Emby:
    def __init__(self, base):
        self.base = base.rstrip("/") + "/emby"
        self.token = None
        self.user_id = None

    def call(self, method, path, body=None, ok=(200, 204)):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method=method)
        req.add_header("X-Emby-Authorization", AUTH + (f', Token="{self.token}"' if self.token else ""))
        if data is not None:
            req.add_header("Content-Type", "application/json")
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                raw = r.read()
                return json.loads(raw) if raw and r.headers.get("Content-Type", "").startswith("application/json") else None
        except urllib.error.HTTPError as e:
            if e.code in ok:
                return None
            raise RuntimeError(f"{method} {path} -> {e.code} {e.read()[:300]!r}") from None

    def wait_up(self, timeout=180):
        end = time.time() + timeout
        while time.time() < end:
            try:
                return self.call("GET", "/System/Info/Public")
            except Exception:
                time.sleep(2)
        raise TimeoutError("Emby did not start")

    def setup(self):
        info = self.wait_up()
        try:
            self.call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
            self.call("POST", "/Startup/User", {"Name": USER, "Password": PASSWORD})
            self.call("POST", "/Startup/Complete")
        except RuntimeError:
            pass  # wizard already done
        auth = self.call("POST", "/Users/AuthenticateByName", {"Username": USER, "Pw": PASSWORD})
        self.token, self.user_id = auth["AccessToken"], auth["User"]["Id"]
        return info

    def ensure_libraries(self):
        existing = {f["Name"] for f in self.call("GET", "/Library/VirtualFolders")}
        for name, ctype, path in (("Movies", "movies", "/media/movies"), ("TV", "tvshows", "/media/tv")):
            if name in existing:
                continue
            opts = {"LibraryOptions": {"PathInfos": [{"Path": path}], "EnableRealtimeMonitor": False,
                                       "EnableChapterImageExtraction": False, "DownloadImagesInAdvance": False,
                                       "MetadataSavers": [], "ImportMissingEpisodes": False,
                                       "TypeOptions": [{"Type": t, "MetadataFetchers": [], "ImageFetchers": []}
                                                       for t in ("Movie", "Series", "Season", "Episode")]}}
            self.call("POST", f"/Library/VirtualFolders?name={name}&collectionType={ctype}&refreshLibrary=false", opts)
        self.call("POST", "/Library/Refresh")

    def items(self, types="Movie,Episode"):
        return self.call("GET", f"/Items?Recursive=true&IncludeItemTypes={types}&Fields=Chapters,ProviderIds,Path,MediaSources&SortBy=SortName")["Items"]

    def item(self, item_id):
        return self.call("GET", f"/Users/{self.user_id}/Items/{item_id}?Fields=Chapters,ProviderIds")

    def wait_scan(self, expected, timeout=240):
        end = time.time() + timeout
        while time.time() < end:
            items = self.items()
            if len(items) >= expected and all(i.get("RunTimeTicks") for i in items):
                return items
            time.sleep(3)
        raise TimeoutError(f"library scan incomplete: {len(self.items())} items")

    def task_id(self, key):
        return next(t["Id"] for t in self.call("GET", "/ScheduledTasks") if t.get("Key") == key)

    def run_task(self, key, timeout=300):
        tid = self.task_id(key)
        self.call("POST", f"/ScheduledTasks/Running/{tid}")
        end = time.time() + timeout
        time.sleep(2)
        while time.time() < end:
            t = self.call("GET", f"/ScheduledTasks/{tid}")
            if t["State"] == "Idle":
                return t.get("LastExecutionResult")
            time.sleep(1)
        raise TimeoutError("task did not finish")
