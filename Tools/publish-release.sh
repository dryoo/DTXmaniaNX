#!/usr/bin/env bash
# Publishes a DTXManiaNX auto-update channel release on GitHub.
#
#   Tools/publish-release.sh 1.4.2.1 [--with-files] [--notes "text"] [--notes-file path] [--dry-run]
#
# Assets uploaded (all under the same release tag v<version>):
#   latest.json          manifest the in-game updater reads (published last, release goes live atomically)
#   DTXManiaNX.exe       small payload the updater downloads
#   DTXManiaNXUpdater.exe
#   DTXManiaNX-v<ver>.zip  full play folder for a fresh install
#   runtime-files.zip    optional overlay (--with-files) for dll/ja-JP/System changes
#
# The updater reads https://github.com/dryoo/DTXmaniaNX/releases/latest/download/latest.json,
# so the tag must be the newest published (non-draft, non-prerelease) release.
set -euo pipefail

REPO="dryoo/DTXmaniaNX"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RUNTIME="$ROOT/Runtime"

VERSION=""
WITH_FILES=0
NOTES=""
NOTES_FILE=""
DRY=0

while [ $# -gt 0 ]; do
  case "$1" in
    --with-files) WITH_FILES=1 ;;
    --notes) shift; NOTES="${1:-}" ;;
    --notes-file) shift; NOTES_FILE="${1:-}" ;;
    --dry-run) DRY=1 ;;
    -*) echo "unknown option: $1" >&2; exit 2 ;;
    *) VERSION="$1" ;;
  esac
  shift
done

[ -n "$VERSION" ] || { echo "usage: $0 <version> [--with-files] [--notes text] [--dry-run]" >&2; exit 2; }
TAG="v$VERSION"

[ -f "$RUNTIME/DTXManiaNX.exe" ] || { echo "missing $RUNTIME/DTXManiaNX.exe" >&2; exit 1; }
[ -f "$RUNTIME/DTXManiaNXUpdater.exe" ] || { echo "missing $RUNTIME/DTXManiaNXUpdater.exe (run Tools/DTXManiaNXUpdater/build_updater.ps1 on Windows)" >&2; exit 1; }

# The tag, the manifest and the assembly version must be the same number, otherwise
# every client re-downloads the same file forever.
ASSEMBLY_VERSION="$(grep -o 'AssemblyVersion( "[0-9.]*" )' "$ROOT/DTXMania/Properties/AssemblyInfo.cs" | grep -o '[0-9][0-9.]*' | head -1)"
if [ "$ASSEMBLY_VERSION" != "$VERSION" ]; then
  echo "version mismatch: AssemblyInfo.cs says '$ASSEMBLY_VERSION', release asked for '$VERSION'" >&2
  echo "bump DTXMania/Properties/AssemblyInfo.cs and rebuild first" >&2
  exit 1
fi

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

cp "$RUNTIME/DTXManiaNX.exe" "$STAGE/DTXManiaNX.exe"
cp "$RUNTIME/DTXManiaNXUpdater.exe" "$STAGE/DTXManiaNXUpdater.exe"

EXE_SHA="$(shasum -a 256 "$STAGE/DTXManiaNX.exe" | awk '{print $1}')"
EXE_SIZE="$(stat -f%z "$STAGE/DTXManiaNX.exe")"
UPD_SHA="$(shasum -a 256 "$STAGE/DTXManiaNXUpdater.exe" | awk '{print $1}')"
UPD_SIZE="$(stat -f%z "$STAGE/DTXManiaNXUpdater.exe")"
README_SHA="$(shasum -a 256 "$ROOT/README.md" | awk '{print $1}')"
README_SIZE="$(stat -f%z "$ROOT/README.md")"

FILES_ZIP_NAME=""
FILES_SHA=""
FILES_SIZE=0
if [ "$WITH_FILES" -eq 1 ]; then
  FILES_ZIP_NAME="runtime-files.zip"
  ( cd "$RUNTIME" && zip -r -q -X "$STAGE/$FILES_ZIP_NAME" . \
      -x 'Config.ini' -x 'Config.ini.*' -x '*.db' -x 'DTXManiaLog.txt' -x '*.pdb' \
      -x '*.old-*' -x '*.new' -x '.DS_Store' -x '__MACOSX/*' -x 'DTXManiaNX.exe' \
      -x 'DTXManiaNXUpdater.exe' )
  FILES_SHA="$(shasum -a 256 "$STAGE/$FILES_ZIP_NAME" | awk '{print $1}')"
  FILES_SIZE="$(stat -f%z "$STAGE/$FILES_ZIP_NAME")"
fi

FULL_ZIP="DTXManiaNX-v$VERSION.zip"
( cd "$RUNTIME" && zip -r -q -X "$STAGE/$FULL_ZIP" . \
    -x 'Config.ini' -x 'Config.ini.*' -x '*.db' -x 'DTXManiaLog.txt' -x '*.pdb' \
    -x '*.old-*' -x '*.new' -x '.DS_Store' -x '__MACOSX/*' )
zip -j -q "$STAGE/$FULL_ZIP" "$ROOT/README.md"

[ -n "$NOTES_FILE" ] || { NOTES_FILE="$STAGE/notes.txt"; printf '%s\n' "${NOTES:-DTXManiaNX $VERSION}" > "$NOTES_FILE"; }

python3 - "$STAGE/latest.json" "$VERSION" "$EXE_SHA" "$EXE_SIZE" "$UPD_SHA" "$UPD_SIZE" "$README_SHA" "$README_SIZE" "$FILES_ZIP_NAME" "$FILES_SHA" "$FILES_SIZE" "$NOTES" <<'PY'
import json, sys, datetime
(path, version, exe_sha, exe_size, upd_sha, upd_size, readme_sha, readme_size,
 files_name, files_sha, files_size, notes) = sys.argv[1:13]
doc = {
    "schema": 1,
    "version": version,
    "exe": {"name": "DTXManiaNX.exe", "sha256": exe_sha, "size": int(exe_size)},
    "updater": {"name": "DTXManiaNXUpdater.exe", "sha256": upd_sha, "size": int(upd_size)},
    "readme": {"name": "README.md", "sha256": readme_sha, "size": int(readme_size)},
    "notes": notes,
    "published": datetime.datetime.now().astimezone().isoformat(timespec="seconds"),
}
if files_name:
    doc["files"] = {"name": files_name, "sha256": files_sha, "size": int(files_size)}
with open(path, "w", encoding="utf-8", newline="\n") as f:
    json.dump(doc, f, ensure_ascii=False, indent=2)
    f.write("\n")
PY

echo "manifest:"
cat "$STAGE/latest.json"
echo
ls -l "$STAGE"

if [ "$DRY" -eq 1 ]; then
  echo "dry run: assets staged in $STAGE (not removed)"
  trap - EXIT
  exit 0
fi

if gh release view "$TAG" --repo "$REPO" >/dev/null 2>&1; then
  echo "release $TAG already exists" >&2
  exit 1
fi

# Draft first, upload everything, then publish: a client must never see a release
# whose manifest points at assets that are still uploading.
gh release create "$TAG" --repo "$REPO" --draft --target master \
  --title "DTXManiaNX $VERSION" --notes-file "$NOTES_FILE" >/dev/null

gh release upload "$TAG" --repo "$REPO" --clobber \
  "$STAGE/DTXManiaNXUpdater.exe" "$STAGE/$FULL_ZIP"

if [ -n "$FILES_ZIP_NAME" ]; then
  gh release upload "$TAG" --repo "$REPO" --clobber "$STAGE/$FILES_ZIP_NAME"
fi

# Payload first, manifest last.
gh release upload "$TAG" --repo "$REPO" --clobber "$STAGE/DTXManiaNX.exe"
gh release upload "$TAG" --repo "$REPO" --clobber "$ROOT/README.md"
gh release upload "$TAG" --repo "$REPO" --clobber "$STAGE/latest.json"

gh release edit "$TAG" --repo "$REPO" --draft=false >/dev/null

gh release view "$TAG" --repo "$REPO" --json tagName,isDraft,assets \
  --jq '{tag:.tagName, draft:.isDraft, assets:[.assets[]|{name:.name,size:.size,state:.state}]}'
