// WTIO Edge Touch Fix — 0.0.58 skeleton.
// This file exists so the project builds as a real assembly. The actual edge-touch
// patches land in later versions; see docs/DESIGN.md for the plan and docs/0.0.58-evidence.md
// for the verified 0.0.58 contracts this build must target.
using HarmonyLib;

namespace EdgeTouchFix;

internal static class EdgeTouchFixMod
{
    // Distinct Harmony id: PortUI 0.0.58 embeds its own touch fixes under
    // "ports1de.waylith.touch" (PortUI.Wtio). This mod must NOT reuse that id.
    internal const string HarmonyId = "ports1de.waylith.edgetouch";

    internal static void Apply(Harmony harmony)
    {
        // No patches yet: skeleton release. See docs/DESIGN.md.
    }
}
