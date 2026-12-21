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
// Fix (order- and direction-independent):
//   A restore postfix on the same getter, registered at one priority below and
//   one above PortUI's default (0), so whichever runs AFTER PortUI's postfix
//   overwrites the forced false with the real saved value. Reading the backing
//   PrefsData.edgeScreenScroll field (not the getter) avoids recursion.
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

            MethodInfo getter = AccessTools.PropertyGetter(typeof(Prefs), "EdgeScreenScroll");
            if (getter == null)
            {
                Log.Warning("WTIO Edge Touch Fix: Prefs.EdgeScreenScroll getter not found");
                return;
            }

            // Order-independent restore: one below and one above PortUI's default
            // priority (0). Whichever executes after PortUI's postfix wins, so the
            // getter always yields the real saved value.
            HarmonyMethod restoreLow = new HarmonyMethod(typeof(EdgeScrollToggle), "RestoreGetter");
            HarmonyMethod restoreHigh = new HarmonyMethod(typeof(EdgeScrollToggle), "RestoreGetter");
            harmony.Patch(getter, null, restoreLow, null, null, -1000);
            harmony.Patch(getter, null, restoreHigh, null, null, 1000);

            // Touch-mode consumer guard: keep mouse edge-scroll inert on touch.
            PatchConsumer(harmony, "Verse.CameraDriver", "CalculateCurInputDollyVect", "desiredDolly", typeof(CameraDriver));
            PatchConsumer(harmony, "RimWorld.Planet.WorldCameraDriver", "CalculateCurInputDollyVect", "desiredRotation", null);
        }

        private static void PatchConsumer(Harmony harmony, string fullTypeName, string methodName, string baseField, Type knownType)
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
                HarmonyMethod consumerPrefix = new HarmonyMethod(typeof(EdgeScrollToggle), "ConsumerPrefix");
                harmony.Patch(method, consumerPrefix, null, null, null, 0);
            }
            catch (Exception ex)
            {
                Log.Warning("WTIO Edge Touch Fix: consumer patch skipped for " + fullTypeName + ": " + ex.Message);
            }
        }

        private static void RestoreGetter(ref bool __result)
        {
            __result = RealEdgeScreenScroll();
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
