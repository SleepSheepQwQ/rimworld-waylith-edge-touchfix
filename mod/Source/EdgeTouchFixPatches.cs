// WTIO Edge Touch Fix — 0.0.58 edge-gesture classification + stale two-finger state.
//
// Root cause (verified against decompiled PortUI 0.0.58, see docs/0.0.58-evidence.md):
//   PortUI.Wtio.TouchUiPatches.IsUiPoint (private static bool IsUiPoint(float rawX, float rawY))
//   classifies a point as UI when it is inside an active/recent Verse window OR inside
//   PortUI.LegacyMobileControls.UiRegions() (portrait bar, gizmo grid, tab strip, quick-order/
//   help buttons). Several of those chrome regions extend to the screen's left edge, so a bare
//   MAP touch at the left edge is reported Ui=true. TouchGestureEngine.Down stores that context
//   and Move() then takes the UI branch (Move.cs:733-748): a vertical drag -> State.Scroll ->
//   TouchSignal.Scroll (camera zoom) and a horizontal swipe -> State.Drag -> DragBegin/DragMove
//   (box select), instead of the map Pan / EdgeSwipe branch (Move.cs:714-731). That is exactly
//   "竖向拖变缩放、水平滑变框选". A residual held pointer after a two-finger gesture adds the
//   "second finger" feel (engine parks in State.Ignore; SecondUp cleanup below returns it to Idle).
//
// Fix (lowest risk, evidence-backed, conservative):
//   1) Harmony prefix on IsUiPoint: a point in a narrow left-edge strip (x < 24*dp, matching the
//      engine's own EdgeSwipe threshold) is NOT UI unless a real Verse window, a horizontal scroll
//      region, OR a PortUI UI region covers it. Real windows/sliders/portrait/gizmo still classify
//      as UI because the original method runs for them (conservative region judgement).
//   2) TouchGestureEngine.Down postfix re-checks the (corrected) IsUiPoint and forces Ui=false
//      for a bare map edge so Move() classifies it as Pan / EdgeSwipe.
//   3) TouchGestureEngine.SecondUp(long) postfix returns the engine to Idle (clearing twoMoved/
//      twoPan) when the original leaves Ignore, so no residual two-finger state lingers. The
//      Resume overload re-asserts Resume afterwards, so continued panning is preserved.
//
// Coexistence: PortUI 0.0.58 embeds its fixes under Harmony id "ports1de.waylith.touch" and does
//   NOT patch TouchGestureEngine or IsUiPoint's edge behaviour. This layer uses a distinct id
//   ("ports1de.waylith.edgetouch"), patches only the gesture engine + the UI classifier, and is
//   additive/idempotent, so it cannot double-consume with the embedded layer or the legacy
//   external WTIO package (which the embedded layer defers to via External=true).
//
// Reflection-only: no compile-time Verse / UnityEngine / PortUI references.

using System;
using System.Reflection;
using HarmonyLib;

namespace EdgeTouchFix
{
    [Verse.StaticConstructorOnStartup]
    internal static class EdgeTouchFixPatches
    {
        internal const string HarmonyId = "ports1de.waylith.edgetouch";

        // Kill switch for the SecondUp cleanup:
        // /data/data/com.ports1de.waylith/files/game/agenttouchfix.edgetouch.nosecondup
        private const string NoSecondUpPath =
            "/data/data/com.ports1de.waylith/files/game/agenttouchfix.edgetouch.nosecondup";

        private static readonly Harmony H = new Harmony(HarmonyId);

        private static Type _engine;          // Ports1de.TouchGestureEngine
        private static FieldInfo _fContext;   // context
        private static FieldInfo _fState;     // state (State enum)
        private static FieldInfo _fTwoMoved;
        private static FieldInfo _fTwoPan;
        private static FieldInfo _fDp;        // dp (density) used by the engine's edge threshold
        private static Type _stateEnum;
        private static int _stateIdle = -1;
        private static int _stateIgnore = -1;
        private static float _dp;              // engine density; 0 = not yet resolved (cached on first Down, else Screen.dpi/160f clamp)

        // Verse / UnityEngine / PortUI handles used to re-derive real UI hit-testing.
        private static Type _tFind;
        private static PropertyInfo _pWindowStack;
        private static MethodInfo _mGetWindowAt;
        private static Type _tVector2;
        private static Type _tRect;
        private static Type _tPrefs;
        private static PropertyInfo _pUIScale;
        private static Type _tScreen;
        private static PropertyInfo _pScreenHeight;
        private static PropertyInfo _pScreenDpi;
        private static Type _tLegacyMobileControls;
        private static MethodInfo _mUiRegions;
        private static MethodInfo _mHorizontalScrollAt;
        private static MethodInfo _mRectContains;
        private static Type _wtioTouchUiPatches;   // PortUI.Wtio.TouchUiPatches
        private static MethodInfo _mIsUiPoint;     // patched IsUiPoint(float,float)
        private static MethodInfo _mIsInRecentWindow; // PortUI.Wtio.TouchUiPatches.IsInRecentWindow(Vector2,long)

        private static bool _warned;

        static EdgeTouchFixPatches()
        {
            try
            {
                _engine = ResolveEngine();
                if (_engine == null)
                {
                    WarnOnce("Ports1de.TouchGestureEngine not found - edge-touch patches disabled");
                    return;
                }
                _fContext = AccessTools.Field(_engine, "context");
                _fState = AccessTools.Field(_engine, "state");
                _fTwoMoved = AccessTools.Field(_engine, "twoMoved");
                _fTwoPan = AccessTools.Field(_engine, "twoPan");
                _fDp = AccessTools.Field(_engine, "dp");
                _stateEnum = _fState.FieldType;
                _stateIdle = (int)Enum.Parse(_stateEnum, "Idle");
                _stateIgnore = (int)Enum.Parse(_stateEnum, "Ignore");

                ResolveVerse();
                ResolvePortUi();
                ResolveWtioClassifier();

                Patch("IsUiPoint", _mIsUiPoint, typeof(EdgeTouchFixPatches).GetMethod("IsUiPoint_Prefix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), null);
                // Explicit parameter types so Harmony binds the exact Down(float,float,long,TouchContext)
                // overload instead of guessing among overloads; TouchContext is resolved reflection-only.
                Patch("Down", AccessTools.Method(_engine, "Down", new Type[] { typeof(float), typeof(float), typeof(long), _fContext.FieldType }), null, typeof(EdgeTouchFixPatches).GetMethod("Down_Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
                Patch("SecondUp", AccessTools.Method(_engine, "SecondUp", new Type[] { typeof(long) }), null, typeof(EdgeTouchFixPatches).GetMethod("SecondUp_Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
            }
            catch (Exception e)
            {
                WarnOnce("edge-touch bootstrap failed: " + e.Message);
            }
        }

        private static void Patch(string label, MethodInfo original, MethodInfo prefix, MethodInfo postfix)
        {
            if (original == null)
            {
                WarnOnce("skipped (target not found): " + label);
                return;
            }
            if (prefix == null && postfix == null)
            {
                WarnOnce("skipped (patch method missing): " + label);
                return;
            }
            H.Patch(original, prefix == null ? null : new HarmonyMethod(prefix), postfix == null ? null : new HarmonyMethod(postfix));
        }

        // ---------------------------------------------------------------- resolution

        private static Type ResolveEngine()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = a.GetType("Ports1de.TouchGestureEngine", false); } catch { }
                if (t != null) return t;
            }
            try { return AccessTools.TypeByName("Ports1de.TouchGestureEngine"); } catch { }
            return null;
        }

        private static void ResolveVerse()
        {
            _tVector2 = AccessTools.TypeByName("UnityEngine.Vector2");
            _tFind = AccessTools.TypeByName("Verse.Find");
            if (_tFind != null) _pWindowStack = _tFind.GetProperty("WindowStack", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _mGetWindowAt = _pWindowStack == null ? null : _pWindowStack.PropertyType.GetMethod("GetWindowAt", new Type[] { _tVector2 });
            _tPrefs = AccessTools.TypeByName("Verse.Prefs");
            if (_tPrefs != null) _pUIScale = _tPrefs.GetProperty("UIScale", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _tScreen = AccessTools.TypeByName("UnityEngine.Screen");
            if (_tScreen != null)
            {
                _pScreenHeight = _tScreen.GetProperty("height", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                _pScreenDpi = _tScreen.GetProperty("dpi", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            }
        }

        private static void ResolvePortUi()
        {
            _tLegacyMobileControls = AccessTools.TypeByName("PortUI.LegacyMobileControls");
            if (_tLegacyMobileControls != null)
            {
                _mUiRegions = AccessTools.Method(_tLegacyMobileControls, "UiRegions");
                _mHorizontalScrollAt = AccessTools.Method(_tLegacyMobileControls, "HorizontalScrollAt");
            }
            _tRect = AccessTools.TypeByName("UnityEngine.Rect");
            if (_tRect != null) _mRectContains = _tRect.GetMethod("Contains", new Type[] { _tVector2 });
        }

        private static void ResolveWtioClassifier()
        {
            _wtioTouchUiPatches = AccessTools.TypeByName("PortUI.Wtio.TouchUiPatches");
            if (_wtioTouchUiPatches != null)
            {
                _mIsUiPoint = AccessTools.Method(_wtioTouchUiPatches, "IsUiPoint");
                // IsInRecentWindow is private static; resolve it so we can consult the 200ms
                // recent-window path without calling IsUiPoint (which would recurse).
                _mIsInRecentWindow = AccessTools.Method(_wtioTouchUiPatches, "IsInRecentWindow");
            }
        }

        // ---------------------------------------------------------------- helpers

        // Density used for the edge threshold. The engine's dp is an INSTANCE field set from
        // the constructor's density arg (native), so a static read silently yields nothing.
        // We cache the real instance value on the first Down() (authoritative) and otherwise
        // fall back to PortUI's own canonical dp scale: Screen.dpi/160f clamped [0.75,3.5]
        // (PortUI.SnapGeometry.DpScale, PortUI.cs:17048) so we never silently use 1f.
        private static float Dp()
        {
            if (_dp > 0f) return _dp;
            _dp = DpFromScreen();
            return _dp;
        }

        private static float DpFromScreen()
        {
            float dpi = 0f;
            if (_pScreenDpi != null)
            {
                try { dpi = Convert.ToSingle(_pScreenDpi.GetValue(null, null)); } catch { }
            }
            float scale = (dpi > 1f) ? (dpi / 160f) : 1f;
            if (scale < 0.75f) scale = 0.75f;
            if (scale > 3.5f) scale = 3.5f;
            return scale;
        }

        private static object WindowStackOrNull()
        {
            if (_pWindowStack == null) return null;
            try { return _pWindowStack.GetValue(null); } catch { return null; }
        }

        // IsUiPoint uses UI coords top-origin with NO y-flip: (rawX/uIScale, rawY/uIScale).
        // Match that exactly so window hit-testing agrees with the patched classifier.
        private static bool RealWindowAt(float rawX, float rawY)
        {
            if (_mGetWindowAt == null || _tVector2 == null) return false;
            try
            {
                float s = UIScale();
                object point = Activator.CreateInstance(_tVector2, new object[] { rawX / s, rawY / s });
                object ws = WindowStackOrNull();
                if (ws == null) return false;
                object window = _mGetWindowAt.Invoke(ws, new object[] { point });
                return window != null;
            }
            catch { return false; }
        }

        private static bool ScrollRegionAt(float rawX, float rawY)
        {
            if (_mHorizontalScrollAt == null) return false;
            try
            {
                float s = UIScale();
                // HorizontalScrollAt expects UI-scaled coords (it does Contains directly).
                return Convert.ToBoolean(_mHorizontalScrollAt.Invoke(null, new object[] { rawX / s, rawY / s }));
            }
            catch { return false; }
        }

        private static bool InPortUiRegion(float rawX, float rawY)
        {
            if (_mUiRegions == null || _tVector2 == null || _mRectContains == null || _tRect == null) return false;
            try
            {
                object regions = _mUiRegions.Invoke(null, null);
                if (regions == null) return false;
                Array array = regions as Array;
                if (array == null) return false;
                float s = UIScale();
                object point = Activator.CreateInstance(_tVector2, new object[] { rawX / s, rawY / s });
                for (int i = 0; i < array.Length; i++)
                {
                    object rect = array.GetValue(i);
                    if (rect == null) continue;
                    if ((bool)_mRectContains.Invoke(rect, new object[] { point })) return true;
                }
                return false;
            }
            catch { return false; }
        }

        private static bool IsRealUi(float rawX, float rawY)
        {
            return RealWindowAt(rawX, rawY) || ScrollRegionAt(rawX, rawY) || InPortUiRegion(rawX, rawY);
        }

        private static float UIScale()
        {
            if (_pUIScale == null) return 1f;
            try { return Convert.ToSingle(_pUIScale.GetValue(null)); } catch { return 1f; }
        }

        private static void WarnOnce(string m)
        {
            if (_warned) return;
            _warned = true;
            try
            {
                Type t = AccessTools.TypeByName("Verse.Log");
                if (t == null) return;
                MethodInfo mi = AccessTools.Method(t, "Error");
                if (mi != null) mi.Invoke(null, new object[] { "[WTIO-Edge] " + m });
            }
            catch { }
        }

        private static void CacheInstanceDp(object instance)
        {
            if (_fDp == null || instance == null || _dp > 0f) return;
            try
            {
                float v = Convert.ToSingle(_fDp.GetValue(instance));
                if (v > 0f) _dp = v;
            }
            catch { }
        }

        // Pure, testable edge classifier: a point in the left-edge strip (x < 24*dp) is a bare
        // map edge (not UI) only when no real window, horizontal scroll region, or PortUI UI
        // region covers it. Portrait/gizmo/windows stay UI. Density is explicit so the decision
        // is deterministic across densities and UI coverage.
        internal static bool IsBareEdge(float rawX, float rawY, float dp, bool realWindow, bool scrollRegion, bool portUiRegion, bool recentWindow)
        {
            float edge = 24f * dp;
            return rawX >= 0f && rawX < edge && !realWindow && !scrollRegion && !portUiRegion && !recentWindow;
        }

        // Consult PortUI's 200ms recent-window path (IsInRecentWindow) for a left-edge point,
        // without calling IsUiPoint (avoids recursion). Fail-open: on any resolution error we
        // treat the point as UI so a just-closed window cannot leak a map touch through.
        private static bool InRecentWindow(float rawX, float rawY)
        {
            if (_mIsInRecentWindow == null || _tVector2 == null) return true;   // fail-open: treat as UI
            if (rawX < 0f || rawX >= 24f * Dp()) return false;                  // only the left strip matters
            try
            {
                float u = UIScale();
                if (u <= 0f) return true;
                object point = Activator.CreateInstance(_tVector2, new object[] { rawX / u, rawY / u });
                return Convert.ToBoolean(_mIsInRecentWindow.Invoke(null, new object[] { point, NowTick() }));
            }
            catch { return true; }
        }

        // Matches PortUI.Wtio.TouchUiPatches.Now() (Environment.TickCount64).
        private static long NowTick()
        {
            try { return Environment.TickCount64; } catch { return 0L; }
        }

        // ---------------------------------------------------------------- patches

        /// <summary>
        /// A point in the narrow left-edge strip (x &lt; 24*dp, the engine's own EdgeSwipe
        /// threshold) is not UI unless a real Verse window, a horizontal scroll region, OR a
        /// PortUI UI region covers it. Portrait/gizmo/windows that merely extend to x=0 keep
        /// classifying as UI (conservative); only a bare map edge is reclassified as map.
        /// </summary>
        internal static bool IsUiPoint_Prefix(float rawX, float rawY, ref bool __result)
        {
            if (IsBareEdge(rawX, rawY, Dp(), RealWindowAt(rawX, rawY), ScrollRegionAt(rawX, rawY), InPortUiRegion(rawX, rawY), InRecentWindow(rawX, rawY)))
            {
                __result = false;
                return false;
            }
            return true;
        }

        /// <summary>
        /// After the original Down(px, py, time, current) stored the native context, ask the
        /// (corrected) IsUiPoint whether the touch is really UI. For a bare map edge force
        /// Ui=false / HorizontalScroll=false so Move() classifies it as Pan / EdgeSwipe instead
        /// of Scroll (zoom) / Drag (box select).
        /// </summary>
        internal static void Down_Postfix(object __instance, float px, float py, long time, object current)
        {
            if (__instance == null || current == null) return;
            CacheInstanceDp(__instance);
            if (IsUiPointViaReflection(px, py)) return;   // genuine UI: leave native classification alone

            try
            {
                Type ctxType = current.GetType();
                bool ui = ReadBool(ctxType, current, "Ui");
                bool hscroll = ReadBool(ctxType, current, "HorizontalScroll");
                if (ui || hscroll)
                {
                    object corrected = Activator.CreateInstance(ctxType, new object[] { false, false, ReadBool(ctxType, current, "Tool"), ReadBool(ctxType, current, "Gameplay") });
                    _fContext.SetValue(__instance, corrected);
                }
            }
            catch (Exception e)
            {
                WarnOnce("Down context correction failed: " + e.Message);
            }
        }

        private static bool IsUiPointViaReflection(float rawX, float rawY)
        {
            if (_mIsUiPoint == null) return false;
            try { return Convert.ToBoolean(_mIsUiPoint.Invoke(null, new object[] { rawX, rawY })); }
            catch { return false; }
        }

        private static bool ReadBool(Type ctxType, object instance, string name)
        {
            PropertyInfo p = ctxType.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null)
            {
                try { return Convert.ToBoolean(p.GetValue(instance)); } catch { }
            }
            FieldInfo f = ctxType.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null) return false;
            try { return Convert.ToBoolean(f.GetValue(instance)); } catch { return false; }
        }

        /// <summary>
        /// After a two-finger gesture ends the engine parks in State.Ignore to swallow the
        /// remaining finger. When the original leaves Ignore (no Resume handoff) return the
        /// engine to Idle and clear twoMoved/twoPan so no residual two-finger state lingers and
        /// the next Up() does not feel like a held "second finger". The Resume overload re-asserts
        /// Resume after calling this, so continued panning is preserved. Disabled by
        /// agenttouchfix.edgetouch.nosecondup.
        /// </summary>
        internal static void SecondUp_Postfix(object __instance, long time)
        {
            if (__instance == null || _fState == null) return;
            try
            {
                if (System.IO.File.Exists(NoSecondUpPath)) return;
                object stateObj = _fState.GetValue(__instance);
                if (stateObj == null) return;
                if (Convert.ToInt32(stateObj) == _stateIgnore)
                {
                    _fState.SetValue(__instance, Enum.ToObject(_stateEnum, _stateIdle));
                    if (_fTwoMoved != null) _fTwoMoved.SetValue(__instance, false);
                    if (_fTwoPan != null) _fTwoPan.SetValue(__instance, false);
                }
            }
            catch (Exception e)
            {
                WarnOnce("SecondUp cleanup failed: " + e.Message);
            }
        }
    }
}
