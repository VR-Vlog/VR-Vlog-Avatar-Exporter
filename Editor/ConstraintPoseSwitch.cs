using System;
using System.Collections.Generic;
using System.Linq;
using VRVlog.AvatarAnimator;
using VRVlog.Expressions;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;

namespace VRVlog.LilToonExporter
{
    // A menu that moves a part between places by switching the source weights
    // of its parent constraint in FX (goggles over the eyes or up on the head,
    // VR-Vlog/VR-Vlog#4981): the app has no weight to switch, and
    // ConstraintExport would fix the part to the source the weights give now.
    // Where every place hangs from one bone through bones that never move
    // (the frame), each FX state's pose is a fixed pose in that frame. The
    // part stays under the frame and each clip that switches the weights moves
    // it there by translation and rotation curves, which the app (1.2.9 and
    // later) plays already. The pose is the one the app's constraint solver
    // would give (AvatarConstraintSolver), and is checked against the pose the
    // editor solved now. Only the simple switch is written so: each state puts
    // the part on one source at full weight or at rest, each clip is the
    // motion of FX states alone, and every crossfade between two states gives
    // the pose the constraint would. A constraint that does not fit is
    // exported as before and named in the warnings.
    internal sealed class ConstraintPoseSwitch
    {
        internal const string Reason = "メニューで切り替える位置を、状態ごとの位置と向きのアニメーションにして書き出しました";
        internal const string Unswitched = "メニューで位置を切り替えるコンストレイントのうち、アプリで切り替わらないもの: ";
        // The result line of one kept under its frame whose curves could not be added after all.
        internal const string Fixed = "メニューで切り替える位置を書き出せず、書き出したときの位置に固定しました";
        // How far the solved pose may be from the one the editor shows.
        const float PositionTolerance = .001f, AngleTolerance = .5f;
        const string VrcParent = "VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint";

        sealed class Candidate
        {
            internal Transform Target, Frame;
            // Whether the target has to be moved under the frame first.
            internal bool Move;
            internal readonly List<(int Clip, Vector3 Position, Quaternion Rotation, ExpressionAnimationData.Curve Times)> States =
                new List<(int, Vector3, Quaternion, ExpressionAnimationData.Curve)>();
            // The FX weight and Is Active curves on the constraint, counted as other when read.
            internal int Curves;
        }

        readonly Dictionary<Component, Candidate> candidates = new Dictionary<Component, Candidate>();
        readonly List<Candidate> held = new List<Candidate>();
        // The result lines ConstraintExport wrote for the held ones.
        readonly Dictionary<Candidate, ExportResultEntry> entries = new Dictionary<Candidate, ExportResultEntry>();
        // The targets of the constraints FX switches that are not written so.
        readonly List<string> left = new List<string>();
        // The held ones whose curves Apply added.
        readonly List<Candidate> written = new List<Candidate>();

        // Finds the constraints that FX switches between poses, before
        // ConstraintExport. animated are the bones other tracks move.
        internal static ConstraintPoseSwitch Find(AvatarAnimatorCapture capture, GameObject clone, IEnumerable<Transform> animated)
        {
            var result = new ConstraintPoseSwitch();
            if (capture == null || clone == null) return result;
            // Reading a constraint must never stop the export: one that fails stays as before.
            try { result.Read(capture, clone, animated); }
            catch (Exception error) when (!(error is OperationCanceledException))
            {
                Debug.LogException(error);
                result.candidates.Clear();
            }
            return result;
        }

        void Read(AvatarAnimatorCapture capture, GameObject clone, IEnumerable<Transform> animated)
        {
            var read = new Dictionary<Component, List<(int Clip, bool Additive, EditorCurveBinding Binding, AnimationCurve Curve)>>();
            foreach (var (clip, index, additive) in capture.FxClips())
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    if (!AvatarConstraintsExport.IsConstraint(binding.type)) continue;
                    var holder = binding.path.Length == 0 ? clone.transform : clone.transform.Find(binding.path);
                    var component = holder == null ? null : holder.GetComponent(binding.type);
                    if (component == null) continue;
                    if (!read.TryGetValue(component, out var list)) read[component] = list = new List<(int, bool, EditorCurveBinding, AnimationCurve)>();
                    list.Add((index, additive, binding, AnimationUtility.GetEditorCurve(clip, binding)));
                }
            if (read.Count == 0) return;
            var moving = new HashSet<Transform>((animated ?? Enumerable.Empty<Transform>()).Where(t => t != null));
            moving.UnionWith(capture.MovedObjects().Select(o => o.transform));
            var humanoid = ConstraintExport.HumanoidBones(clone);
            var turning = Turning(clone, humanoid, moving);
            foreach (var pair in read)
            {
                // Only weights move a part between poses; on and off alone stay as before.
                if (!pair.Value.Any(curve => Setting(pair.Key, curve.Binding.propertyName).Kind is var kind && (kind == 'w' || kind == 'g'))) continue;
                var candidate = Read(pair.Key, pair.Value, capture, clone.transform, turning, humanoid, moving);
                if (candidate != null) candidates[pair.Key] = candidate;
                else left.Add(AvatarConstraintsExport.TargetOf(pair.Key)?.name ?? pair.Key.name);
            }
            // Each fits its clips alone; together they may not. The later ones
            // stay as before, decided here so ConstraintExport converts them so.
            var taken = new Dictionary<int, (long Keys, int Tracks)>();
            foreach (var pair in candidates.ToList())
            {
                var keys = pair.Value.States.GroupBy(state => state.Clip).ToDictionary(clip => clip.Key, clip => 7L * clip.Count());
                (long Keys, int Tracks) Taken(int clip) => taken.TryGetValue(clip, out var count) ? count : (0, 0);
                if (keys.Any(clip => capture.KeysRead(clip.Key) + Taken(clip.Key).Keys + clip.Value > AvatarAnimatorData.MaximumKeysPerClip ||
                    capture.TracksRead(clip.Key) + Taken(clip.Key).Tracks + 7 > AvatarAnimatorData.MaximumTracksPerClip))
                {
                    candidates.Remove(pair.Key);
                    left.Add(pair.Value.Target.name);
                    continue;
                }
                foreach (var clip in keys) taken[clip.Key] = (Taken(clip.Key).Keys + clip.Value, Taken(clip.Key).Tracks + 7);
            }
        }

        // Whether the constraint is switched here; frame is where its target
        // stays, and move whether ConstraintExport has to move it there.
        internal bool Switches(Component constraint, out Transform frame, out bool move)
        {
            var found = constraint != null && candidates.TryGetValue(constraint, out var candidate) ? candidate : null;
            frame = found?.Frame; move = found?.Move ?? false;
            return found != null;
        }

        // ConstraintExport kept the target under the frame.
        internal void Held(Component constraint)
        {
            if (constraint != null && candidates.TryGetValue(constraint, out var candidate) && !held.Contains(candidate)) held.Add(candidate);
        }

        // The result line ConstraintExport wrote for a held one.
        internal void Recorded(Component constraint, ExportResultEntry entry)
        {
            if (constraint != null && entry != null && candidates.TryGetValue(constraint, out var candidate) && held.Contains(candidate)) entries[candidate] = entry;
        }

        // Gives each clip that switches a held constraint the target's pose
        // in its parent now, as constant curves at the times of its own
        // weight curve, and names the rest in warnings. Returns how many
        // constraints are written.
        internal int Apply(AvatarAnimatorCapture capture, ICollection<string> warnings)
        {
            var unwritten = new List<string>(left);
            if (capture != null) unwritten.AddRange(capture.ActiveSwitchesLeft);
            unwritten.AddRange(candidates.Values.Where(candidate => !held.Contains(candidate)).Select(candidate => candidate.Target != null ? candidate.Target.name : ""));
            // Kept under its frame at the pose it has now, but no longer switched.
            void Unwritten(Candidate candidate)
            {
                unwritten.Add(candidate.Target != null ? candidate.Target.name : "");
                if (entries.TryGetValue(candidate, out var entry)) entry.Reason = Fixed;
            }
            foreach (var candidate in held)
            {
                if (capture == null || candidate.Target == null || candidate.Target.parent == null) { Unwritten(candidate); continue; }
                // Every curve is made before any is added, so a failure adds none.
                List<(int Clip, (string, string, bool) Moves, ExpressionAnimationData.Curve Curve)> curves;
                try { curves = Curves(candidate); }
                catch (Exception error) when (!(error is OperationCanceledException))
                {
                    Debug.LogException(error);
                    Unwritten(candidate);
                    continue;
                }
                // Find made room for them all; checked again in case the clip took keys since.
                if (curves.GroupBy(curve => curve.Clip).Any(clip => capture.KeysRead(clip.Key) + clip.Sum(curve => (long)curve.Curve.Keys.Count) >
                    AvatarAnimatorData.MaximumKeysPerClip || capture.TracksRead(clip.Key) + clip.Count() > AvatarAnimatorData.MaximumTracksPerClip))
                {
                    Unwritten(candidate);
                    continue;
                }
                foreach (var (clip, moves, curve) in curves) capture.AddTransformCurve(clip, candidate.Target.gameObject, moves, curve);
                capture.Uncount(candidate.Target.gameObject, candidate.Curves);
                written.Add(candidate);
            }
            if (unwritten.Count > 0) warnings?.Add(ExporterLocalization.T(Unswitched) + string.Join(", ", unwritten.Distinct()));
            return written.Count;
        }

        // After the animator is resolved for the file: one whose curves the
        // file does not hold (inAnimator false when it holds no animator, or
        // left out to stay within its size) stays where it is now, which its
        // result line and the warnings then say.
        internal void Settle(AvatarAnimatorCapture capture, bool inAnimator, ICollection<string> warnings)
        {
            var lost = written.Where(candidate => !inAnimator || capture == null || candidate.Target == null || !capture.PoseWritten(candidate.Target.gameObject)).ToList();
            foreach (var candidate in lost)
                if (entries.TryGetValue(candidate, out var entry)) entry.Reason = Fixed;
            if (lost.Count > 0)
                warnings?.Add(ExporterLocalization.T(Unswitched) + string.Join(", ", lost.Select(candidate => candidate.Target != null ? candidate.Target.name : "").Distinct()));
        }

        // The pose in each state, in the target's parent now, one key a channel.
        static List<(int Clip, (string, string, bool) Moves, ExpressionAnimationData.Curve Curve)> Curves(Candidate candidate)
        {
            var result = new List<(int, (string, string, bool), ExpressionAnimationData.Curve)>();
            var parent = candidate.Target.parent;
            var rest = candidate.Target.localRotation;
            foreach (var (clip, position, rotation, times) in candidate.States)
            {
                var local = parent.InverseTransformPoint(position);
                var turn = Quaternion.Inverse(parent.rotation) * rotation;
                // The sign nearest the rest, so a player blending channels turns the short way.
                if (Quaternion.Dot(turn, rest) < 0) turn = new Quaternion(-turn.x, -turn.y, -turn.z, -turn.w);
                var values = new[] { turn.x, turn.y, turn.z, turn.w };
                if (!float.IsFinite(local.x + local.y + local.z) || values.Any(v => !float.IsFinite(v))) throw new InvalidOperationException("Pose is not finite.");
                for (var c = 0; c < 3; c++)
                    result.Add((clip, ("translation", AvatarAnimatorData.VectorChannels[c], false), Constant(times, local[c])));
                for (var c = 0; c < 4; c++)
                    result.Add((clip, ("rotation", AvatarAnimatorData.QuaternionChannels[c], false), Constant(times, values[c])));
            }
            return result;
        }

        static ExpressionAnimationData.Curve Constant(ExpressionAnimationData.Curve times, double value)
        {
            // One key holds the value for the whole clip, whose length is written apart.
            var result = new ExpressionAnimationData.Curve();
            result.Keys.Add(new ExpressionAnimationData.Key { Time = times.Keys[0].Time, Value = value, InTangent = 0, OutTangent = 0 });
            // What the file would refuse: one bad curve would lose the whole animator.
            result.Validate();
            return result;
        }

        // A bone that moves apart from its parent: a Humanoid bone, a spring
        // joint, the target of any constraint, or a bone a track moves.
        static HashSet<Transform> Turning(GameObject clone, HashSet<Transform> humanoid, HashSet<Transform> moving)
        {
            var result = new HashSet<Transform>(humanoid);
            result.UnionWith(clone.GetComponentsInChildren<VRM10SpringBoneJoint>(true).Select(joint => joint.transform));
            result.UnionWith(clone.GetComponentsInChildren<IVrm10Constraint>(true).Select(c => c.ConstraintTarget).Where(t => t != null));
            result.UnionWith(clone.GetComponentsInChildren<Component>(true).Where(c => c != null && AvatarConstraintsExport.IsConstraint(c.GetType()))
                .Select(AvatarConstraintsExport.TargetOf).Where(t => t != null));
            result.UnionWith(moving);
            return result;
        }

        // What an FX curve on the constraint sets: w a source weight (Index),
        // g the constraint's weight, a its Is Active, e its enabled; '\0' anything else.
        static (char Kind, int Index) Setting(Component constraint, string property)
        {
            if (property == "m_Enabled") return ('e', 0);
            if (constraint is IConstraint)
            {
                if (property == "m_Weight") return ('g', 0);
                if (property == "m_Active") return ('a', 0);
                const string prefix = "m_Sources.Array.data[", suffix = "].weight";
                if (property.StartsWith(prefix, StringComparison.Ordinal) && property.EndsWith(suffix, StringComparison.Ordinal) &&
                    int.TryParse(property.Substring(prefix.Length, property.Length - prefix.Length - suffix.Length), out var unity) && unity >= 0)
                    return ('w', unity);
                return ('\0', 0);
            }
            if (property == "GlobalWeight") return ('g', 0);
            if (property == "IsActive") return ('a', 0);
            const string inline = "Sources.source", weight = ".Weight";
            if (property.StartsWith(inline, StringComparison.Ordinal) && property.EndsWith(weight, StringComparison.Ordinal) &&
                int.TryParse(property.Substring(inline.Length, property.Length - inline.Length - weight.Length), out var vrc) && vrc >= 0 && vrc < 16)
                return ('w', vrc);
            return ('\0', 0);
        }

        sealed class Settings
        {
            internal Transform Target;
            internal readonly List<(Transform Transform, float Weight, Vector3 PositionOffset, Quaternion RotationOffset)> Sources =
                new List<(Transform, float, Vector3, Quaternion)>();
            internal float Weight;
            internal bool On, Plain;
            internal Vector3 PositionAtRest;
            internal Quaternion RotationAtRest;
        }

        // A Unity ParentConstraint or a VRC Parent Constraint, read by name
        // (the exporter has no SDK reference); null for any other.
        static Settings Parent(Component component)
        {
            if (component is ParentConstraint unity)
            {
                var all = Axis.X | Axis.Y | Axis.Z;
                var settings = new Settings
                {
                    Target = unity.transform, Weight = unity.weight, On = unity.isActiveAndEnabled && unity.constraintActive,
                    Plain = unity.translationAxis == all && unity.rotationAxis == all,
                    PositionAtRest = unity.translationAtRest, RotationAtRest = Quaternion.Euler(unity.rotationAtRest),
                };
                for (var i = 0; i < unity.sourceCount; i++)
                {
                    var source = unity.GetSource(i);
                    settings.Sources.Add((source.sourceTransform, source.weight, unity.GetTranslationOffset(i), Quaternion.Euler(unity.GetRotationOffset(i))));
                }
                return settings;
            }
            if (component == null || component.GetType().FullName != VrcParent) return null;
            using var serialized = new SerializedObject(component);
            bool True(string property) => serialized.FindProperty(property)?.boolValue == true;
            Vector3 Vector(string property) => serialized.FindProperty(property)?.vector3Value ?? Vector3.zero;
            var vrc = new Settings
            {
                Target = AvatarConstraintsExport.TargetOf(component),
                Weight = serialized.FindProperty("GlobalWeight")?.floatValue ?? 0,
                On = (component is Behaviour behaviour ? behaviour.isActiveAndEnabled : component.gameObject.activeInHierarchy) && True("IsActive"),
                // Solve In Local Space and Freeze To World solve in other frames.
                Plain = !True("SolveInLocalSpace") && !True("FreezeToWorld") &&
                    new[] { "PositionX", "PositionY", "PositionZ", "RotationX", "RotationY", "RotationZ" }.All(axis => True("Affects" + axis)),
                PositionAtRest = Vector("PositionAtRest"), RotationAtRest = Quaternion.Euler(Vector("RotationAtRest")),
            };
            var count = serialized.FindProperty("Sources.totalLength")?.intValue ?? 0;
            // Sixteen inline entries; the overflow list is not switched here.
            if (count > 16) return null;
            for (var i = 0; i < count; i++)
            {
                var path = "Sources.source" + i;
                vrc.Sources.Add((serialized.FindProperty(path + ".SourceTransform")?.objectReferenceValue as Transform,
                    serialized.FindProperty(path + ".Weight")?.floatValue ?? 0, Vector(path + ".ParentPositionOffset"), Quaternion.Euler(Vector(path + ".ParentRotationOffset"))));
            }
            return vrc;
        }

        // The constraint as a candidate, or null when the states are not
        // fixed poses in one frame or the solve does not match the editor.
        static Candidate Read(Component component, List<(int Clip, bool Additive, EditorCurveBinding Binding, AnimationCurve Curve)> curves,
            AvatarAnimatorCapture capture, Transform root, HashSet<Transform> turning, HashSet<Transform> humanoid, HashSet<Transform> moving)
        {
            var settings = Parent(component);
            var target = settings?.Target;
            // The target's own local pose must be the constraint's alone: no
            // other track, constraint or bone moves it.
            if (settings == null || !settings.Plain || !settings.On || target == null || target == root || !target.IsChildOf(root) ||
                !target.gameObject.activeInHierarchy || target.parent == null || moving.Contains(target) || component.transform != target || !IsOwnTarget(component, target, root) ||
                humanoid.Any(bone => bone.IsChildOf(target)) || capture.EnabledOutsideFx(component))
                return null;
            // Each clip sets every switched setting to one value for its whole length.
            var switched = new HashSet<(char, int)>();
            var clips = new SortedDictionary<int, Dictionary<(char, int), float>>();
            var times = new Dictionary<int, ExpressionAnimationData.Curve>();
            foreach (var (clip, additive, binding, curve) in curves)
            {
                var setting = Setting(component, binding.propertyName);
                if (setting.Kind == '\0' || additive || curve == null || curve.length == 0) return null;
                if (setting.Kind == 'w' && setting.Index >= settings.Sources.Count) return null;
                if (!Constant(curve, out var value)) return null;
                // Turning the constraint off leaves the part where it was, which no pose holds.
                if ((setting.Kind == 'a' || setting.Kind == 'e') && value == 0) return null;
                switched.Add(setting);
                if (!clips.TryGetValue(clip, out var values)) clips[clip] = values = new Dictionary<(char, int), float>();
                values[setting] = value;
                if (!times.ContainsKey(clip) || times[clip].Keys.Count < curve.length) times[clip] = VrChatGestureExpressions.ConvertCurve(curve);
            }
            if (clips.Values.Any(values => !switched.All(values.ContainsKey))) return null;
            // A clip the file could not hold, or one whose layer masks the target's Transform out.
            foreach (var clip in clips.Keys)
            {
                try { Constant(times[clip], 0); }
                catch (InvalidOperationException) { return null; }
                if (capture.TransformMasked(clip, target.gameObject) || !capture.PlayedAlone(clip)) return null;
            }
            // The frame: the bone every source that ever counts hangs from
            // without anything between moving on its own.
            var weights = new List<float[]>();
            var globals = new List<float>();
            foreach (var values in clips.Values)
            {
                weights.Add(settings.Sources.Select((s, i) => values.TryGetValue(('w', i), out var w) ? w : s.Weight).ToArray());
                globals.Add(values.TryGetValue(('g', 0), out var g) ? g : settings.Weight);
            }
            var authored = settings.Sources.Select(s => s.Weight).ToArray();
            var all = weights.Prepend(authored).ToList();
            // The simple switch: on one source at full weight, or off (overall weight 0) at rest.
            if (all.Zip(globals.Prepend(settings.Weight), (state, g) => (State: state, Global: g))
                .Any(each => each.Global != 0 && each.Global != 1 || each.State.Any(w => w != 0 && w != 1) || each.Global == 1 && each.State.Count(w => w == 1) != 1))
                return null;
            // An empty source slot with weight, which Unity skips but the solve would count,
            // and one source below weight 1, whose pose scales its world position: not a pose in a frame.
            if (settings.Sources.Where((s, i) => s.Transform == null && all.Any(state => state[i] > 0)).Any() ||
                settings.Sources.Count == 1 && all.Any(state => state[0] > 0 && state[0] < 1))
                return null;
            var used = settings.Sources.Where((s, i) => s.Transform != null && (s.Weight > 0 || weights.Any(state => state[i] > 0))).Select(s => s.Transform).ToArray();
            if (used.Length == 0 || used.Any(source => source == root || !source.IsChildOf(root) || !source.gameObject.activeInHierarchy || source.IsChildOf(target)))
                return null;
            var frame = used[0];
            while (frame != null && !used.All(source => source.IsChildOf(frame))) frame = frame.parent;
            // Up to the bone that moves them: a target beside the sources under it stays put.
            while (frame != null && frame != root && !turning.Contains(frame)) frame = frame.parent;
            if (frame == null || frame == root || frame.IsChildOf(target) || !used.All(source => Rigid(source, frame, turning))) return null;
            var move = !(target.parent == frame || target.parent.IsChildOf(frame) && Rigid(target.parent, frame, turning));
            // A Parent Constraint takes no scale from its sources: a size curve
            // on a bone the part would ride or leave changes its size there.
            var scaled = capture.ScaledObjects();
            for (var at = frame; at != null; at = at.parent)
                if (scaled.Contains(at.gameObject) && !target.IsChildOf(at)) return null;
            for (var at = target.parent; at != null; at = at.parent)
                if (scaled.Contains(at.gameObject) && !frame.IsChildOf(at)) return null;
            // The rest pose is in the target's parent, which must then ride with the frame.
            var rests = settings.Weight < 1 || globals.Any(g => g < 1) || all.Any(state => !state.Any(w => w > 0));
            if (move && rests) return null;
            // A blend tree or crossfade mixes the clips' poses linearly; the
            // constraint mixes their weights, whose solve is the same only when
            // every state has the same total source weight and either the same
            // overall weight or the same source weights.
            var globalsAll = globals.Prepend(settings.Weight).ToList();
            if (!(all.All(state => Math.Abs(state.Sum() - all[0].Sum()) < 1e-4f) && globalsAll.All(g => Math.Abs(g - globalsAll[0]) < 1e-4f) ||
                  all.All(state => state.Zip(all[0], (a, b) => Math.Abs(a - b) < 1e-4f).All(same => same))))
                return null;
            // Moved out from under a spring joint, a joint at or below it would
            // leave the chain the spring lists.
            if (move && target.GetComponentsInChildren<VRM10SpringBoneJoint>(true).Length > 0 &&
                target.parent.GetComponentsInParent<VRM10SpringBoneJoint>(true).Length > 0)
                return null;
            if (!Solve(settings, settings.Sources.Select(s => s.Weight).ToArray(), settings.Weight, target.parent, out var nowPosition, out var nowRotation) ||
                Vector3.Distance(nowPosition, target.position) > PositionTolerance || Quaternion.Angle(nowRotation, target.rotation) > AngleTolerance)
                return null;
            var candidate = new Candidate
            {
                Target = target, Frame = frame, Move = move,
                Curves = curves.Count(curve => Setting(component, curve.Binding.propertyName).Kind != 'e'),
            };
            var index = 0;
            foreach (var clip in clips.Keys)
            {
                if (!Solve(settings, weights[index], globals[index], target.parent, out var position, out var rotation) ||
                    capture.KeysRead(clip) + 7L > AvatarAnimatorData.MaximumKeysPerClip || capture.TracksRead(clip) + 7 > AvatarAnimatorData.MaximumTracksPerClip)
                    return null;
                candidate.States.Add((clip, position, rotation, times[clip]));
                index++;
            }
            // A player blending the channels between any two poses, or a pose
            // and the rest, turns the short way only when all lie on one side.
            var turns = candidate.States.Select(state => Quaternion.Dot(state.Rotation, target.rotation) < 0
                ? new Quaternion(-state.Rotation.x, -state.Rotation.y, -state.Rotation.z, -state.Rotation.w) : state.Rotation).Prepend(target.rotation).ToList();
            for (var a = 0; a < turns.Count; a++)
                for (var b = a + 1; b < turns.Count; b++)
                    if (Quaternion.Dot(turns[a], turns[b]) < 0) return null;
            // A crossfade between two states, or a state and the rest, mixes the
            // poses' channels where VRChat mixes the weights: both must give
            // one pose through the fade.
            var poses = candidate.States.Select((state, i) => (Weights: weights[i], Global: globals[i], state.Position, Rotation: turns[i + 1]))
                .Prepend((Weights: authored, Global: settings.Weight, Position: target.position, Rotation: target.rotation)).ToList();
            for (var a = 0; a < poses.Count; a++)
                for (var b = a + 1; b < poses.Count; b++)
                    foreach (var t in new[] { .25f, .5f, .75f })
                    {
                        var mix = poses[a].Weights.Zip(poses[b].Weights, (x, y) => x + (y - x) * t).ToArray();
                        if (!Solve(settings, mix, poses[a].Global + (poses[b].Global - poses[a].Global) * t, target.parent, out var position, out var rotation)) return null;
                        var x0 = poses[a].Rotation; var x1 = poses[b].Rotation;
                        var blended = new Quaternion(x0.x + (x1.x - x0.x) * t, x0.y + (x1.y - x0.y) * t, x0.z + (x1.z - x0.z) * t, x0.w + (x1.w - x0.w) * t).normalized;
                        if (Vector3.Distance(Vector3.Lerp(poses[a].Position, poses[b].Position, t), position) > PositionTolerance ||
                            Quaternion.Angle(blended, rotation) > AngleTolerance)
                            return null;
                    }
            return candidate;
        }

        // Whether the curve holds one value for its whole length: equal keys
        // with flat or stepped tangents between them.
        static bool Constant(AnimationCurve curve, out float value)
        {
            var keys = curve.keys;
            value = keys[0].value;
            var first = value;
            if (!float.IsFinite(value) || keys.Any(key => key.value != first)) return false;
            static bool Flat(float tangent) => tangent == 0 || float.IsInfinity(tangent);
            for (var i = 0; i + 1 < keys.Length; i++)
                if (!Flat(keys[i].outTangent) || !Flat(keys[i + 1].inTangent)) return false;
            return true;
        }

        // A VRC constraint may move another object (Target Transform); its own one is then not a target.
        static bool IsOwnTarget(Component component, Transform target, Transform root) =>
            root.GetComponentsInChildren<Component>(true).Count(c => c != null && AvatarConstraintsExport.IsConstraint(c.GetType()) &&
                AvatarConstraintsExport.TargetOf(c) == target) == 1 && AvatarConstraintsExport.TargetOf(component) == target;

        // Whether nothing from the bone up to the frame moves apart from it.
        static bool Rigid(Transform bone, Transform frame, HashSet<Transform> turning)
        {
            for (var at = bone; at != frame; at = at.parent)
                if (at == null || turning.Contains(at)) return false;
            return true;
        }

        // The world pose the app's solver gives the target (AvatarConstraintSolver.Solve,
        // parent type, every axis, world space), with the rest pose in parent.
        static bool Solve(Settings settings, float[] weights, float weight, Transform parent, out Vector3 position, out Quaternion rotation)
        {
            position = default; rotation = default;
            var sources = settings.Sources;
            var largest = 0d;
            foreach (var w in weights) if (w > largest && !float.IsInfinity(w)) largest = w;
            var shares = new double[weights.Length];
            var total = 0d;
            if (largest > 0)
            {
                var sum = 0d;
                foreach (var w in weights) if (w > 0) sum += Math.Min(w, largest) / largest;
                for (var i = 0; i < weights.Length; i++) if (weights[i] > 0) shares[i] = Math.Min(weights[i], largest) / largest / sum;
                total = sum * largest;
            }
            bool Counts(int i) => shares[i] > 0 && sources[i].Transform != null;
            var moved = total > 0;
            var solvedPosition = Vector3.zero;
            var mixed = new Vector4();
            if (moved)
            {
                // Unity does not normalise one source below weight 1.
                var normalise = !(sources.Count == 1 && total < 1);
                var started = false;
                for (var i = 0; i < sources.Count; i++)
                {
                    if (!Counts(i)) continue;
                    var s = sources[i].Transform;
                    solvedPosition += (s.position + s.rotation * sources[i].PositionOffset) * (float)(normalise ? shares[i] : weights[i]);
                    var q = s.rotation * sources[i].RotationOffset;
                    var next = new Vector4(q.x, q.y, q.z, q.w);
                    if (!started) { mixed = next; started = true; continue; }
                    if (Vector4.Dot(mixed, next) < 0) next = -next;
                    var t = (float)shares[i];
                    mixed = (mixed * (1 - t) + next * t).normalized;
                }
                if (mixed.sqrMagnitude < 1e-12f) moved = false;
            }
            var w01 = Mathf.Clamp01(weight);
            var localPosition = Vector3.Lerp(settings.PositionAtRest, moved ? parent.InverseTransformPoint(solvedPosition) : settings.PositionAtRest, w01);
            var solvedRotation = moved ? new Quaternion(mixed.x, mixed.y, mixed.z, mixed.w).normalized : Quaternion.identity;
            var localRotation = Quaternion.Lerp(settings.RotationAtRest, moved ? Quaternion.Inverse(parent.rotation) * solvedRotation : settings.RotationAtRest, w01);
            position = parent.TransformPoint(localPosition);
            rotation = parent.rotation * localRotation;
            return !float.IsNaN(position.x + position.y + position.z) && !float.IsInfinity(position.x + position.y + position.z) &&
                !float.IsNaN(rotation.x + rotation.y + rotation.z + rotation.w);
        }
    }
}
