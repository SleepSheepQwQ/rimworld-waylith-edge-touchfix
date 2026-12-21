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
//   the edge-scroll branch, so restoring the honest preference cannot cause a
//   ghost edge-scroll from the parked touch cursor.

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

            // Neutralize PortUI's forced-false postfix on the getter. Resolving the
            // method by name (AccessTools covers non-public) is enough; a prefix
            // that returns false suppresses the postfix regardless of patch order.
            Type legacyControls = FindType("PortUI.LegacyMobileControls");
            if (legacyControls == null)
            {
                Log.Warning("WTIO Edge Touch Fix: PortUI.LegacyMobileControls not found");
                return;
            }
            MethodInfo portUiPostfix = AccessTools.Method(legacyControls, "TouchEdgeScroll");
            if (portUiPostfix == null)
            {
                Log.Warning("WTIO Edge Touch Fix: TouchEdgeScroll postfix not found");
                return;
            }
            harmony.Patch(portUiPostfix, new HarmonyMethod(typeof(EdgeScrollToggle), "NeutralizePortUiPostfix"), null);

            // Touch-mode consumer guard: keep mouse edge-scroll inert on touch.
            PatchConsumer(harmony, "Verse.CameraDriver", "CalculateCurInputDollyVect", typeof(CameraDriver));
            PatchConsumer(harmony, "RimWorld.Planet.WorldCameraDriver", "CalculateCurInputDollyVect", null);
        }

        private static void PatchConsumer(Harmony harmony, string fullTypeName, string methodName, Type knownType)
        {
            try
            {
                Type type = knownType ?? FindType(fullTypeName);
                if (type == null)
                {
                    Log.Warning("WTIO Edge Touch Fix: type not found: " + fullTypeName);
                    return;
                }
                MethodBase method = AccessTools.Method(type, methodName);
                if (method == null)
                {
                    Log.Warning("WTIO Edge Touch Fix: method not found: " + fullTypeName + "." + methodName);
                    return;
                }
                harmony.Patch(method, new HarmonyMethod(typeof(EdgeScrollToggle), "ConsumerPrefix"), null);
            }
            catch (Exception ex)
            {
                Log.Warning("WTIO Edge Touch Fix: consumer patch skipped for " + fullTypeName + ": " + ex.Message);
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
                if (!TouchMode()) return true;
                FieldInfo baseField = AccessTools.Field(__instance.GetType(), "desiredDolly");
                if (baseField == null) baseField = AccessTools.Field(__instance.GetType(), "desiredRotation");
                if (baseField == null) return true;
                __result = (Vector2)baseField.GetValue(__instance);
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool TouchMode()
        {
            try
            {
                Type type = FindType("PortUI.LegacyMobileControls");
                if (type == null) return false;
                MethodInfo getter = AccessTools.PropertyGetter(type, "TouchMode");
                if (getter == null) return false;
                return (bool)getter.Invoke(null, null);
            }
            catch
            {
                return false;
            }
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
