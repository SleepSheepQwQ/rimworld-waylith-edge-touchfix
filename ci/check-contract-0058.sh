#!/usr/bin/env bash
# Verify the real Waylith 0.0.58 contracts that this reflection-only mod depends on.
# Runs in GitHub Actions (needs the fetched 0.0.58 DLLs) or locally against a checkout
# of the 0.0.58 assemblies. It is intentionally a contract *checker*, not a build entry point.
set -euo pipefail

root=${1:-.}
dlls="$root/dlls"
out="$root/out/contract"
tool=${ILSPYCMD:-"$root/.tools/ilspycmd"}

[ -s "$dlls/PortUI.dll" ] || { echo "ERROR: run ci/fetch-dlls.sh first" >&2; exit 1; }
[ -x "$tool" ] || { echo "ERROR: ilspycmd not found at $tool" >&2; exit 1; }
mkdir -p "$out"

fail() { echo "ERROR: $*" >&2; exit 1; }
require() { grep -Fq -- "$1" "$2" || fail "missing '$1' in $2"; }

decompile() {
  local type="$1" dll="$2" output="$3"
  "$tool" -t "$type" "$dlls/$dll" > "$out/$output"
  [ -s "$out/$output" ] || fail "decompiled $type is empty"
  echo "[contract] $type"
}

# Core 0.0.58 touch contracts (names/signatures verified against the installed APK).
decompile Ports1de.TouchGestureEngine PortUI.dll TouchGestureEngine.cs
decompile Ports1de.TouchSignal PortUI.dll TouchSignal.cs
decompile Ports1de.TouchContext PortUI.dll TouchContext.cs
decompile PortUI.MobileTouchInput PortUI.dll MobileTouchInput.cs
decompile PortUI.MobileSelectionController PortUI.dll MobileSelectionController.cs
decompile PortUI.Wtio.Bootstrap PortUI.dll WtioBootstrap.cs
decompile PortUI.Wtio.TouchUiPatches PortUI.dll WtioTouchUiPatches.cs
decompile Verse.FloatMenu Assembly-CSharp.dll FloatMenu.cs
decompile Verse.WindowStack Assembly-CSharp.dll WindowStack.cs
decompile Verse.TooltipHandler Assembly-CSharp.dll TooltipHandler.cs
decompile RimWorldWaylith.WindowInputBridge RimWorld.dll WindowInputBridge.cs
decompile RimWorldWaylith.Bootstrap RimWorld.dll Bootstrap.cs

# 0.0.58 deltas vs 0.0.47 that the mod must respect.
grep -q 'EdgeSwipe' "$out/TouchGestureEngine.cs" || fail "TouchGestureEngine.State lost EdgeSwipe"
grep -q 'Scroll'     "$out/TouchGestureEngine.cs" || fail "TouchGestureEngine.State lost Scroll"
grep -q 'readonly record struct TouchContext' "$out/TouchContext.cs" || fail "TouchContext is not the 0.0.58 record struct"

# Coexistence precondition: PortUI 0.0.58 already embeds the absorbed WTIO fixes.
grep -q 'ports1de.waylith.touch' "$out/WtioBootstrap.cs" || fail "embedded PortUI.Wtio not found (coexistence assumption invalid)"

echo "contract-0058: OK"
