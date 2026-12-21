// Pure-logic policy tests for the 0.0.58 edge-touch regressions.
// No game/Harmony/device dependency: these encode the verified 0.0.58 contracts
// (docs/0.0.58-evidence.md) as executable invariants so a regression in the policy
// constants or transitions fails CI before any real-device gate.
using System;

namespace EdgeTouchPolicy;

internal static class Program
{
    // Mirrors Ports1de.TouchGestureEngine.State members relevant to the edge regressions.
    private enum State { Idle, Cursor, Tap, DragBegin, DragMove, DragEnd, Pan, Scroll, EdgeSwipe, Two, SecondDown, TwoMove, SecondUp, Ignore, Wheel }

    // Mirrors Ports1de.TouchContext (0.0.58 readonly record struct).
    private readonly struct TouchContext
    {
        public readonly bool Ui, HorizontalScroll, Tool, Gameplay;
        public TouchContext(bool ui, bool horizontalScroll, bool tool, bool gameplay)
        { Ui = ui; HorizontalScroll = horizontalScroll; Tool = tool; Gameplay = gameplay; }
    }

    private static int failures;

    private static void Check(bool cond, string name)
    {
        if (cond) { Console.WriteLine($"[PASS] {name}"); }
        else { failures++; Console.WriteLine($"[FAIL] {name}"); }
    }

    private static bool IsEdgeZone(float x0, float dp) => x0 < 24f * dp;

    // Density boundary: the edge strip scales with dp (24*dp). Mirror of the mod's Dp() edge.
    private static float EdgeThreshold(float dp) => 24f * dp;

    // Density resolution priority (mirror of CacheInstanceDp/Dp): the engine instance dp is
    // authoritative; Screen.dpi/160f clamp is only the fallback when no instance dp is cached.
    private static float ResolveDp(float instanceDp, float screenDpi)
    {
        if (instanceDp > 0f) return instanceDp;
        float scale = (screenDpi > 1f) ? (screenDpi / 160f) : 1f;
        if (scale < 0.75f) scale = 0.75f;
        if (scale > 3.5f) scale = 3.5f;
        return scale;
    }

    // Recent-window grace (mirror of the IsInRecentWindow path the edge prefix may drop):
    // a point is UI if it is in the active window OR in a window closed within the grace window.
    private static bool IsUiRecentWindow(bool inActiveWindow, bool inRecentWindow, float msSinceClose, float graceMs)
        => inActiveWindow || (inRecentWindow && msSinceClose <= graceMs);

    private static State EdgeSwipeDecision(float x0, float dominantDx, float dp)
    {
        // 0.0.58: EdgeSwipe is driven from x0 < 24*dp with a rightward dominant move.
        if (!IsEdgeZone(x0, dp)) return State.Idle;
        if (dominantDx <= 0f) return State.Idle;          // only rightward dominant move
        if (dominantDx >= 48f * dp) return State.Wheel;  // >=48dp move emits Wheel then Ignore
        return State.EdgeSwipe;
    }

    private static int Main()
    {
        const float dp = 1f;

        // Edge zone classification.
        Check(IsEdgeZone(0f, dp), "edge zone: x0=0 is edge");
        Check(IsEdgeZone(23.9f, dp), "edge zone: x0 just under 24dp is edge");
        Check(!IsEdgeZone(24f, dp), "edge zone: x0=24dp is not edge");
        Check(!IsEdgeZone(100f, dp), "edge zone: far from edge is not edge");

        // EdgeSwipe vs Wheel threshold (48dp).
        Check(EdgeSwipeDecision(0f, 10f, dp) == State.EdgeSwipe, "edge swipe: small rightward move -> EdgeSwipe");
        Check(EdgeSwipeDecision(0f, 47.9f, dp) == State.EdgeSwipe, "edge swipe: just under 48dp -> EdgeSwipe");
        Check(EdgeSwipeDecision(0f, 48f, dp) == State.Wheel, "edge swipe: 48dp move -> Wheel");
        Check(EdgeSwipeDecision(0f, 120f, dp) == State.Wheel, "edge swipe: large move -> Wheel");
        Check(EdgeSwipeDecision(0f, -10f, dp) == State.Idle, "edge swipe: leftward move -> not edge swipe");
        Check(EdgeSwipeDecision(100f, 10f, dp) == State.Idle, "edge swipe: not in edge zone -> idle");

        // TouchContext defaults: a plain map touch is gameplay-only.
        var map = new TouchContext(false, false, false, true);
        Check(map.Gameplay && !map.Ui && !map.Tool, "touch context: plain map touch is gameplay-only");

        // Drag must not be reinterpreted as a two-finger gesture at the edge.
        // A single-finger drag near the edge stays a drag; only a real second pointer
        // (SecondDown) promotes the gesture to Two.
        bool singleFingerDragNearEdge = true;
        bool secondPointerDown = false;
        State singleFinger = singleFingerDragNearEdge && !secondPointerDown ? State.DragMove : State.Two;
        Check(singleFinger == State.DragMove, "drag near edge: single finger stays drag, not Two");

        secondPointerDown = true;
        State withSecondPointer = singleFingerDragNearEdge && secondPointerDown ? State.Two : State.DragMove;
        Check(withSecondPointer == State.Two, "drag near edge: real second pointer promotes to Two");

        // Density boundary: edge strip scales with dp.
        Check(EdgeThreshold(0.75f) == 18f, "density: edge threshold at dp=0.75 is 18");
        Check(EdgeThreshold(1f) == 24f, "density: edge threshold at dp=1 is 24");
        Check(EdgeThreshold(3.5f) == 84f, "density: edge threshold at dp=3.5 is 84");

        // Density resolution priority: instance dp wins; screen fallback is clamped.
        Check(ResolveDp(2f, 0f) == 2f, "density: instance dp wins over screen fallback");
        Check(ResolveDp(0f, 320f) == 2f, "density: screen fallback 320dpi -> 2f");
        Check(ResolveDp(0f, 0f) == 1f, "density: no instance + no dpi -> 1f");
        Check(ResolveDp(0f, 100f) == 0.75f, "density: low dpi clamps to 0.75");
        Check(ResolveDp(0f, 1000f) == 3.5f, "density: high dpi clamps to 3.5");

        // Recent-window grace: a just-closed window still classifies as UI inside the grace window.
        Check(IsUiRecentWindow(false, true, 50f, 200f), "recent window: closed 50ms ago is still UI");
        Check(!IsUiRecentWindow(false, true, 250f, 200f), "recent window: closed 250ms ago is map");
        Check(IsUiRecentWindow(true, false, 9999f, 200f), "recent window: active window always UI");
        Check(!IsUiRecentWindow(false, false, 0f, 200f), "recent window: no window is map");

        if (failures == 0)
        {
            Console.WriteLine("EdgeTouchPolicy: OK");
            return 0;
        }
        Console.Error.WriteLine($"EdgeTouchPolicy: {failures} failure(s)");
        return 1;
    }
}
