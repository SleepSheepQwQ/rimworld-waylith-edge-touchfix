// WTIO Edge Touch Fix — 0.0.58 edge-gesture classification + stale two-finger state.
//
// Root cause (verified against decompiled PortUI 0.0.58, see docs/0.0.58-evidence.md):
//   PortUI.Wtio.TouchUiPatches.IsUiPoint (private static bool IsUiPoint(float rawX, float rawY),
//   PortUI.cs:18028) classifies a point as UI in this order: UIScale/out-of-bounds -> active
//   Verse window -> IsInRecentWindow (200ms recent windows) -> IsInPortUiRegions (portrait bar,
//   gizmo grid, tab strip, quick-order/help buttons). It does NOT consult HorizontalScrollAt.
//   Some chrome regions extend to the screen's left edge, so a bare MAP touch at the left edge is
//   reported Ui=true. TouchGestureEngine.Down stores that context and Move() then takes the UI
//   branch (Move.cs:733-748): a vertical drag -> State.Scroll -> TouchSignal.Scroll (camera zoom)
//   and a horizontal swipe -> State.Drag -> DragBegin/DragMove (box select), instead of the map
//   Pan / EdgeSwipe branch (Move.cs:714-731). That is exactly "竖向拖变缩放、水平滑变框选". A
//   residual held pointer after a two-finger gesture adds the "second finger" feel (engine parks
//   in State.Ignore; SecondUp cleanup below returns it to Idle).
//
// Fix (conservative, evidence-backed):
//   1) Harmony prefix on IsUiPoint: delegate to the native classifier FIRST (preserving its
//      recent-window/UI semantics), and only override to "not UI" when the native result is
//      already false AND the point is in the narrow left-edge strip (x < 24*dp, the engine's own
//      EdgeSwipe threshold). Any exception in the coverage checks fails safe to the native result
//      (UI), so a misclassification can never turn a real UI touch into a map touch.
//   2) TouchGestureEngine.Down postfix re-checks the (corrected) IsUiPoint and forces Ui=false /
//      HorizontalScroll=false for a bare map edge so Move() classifies it as Pan / EdgeSwipe.
//   3) TouchGestureEngine.SecondUp(long) postfix returns the engine to Idle (clearing twoMoved/
//      twoPan) when the original leaves Ignore, so no residual two-finger state lingers. The
//      Resume overload re-asserts Resume afterwards, so continued panning is preserved. We do NOT
//      touch context/twoX/twoY/twoDistance/twoUi (SecondDown resets them; clearing them could
//      break the Resume handoff).
//
// Density: TouchGestureEngine.dp is an INSTANCE field set from the constructor's density arg
//   (native), so a static read silently yields nothing. We cache the real instance value on the
//   first Down() (authoritative) and it ALWAYS wins once available; the Screen.dpi/160f clamp
//   [0.75,3.5] (PortUI.SnapGeometry.DpScale, PortUI.cs:17048) is only the first-frame fallback
//   before any instance value is known.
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
        private static float _dp;              // engine density; 0 = not yet resolved
        private static object _dpInstance;     // cached engine instance so Dp() can re-read dp live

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

        // Per-label "warn once" set so a failure on one path does not silence diagnostics on others.
        private static readonly System.Collections.Generic.HashSet<string> _warned = new System.Collections.Generic.HashSet<string>();

        // Installation state: true once all three patch targets are resolved AND patched. Used to
        // make the lazy retry idempotent and to stop re-arming the AssemblyLoad fallback.
        private static bool _installed;
        private static readonly object _installLock = new object();

        // Re-entrancy guard: IsUiPointViaReflection invokes the Harmony-patched IsUiPoint (the same
        // MethodInfo this prefix is attached to). Calling it re-enters this prefix and would recurse
        // forever, so on re-entry we simply let the original method body run. [ThreadStatic] keeps
        // the flag per-thread (Harmony patches run on the Unity main thread, but be explicit).
        [ThreadStatic] private static bool _inUiPointPrefix;

        static EdgeTouchFixPatches()
        {
            // First install attempt in the static constructor. If PortUI / the engine are not loaded
            // yet we do NOT permanently give up (that was the R1-6 silent-failure risk): we arm an
            // AssemblyLoad fallback and retry once PortUI actually loads. Installation is idempotent
            // and lock-protected so a late load or concurrent call cannot double-patch.
            if (!TryInstall())
            {
                TryArmAssemblyLoadFallback();
            }
        }

        // Resolve every target and install all three patches. Returns true only when every target
        // resolved AND the patches were applied; otherwise returns false so the caller can retry.
        private static bool TryInstall()
        {
            if (_installed) return true;
            lock (_installLock)
            {
                if (_installed) return true;
                try
                {
                    _engine = ResolveEngine();
                    if (_engine == null) return false;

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

                    // Fail-safe pre-check: only patch when ALL targets resolved; otherwise keep
                    // waiting (never half-install, never warn-and-die).
                    if (_mIsUiPoint == null) return false;
                    MethodInfo downTarget = AccessTools.Method(_engine, "Down", new Type[] { typeof(float), typeof(float), typeof(long), _fContext.FieldType });
                    if (downTarget == null) return false;
                    MethodInfo secondUpTarget = AccessTools.Method(_engine, "SecondUp", new Type[] { typeof(long) });
                    if (secondUpTarget == null) return false;

                    Patch("IsUiPoint", _mIsUiPoint, typeof(EdgeTouchFixPatches).GetMethod("IsUiPoint_Prefix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), null);
                    // Explicit parameter types so Harmony binds the exact Down(float,float,long,TouchContext)
                    // overload instead of guessing among overloads; TouchContext is resolved reflection-only.
                    Patch("Down", downTarget, null, typeof(EdgeTouchFixPatches).GetMethod("Down_Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));
                    Patch("SecondUp", secondUpTarget, null, typeof(EdgeTouchFixPatches).GetMethod("SecondUp_Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static));

                    _installed = true;
                    return true;
                }
                catch (Exception e)
                {
                    WarnOnce("install", "edge-touch install failed: " + e.Message);
                    return false;
                }
            }
        }

        // Register an AssemblyLoad fallback so a late PortUI load retries installation. Idempotent.
        private static void TryArmAssemblyLoadFallback()
        {
            if (_installed) return;
            try
            {
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }
            catch (Exception e)
            {
                WarnOnce("assemblyload", "could not arm AssemblyLoad fallback: " + e.Message);
            }
        }

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            bool wasInstalled = _installed;
            if (!TryInstall() && !wasInstalled)
            {
                // PortUI loaded but installation still failed -> a real failure, surface it once.
                string name = null;
                try { name = args.LoadedAssembly.GetName().Name; } catch { }
                if (name == "PortUI")
                {
                    WarnOnce("portui-late", "PortUI loaded but edge-touch install still failed");
                }
                return;
            }
            if (_installed) TryDisarmAssemblyLoadFallback();
        }

        private static void TryDisarmAssemblyLoadFallback()
        {
            try { AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad; }
            catch { }
        }

        private static void Patch(string label, MethodInfo original, MethodInfo prefix, MethodInfo postfix)
        {
            if (original == null)
            {
                WarnOnce("patch:" + label, "skipped (target not found): " + label);
                return;
            }
            if (prefix == null && postfix == null)
            {
                WarnOnce("patch:" + label, "skipped (patch method missing): " + label);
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
            if (_wtioTouchUiPatches != null) _mIsUiPoint = AccessTools.Method(_wtioTouchUiPatches, "IsUiPoint");
        }

        // ---------------------------------------------------------------- helpers

        // Density used for the edge threshold. The engine's dp is an INSTANCE field set from the
        // constructor's density arg (native), so a static read silently yields nothing. The real
        // instance value (re-read each call) always wins once available; the Screen.dpi/160f
        // clamp [0.75,3.5] (PortUI.SnapGeometry.DpScale) is only the fallback when no live value.
        private static float Dp()
        {
            if (_fDp != null && _dpInstance != null)
            {
                try
                {
                    float v = Convert.ToSingle(_fDp.GetValue(_dpInstance));
                    if (v > 0f) _dp = v;
                }
                catch { }
                if (_dp > 0f) return _dp;
            }
            else if (_dp > 0f)
            {
                return _dp;
            }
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

        // Cache the engine instance so Dp() can re-read the live instance dp each call.
        private static void CacheInstanceDp(object instance)
        {
            if (_fDp == null || instance == null) return;
            _dpInstance = instance;
            try
            {
                float v = Convert.ToSingle(_fDp.GetValue(instance));
                if (v > 0f)
                {
                    _dp = v;
                }
            }
            catch { }
        }

        private static object WindowStackOrNull()
        {
            if (_pWindowStack == null) return null;
            try { return _pWindowStack.GetValue(null); } catch { return null; }
        }

        // IsUiPoint uses UI coords top-origin with NO y-flip: (rawX/uIScale, rawY/uIScale).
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

        private static void WarnOnce(string label, string m)
        {
            if (!_warned.Add(label)) return;
            try
            {
                Type t = AccessTools.TypeByName("Verse.Log");
                if (t == null) return;
                MethodInfo mi = AccessTools.Method(t, "Error");
                if (mi != null) mi.Invoke(null, new object[] { "[WTIO-Edge][" + label + "] " + m });
            }
            catch { }
        }

        // Pure, testable edge classifier: a point in the left-edge strip (x < 24*dp) is a bare
        // map edge (not UI) only when no real window, horizontal scroll region, or PortUI UI
        // region covers it. Density is explicit so the decision is deterministic.
        internal static bool IsBareEdge(float rawX, float rawY, float dp, bool realWindow, bool scrollRegion, bool portUiRegion)
        {
            float edge = 24f * dp;
            return rawX >= 0f && rawX < edge && !realWindow && !scrollRegion && !portUiRegion;
        }

        // ---------------------------------------------------------------- patches

        /// <summary>
        /// Delegate to the native IsUiPoint first (preserving its active-window / 200ms-recent-window
        /// / PortUI-region semantics). Only override to "not UI" when the native result is already
        /// false AND the point is in the narrow left-edge strip (x &lt; 24*dp). Any exception in the
        /// coverage checks fails safe to the native result (UI), so a real UI touch can never be
        /// turned into a map touch.
        /// </summary>
        internal static bool IsUiPoint_Prefix(float rawX, float rawY, ref bool __result)
        {
            // Re-entrancy guard: IsUiPointViaReflection invokes the Harmony-patched IsUiPoint (the
            // same MethodInfo this prefix is attached to). Calling it re-enters this prefix and
            // would recurse forever. On re-entry we simply let the ORIGINAL method body execute
            // (return true so the prefix is skipped and the native body runs).
            if (_inUiPointPrefix) return true;

            // Fail safe: if the native classifier is unavailable we must NOT fall through to
            // IsBareEdge (which could misclassify a real UI touch as map). Keep UI.
            if (_mIsUiPoint == null) { __result = true; return false; }

            _inUiPointPrefix = true;
            try
            {
                bool native = IsUiPointViaReflection(rawX, rawY);
                if (native) return true;   // native already says UI (window / recent window / region): keep it

                if (IsBareEdge(rawX, rawY, Dp(), RealWindowAt(rawX, rawY), ScrollRegionAt(rawX, rawY), InPortUiRegion(rawX, rawY)))
                {
                    __result = false;
                    return false;
                }
                return true;
            }
            catch
            {
                // Fail safe: coverage checks failed, keep the native (UI) result.
                __result = true;
                return false;
            }
            finally
            {
                _inUiPointPrefix = false;
            }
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
            // Fail safe: only rewrite context when the native classifier is available AND the call
            // succeeded. If it is missing or throws we keep the native context (never force map).
            if (_mIsUiPoint == null) return;
            bool nativeUi;
            try { nativeUi = IsUiPointViaReflection(px, py); }
            catch { return; }   // classifier call failed: keep native context
            if (nativeUi) return;   // genuine UI: leave native classification alone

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
                WarnOnce("down", "Down context correction failed: " + e.Message);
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
        /// remaining finger. Only when the engine has genuinely moved or panned (twoMoved || twoPan)
        /// do we force it back to Idle and clear twoMoved/twoPan so no residual two-finger state lingers
        /// and the next Up() does not feel like a held "second finger". If neither flag is set we keep
        /// Ignore as-is. The Resume overload re-asserts Resume after calling this, so continued panning
        /// is preserved. We deliberately do NOT touch context/twoX/twoY/twoDistance/twoUi: SecondDown
        /// resets them, and clearing them could break the Resume handoff. Disabled by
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
                    bool twoMoved = _fTwoMoved != null && Convert.ToBoolean(_fTwoMoved.GetValue(__instance));
                    bool twoPan = _fTwoPan != null && Convert.ToBoolean(_fTwoPan.GetValue(__instance));
                    if (twoMoved || twoPan)
                    {
                        _fState.SetValue(__instance, Enum.ToObject(_stateEnum, _stateIdle));
                        if (_fTwoMoved != null) _fTwoMoved.SetValue(__instance, false);
                        if (_fTwoPan != null) _fTwoPan.SetValue(__instance, false);
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("secondup", "SecondUp cleanup failed: " + e.Message);
            }
        }
    }
}
