using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.AvatarAnimator;

namespace VRVlog.LilToonExporter
{
    // The Is Active curves of constraints that are off at rest
    // (VR-Vlog/VR-Vlog#4981): a menu that turns such a constraint on, so that
    // the part starts following its source. The app has only the constraint's
    // enabled to switch; such a constraint is written active and off
    // (AvatarConstraintsExport.SwitchActive), and the curve is its enabled track.
    internal sealed partial class AvatarAnimatorCapture
    {
        internal const string ActiveUnswitched = "メニューでIs Activeを切り替えるコンストレイントのうち、アプリで切り替わらないもの: ";

        // The constraints an Is Active curve would switch that are left as
        // before, by the name of what they move.
        readonly List<string> activeLeft = new List<string>();
        internal IEnumerable<string> ActiveSwitchesLeft => activeLeft;

        // An Is Active curve (VRC IsActive, Unity m_Active) on a constraint
        // that is on but not active at rest. Another Is Active curve is
        // counted as other, as before.
        bool ActiveSwitch(EditorCurveBinding binding)
        {
            if (!AvatarConstraintsExport.IsConstraint(binding.type)) return false;
            var unity = typeof(IConstraint).IsAssignableFrom(binding.type);
            if (binding.propertyName != (unity ? "m_Active" : "IsActive")) return false;
            var holder = binding.path.Length == 0 ? root.transform : root.transform.Find(binding.path);
            var constraint = holder == null ? null : holder.GetComponent(binding.type) as Behaviour;
            if (constraint == null || !constraint.enabled || AvatarConstraintsExport.IsActive(constraint) != false) return false;
            // A VRC constraint that moves another object stops when its holder
            // is hidden, which the entry of the target cannot say.
            var target = AvatarConstraintsExport.TargetOf(constraint);
            if (target == constraint.transform) return true;
            var name = target != null ? target.name : constraint.name;
            if (!activeLeft.Contains(name)) activeLeft.Add(name);
            return false;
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

        // Whether the last Resolve left the Is Active tracks out to keep the
        // rest within MaximumBytes, and the targets of those it wrote.
        bool activeOff;
        readonly HashSet<AvatarAnimatorData.Target> activeWritten = new HashSet<AvatarAnimatorData.Target>();

        // An Is Active entry stands alone: with enabled curves on the same
        // constraint as well, the app could not tell the two apart.
        bool ActiveEntryLeftOut(int entry) =>
            activeEntries.Contains(entry) && (activeOff || constraintIndex.ContainsKey(constraints[entry].Constraint));

        // The constraints whose Is Active curves the file switches.
        internal IEnumerable<Component> ConstraintsSwitchedByActive() =>
            activeIndex.Keys.Where(constraint => constraint != null && !constraintIndex.ContainsKey(constraint)).ToList();

        // Inject, which adds the faces' ways in and fails over MaximumBytes:
        // over it, the Is Active tracks go and it runs once more, so that
        // they do not cost the animator what it was without them. Their
        // constraints stay off, as before; the tracks count as other.
        internal byte[] InjectLeavingActiveOutOverSize(byte[] bytes, AvatarAnimatorData written)
        {
            try { return Inject(bytes, written, FaceClips); }
            catch (InvalidOperationException error) when (error.Message == TooLarge && LeaveActiveOut(written))
            {
                return Inject(bytes, written, FaceClips);
            }
        }

        // Takes the Is Active tracks out of the written clips; false when there are none.
        bool LeaveActiveOut(AvatarAnimatorData written)
        {
            var removed = written.Clips.Sum(clip => clip.Tracks.RemoveAll(track =>
                track.Target >= 0 && track.Target < written.Targets.Count && activeWritten.Contains(written.Targets[track.Target])));
            if (removed == 0) return false;
            var other = written.Omitted.FirstOrDefault(omission => omission.Kind == "other");
            if (other != null) other.Count += removed;
            else
            {
                // In the kinds' order, as Build writes them.
                written.Omitted.Add(new AvatarAnimatorData.Omission { Kind = "other", Count = removed });
                var order = AvatarAnimatorData.OmittedKinds.ToList();
                written.Omitted.Sort((a, b) => order.IndexOf(a.Kind).CompareTo(order.IndexOf(b.Kind)));
            }
            return true;
        }
    }
}
