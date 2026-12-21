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
// Timing fix (this revision):
//   The previous version resolved PortUI.LegacyMobileControls inside
//   [StaticConstructorOnStartup]. If PortUI had not loaded yet at that point,
//   FindType returned null and the fix silently no-op'd. We now register lazily:
//   [StaticConstructorOnStartup] only patches the Prefs.EdgeScreenScroll getter
//   (Assembly-CSharp, always loaded) with GetterPrefix. GetterPrefix resolves
//   PortUI at first getter access (guaranteed loaded at runtime) and, idempotently,
//   neutralizes PortUI's postfix and installs the consumer guards. It then returns
//   the real saved value read straight from the backing PrefsData field, so it
//   never recurses into the getter.
//
//   Known first-call nuance: on the very first getter invocation, the neutralization
//   patch is installed but the in-flight PortUI postfix for that same call still
//   runs after GetterPrefix, so that single call can still observe false. Every
//   later call reads the real value. This is a one-frame Options flicker at most,
//   not a persistent bug.
//
//   Additive consumer guard: in touch mode the two mouse edge-scroll consumers
//   (CameraDriver / WorldCameraDriver) return their base dolly vector and skip
//   the edge-scroll branch. The whole-method short-circuit is safe today because
//   the only other work in CalculateCurInputDollyVect is the LeftShift x2.4 dolly
//   speed multiplier and the mouse bottom-edge hold timer - both keyboard/mouse
//   only and inert on touch.

using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EdgeTouchFix
{
    [StaticConstructorOnStartup]
    internal class EdgeScrollToggle
    {
        // Resolved once and cached to avoid per-frame reflection.
        private static readonly object Gate = new object();
        private static bool _registered;

        private static Type _legacyControls;
        private static MethodInfo _touchModeGetter;
        private static FieldInfo _cameraDriverDollyField;   // Verse.CameraDriver.desiredDolly
        private static FieldInfo _worldDriverRotationField; // RimWorld.Planet.WorldCameraDriver.desiredRotation
        private static bool _diagnosed;

        static EdgeScrollToggle()
        {
            try
            {
                // Register only the getter prefix here (Assembly-CSharp is always
                // loaded); PortUI-dependent patches install lazily on first access.
                MethodInfo getter = AccessTools.PropertyGetter(typeof(Prefs), "EdgeScreenScroll");
                if (getter == null)
                {
                    WarnOnce("edge-scroll toggle: Prefs.EdgeScreenScroll getter not found - patches disabled");
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(getter,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "GetterPrefix"), null);
                WarnOnce("edge-scroll toggle: registered lazy getter hook; PortUI patches install on first access");
            }
            catch (Exception ex)
            {
                Log.Error("WTIO Edge Touch Fix: edge-scroll toggle hook failed: " + ex);
            }
        }

        // Called from the getter prefix (and only from there). Idempotent; resolves
        // PortUI at runtime and neutralizes the forced-false postfix + installs the
        // consumer guards. Never calls the getter itself, so no recursion.
        private static void EnsureRegistered()
        {
            lock (Gate)
            {
                if (_registered) return;
                _registered = true;
            }

            try
            {
                _legacyControls = FindType("PortUI.LegacyMobileControls");
                if (_legacyControls == null)
                {
                    WarnOnce("edge-scroll toggle: PortUI.LegacyMobileControls not found at first getter access - neutralization skipped");
                    return;
                }
                _touchModeGetter = AccessTools.PropertyGetter(_legacyControls, "TouchMode");

                MethodInfo portUiPostfix = AccessTools.Method(_legacyControls, "TouchEdgeScroll");
                if (portUiPostfix == null)
                {
                    WarnOnce("edge-scroll toggle: TouchEdgeScroll postfix not found - getter stays forced-false in touch mode");
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(portUiPostfix,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "NeutralizePortUiPostfix"), null);
                WarnOnce("edge-scroll toggle: neutralized PortUI TouchEdgeScroll postfix; Options EdgeScreenScroll now reads the real value");

                Type cameraDriver = FindType("Verse.CameraDriver");
                if (cameraDriver != null) _cameraDriverDollyField = AccessTools.Field(cameraDriver, "desiredDolly");
                Type worldDriver = FindType("RimWorld.Planet.WorldCameraDriver");
                if (worldDriver != null) _worldDriverRotationField = AccessTools.Field(worldDriver, "desiredRotation");

                PatchConsumer(cameraDriver, "CalculateCurInputDollyVect");
                PatchConsumer(worldDriver, "CalculateCurInputDollyVect");
            }
            catch (Exception ex)
            {
                WarnOnce("edge-scroll toggle: lazy registration failed: " + ex.Message);
            }
        }

        private static void PatchConsumer(Type type, string methodName)
        {
            if (type == null)
            {
                WarnOnce("edge-scroll toggle: consumer type not found - edge-scroll guard skipped");
                return;
            }
            try
            {
                MethodBase method = AccessTools.Method(type, methodName);
                if (method == null)
                {
                    WarnOnce("edge-scroll toggle: method not found: " + type.FullName + "." + methodName);
                    return;
                }
                new Harmony("ports1de.waylith.edgetouch").Patch(method,
                    new HarmonyMethod(typeof(EdgeScrollToggle), "ConsumerPrefix"), null);
            }
            catch (Exception ex)
            {
                WarnOnce("edge-scroll toggle: consumer patch skipped for " + type.FullName + ": " + ex.Message);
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
        // forces the getter to false in touch mode). Returning false skips that
        // postfix, so the original getter runs and returns the real saved value.
        private static bool NeutralizePortUiPostfix(ref bool __result)
        {
            return false;
        }

        private static bool ConsumerPrefix(object __instance, ref Vector2 __result)
        {
            try
            {
                if (!TouchMode()) return true;   // desktop/mouse: original edge-scroll path runs
                if (__instance == null) return true;
                FieldInfo baseField = BaseField(__instance);
                if (baseField == null) return true;  // unknown driver shape: fail-safe, run original
                __result = (Vector2)baseField.GetValue(__instance);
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
            PropertyInfo prop = AccessTools.Property(typeof(Prefs), "data");
            if (prop != null)
            {
                MethodInfo getter = prop.GetGetMethod() ?? AccessTools.PropertyGetter(typeof(Prefs), "data");
                if (getter != null) return getter.Invoke(null, null);
            }
            FieldInfo field = AccessTools.Field(typeof(Prefs), "data");
            if (field != null) return field.GetValue(null);
            return null;
        }

        private static void WarnOnce(string message)
        {
            if (_diagnosed) return;
            _diagnosed = true;
            try { Log.Warning("[WTIO-Edge-Scroll] " + message); } catch { }
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType(fullName, throwOnError: false);
                if (type != null) return type;
            }
            return null;
        }
    }
}
