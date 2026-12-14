using System;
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

        // The objects a scale curve of any controller sizes.
        internal HashSet<GameObject> ScaledObjects() =>
            new HashSet<GameObject>(transforms.Where(each => each.Moves.Property == "scale").Select(each => each.Object).Where(each => each != null));

        // The keys the clip held when read, with a material curve counted
        // once for each slot it was read with (MaterialTargets writes it once
        // per material) and a part curve once more for each part it may turn
        // (Build writes it once per part, after the rest): at most what Build writes.
        internal long KeysRead(int clip) => clip >= 0 && clip < clipKeysRead.Count
            ? clipKeysRead[clip] + clipMaterialTracks[clip].Sum(track => (long)track.Curve.Keys.Count * (MaterialSlots(track.Renderer, track.Moves) - 1)) +
              clipPartTracks[clip].Sum(track => (long)track.Curve.Keys.Count * partSources[track.Source].Parts.Length)
            : int.MaxValue;

        // The tracks the clip holds now, of every kind, counted the same way.
        internal long TracksRead(int clip) => clip < 0 || clip >= clipTracks.Count ? int.MaxValue :
            (long)clipTracks[clip].Count + clipMorphTracks[clip].Count + clipEnabledTracks[clip].Count + clipConstraintTracks[clip].Count +
            clipMaterialTracks[clip].Sum(track => (long)MaterialSlots(track.Renderer, track.Moves)) + clipSlotTracks[clip].Count +
            clipTransformTracks[clip].Count + clipMuscleTracks[clip].Count + clipParameterTracks[clip].Count +
            clipPartTracks[clip].Sum(track => (long)partSources[track.Source].Parts.Length);

        int MaterialSlots(Renderer renderer, (string, string, string) moves) =>
            slotsAtRead.TryGetValue((renderer, moves), out var slots) ? Math.Max(1, slots.Length) : 1;

        // The objects ConstraintPoseSwitch wrote Transform curves for, which
        // the file has to keep (ExportEmptyNodes.Prune).
        internal IEnumerable<GameObject> PosedObjects => posedObjects;

        // Whether a clip of another controller than the FX writes the
        // constraint's enabled: a pose in place of the constraint would lose it.
        internal bool EnabledOutsideFx(Component constraint)
        {
            var clips = Enumerable.Range(0, clipConstraintTracks.Count).Where(clip => clipConstraintTracks[clip].Any(track =>
                track.Constraint >= 0 && track.Constraint < constraints.Count && constraints[track.Constraint].Constraint == constraint)).ToList();
            return clips.Count > 0 && data.Controllers.Skip(1).Any(controller =>
                controller.Layers.Any(layer => layer.States.Any(state => clips.Any(clip => Plays(state.Motion, clip)))));
        }

        // Whether the clip is played only as the motion of FX states, not by a
        // blend tree, which mixes the poses where VRChat mixes the weights,
        // nor by another controller.
        internal bool PlayedAlone(int clip)
        {
            var played = false;
            for (var c = 0; c < data.Controllers.Count; c++)
                foreach (var layer in data.Controllers[c].Layers)
                    foreach (var state in layer.States)
                    {
                        if (!Plays(state.Motion, clip)) continue;
                        if (c != 0 || data.Motions[state.Motion].Type != "clip") return false;
                        played = true;
                    }
            return played;
        }

        // Whether a layer of the FX that plays the clip has a mask naming
        // transforms without the object's, so the app would not move it there.
        internal bool TransformMasked(int clip, GameObject gameObject)
        {
            if (data.Controllers.Count == 0) return true;
            foreach (var layer in data.Controllers[0].Layers)
            {
                if (layer.Mask == null) continue;
                var objects = masks.FirstOrDefault(mask => ReferenceEquals(mask.Mask, layer.Mask)).Objects;
                if (objects == null || objects.Contains(gameObject)) continue;
                if (layer.States.Any(state => Plays(state.Motion, clip))) return true;
            }
            return false;
        }

        // Whether the motion plays the clip, through its blend trees.
        bool Plays(int motion, int clip)
        {
            var pending = new Stack<int>();
            pending.Push(motion);
            var seen = new HashSet<int>();
            while (pending.Count > 0)
            {
                var at = pending.Pop();
                if (at < 0 || at >= data.Motions.Count || !seen.Add(at)) continue;
                var written = data.Motions[at];
                if (written.Type == "clip" && written.Clip == clip) return true;
                foreach (var child in written.Children) pending.Push(child.Motion);
            }
            return false;
        }

        // A Transform curve that the clip did not have, read as if it had.
        // The object has moved since it was read; the path it had then stays.
        internal void AddTransformCurve(int clip, GameObject gameObject, (string Property, string Channel, bool Euler) moves, ExpressionAnimationData.Curve curve)
        {
            var read = pathAtRead.TryGetValue(gameObject, out var path);
            clipTransformTracks[clip].Add((TransformTarget(gameObject, moves), curve));
            if (read) pathAtRead[gameObject] = path;
            clipKeysRead[clip] += curve.Keys.Count;
            posedObjects.Add(gameObject);
        }

        bool Posed(GameObject gameObject) => gameObject != null && posedObjects.Contains(gameObject);

        // Whether the last Resolve left every pose curve out to keep the rest
        // within MaximumBytes, the posed objects it left out because a curve
        // of theirs could not be written (a part half posed would be in
        // neither place), and those the last Build could not write all of.
        bool posesOff;
        readonly HashSet<GameObject> posesLeft = new HashSet<GameObject>();
        readonly HashSet<GameObject> posesCut = new HashSet<GameObject>();

        bool PoseLeft(GameObject gameObject) => Posed(gameObject) && (posesOff || posesLeft.Contains(gameObject));

        // Whether the last Resolve wrote every pose curve of the object.
        internal bool PoseWritten(GameObject gameObject) => Posed(gameObject) && !PoseLeft(gameObject) && !posesCut.Contains(gameObject);

        // The constraints an Is Active curve would switch that are left as
        // before, by the name of what they move.
        readonly List<string> activeLeft = new List<string>();
        internal IEnumerable<string> ActiveSwitchesLeft => activeLeft;

        // The curves the FX counted as left out as other that are now written
        // as the object's poses; they count again when its poses are left out.
        readonly Dictionary<GameObject, int> posesUncounted = new Dictionary<GameObject, int>();
        internal void Uncount(GameObject posed, int times)
        {
            if (times <= 0 || !omitted.TryGetValue("other", out var count)) return;
            posesUncounted[posed] = (posesUncounted.TryGetValue(posed, out var before) ? before : 0) + Math.Min(count, times);
            if (count > times) omitted["other"] = count - times;
            else omitted.Remove("other");
        }

        int PosesRecounted() => posesUncounted.Where(pair => PoseLeft(pair.Key)).Sum(pair => pair.Value);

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

        // An Is Active entry stands alone: with enabled curves on the same
        // constraint as well, the app could not tell the two apart.
        bool ActiveEntryLeftOut(int entry) => activeEntries.Contains(entry) && constraintIndex.ContainsKey(constraints[entry].Constraint);

        // The constraints whose Is Active curves the file switches.
        internal IEnumerable<Component> ConstraintsSwitchedByActive() =>
            activeIndex.Keys.Where(constraint => constraint != null && !constraintIndex.ContainsKey(constraint)).ToList();
    }
}
