#!/usr/bin/env bash
# Supplemental contract for the edge-touch patch layer: greps the reflection-only patch
# source for the exact 0.0.58 targets it depends on and enforces reflection-only hygiene
# (no compile-time Verse / UnityEngine / PortUI references). Runs in CI after the build.
set -euo pipefail

src="mod/Source/EdgeTouchFixPatches.cs"
[ -s "$src" ] || { echo "ERROR: missing $src" >&2; exit 1; }

fail() { echo "ERROR: $*" >&2; exit 1; }
require() { grep -Fq -- "$1" "$src" || fail "missing '$1' in $src"; }

# Targets verified against decompiled PortUI 0.0.58.
require 'Ports1de.TouchGestureEngine'
require '"IsUiPoint"'
require 'IsUiPoint_Prefix'
require 'Down_Postfix'
require 'SecondUp_Postfix'
require 'AccessTools.Method(_engine, "Down")'
require 'AccessTools.Method(_engine, "SecondUp"'
require 'PortUI.Wtio.TouchUiPatches'
require 'PortUI.LegacyMobileControls'

# Distinct Harmony id; never collide with the embedded PortUI.Wtio id.
require 'ports1de.waylith.edgetouch'
grep -qE '= "ports1de\.waylith\.touch"|Harmony\("ports1de\.waylith\.touch"' "$src" && fail "must not reuse the embedded Wtio harmony id as the patch id"

# Reflection-only hygiene: no compile-time game-type usings.
grep -qE '^using (Verse|UnityEngine|PortUI);' "$src" && fail "compile-time game-type using present"

# No game-type field/property access that would require a compile-time reference.
grep -qE 'typeof\((Verse|UnityEngine|PortUI)\.' "$src" && fail "compile-time typeof on a game namespace"

echo "edge-patch-contract: OK"
