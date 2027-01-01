"""Generates the synthetic test library: tiny generated videos (test pattern + tone), never real media.
Writes media/ and fixtures.json (the mock API's catalogue, keyed by the files' OpenSubtitles hashes)."""
import json, os, struct, subprocess, sys
ROOT = os.path.dirname(os.path.abspath(__file__))
MEDIA = os.path.join(ROOT, "media")

def oshash(path):
    size = os.path.getsize(path); h = size
    with open(path, "rb") as f:
        for off in (0, max(0, size - 65536)):
            f.seek(off); buf = f.read(65536); buf += b"\0" * ((8 - len(buf) % 8) % 8)
            for (w,) in struct.iter_unpack("<Q", buf): h = (h + w) & 0xFFFFFFFFFFFFFFFF
    return "%016x" % h

def make(path, seconds, chapters=None, seed=0):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if os.path.exists(path): return
    cmd = ["ffmpeg", "-loglevel", "error", "-y", "-f", "lavfi", "-i", f"testsrc2=size=320x180:rate=10:duration={seconds}",
           "-f", "lavfi", "-i", f"sine=frequency={440+seed*37}:duration={seconds}"]
    meta = None
    if chapters:
        meta = path + ".ffmeta"
        with open(meta, "w") as m:
            m.write(";FFMETADATA1\n")
            for i, (start, end, title) in enumerate(chapters):
                m.write(f"[CHAPTER]\nTIMEBASE=1/1000\nSTART={start}\nEND={end}\ntitle={title}\n")
        cmd += ["-i", meta, "-map_metadata", "2", "-map_chapters", "2"]
    cmd += ["-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "38", "-c:a", "aac", "-b:a", "32k",
            "-metadata", f"comment=chapterdb-emby synthetic test media {seed}", path]
    subprocess.run(cmd, check=True)
    if meta: os.remove(meta)

def nfo(path, xml):
    with open(path, "w", encoding="utf-8") as f: f.write(xml)

movies = [
    ("Synthetic Alpha", 2001, 990001, None),
    ("Synthetic Beta", 2002, 990002, [(0, 60000, "Disc Chapter One"), (60000, 180000, "Disc Chapter Two")]),
    ("Synthetic Gamma", 2003, 990003, None),
    ("Synthetic Delta", 2004, 990004, None),
]
fixtures = {"items": []}
for i, (name, year, tmdb, chapters) in enumerate(movies):
    d = os.path.join(MEDIA, "movies", f"{name} ({year}) [tmdbid={tmdb}]")
    p = os.path.join(d, f"{name} ({year}).mkv")
    make(p, 180, chapters, seed=i)
    nfo(os.path.join(d, f"{name} ({year}).nfo"), f"<?xml version='1.0' encoding='utf-8'?><movie><title>{name}</title><year>{year}</year><tmdbid>{tmdb}</tmdbid><uniqueid type='tmdb' default='true'>{tmdb}</uniqueid></movie>")
    fixtures["items"].append({"kind": "movie", "name": name, "tmdb_id": tmdb, "hash": oshash(p), "size": os.path.getsize(p)})

show = os.path.join(MEDIA, "tv", "Synthetic Show [tvdbid=990100]")
nfo(os.path.join(show, "tvshow.nfo") if os.makedirs(os.path.join(show, "Season 01"), exist_ok=True) is None else "", "<?xml version='1.0' encoding='utf-8'?><tvshow><title>Synthetic Show</title><tvdbid>990100</tvdbid><uniqueid type='tvdb' default='true'>990100</uniqueid></tvshow>")
for ep in (1, 2, 3):
    p = os.path.join(show, "Season 01", f"Synthetic Show - S01E0{ep}.mkv")
    make(p, 150, None, seed=10 + ep)
    nfo(p[:-4] + ".nfo", f"<?xml version='1.0' encoding='utf-8'?><episodedetails><title>Episode {ep}</title><season>1</season><episode>{ep}</episode></episodedetails>")
    fixtures["items"].append({"kind": "episode", "name": f"S01E0{ep}", "tvdb_id": 990100, "season": 1, "episode": ep, "hash": oshash(p), "size": os.path.getsize(p)})

with open(os.path.join(ROOT, "fixtures.json"), "w") as f: json.dump(fixtures, f, indent=1)
print(json.dumps(fixtures, indent=1))
