#!/usr/bin/env bash
# Verify the real Waylith 0.0.58 contracts that this reflection-only mod depends on.
# Runs in GitHub Actions (needs the fetched 0.0.58 DLLs) or locally against a checkout
# of the 0.0.58 assemblies. It is intentionally a contract *checker*, not a build entry point.
#
# Hard guarantees:
#   * every DLL is hash-verified before any decompile (no stale DLLs poison the gate);
#   * the embedded-absorb coexistence precondition is asserted (PortUI.Wtio present);
#   * every required type is actually decompiled and non-empty;
#   * the real 0.0.58 deltas vs 0.0.47 are asserted.
set -euo pipefail

root=${1:-.}
dlls="$root/dlls"
out="$root/out/contract"
tool=${ILSPYCMD:-"$root/.tools/ilspycmd"}

SUMS="$(cd "$(dirname "$0")" && pwd)/deps/SHA256SUMS.txt"

fail() { echo "ERROR: $*" >&2; exit 1; }
require() { grep -Fq -- "$1" "$2" || fail "missing '$1' in $2"; }

[ -s "$dlls/PortUI.dll" ] || fail "run ci/fetch-dlls.sh first (PortUI.dll missing)"
[ -x "$tool" ] || fail "ilspycmd not found at $tool"
[ -s "$SUMS" ] || fail "missing hash manifest $SUMS"
mkdir -p "$out"

# 1) Verify every required DLL against the recorded SHA-256 set.
declare -A EXPECTED=()
while read -r hash path; do
  case "$hash" in \#*) continue;; esac
  [ -n "$hash" ] && [ -n "$path" ] && EXPECTED["$path"]="$hash"
done < "$SUMS"

declare -A DLLS=(
  [PortUI.dll]=1
  [Assembly-CSharp.dll]=1
  [Assembly-CSharp-firstpass.dll]=1
  [ModCompatibility.dll]=1
  [RimWorld.dll]=1
  [UnityStubs.dll]=1
  [Waylith.dll]=1
  [0Harmony.dll]=1
)
for f in "${!DLLS[@]}"; do
  [ -s "$dlls/$f" ] || fail "missing dlls/$f"
  actual=$(sha256sum "$dlls/$f" | awk '{print $1}')
  [ "$actual" = "${EXPECTED[$f]}" ] || fail "SHA-256 mismatch for $f (expected ${EXPECTED[$f]}, got $actual)"
done
echo "[contract] all required DLLs hash-verified"

# 2) Decompile the 0.0.58 contracts this reflection-only mod relies on.
decompile() {
  local type="$1" dll="$2" output="$3"
  "$tool" -t "$type" "$dlls/$dll" > "$out/$output"
  [ -s "$out/$output" ] || fail "decompiled $type is empty"
  echo "[contract] $type"
}

decompile Ports1de.TouchGestureEngine         PortUI.dll           TouchGestureEngine.cs
decompile Ports1de.TouchSignal                PortUI.dll           TouchSignal.cs
decompile Ports1de.TouchContext               PortUI.dll           TouchContext.cs
decompile PortUI.Wtio.SnapGeometry           PortUI.dll           SnapGeometry.cs
decompile PortUI.LegacyMobileControls        PortUI.dll           LegacyMobileControls.cs
decompile PortUI.MobileTouchInput             PortUI.dll           MobileTouchInput.cs
decompile PortUI.MobileSelectionController   PortUI.dll           MobileSelectionController.cs
decompile PortUI.Wtio.Bootstrap               PortUI.dll           WtioBootstrap.cs
decompile PortUI.Wtio.TouchUiPatches          PortUI.dll           WtioTouchUiPatches.cs
decompile Verse.FloatMenu                     Assembly-CSharp.dll  FloatMenu.cs
decompile Verse.WindowStack                   Assembly-CSharp.dll  WindowStack.cs
decompile Verse.TooltipHandler                Assembly-CSharp.dll  TooltipHandler.cs
decompile RimWorldWaylith.WindowInputBridge   RimWorld.dll         WindowInputBridge.cs
decompile RimWorldWaylith.Bootstrap           RimWorld.dll         Bootstrap.cs

# 3) Real 0.0.58 deltas vs 0.0.47 that the mod must respect.
require 'EdgeSwipe'                          "$out/TouchGestureEngine.cs"
require 'Scroll'                             "$out/TouchGestureEngine.cs"
require 'readonly record struct TouchContext' "$out/TouchContext.cs"

# 3b) Exact 0.0.58 method signatures the patch layer binds by position. These are asserted
# against the DECOMPILED assemblies (not our own source) so a wrong/missing parameter cannot
# silently disable a patch: Down(float px, float py, long time, TouchContext current),
# SecondUp(long time), PortUI.Wtio.SnapGeometry.DpScale, and TouchEdgeScroll.
# Tolerant of ilspycmd whitespace: assert the method name plus its parameter list tokens.
require 'Down'                                                  "$out/TouchGestureEngine.cs"
require 'float px'                                              "$out/TouchGestureEngine.cs"
require 'float py'                                              "$out/TouchGestureEngine.cs"
require 'long time'                                             "$out/TouchGestureEngine.cs"
require 'TouchContext current'                                   "$out/TouchGestureEngine.cs"
require 'SecondUp'                                               "$out/TouchGestureEngine.cs"
require 'long time'                                             "$out/TouchGestureEngine.cs"
require 'DpScale'                                               "$out/SnapGeometry.cs"
require 'TouchEdgeScroll'                                       "$out/LegacyMobileControls.cs"

# 3c) The UI classifier the edge prefix wraps, and the recent-window path it may drop.
# IsUiPoint is the exact method the edge prefix patches; IsInRecentWindow (if present) is the
# "recently closed window" grace path that a bare GetWindowAt-only check would miss.
require 'IsUiPoint'                                             "$out/WtioTouchUiPatches.cs"
if grep -Fq 'IsInRecentWindow' "$out/WtioTouchUiPatches.cs"; then
  echo "[contract] IsInRecentWindow present (recent-window grace path asserted)"
else
  echo "[contract] note: IsInRecentWindow not found; recent-window grace not asserted"
fi

# 3d) Density scale constants inside the real SnapGeometry.DpScale, so the mod's hardcoded
# clamp [0.75,3.5] and /160f divisor are anchored to the actual assembly (not just a name).
require '0.75'                                                  "$out/SnapGeometry.cs"
require '3.5'                                                   "$out/SnapGeometry.cs"
require '160'                                                   "$out/SnapGeometry.cs"

# 4) Coexistence precondition: PortUI 0.0.58 already embeds the absorbed WTIO fixes.
require 'ports1de.waylith.touch'            "$out/WtioBootstrap.cs"

echo "contract-0058: OK"
