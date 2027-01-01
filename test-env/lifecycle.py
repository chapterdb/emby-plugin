# Install / update / uninstall / reinstall: python lifecycle.py <test-env dir> <newer ChapterDB.Emby.dll> [expected version]
# Needs a container cdb-emby-test-lifecycle on 127.0.0.1:18100 with an older build already in /config/plugins.
import sys, json, subprocess, time
sys.path.insert(0, sys.argv[1])
from emby_api import Emby
C = "cdb-emby-test-lifecycle"
def sh(cmd): return subprocess.run(cmd, capture_output=True, text=True).stdout.strip()
def ex(script): return sh(["docker", "exec", C, "sh", "-c", script])
def plugin(e):
    return next((p for p in e.call("GET", "/Plugins") if p["Name"] == "ChapterDB"), None)
def restart(e):
    sh(["docker", "restart", C]); time.sleep(8); e.wait_up()
res = []
def check(n, ok, d=""): res.append((n, bool(ok))); print(("PASS " if ok else "FAIL ") + n + (" - " + str(d) if d else ""))
e = Emby("http://127.0.0.1:18100"); e.setup()
p = plugin(e); check("installed by copying the DLL", p, p and p["Version"])
ex('mkdir -p /config/data/chapterdb && echo \'{"apiKey":"cdb_test_emby_key_0001_synthetic"}\' > /config/data/chapterdb/credentials.json && echo \'{"Items":{}}\' > /config/data/chapterdb/state.json && chown -R $(stat -c %u:%g /config/plugins) /config/data/chapterdb')
sh(["docker", "cp", sys.argv[2], C + ":/config/plugins/ChapterDB.Emby.dll"]); restart(e)
exp = sys.argv[3] if len(sys.argv) > 3 else "0.2.0"
p = plugin(e); check("update to " + exp + " by replacing the DLL", p and p["Version"].startswith(exp), p and p["Version"])
check("update keeps the saved key", "cdb_test" in ex("cat /config/data/chapterdb/credentials.json"))
e.call("DELETE", f"/Plugins/{p['Id']}"); time.sleep(2)
check("uninstall deletes the saved key", ex("test -e /config/data/chapterdb/credentials.json && echo yes || echo no") == "no")
check("uninstall keeps restore state", ex("test -e /config/data/chapterdb/state.json && echo yes") == "yes")
restart(e)
check("plugin gone after restart", plugin(e) is None, ex("ls /config/plugins | grep -i chapterdb || echo none"))
sh(["docker", "cp", sys.argv[2], C + ":/config/plugins/ChapterDB.Emby.dll"]); restart(e)
p = plugin(e); check("reinstall finds the kept restore state", p and ex("test -e /config/data/chapterdb/state.json && echo yes") == "yes", p and p["Version"])
print(f"{sum(o for _, o in res)}/{len(res)} passed")
