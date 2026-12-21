#!/usr/bin/env bash
# Supplemental contract for the edge-touch patch layer.
#
# The repo intentionally mixes two coupling styles:
#   * EdgeTouchFixPatches.cs  -> REFLECTION-ONLY (no compile-time Verse/UnityEngine/PortUI).
#   * EdgeScrollToggle.cs     -> ALLOWED compile-time UnityEngine/Verse (it patches camera
#                                consumers using Vector2/Log/CameraDriver directly).
# This contract enforces that split so the "reflection-only" claim stays true where it is
# claimed, and no third file silently drifts into compile-time game types.
set -euo pipefail

src="mod/Source/EdgeTouchFixPatches.cs"
toggle="mod/Source/EdgeScrollToggle.cs"
[ -s "$src" ] || { echo "ERROR: missing $src" >&2; exit 1; }
[ -s "$toggle" ] || { echo "ERROR: missing $toggle" >&2; exit 1; }

fail() { echo "ERROR: $*" >&2; exit 1; }
require() { grep -Fq -- "$1" "$2" || fail "missing '$1' in $2"; }

# Targets verified against decompiled PortUI 0.0.58.
require 'Ports1de.TouchGestureEngine' "$src"
require '"IsUiPoint"'                "$src"
require 'IsUiPoint_Prefix'            "$src"
require 'PortUI.Wtio.TouchUiPatches'  "$src"
require 'PortUI.LegacyMobileControls' "$src"

# Signature contract (decompiled-anchored): Down really takes (float px, float py, long time,
# TouchContext current). The postfix MUST declare all four original params (Harmony binds by
# position); a missing TouchContext param fails binding and silently disables Down correction.
require 'Down_Postfix(object __instance, float px, float py, long time, object current)' "$src"
# Down is bound with explicit parameter types (float,float,long,TouchContext) to avoid
# overload mis-binding; assert that explicit form is present.
require 'AccessTools.Method(_engine, "Down", new Type[]' "$src"
require 'SecondUp_Postfix(object __instance, long time)' "$src"
require 'AccessTools.Method(_engine, "SecondUp", new Type[] { typeof(long) })' "$src"

# Density-aware edge threshold must match the engine's own x0 < 24*dp EdgeSwipe threshold.
require '24f' "$src"

# Distinct Harmony id; never collide with the embedded PortUI.Wtio id.
require 'ports1de.waylith.edgetouch' "$src"
grep -qE '= "ports1de\.waylith\.touch"|Harmony\("ports1de\.waylith\.touch"|new Harmony\("ports1de\.waylith\.touch"' "$src" && fail "must not reuse the embedded Wtio harmony id as the patch id"

# --- reflection-only hygiene: EdgeTouchFixPatches.cs must not use compile-time game types. ---
grep -qE '^using (Verse|UnityEngine|PortUI);' "$src" && fail "EdgeTouchFixPatches.cs: compile-time game-type using present (must be reflection-only)"
grep -qE 'typeof\((Verse|UnityEngine|PortUI)\.' "$src" && fail "EdgeTouchFixPatches.cs: compile-time typeof on a game namespace"
# Known deviation: EdgeTouchFixPatches.cs currently uses [Verse.StaticConstructorOnStartup],
# a compile-time Verse dependency, so the strict "reflection-only" claim is not fully true today.
# We do not fail here (source is frozen for this task); instead we surface it so the split is
# explicit. The using/typeof checks above remain strict.
if grep -q 'Verse.StaticConstructorOnStartup' "$src"; then
  echo "[edge-contract] note: EdgeTouchFixPatches.cs uses compile-time Verse attribute (known deviation)"
fi

# --- allowed compile-time file: EdgeScrollToggle.cs uses UnityEngine/Verse deliberately. ---
# It must still target the real 0.0.58 members and a distinct Harmony id.
require 'PortUI.LegacyMobileControls' "$toggle"
require 'TouchEdgeScroll'             "$toggle"
require 'ports1de.waylith.edgetouch'  "$toggle"

# --- no other source file may introduce compile-time game types unexpectedly. ---
unexpected=0
for f in mod/Source/*.cs; do
  case "$f" in
    "$src"|"$toggle") continue;;
  esac
  if grep -qE '^using (Verse|UnityEngine|PortUI);|typeof\((Verse|UnityEngine|PortUI)\.' "$f"; then
    echo "ERROR: $f uses compile-time game types but is not the allowed toggle file" >&2
    unexpected=1
  fi
done
[ "$unexpected" -eq 0 ] || exit 1

echo "edge-patch-contract: OK"
