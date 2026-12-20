using System.Linq;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // Adds AAO's Trace and Optimize to the export copy of a VRChat avatar that
    // has none, before AAO's Optimizing pass, with only the removal of unused
    // objects and bones on (see ExportAvatarOptimizerAdapter for each switch).
    // An avatar with its own Trace and Optimize keeps it and its settings.
    // Without a VRChat avatar descriptor NDMF builds for its generic platform,
    // where the root Animator has no controller to keep it: the removal would
    // take it and the humanoid with it, so such an avatar gets none.
    // See Documentation~/decisions/2026-12-20-aao-trace-and-optimize.md.
    internal static class ExportTraceAndOptimize
    {
        const string TraceAndOptimizeType = "Anatawa12.AvatarOptimizer.TraceAndOptimize";

        internal static bool Available => ExportOptimizationMarker.AddTraceAndOptimizeComponent != null && ExportOptimizationMarker.AvatarOptimizerAdapterAvailable;

        // Whether one may be added. The export runs the NDMF build for it even
        // when the avatar has nothing else to build.
        internal static bool MayApply(GameObject avatar) =>
            Available && avatar != null && AvatarBuildCallbacks.IsVrcAvatar(avatar) && !HasOwn(avatar);

        static bool HasOwn(GameObject avatar) =>
            avatar.GetComponents<Component>().Any(component => component != null && component.GetType().FullName == TraceAndOptimizeType);

        // Returns whether one was added.
        internal static bool Apply(GameObject avatar) => MayApply(avatar) && ExportOptimizationMarker.AddTraceAndOptimizeComponent(avatar);
    }
}
