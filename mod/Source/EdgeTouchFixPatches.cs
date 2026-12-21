// WTIO Edge Touch Fix — 0.0.58 edge-gesture classification + stale two-finger state.
//
// Root cause (verified against decompiled PortUI 0.0.58, see docs/0.0.58-evidence.md):
//   PortUI.Wtio.TouchUiPatches.IsUiPoint (~18028) classifies a point as UI when it is
//   inside an active/recent Verse window OR inside PortUI.LegacyMobileControls.UiRegions()
//   (portrait bar, gizmo grid, tab strip, quick-order/help buttons around TimeBarRect.x-70).
//   Several of those chrome regions extend to the screen's left edge, so a bare MAP touch
//   at the left edge is reported Ui=true. TouchGestureEngine.Down() stores that context and
//   Move() then takes the UI branch (Move.cs:733-748): a vertical drag -> State.Scroll ->
//   TouchSignal.Scroll (camera zoom) and a horizontal swipe -> State.Drag -> DragBegin/DragMove
//   (box select), instead of the map Pan / EdgeSwipe branch (Move.cs:714-731). That is exactly
//   "竖向拖变缩放、水平滑变框选". A residual held pointer after a two-finger gesture adds the
//   "second finger" feel (engine parks in State.Ignore; SecondUp cleanup below returns it to Idle).
//
// Fix (lowest risk, evidence-backed):
//   1) Harmony prefix on IsUiPoint: a point in a narrow left-edge strip is NOT UI when no real
//      Verse window and no horizontal scroll region covers it. Real windows (FloatMenu, popups)
//      and genuine chrome still classify as UI because the original method runs for them.
//   2) TouchGestureEngine.Down postfix re-checks the (now corrected) IsUiPoint and forces
//      Ui=false for a bare map edge so Move() classifies it as Pan / EdgeSwipe.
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
    [StaticConstructorOnStartup]
    internal static class EdgeTouchFixPatches
    {
        internal const string HarmonyId = "ports1de.waylith.edgetouch";

        // Kill switch for the SecondUp cleanup: /data/data/com.ports1de.waylith/files/game/agenttouchfix.edgetouch.nosecondup
        private const string NoSecondUpPath =
            "/data/data/com.ports1de.waylith/files/game/agenttouchfix.edgetouch.nosecondup";

        // Raw-pixel width of the left-edge strip re-classified as map (not UI). Matches the
        // engine's own EdgeSwipe threshold (x0 < 24*dp); kept conservative so real left-edge
        // chrome is not stolen.
        private const float EdgeStripPx = 24f;

        private static readonly Harmony H = new Harmony(HarmonyId);

        private static Type _engine;          // Ports1de.TouchGestureEngine
        private static FieldInfo _fContext;   // context
        private static FieldInfo _fState;     // state (State enum)
        private static FieldInfo _fTwoMoved;
        private static FieldInfo _fTwoPan;
        private static Type _stateEnum;
        private static int _stateIdle = -1;
        private static int _stateIgnore = -1;

        // Verse / UnityEngine / PortUI handles used to re-derive real UI hit-testing.
        private static Type _tFind;
        private static PropertyInfo _pWindowStack;
        private static MethodInfo _mGetWindowAt;
        private static Type _tVector2;
        private static Type _tPrefs;
        private static PropertyInfo _pUIScale;
        private static Type _tScreen;
        private static PropertyInfo _pScreenHeight;
        private static Type _tLegacyMobileControls;
        private static MethodInfo _mUiRegions;
        private static MethodInfo _mHorizontalScrollAt;
        private static Type _wtioTouchUiPatches;   // PortUI.Wtio.TouchUiPatches
        private static MethodInfo _mIsUiPoint;     // patched IsUiPoint(float,float)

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
                _stateEnum = _fState.FieldType;
                _stateIdle = (int)Enum.Parse(_stateEnum, "Idle");
                _stateIgnore = (int)Enum.Parse(_stateEnum, "Ignore");

                ResolveVerse();
                ResolvePortUi();
                ResolveWtioClassifier();

                Patch("IsUiPoint", _mIsUiPoint, typeof(EdgeTouchFixPatches).GetMethod("IsUiPoint_Prefix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), null);
                Patch("Down", AccessTools.Method(_engine, "Down"), null, typeof(EdgeTouchFixPatches).GetMethod("Down_Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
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
            _tFind = AccessTools.TypeByName("Verse.Find");
            if (_tFind != null) _pWindowStack = _tFind.GetProperty("WindowStack", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _mGetWindowAt = _pWindowStack == null ? null : _pWindowStack.PropertyType.GetMethod("GetWindowAt", new Type[] { typeof(object) });
            _tPrefs = AccessTools.TypeByName("Verse.Prefs");
            if (_tPrefs != null) _pUIScale = _tPrefs.GetProperty("UIScale", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _tScreen = AccessTools.TypeByName("UnityEngine.Screen");
            if (_tScreen != null) _pScreenHeight = _tScreen.GetProperty("height", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _tVector2 = AccessTools.TypeByName("UnityEngine.Vector2");
        }

        private static void ResolvePortUi()
        {
            _tLegacyMobileControls = AccessTools.TypeByName("PortUI.LegacyMobileControls");
            if (_tLegacyMobileControls != null)
            {
                _mUiRegions = AccessTools.Method(_tLegacyMobileControls, "UiRegions");
                _mHorizontalScrollAt = AccessTools.Method(_tLegacyMobileControls, "HorizontalScrollAt");
            }
        }

        private static void ResolveWtioClassifier()
        {
            _wtioTouchUiPatches = AccessTools.TypeByName("PortUI.Wtio.TouchUiPatches");
            if (_wtioTouchUiPatches != null) _mIsUiPoint = AccessTools.Method(_wtioTouchUiPatches, "IsUiPoint");
        }

        // ---------------------------------------------------------------- helpers

        private static object WindowStackOrNull()
        {
            if (_pWindowStack == null) return null;
            try { return _pWindowStack.GetValue(null); } catch { return null; }
        }

        private static bool RealWindowAt(float px, float py)
        {
            if (_mGetWindowAt == null || _tVector2 == null) return false;
            try
            {
                object point = Activator.CreateInstance(_tVector2, new object[] { px / UIScale(), (ScreenHeight() - py) / UIScale() });
                object ws = WindowStackOrNull();
                if (ws == null) return false;
                object window = _mGetWindowAt.Invoke(ws, new object[] { point });
                return window != null;
            }
            catch { return false; }
        }

        private static bool ScrollRegionAt(float px, float py)
        {
            if (_mHorizontalScrollAt == null || _tVector2 == null) return false;
            try
            {
                object point = Activator.CreateInstance(_tVector2, new object[] { px / UIScale(), ScreenHeight() - py / UIScale() });
                return Convert.ToBoolean(_mHorizontalScrollAt.Invoke(null, new object[] { px, py }));
            }
            catch { return false; }
        }

        private static bool InLeftEdgeStrip(float rawX)
        {
            return rawX >= 0f && rawX < EdgeStripPx;
        }

        private static float UIScale()
        {
            if (_pUIScale == null) return 1f;
            try { return Convert.ToSingle(_pUIScale.GetValue(null)); } catch { return 1f; }
        }

        private static float ScreenHeight()
        {
            if (_pScreenHeight == null) return 1080f;
            try { return Convert.ToSingle(_pScreenHeight.GetValue(null)); } catch { return 1080f; }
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

        // ---------------------------------------------------------------- patches

        /// <summary>
        /// A point in the narrow left-edge strip is not UI unless a real Verse window or a
        /// horizontal scroll region covers it. Portrait/gizmo/quick-button chrome that merely
        /// extends to x=0 no longer hijacks bare map touches; genuine windows and sliders
        /// still classify as UI because the original method runs for them.
        /// </summary>
        internal static bool IsUiPoint_Prefix(float rawX, float rawY, ref bool __result)
        {
            if (InLeftEdgeStrip(rawX) && !RealWindowAt(rawX, rawY) && !ScrollRegionAt(rawX, rawY))
            {
                __result = false;
                return false;
            }
            return true;
        }

        /// <summary>
        /// After the original Down() stored the native context, ask the (corrected) IsUiPoint
        /// whether the touch is really UI. For a bare map edge force Ui=false / HorizontalScroll
        /// =false so Move() classifies it as Pan / EdgeSwipe instead of Scroll (zoom) / Drag
        /// (box select).
        /// </summary>
        internal static void Down_Postfix(object __instance, float px, float py, long time)
        {
            if (__instance == null || _fContext == null || _fContext.FieldType == null) return;
            if (IsUiPointViaReflection(px, py)) return;   // genuine UI: leave native classification alone

            try
            {
                object current = _fContext.GetValue(__instance);
                if (current == null) return;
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
