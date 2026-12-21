# Design — WTIO Edge Touch Fix (0.0.58)

Scope: fix the 0.0.58 edge-touch regressions without disturbing the touch fixes already
embedded in PortUI (PortUI.Wtio). This is a design doc; no fix is implemented in the skeleton.

## Goals

1. Phantom finger at screen edges.
2. Drag turning into scale / box-select near edges.
3. Edge-scroll switch that cannot be opened.

## Constraints

- Distinct Harmony id `ports1de.waylith.edgetouch`; never reuse `ports1de.waylith.touch`.
- Coexist with embedded `PortUI.Wtio.Bootstrap` (which defers only for package
  `sleepsheep.waylith.wtio`, not this package). Prefer prefix/postfix patches on
  `Ports1de.TouchGestureEngine` and `PortUI.MobileTouchInput` that are additive and idempotent.
- Reflection-only resolution (no compile-time game types), matching the old repo's resilience.

## Approach (to be validated against 0.0.58 evidence)

- Phantom finger: instrument `TouchGestureEngine` EdgeSwipe/Resume/Ignore transitions; ensure a
  consumed edge swipe leaves no residual pointer/cursor and that `MobileTouchInput` drains the
  queue. Candidate: a postfix on `TouchGestureEngine.Move`/`SecondUp` that clears stale state.
- Drag -> scale/box-select: review `Two`/`SecondDown`/`TwoMove`/`SecondUp` near edges and
  `MobileSelectionController.Candidates` radius search; ensure a single-finger drag near the edge
  cannot be reinterpreted as a two-finger gesture or a box-select.
- Edge-scroll switch: inspect `TouchPreferences`/settings UI for the toggle key and why it does
  not open; candidate: a settings postfix or a small Harmony patch on the toggle handler.

## Acceptance

- CI: `contract-0058`, `edge-patch-contract`, and `policy-tests` pass against the real 0.0.58 DLLs
  (static/CI only). The 0.0.47 fixes are already embedded as `PortUI.Wtio`; this repo does not
  re-apply them, it fixes the 0.0.58 regressions and coexists via a distinct Harmony id.
- headless host boots with the mod active (target resolution, no patch storms).
- **Pending (real device):** phantom finger, drag->scale/box-select, edge-scroll switch opening,
  `SecondUp` two-finger cleanup, and density resolution on hardware are **not yet verified** and
  must not be claimed as fixed until the real-device gate passes.
- Real-device gate: phantom finger, drag, edge-scroll switch all resolved; no native crashes.
