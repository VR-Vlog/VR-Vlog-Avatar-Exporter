using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarConstraints;

namespace VRVlog.LilToonExporter
{
    internal sealed partial class ParentConstraintSwitches
    {
        // Work only on a private read of the finished bytes. In particular,
        // no export stage, fallback, face selection or FX budget allocation
        // runs again. A rejected addition returns the very same byte array.
        internal byte[] Append(byte[] baseline, ref AvatarAnimatorData reported)
        {
            if (candidates.Count == 0) return baseline;
            try
            {
                var glb = GlbDocument.Read(baseline);
                var animator = AvatarAnimatorData.Read(AvatarAnimatorPacking.Document(glb));
                var raw = glb.Find("extensions", AvatarConstraintsData.Extension);
                var table = raw == null ? new AvatarConstraintsData() : AvatarConstraintsData.Read(raw);
                var nodes = (List<object>)glb.Json["nodes"];
                foreach (var item in candidates)
                {
                    var entry = item.Entry;
                    var index = item.Index;
                    if (index < 0)
                    {
                        if (table.Constraints.Count >= AvatarConstraintsData.MaximumConstraints) return baseline;
                        index = table.Constraints.Count;
                        table.Constraints.Add(entry);
                    }
                    else
                    {
                        if (index >= table.Constraints.Count || table.Constraints[index].Node != entry.Node ||
                            table.Constraints[index].Type != entry.Type) return baseline;
                        table.Constraints[index] = entry;
                    }
                    for (var i = 0; i < item.Anchors.Count; i++)
                    {
                        var anchor = item.Anchors[i];
                        entry.Sources[i].Node = anchor.Node >= 0 ? anchor.Node : AppendAnchor(nodes, anchor);
                    }
                    if (item.ActiveSwitch)
                    {
                        entry.Active = true;
                        entry.Enabled = false;
                    }
                    var targets = new Dictionary<int, int>();
                    foreach (var (clip, source, curve) in item.Tracks)
                    {
                        if (!targets.TryGetValue(source, out var target))
                        {
                            target = animator.Targets.Count;
                            targets.Add(source, target);
                            animator.Targets.Add(item.ActiveSwitch
                                ? new AvatarAnimatorData.Target { Node = entry.Node, Property = "enabled", Component = "constraint", Index = index, Rest = 0 }
                                : new AvatarAnimatorData.Target { Node = entry.Node, Property = "constraintWeight", Index = index, Source = source,
                                    Rest = source < 0 ? entry.Weight : entry.Sources[source].Weight });
                        }
                        var tracks = animator.Clips[clip].Tracks;
                        if (tracks.Count >= AvatarAnimatorData.MaximumTracksPerClip) return baseline;
                        tracks.Add(new AvatarAnimatorData.Track { Target = target, Curves = { curve } });
                    }
                }
                foreach (var clip in candidates.SelectMany(item => item.Tracks).Select(t => t.Clip).Distinct())
                    if (animator.Clips[clip].Tracks.Sum(t => (long)t.Curves[0].Keys.Count) > AvatarAnimatorData.MaximumKeysPerClip)
                        return baseline;
                var other = animator.Omitted.SingleOrDefault(o => o.Kind == "other");
                var added = candidates.Sum(item => item.Tracks.Count);
                if (other == null || other.Count < added) return baseline;
                other.Count -= added;
                if (other.Count == 0) animator.Omitted.Remove(other);

                // Includes all the old expression entrances and part tracks.
                var json = JsonDom.Serialize(AvatarAnimatorData.Write(animator));
                if (Encoding.UTF8.GetByteCount(json) > AvatarAnimatorCapture.MaximumBytes) return baseline;
                if (table.Constraints.Any(c => c.Node >= nodes.Count || c.WorldUpNode >= nodes.Count ||
                    c.Sources.Any(s => s.Node >= nodes.Count))) return baseline;
                glb.PlaceExtension(AvatarConstraintsData.Extension, AvatarConstraintsData.Write(table));
                ReplaceAnimator(glb, AvatarAnimatorData.Pack(json));
                var finished = AvatarFormatRequirements.Write(glb.Write());
                if (BitConverter.ToUInt32(finished, 12) > AvatarAnimatorCapture.AppJsonBytes) return baseline;
                reported = animator;
                return finished;
            }
            catch (Exception error) when (!(error is OperationCanceledException) && !(error is OutOfMemoryException))
            {
                Debug.LogWarning(error.Message);
                return baseline;
            }
        }

        // An empty source lost to pruning has no identity in the ordinary
        // file. Only this constraint refers to the new leaf. Even another
        // constraint that used the same Unity Transform keeps its old sources.
        static int AppendAnchor(List<object> nodes, Anchor anchor)
        {
            var parent = (Dictionary<string, object>)nodes[anchor.ParentNode];
            if (!parent.TryGetValue("children", out var children)) parent["children"] = children = new List<object>();
            var index = nodes.Count;
            ((List<object>)children).Add((long)index);
            var p = anchor.Position;
            var q = anchor.Rotation;
            var s = anchor.Scale;
            // Unity to VRM 1, the same X reflection as Vrm10AppearanceExporter.
            nodes.Add(new Dictionary<string, object>
            {
                ["name"] = "Constraint source " + index,
                ["translation"] = new List<object> { -p.x, p.y, p.z },
                ["rotation"] = new List<object> { q.x, -q.y, -q.z, q.w },
                ["scale"] = new List<object> { s.x, s.y, s.z }
            });
            return index;
        }

        // Effect images can follow the packed animator. Keep every view's
        // number, shifting the suffix (including padding) by whole words.
        internal static void ReplaceAnimator(GlbDocument glb, byte[] packed)
        {
            var index = AvatarAnimatorData.PackedView(glb.Find("extensions", AvatarAnimatorData.Extension));
            var (offset, length) = AvatarAnimatorData.BufferViewRange(glb.Json, index);
            var end = checked(offset + length + 3) & ~3;
            var next = checked(offset + packed.Length + 3) & ~3;
            var delta = next - end;
            var declared = Convert.ToInt32(glb.EmbeddedBuffer()["byteLength"]);
            var total = declared == offset + length ? offset + packed.Length : checked(declared + delta);
            var bytes = new byte[total];
            Buffer.BlockCopy(glb.Binary, 0, bytes, 0, offset);
            Buffer.BlockCopy(packed, 0, bytes, offset, packed.Length);
            if (declared > end) Buffer.BlockCopy(glb.Binary, end, bytes, next, declared - end);
            var views = (List<object>)glb.Json["bufferViews"];
            for (var i = 0; i < views.Count; i++)
            {
                var view = (Dictionary<string, object>)views[i];
                if (i == index) view["byteLength"] = (long)packed.Length;
                else if (view.TryGetValue("byteOffset", out var value) && Convert.ToInt64(value) >= end)
                    view["byteOffset"] = Convert.ToInt64(value) + delta;
            }
            glb.ReplaceBinary(bytes);
        }
    }
}
