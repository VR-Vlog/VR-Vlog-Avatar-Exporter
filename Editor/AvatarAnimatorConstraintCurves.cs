using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.Expressions;

namespace VRVlog.LilToonExporter
{
    // What the capture gives ConstraintPoseSwitch and takes from it, and the
    // Is Active curves of constraints that are off at rest (VR-Vlog/VR-Vlog#4981).
    internal sealed partial class AvatarAnimatorCapture
    {
        // The objects whose Transform curves ConstraintPoseSwitch wrote. Unity
        // plays the constraint, not these curves, on the copy, and VRChat's
        // constraints do not run there, so the cross-check leaves them out.
        readonly HashSet<GameObject> posedObjects = new HashSet<GameObject>();

        // The FX controller's clips, each with its index and whether an
        // additive layer plays it.
        internal IEnumerable<(AnimationClip Clip, int Index, bool Additive)> FxClips() =>
            clipIndex.Where(pair => pair.Key != null).Select(pair => (pair.Key, pair.Value, additiveClips.Contains(pair.Value))).ToList();

        // The objects a Transform curve of any controller moves.
        internal HashSet<GameObject> MovedObjects() => new HashSet<GameObject>(transforms.Select(each => each.Object).Where(each => each != null));

        // The keys the clip held when read.
        internal int KeysRead(int clip) => clip >= 0 && clip < clipKeysRead.Count ? clipKeysRead[clip] : int.MaxValue;

        // A Transform curve that the clip did not have, read as if it had.
        internal void AddTransformCurve(int clip, GameObject gameObject, (string Property, string Channel, bool Euler) moves, ExpressionAnimationData.Curve curve)
        {
            clipTransformTracks[clip].Add((TransformTarget(gameObject, moves), curve));
            clipKeysRead[clip] += curve.Keys.Count;
            posedObjects.Add(gameObject);
        }

        bool Posed(GameObject gameObject) => gameObject != null && posedObjects.Contains(gameObject);

        // Curves the FX counted as left out that are now written another way.
        internal void Uncount(string kind, int times)
        {
            if (times <= 0 || !omitted.TryGetValue(kind, out var count)) return;
            if (count > times) omitted[kind] = count - times;
            else omitted.Remove(kind);
        }

        // An Is Active curve (VRC IsActive, Unity m_Active) on a constraint
        // that is on but not active at rest. The app has only the constraint's
        // enabled to switch; such a constraint is written active and off
        // (AvatarConstraintsExport.SwitchActive), so the curve switches it as
        // Is Active does. Another Is Active curve is counted as other.
        bool ActiveSwitch(EditorCurveBinding binding)
        {
            if (!AvatarConstraintsExport.IsConstraint(binding.type)) return false;
            var unity = typeof(IConstraint).IsAssignableFrom(binding.type);
            if (binding.propertyName != (unity ? "m_Active" : "IsActive")) return false;
            var holder = binding.path.Length == 0 ? root.transform : root.transform.Find(binding.path);
            var constraint = holder == null ? null : holder.GetComponent(binding.type) as Behaviour;
            return constraint != null && constraint.enabled && AvatarConstraintsExport.IsActive(constraint) == false;
        }

        // The constraint entries that Is Active curves switch, and whether each is one.
        readonly HashSet<int> activeEntries = new HashSet<int>();
        readonly Dictionary<Behaviour, int> activeIndex = new Dictionary<Behaviour, int>();

        int ActiveTarget(Behaviour constraint)
        {
            if (activeIndex.TryGetValue(constraint, out var index)) return index;
            index = constraints.Count;
            activeIndex[constraint] = index;
            activeEntries.Add(index);
            // Written off at rest: on, but not active.
            constraints.Add((constraint, 0));
            return index;
        }

        // An Is Active entry stands alone: with enabled curves on the same
        // constraint as well, the app could not tell the two apart.
        bool ActiveEntryLeftOut(int entry) => activeEntries.Contains(entry) && constraintIndex.ContainsKey(constraints[entry].Constraint);

        // The constraints whose Is Active curves the file switches.
        internal IEnumerable<Component> ConstraintsSwitchedByActive() =>
            activeIndex.Keys.Where(constraint => constraint != null && !constraintIndex.ContainsKey(constraint)).ToList();
    }
}
