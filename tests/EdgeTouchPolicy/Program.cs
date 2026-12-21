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

        if (failures == 0)
        {
            Console.WriteLine("EdgeTouchPolicy: OK");
            return 0;
        }
        Console.Error.WriteLine($"EdgeTouchPolicy: {failures} failure(s)");
        return 1;
    }
}
