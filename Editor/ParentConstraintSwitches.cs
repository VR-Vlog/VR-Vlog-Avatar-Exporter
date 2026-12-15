using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.AvatarConstraints;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using CurveData = VRVlog.Expressions.ExpressionAnimationData.Curve;

namespace VRVlog.LilToonExporter
{
    internal sealed partial class AvatarAnimatorCapture
    {
        // Keep the clip number from each controller, even when two controllers
        // use the same asset. These curves still go through the usual omission
        // accounting. They take no space from the other tracks.
        readonly List<(AnimationClip Clip, int Index, EditorCurveBinding Binding)> parentBindings =
            new List<(AnimationClip, int, EditorCurveBinding)>();

        void RecordSwitchBindings(AnimationClip clip, int index, EditorCurveBinding[] bindings)
        {
            foreach (var binding in bindings)
                if (binding.type == typeof(ParentConstraint) ||
                    binding.type?.FullName == "VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint")
                    parentBindings.Add((clip, index, binding));
        }

        internal ParentConstraintSwitches ParentSwitches(GameObject clone, IEnumerable<Transform> animated)
        {
            if (parentBindings.Count == 0 || parentBindings.All(b => b.Binding.propertyName == "m_Enabled")) return null;
            try
            {
                var moved = new HashSet<Transform>(animated);
                foreach (var item in transforms)
                    if (item.Object != null) moved.Add(item.Object.transform);
                var result = new ParentConstraintSwitches(clone);
                foreach (var group in parentBindings.GroupBy(b => (b.Binding.path, b.Binding.type)))
                {
                    var path = group.Key.path;
                    if (string.IsNullOrEmpty(path)) continue;
                    var holder = clone.transform.Find(path);
                    if (holder == null) continue;
                    var component = holder.GetComponent(group.Key.type) as UnityEngine.Behaviour;
                    if (component == null || !component.enabled || AvatarConstraintsExport.TargetOf(component) != holder) continue;
                    var curves = new List<ParentConstraintSwitches.Input>();
                    foreach (var item in group)
                    {
                        var keys = 0;
                        var curve = additiveClips.Contains(item.Index) ? null : Curve(item.Clip, item.Binding, ref keys);
                        if (curve == null) { curves.Clear(); break; }
                        curves.Add(new ParentConstraintSwitches.Input(item.Index, item.Binding.propertyName, curve));
                    }
                    if (curves.Count > 0) result.Read(component, curves, moved);
                }
                return result;
            }
            catch (Exception error) when (!(error is OperationCanceledException) && !(error is OutOfMemoryException))
            {
                Debug.LogWarning(error.Message);
                return null;
            }
        }
    }

    // A read-only snapshot before ConstraintExport changes parents and
    // ExportEmptyNodes removes empty sources. No keep list and no extra
    // references visible to the ordinary export.
    internal sealed partial class ParentConstraintSwitches
    {
        internal readonly struct Input
        {
            internal readonly int Clip;
            internal readonly string Property;
            internal readonly CurveData Curve;
            internal Input(int clip, string property, CurveData curve)
            {
                Clip = clip; Property = property; Curve = curve;
            }
        }

        sealed class Anchor
        {
            internal Transform Original, Parent;
            internal Vector3 Position, Scale;
            internal Quaternion Rotation;
            internal bool StaticLeaf;
            internal int Node = -1, ParentNode = -1;
        }

        sealed class Switch
        {
            internal UnityEngine.Behaviour Component;
            internal Transform Parent;
            internal AvatarConstraintsData.Constraint Entry;
            internal readonly List<Anchor> Anchors = new List<Anchor>();
            internal readonly List<(int Clip, int Source, CurveData Curve)> Tracks = new List<(int, int, CurveData)>();
            internal int Index;
            internal bool ActiveSwitch;
        }

        // The app adds a source's position offset unscaled (s.position +
        // s.rotation * offset), so with the avatar shown at another scale the
        // part would drift from where the ordinary file keeps it: a child of
        // the source, or still. Rotation offsets alone do not move it. Checked
        // as written and in the world, a tenth of a millimetre absorbs the
        // float noise of Activate.
        const float Unmoved = 1e-4f;

        static bool Moves(Transform source, double[] offset)
        {
            if (offset == null) return false;
            var value = new Vector3((float)offset[0], (float)offset[1], (float)offset[2]);
            return !(value.magnitude <= Unmoved && source.TransformVector(value).magnitude <= Unmoved);
        }

        readonly List<Switch> candidates = new List<Switch>();

        readonly Transform root;
        readonly HashSet<Transform> humanoid;
        readonly ILookup<Transform, Transform> driven;

        internal ParentConstraintSwitches(GameObject clone)
        {
            root = clone.transform;
            humanoid = ConstraintExport.HumanoidBones(clone);
            driven = clone.GetComponentsInChildren<Component>(true)
                .Where(c => c != null && AvatarConstraintsExport.IsConstraint(c.GetType()))
                .Select(AvatarConstraintsExport.TargetOf)
                .Concat(clone.GetComponentsInChildren<IVrm10Constraint>(true).Select(c => c.ConstraintTarget)).Where(t => t != null).ToLookup(t => t);
        }

        internal void Read(UnityEngine.Behaviour component, List<Input> curves, HashSet<Transform> moved)
        {
            var target = component.transform;
            var unity = component is ParentConstraint;
            var active = curves.All(c => c.Property == (unity ? "m_Active" : "IsActive"));
            if (!active && curves.All(c => c.Property == "m_Enabled")) return;
            if (moved.Contains(target) || !target.gameObject.activeInHierarchy ||
                humanoid.Any(bone => bone.IsChildOf(target)) ||
                target.GetComponent<VRM10SpringBoneJoint>() != null) return;
            if (driven[target].Count() != 1) return;

            // Read through the same Unity/VRC adapter as the ordinary table.
            // A missing slot would shift the source numbers the curves name.
            var snapshot = new AvatarConstraintsExport();
            snapshot.Add(component);
            var references = new List<Transform>();
            var entry = snapshot.Resolve(go => { references.Add(go.transform); return references.Count - 1; })?.Constraints.Single();
            if (entry == null || entry.Type != "parent" || entry.Freeze || entry.LocalSpace ||
                entry.Active == active || entry.Sources.Count == 0 || entry.Sources.Count > AvatarConstraintsData.MaximumSources) return;
            if (component is ParentConstraint parent)
            {
                if (entry.Sources.Count != parent.sourceCount) return;
            }
            else
            {
                using var settings = new SerializedObject(component);
                if (entry.Sources.Count != settings.FindProperty("Sources.totalLength")?.intValue) return;
            }

            var item = new Switch { Component = component, Parent = target.parent, Entry = entry, ActiveSwitch = active };
            var names = new Dictionary<string, int> { [unity ? "m_Weight" : "GlobalWeight"] = -1 };
            for (var i = 0; i < entry.Sources.Count; i++)
            {
                var source = references[entry.Sources[i].Node];
                if (source == root || !source.IsChildOf(root) || source.IsChildOf(target)) return;
                // No dependencies back through another constraint.
                for (var at = source; at != root; at = at.parent)
                    if (driven.Contains(at)) return;
                // Any source, moved or not, in the table or not: once a
                // switch is written, the app solves every state it reaches.
                if (Moves(source, entry.Sources[i].PositionOffset)) return;
                item.Anchors.Add(new Anchor
                {
                    Original = source, Parent = source.parent, Position = source.localPosition,
                    Scale = source.localScale, Rotation = source.localRotation,
                    StaticLeaf = source.childCount == 0 && !moved.Contains(source) &&
                        source.GetComponent<VRM10SpringBoneJoint>() == null
                });
                var name = unity ? $"m_Sources.Array.data[{i}].weight" : i < 16 ? $"Sources.source{i}.Weight"
                    : $"Sources.overflowList.Array.data[{i - 16}].Weight";
                names.Add(name, i);
            }
            foreach (var curve in curves)
            {
                var source = -1;
                // Never conflate enabled with Is Active, or export only part
                // of a constraint whose other settings are animated.
                if (!active && !names.TryGetValue(curve.Property, out source)) return;
                item.Tracks.Add((curve.Clip, source, curve.Curve));
            }
            candidates.Add(item);
        }

        // After a reparent, the original parent-relative rest pose no
        // longer applies. Only accept switches that never use it, even
        // between states: one source at full weight per clip and at rest.
        static bool AlwaysFollows(Switch item)
        {
            var entry = item.Entry;
            if (item.ActiveSwitch || entry.Weight != 1 || !entry.PositionAxes.All(v => v) || !entry.RotationAxes.All(v => v) ||
                entry.Sources.Any(s => s.Weight != 0 && s.Weight != 1) || entry.Sources.Count(s => s.Weight == 1) != 1 ||
                item.Component.transform.parent != item.Anchors[entry.Sources.FindIndex(s => s.Weight == 1)].Original) return false;
            foreach (var clip in item.Tracks.GroupBy(t => t.Clip))
            {
                if (clip.Count() != entry.Sources.Count || clip.Any(t => t.Source < 0) ||
                    clip.Count(t => t.Curve.Keys[0].Value == 1) != 1) return false;
                foreach (var track in clip)
                {
                    var value = track.Curve.Keys[0].Value;
                    if (value != 0 && value != 1 || track.Curve.Keys.Any(k => k.Value != value ||
                        k.InTangent.GetValueOrDefault() != 0 || k.OutTangent.GetValueOrDefault() != 0)) return false;
                }
            }
            return true;
        }

        internal void Bind(Func<GameObject, int> node, AvatarConstraintsExport existing)
        {
            try
            {
                candidates.RemoveAll(item =>
                {
                    if (item.Component == null || item.Component.transform.parent != item.Parent && !AlwaysFollows(item)) return true;
                    item.Entry.Node = node(item.Component.gameObject);
                    item.Index = existing.IndexOf(item.Component);
                    if (item.Entry.Node < 0) return true;
                    foreach (var anchor in item.Anchors)
                    {
                        if (anchor.Original != null)
                        {
                            anchor.Node = node(anchor.Original.gameObject);
                            if (anchor.Node < 0) return true;
                        }
                        else
                        {
                            if (!anchor.StaticLeaf || anchor.Parent == null) return true;
                            anchor.ParentNode = node(anchor.Parent.gameObject);
                            if (anchor.ParentNode < 0) return true;
                        }
                    }
                    return false;
                });
            }
            catch (Exception error) when (!(error is OperationCanceledException) && !(error is OutOfMemoryException))
            {
                candidates.Clear();
                Debug.LogWarning(error.Message);
            }
        }
    }
}
