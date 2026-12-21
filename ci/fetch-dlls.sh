#!/usr/bin/env bash
# Fetch the runtime DLLs from the released rimworld-waylith-dlls repo into ./dlls.
# CI calls this before building; local developers may run it once when preparing a checkout.
#
# NOTE: rimworld-waylith-dlls currently publishes only v0.0.47. A v0.0.58 release must be
# published before this script can succeed for the 0.0.58 target. Provenance and the
# verified SHA-256 set for the 0.0.58 assemblies live in docs/0.0.58-evidence.md and
# ci/deps/SHA256SUMS.txt (local APK extraction is the documented fallback until the release exists).
set -euo pipefail

REPO=SleepSheepQwQ/rimworld-waylith-dlls
TAG=${1:-v0.0.58}
FILES=(
  0Harmony.dll
  Assembly-CSharp.dll
  ModCompatibility.dll
  PortUI.dll
  RimWorld.dll
  UnityStubs.dll
  Waylith.dll
)

mkdir -p dlls
for f in "${FILES[@]}"; do
  if [ -s "dlls/$f" ]; then
    continue
  fi
  tmp=$(mktemp "dlls/.$f.XXXXXX")
  if ! curl -fsSL --retry 3 --retry-delay 2 -o "$tmp" \
      "https://github.com/$REPO/releases/download/$TAG/$f"; then
    rm -f "$tmp"
    echo "ERROR: failed to fetch $f from $REPO@$TAG" >&2
    exit 1
  fi
  mv "$tmp" "dlls/$f"
done

for f in "${FILES[@]}"; do
  [ -s "dlls/$f" ] || { echo "ERROR: missing dlls/$f" >&2; exit 1; }
done
ls -l dlls
echo "runtime DLLs ready: ${#FILES[@]} from $REPO@$TAG"
