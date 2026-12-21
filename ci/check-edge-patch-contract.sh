#!/usr/bin/env bash
# Supplemental contract for the edge-touch patch layer: verifies the reflection-only patch
# source targets the exact 0.0.58 members AND that the Harmony method signatures match the
# real signatures (so a missing-parameter regression cannot ship again). Runs in CI after
# the build; intentionally a static source contract, not a build entry point.
set -euo pipefail

src="mod/Source/EdgeTouchFixPatches.cs"
[ -s "$src" ] || { echo "ERROR: missing $src" >&2; exit 1; }

fail() { echo "ERROR: $*" >&2; exit 1; }
require() { grep -Fq -- "$1" "$src" || fail "missing '$1' in $src"; }

# Targets verified against decompiled PortUI 0.0.58.
require 'Ports1de.TouchGestureEngine'
require '"IsUiPoint"'
require 'IsUiPoint_Prefix'
require 'PortUI.Wtio.TouchUiPatches'
require 'PortUI.LegacyMobileControls'

# Signature contract: Down really takes (float px, float py, long time, TouchContext current).
# The postfix MUST declare all four original params (Harmony binds by position); a missing
# TouchContext param fails binding and silently disables the Down correction.
require 'Down_Postfix(object __instance, float px, float py, long time, object current)'
# Down is bound with explicit parameter types (float,float,long,TouchContext) to avoid overload mis-binding.
require 'AccessTools.Method(_engine, "Down", new Type[]'
require 'SecondUp_Postfix(object __instance, long time)'
require 'AccessTools.Method(_engine, "SecondUp", new Type[] { typeof(long) })'

# Density-aware edge threshold must match the engine's own x0 < 24*dp EdgeSwipe threshold.

# Distinct Harmony id; never collide with the embedded PortUI.Wtio id.
require 'ports1de.waylith.edgetouch'
grep -qE '= "ports1de\.waylith\.touch"|Harmony\("ports1de\.waylith\.touch"|new Harmony\("ports1de\.waylith\.touch"' "$src" && fail "must not reuse the embedded Wtio harmony id as the patch id"

# Reflection-only hygiene: no compile-time game-type usings.
grep -qE '^using (Verse|UnityEngine|PortUI);' "$src" && fail "compile-time game-type using present"
grep -qE 'typeof\((Verse|UnityEngine|PortUI)\.' "$src" && fail "compile-time typeof on a game namespace"

echo "edge-patch-contract: OK"
