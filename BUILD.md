# WTIO Edge Touch Fix — build and verification notes

Current build and verification record for the Waylith 0.0.58 port.

## Identity

| item | value |
|---|---|
| Mod | `WTIO Edge Touch Fix` |
| packageId | `sleepsheep.waylith.edgetouch` |
| Project | `mod/AgentTouchFix.csproj` |
| Assembly | `WTIOEdgeTouchFix.dll` |
| Version | `0.1.4` |
| Target | RimWorld 1.7 / Waylith Android `0.0.58` (`com.ports1de.waylith`) |
| License | MIT |

This is the successor of the archived 0.0.47 fix (`SleepSheepQwQ/rimworld-waylith-touchfix`),
whose fixes were absorbed into PortUI as `PortUI.Wtio.*`. See `docs/0.0.58-evidence.md`.

## Build

```sh
bash ci/fetch-dlls.sh v0.0.58   # requires a v0.0.58 DLL release, or a local dlls/ checkout
dotnet build mod/AgentTouchFix.csproj -c Release -v minimal
```

Expected output: `mod/bin/Release/WTIOEdgeTouchFix.dll`.

## CI gates

- `build-mod`: build, stage, zip, localization-key and no-game-assembly assertions.
- `contract-0058`: decompile and assert the real 0.0.58 input-layer contracts and the
  embedded-Wtio coexistence precondition.
- `edge-patch-contract`: assert the reflection-only patch source targets the exact 0.0.58
  members and declares the correct Harmony method signatures.
- `policy-tests`: pure-logic edge classifier / density / two-finger policy invariants.
- (later) `unit-tests`, `host`, `headless`, and the real-device gate.

All gates above are CI-only. The real-device gate (phantom finger, drag, edge-scroll switch,
`SecondUp` two-finger cleanup, density on hardware) is **not yet run** and must not be claimed
as verified until it passes. Real-device verification still pending: the "recent window" path (a touch
just after a window closes at the left edge), genuinely-covered left-edge UI (portrait bar /
gizmo at x≈0), and the two-finger `Resume` handoff after `SecondUp`.

**Do not enable the legacy external package `sleepsheep.waylith.wtio` alongside this mod.**
PortUI 0.0.58 embeds its fixes as `PortUI.Wtio.*` and defers only when that external package is
present; enabling it stacks a second touch-patch layer and can conflict. Use only
`sleepsheep.waylith.edgetouch`.

## Release

`WTIOEdgeTouchFix.zip` is produced by the `release` GitHub Actions workflow
(`.github/workflows/release.yml`) on a `v*` tag or manual dispatch. It fetches the
0.0.58 DLLs, builds, verifies localization, zips, and attaches the zip to a GitHub
release. See `docs/RELEASE.md`.
