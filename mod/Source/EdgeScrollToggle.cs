// WTIO Edge Touch Fix - Edge-scroll switch fix for Waylith 0.0.58.
//
// Root cause (verified against the real 0.0.58 assemblies):
//   PortUI.LegacyMobileControls.TouchEdgeScroll is a Harmony POSTFIX on the
//   Prefs.EdgeScreenScroll getter. In touch mode it forces __result = false, so
//   RimWorld.Dialog_Options.DoControlsOptions reads a permanently-false value:
//   the checkbox always renders OFF and any click that writes the real value is
//   masked back to false on the next repaint. The vanilla default is actually
//   ON (PrefsData.edgeScreenScroll = true).
//
// Timing + style:
//   [StaticConstructorOnStartup] only hooks the Prefs.EdgeScreenScroll getter
//   (Assembly-CSharp is always loaded) with GetterPrefix. On first getter access
//   GetterPrefix resolves PortUI at runtime (guaranteed loaded) and, idempotently,
//   neutralizes PortUI's postfix and installs the consumer guards, then returns
//   the real saved value read straight from PrefsData (never the getter, so no
//   recursion). This removes the previous load-order dependency where PortUI not
//   yet loaded made the fix silently no-op.
//
//   First-call nuance: on the very first getter invocation the neutralization
//   patch is installed but the in-flight PortUI postfix for that same call still
//   runs after GetterPrefix, so that single call can still observe false. Every
//   later call reads the real value - a one-frame Options flicker at most.
//
//   Consumer guard: in touch mode CameraDriver / WorldCameraDriver
//   CalculateCurInputDollyVect return their base dolly vector and skip the
//   edge-scroll branch. The whole-method short-circuit is safe today because the
//   only other work there is the LeftShift x2.4 dolly speed multiplier and the
//   mouse bottom-edge hold timer - both keyboard/mouse only and inert on touch.
//
//   Pure reflection-only: no compile-time Verse / UnityEngine usings; every game
//   type is resolved via AccessTools.TypeByName and cached.

using System;
using System.Reflection;
using HarmonyLib;

namespace EdgeTouchFix
{
    [Verse.StaticConstructorOnStartup]
    internal class EdgeScrollToggle
    {
        private static readonly object Gate = new object();
        private static bool _registered;
        private static readonly System.Collections.Generic.HashSet<string> _warned = new System.Collections.Generic.HashSet<string>();
        // Cached PrefsData access handles (resolved independently of PortUI loading).
        private static PropertyInfo _dataProp;
        private static FieldInfo _dataField;

        // Cached reflection handles (resolved once).
        private static Type _tPrefs;                 // Verse.Prefs
        private static Type _tPrefsData;             // Verse.PrefsData
        private static Type _tLegacyControls;         // PortUI.LegacyMobileControls
        private static MethodInfo _touchModeGetter;
        private static Type _tCameraDriver;           // Verse.CameraDriver
        private static Type _tWorldDriver;           // RimWorld.Planet.WorldCameraDriver
        private static FieldInfo _cameraDriverDollyField;   // desiredDolly
        private static FieldInfo _worldDriverRotationField; // desiredRotation

        static EdgeScrollToggle()
        {
            try
            {
                _tPrefs = AccessTools.TypeByName("Verse.Prefs");
                if (_tPrefs == null)
                {
                    WarnOnce("prefs", "edge-scroll toggle: Verse.Prefs not found - patches disabled");
                    return;
                }
                MethodInfo getter = AccessTools.PropertyGetter(_tPrefs, "EdgeScreenScroll");
                if (getter == null)
                {
                    WarnOnce("getter", "edge-scroll toggle: Prefs.EdgeScreenScroll getter not found - patches disabled");
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(getter,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "GetterPrefix"), null);
            }
            catch (Exception ex)
            {
                WarnOnce("hook", "edge-scroll toggle: hook failed: " + ex.Message);
            }
        }

        // Idempotent; resolves PortUI at runtime and neutralizes the forced-false
        // postfix + installs the consumer guards. Never calls the getter itself.
        private static void EnsureRegistered()
        {
            lock (Gate)
            {
                if (_registered) return;
            }

            try
            {
                // PrefsData handle resolution is decoupled from PortUI loading so that
                // RealEdgeScreenScroll is available even if PortUI is not yet ready.
                EnsurePrefsDataHandles();

                _tLegacyControls = AccessTools.TypeByName("PortUI.LegacyMobileControls");
                if (_tLegacyControls == null)
                {
                    WarnOnce("portui", "edge-scroll toggle: PortUI.LegacyMobileControls not found at first getter access - neutralization skipped");
                    return;
                }
                _touchModeGetter = AccessTools.PropertyGetter(_tLegacyControls, "TouchMode");

                MethodInfo portUiPostfix = AccessTools.Method(_tLegacyControls, "TouchEdgeScroll");
                if (portUiPostfix == null)
                {
                    WarnOnce("postfix", "edge-scroll toggle: TouchEdgeScroll postfix not found - getter stays forced-false in touch mode");
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(portUiPostfix,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "NeutralizePortUiPostfix"), null);

                _tCameraDriver = AccessTools.TypeByName("Verse.CameraDriver");
                if (_tCameraDriver != null) _cameraDriverDollyField = AccessTools.Field(_tCameraDriver, "desiredDolly");
                _tWorldDriver = AccessTools.TypeByName("RimWorld.Planet.WorldCameraDriver");
                if (_tWorldDriver != null) _worldDriverRotationField = AccessTools.Field(_tWorldDriver, "desiredRotation");

                PatchConsumer(_tCameraDriver, "CalculateCurInputDollyVect");
                PatchConsumer(_tWorldDriver, "CalculateCurInputDollyVect");
            }
            catch (Exception ex)
            {
                WarnOnce("register", "edge-scroll toggle: lazy registration failed: " + ex.Message);
                return;
            }

            // All key registrations succeeded; mark registered so subsequent calls are idempotent.
            lock (Gate)
            {
                _registered = true;
            }
        }

        // Resolves PrefsData access handles without depending on PortUI being loaded.
        private static void EnsurePrefsDataHandles()
        {
            if (_tPrefsData != null) return;
            _tPrefsData = AccessTools.TypeByName("Verse.PrefsData");
            if (_tPrefsData == null) return;
            _dataProp = AccessTools.Property(_tPrefs, "data");
            _dataField = AccessTools.Field(_tPrefs, "data");
        }

        private static void PatchConsumer(Type type, string methodName)
        {
            if (type == null)
            {
                WarnOnce("consumer", "edge-scroll toggle: consumer type not found - edge-scroll guard skipped");
                return;
            }
            try
            {
                MethodBase method = AccessTools.Method(type, methodName);
                if (method == null)
                {
                    WarnOnce("consumer:" + type.FullName, "edge-scroll toggle: method not found: " + type.FullName + "." + methodName);
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(method,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "ConsumerPrefix"), null);
            }
            catch (Exception ex)
            {
                WarnOnce("consumer:" + type.FullName, "edge-scroll toggle: consumer patch skipped for " + type.FullName + ": " + ex.Message);
            }
        }

        // Getter prefix: install PortUI patches on first access, then return the real
        // saved value straight from PrefsData (never the getter -> no recursion).
        private static bool GetterPrefix(ref bool __result)
        {
            EnsureRegistered();
            __result = RealEdgeScreenScroll();
            return false;   // suppress original getter AND PortUI's postfix for this call
        }

        // Suppress PortUI.LegacyMobileControls.TouchEdgeScroll (the postfix that
        // forces the getter to false in touch mode). Returning false skips it, so
        // the original getter runs and returns the real saved value.
        private static bool NeutralizePortUiPostfix(ref bool __result)
        {
            return false;
        }

        private static bool ConsumerPrefix(object __instance, ref UnityEngine.Vector2 __result)
        {
            try
            {
                if (!TouchMode()) return true;   // desktop/mouse: original edge-scroll path runs
                if (__instance == null) return true;
                FieldInfo baseField = BaseField(__instance);
                if (baseField == null) return true;  // unknown driver shape: fail-safe, run original
                __result = (UnityEngine.Vector2)baseField.GetValue(__instance);
                return false;                    // touch: skip edge-scroll branch, keep base dolly
            }
            catch
            {
                return true;                     // any failure: run original, never break pan/zoom
            }
        }

        private static FieldInfo BaseField(object __instance)
        {
            Type t = __instance.GetType();
            if (_cameraDriverDollyField != null && _cameraDriverDollyField.DeclaringType != null
                && t.IsAssignableFrom(_cameraDriverDollyField.DeclaringType))
            {
                return _cameraDriverDollyField;
            }
            if (_worldDriverRotationField != null && _worldDriverRotationField.DeclaringType != null
                && t.IsAssignableFrom(_worldDriverRotationField.DeclaringType))
            {
                return _worldDriverRotationField;
            }
            return null;
        }

        private static bool TouchMode()
        {
            try
            {
                if (_touchModeGetter == null) return false;
                return (bool)_touchModeGetter.Invoke(null, null);
            }
            catch
            {
                return false;
            }
        }

        private static bool RealEdgeScreenScroll()
        {
            try
            {
                if (_tPrefsData == null) return false;
                object data = ReadPrefsData();
                if (data == null) return false;
                FieldInfo field = AccessTools.Field(data.GetType(), "edgeScreenScroll");
                if (field == null) return false;
                return (bool)field.GetValue(data);
            }
            catch
            {
                return false;
            }
        }

        private static object ReadPrefsData()
        {
            if (_dataProp != null)
            {
                MethodInfo getter = _dataProp.GetGetMethod() ?? AccessTools.PropertyGetter(_tPrefs, "data");
                if (getter != null) return getter.Invoke(null, null);
            }
            if (_dataField != null) return _dataField.GetValue(null);
            return null;
        }

        private static void WarnOnce(string label, string message)
        {
            if (!_warned.Add(label)) return;
            try
            {
                Type logType = AccessTools.TypeByName("Verse.Log");
                if (logType == null) return;
                MethodInfo mi = AccessTools.Method(logType, "Warning");
                if (mi != null) mi.Invoke(null, new object[] { "[WTIO-Edge-Scroll] " + message });
            }
            catch { }
        }
    }
}
