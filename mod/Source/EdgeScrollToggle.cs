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
// Fix (order-independent):
//   Harmony runs prefix -> original -> postfix. A prefix on the getter returning
//   false only skips the original getter; PortUI's postfix still runs afterwards
//   and overwrites __result with false. So we instead patch PortUI's postfix
//   METHOD ITSELF (PortUI.LegacyMobileControls.TouchEdgeScroll, a private static
//   void(ref bool)) with a prefix that returns false. A prefix always runs
//   before the original method and any postfix, so PortUI's forced-false postfix
//   is suppressed no matter which order the two layers patch in. The original
//   getter then runs normally and yields the real saved value.
//
//   Additive consumer guard: in touch mode the two mouse edge-scroll consumers
//   (CameraDriver / WorldCameraDriver) return their base dolly vector and skip
//   the edge-scroll branch. The whole-method short-circuit is safe today because
//   the only other work in CalculateCurInputDollyVect is the LeftShift x2.4 dolly
//   speed multiplier and the mouse bottom-edge hold timer - both keyboard/mouse
//   only and inert on touch. The short-circuit is coarse on purpose; a finer
//   "skip only the edge-scroll block" would be preferable but is not reachable
//   via a prefix without reimplementing the method body.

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
        private static Type _legacyControls;
        private static MethodInfo _touchModeGetter;
        private static FieldInfo _cameraDriverDollyField;   // Verse.CameraDriver.desiredDolly
        private static FieldInfo _worldDriverRotationField; // RimWorld.Planet.WorldCameraDriver.desiredRotation
        private static bool _diagnosed;

        static EdgeScrollToggle()
        {
            try
            {
                Apply();
            }
            catch (Exception ex)
            {
                Log.Error("WTIO Edge Touch Fix: edge-scroll toggle patch failed: " + ex);
            }
        }

        private static void Apply()
        {
            Harmony harmony = new Harmony("ports1de.waylith.edgetouch");

            _legacyControls = FindType("PortUI.LegacyMobileControls");
            if (_legacyControls == null)
            {
                WarnOnce("edge-scroll toggle: PortUI.LegacyMobileControls not found - patches disabled");
                return;
            }
            _touchModeGetter = AccessTools.PropertyGetter(_legacyControls, "TouchMode");

            // Neutralize PortUI's forced-false postfix on the getter. Resolving the
            // method by name (AccessTools covers non-public) is enough; a prefix
            // that returns false suppresses the postfix regardless of patch order.
            MethodInfo portUiPostfix = AccessTools.Method(_legacyControls, "TouchEdgeScroll");
            if (portUiPostfix == null)
            {
                WarnOnce("edge-scroll toggle: TouchEdgeScroll postfix not found - getter stays forced-false in touch mode");
                return;
            }
            harmony.Patch(portUiPostfix, new HarmonyMethod(typeof(EdgeScrollToggle), "NeutralizePortUiPostfix"), null);
            WarnOnce("edge-scroll toggle: neutralized PortUI TouchEdgeScroll postfix; Options EdgeScreenScroll now reads the real value");

            // Cache the consumer base fields once.
            Type cameraDriver = FindType("Verse.CameraDriver");
            if (cameraDriver != null) _cameraDriverDollyField = AccessTools.Field(cameraDriver, "desiredDolly");
            Type worldDriver = FindType("RimWorld.Planet.WorldCameraDriver");
            if (worldDriver != null) _worldDriverRotationField = AccessTools.Field(worldDriver, "desiredRotation");

            // Touch-mode consumer guard: keep mouse edge-scroll inert on touch.
            PatchConsumer(harmony, cameraDriver, "CalculateCurInputDollyVect");
            PatchConsumer(harmony, worldDriver, "CalculateCurInputDollyVect");
        }

        private static void PatchConsumer(Harmony harmony, Type type, string methodName)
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
                harmony.Patch(method, new HarmonyMethod(typeof(EdgeScrollToggle), "ConsumerPrefix"), null);
            }
            catch (Exception ex)
            {
                WarnOnce("edge-scroll toggle: consumer patch skipped for " + type.FullName + ": " + ex.Message);
            }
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
