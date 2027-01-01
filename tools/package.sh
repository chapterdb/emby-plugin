#!/usr/bin/env bash
# Builds the release zip: tools/package.sh <version> <path to ChapterDB.Emby.dll> <output dir>
set -euo pipefail
version="$1"; dll="$2"; out="$3"
root="$(cd "$(dirname "$0")/.." && pwd)"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT

cp "$dll" "$stage/ChapterDB.Emby.dll"
cp "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$root/PRIVACY.md" "$stage/"
cat > "$stage/INSTALL.txt" <<EOF
ChapterDB for Emby $version

1. Copy ChapterDB.Emby.dll into Emby Server's "plugins" folder.
2. Restart Emby Server.
3. Open Dashboard > ChapterDB and paste your ChapterDB API key.

Full guide: docs/installation.md in the project repository.
EOF

mkdir -p "$out"
out="$(cd "$out" && pwd)"
zip="chapterdb-emby-$version.zip"
(cd "$stage" && zip -q -X -r "$out/$zip" .)
(cd "$out" && sha256sum "$zip" > "$zip.sha256")
cp "$dll" "$out/ChapterDB.Emby.dll"
(cd "$out" && sha256sum ChapterDB.Emby.dll > ChapterDB.Emby.dll.sha256)
echo "Packaged $out/$zip"
