#!/usr/bin/env bash
# Fetch the runtime DLLs from the released rimworld-waylith-dlls repo into ./dlls.
# CI calls this before building; local developers may run it once when preparing a checkout.
#
# Each fetched (or locally placed) file is verified against ci/deps/SHA256SUMS.txt, so a
# tampered or wrong-version DLL fails loudly instead of silently poisoning the build.
# The v0.0.58 release of rimworld-waylith-dlls is the only supported source for this target.
set -euo pipefail

REPO=SleepSheepQwQ/rimworld-waylith-dlls
TAG=${1:-v0.0.58}
FILES=(
  0Harmony.dll
  Assembly-CSharp.dll
  Assembly-CSharp-firstpass.dll
  ModCompatibility.dll
  PortUI.dll
  RimWorld.dll
  UnityStubs.dll
  Waylith.dll
)

SUMS="$(cd "$(dirname "$0")" && pwd)/deps/SHA256SUMS.txt"
[ -s "$SUMS" ] || { echo "ERROR: missing hash manifest $SUMS" >&2; exit 1; }

# expected:<sha256>  <relative path>
declare -A EXPECTED=()
while read -r hash path; do
  case "$hash" in \#*) continue;; esac
  [ -n "$hash" ] && [ -n "$path" ] && EXPECTED["$path"]="$hash"
done < "$SUMS"

for f in "${FILES[@]}"; do
  [ -n "${EXPECTED[$f]:-}" ] || { echo "ERROR: $f not listed in $SUMS" >&2; exit 1; }
done

mkdir -p dlls
for f in "${FILES[@]}"; do
  if [ ! -s "dlls/$f" ]; then
    tmp=$(mktemp "dlls/.$f.XXXXXX")
    if ! curl -fsSL --retry 3 --retry-delay 2 -o "$tmp" \
        "https://github.com/$REPO/releases/download/$TAG/$f"; then
      rm -f "$tmp"
      echo "ERROR: failed to fetch $f from $REPO@$TAG" >&2
      exit 1
    fi
    mv "$tmp" "dlls/$f"
  fi
  actual=$(sha256sum "dlls/$f" | awk '{print $1}')
  if [ "$actual" != "${EXPECTED[$f]}" ]; then
    echo "ERROR: SHA-256 mismatch for $f" >&2
    echo "  expected ${EXPECTED[$f]}" >&2
    echo "  actual   $actual" >&2
    exit 1
  fi
done

ls -l dlls
echo "runtime DLLs ready and verified: ${#FILES[@]} from $REPO@$TAG"
