using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // The frame the values of a Transform curve are in: local to the parent
    // the object had when its clip was read. The export may put the object
    // under another parent afterwards (ConstraintExport): a parent or
    // position constraint at full weight becomes a child of its source, and
    // an aim, a rotation or a position at part weight may put a node of its
    // own above the target. A position or rotation read under the old parent
    // no longer means the same there, so whoever writes the curves leaves
    // those out and the object keeps the pose the file gives it, as a bone an
    // object toggle moves does (ObjectToggleCapture). Under a parent
    // constraint at full weight that is what VRChat shows, where the
    // constraint places the object whatever a clip writes on it; under the
    // others a motion VRChat shows is lost instead of played from the wrong
    // frame. A scale still holds while the move left the local scale as it
    // was read.
    internal readonly struct LocalFrame
    {
        // A move that keeps the pose leaves float noise in the local scale.
        const float ScaleTolerance = 1e-4f;

        readonly Transform parent;
        readonly Vector3 scale;

        internal LocalFrame(Transform read)
        {
            parent = read.parent;
            scale = read.localScale;
        }

        // Whether a curve read in this frame still means the same on the object now.
        internal bool Holds(Transform now, bool isScale) => now.parent == parent || isScale && Same(now.localScale, scale);

        static bool Same(Vector3 a, Vector3 b)
        {
            for (var axis = 0; axis < 3; axis++)
                if (Mathf.Abs(a[axis] - b[axis]) > ScaleTolerance * Mathf.Max(1, Mathf.Abs(b[axis]))) return false;
            return true;
        }
    }
}
