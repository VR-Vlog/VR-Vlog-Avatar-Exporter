using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VRVlog.AvatarFormats;
using VRVlog.Expressions;

namespace VRVlog.LilToonExporter
{
    // Decides overrideBlink, overrideLookAt and overrideMouth of the custom
    // expressions the menu wrote (VrmMenuExpressions.Add) from what each one
    // moves in the finished VRM. A face that moves the eyelids blocks blink
    // and gaze, one that moves the mouth blocks the visemes, and one that
    // moves neither (an outfit, hair or tail switch, an overlay) blocks
    // nothing, so UniVRM and the app keep blinking and lip-syncing under it.
    //
    // The eyes are the vertices the Blink, BlinkLeft and BlinkRight presets
    // move; the mouth those Aa, Ih, Ou, Ee and Oh move. The app tells the
    // face parts apart the same way: by the presets' shapes, not by
    // BlendShape or avatar names. A face moves a part when one of its morph
    // targets, at its weight, moves a vertex of the part more than Share of
    // the part's largest movement on that mesh.
    //
    // Without presets that move a part (no visemes, or the blink turned off,
    // whose preset binds a morph that moves nothing) the part's overrides
    // stay as Add wrote them. Custom expressions Add did not write
    // (authored, tracking) are never changed. Kept free of Unity types.
    internal static class CustomExpressionOverrides
    {
        internal const float Share = 0.05f;
        static readonly string[] EyePresets = { "blink", "blinkLeft", "blinkRight" };
        static readonly string[] MouthPresets = { "aa", "ih", "ou", "ee", "oh" };

        internal static byte[] Apply(byte[] bytes, IEnumerable<string> names)
        {
            var wanted = new HashSet<string>(names ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if (wanted.Count == 0) return bytes;
            var glb = GlbDocument.Read(bytes);
            var json = glb.Json;
            var expressions = JsonAccess.Object(JsonAccess.Object(JsonAccess.Object(json, "extensions"), "VRMC_vrm"), "expressions");
            var custom = JsonAccess.Object(expressions, "custom");
            if (custom == null) return bytes;
            var presets = JsonAccess.Object(expressions, "preset") ?? new Dictionary<string, object>();
            var reader = new MorphReader(glb);
            var eyes = Part(reader, presets, EyePresets);
            var mouth = Part(reader, presets, MouthPresets);
            if (eyes == null && mouth == null) return bytes;
            var animated = AnimatedMorphs(json);
            var changed = false;
            foreach (var pair in custom)
            {
                if (!wanted.Contains(pair.Key) || !(pair.Value is Dictionary<string, object> expression)) continue;
                var morphs = Binds(expression).ToList();
                if (animated.TryGetValue(pair.Key, out var moving)) morphs.AddRange(moving.Select(morph => (morph.Node, morph.Index, 1.0)));
                void Set(string key, bool block)
                {
                    var value = block ? "block" : "none";
                    if (expression.TryGetValue(key, out var old) && old as string == value) return;
                    expression[key] = value;
                    changed = true;
                }
                if (eyes != null)
                {
                    var moves = eyes.MovedBy(reader, morphs);
                    Set("overrideBlink", moves);
                    Set("overrideLookAt", moves);
                }
                if (mouth != null) Set("overrideMouth", mouth.MovedBy(reader, morphs));
            }
            return changed ? glb.Write() : bytes;
        }

        // The vertices the presets move, per mesh and primitive; null when the
        // presets move no vertex (none bound, or the still morph written when
        // the blink is off).
        static FacePart Part(MorphReader reader, Dictionary<string, object> presets, string[] names)
        {
            var part = new FacePart();
            foreach (var name in names)
                foreach (var (node, index, weight) in Binds(JsonAccess.Object(presets, name)))
                {
                    if (weight <= 0) continue;
                    var mesh = reader.MeshOf(node);
                    foreach (var primitive in reader.DistinctPrimitives(mesh))
                        part.Add(mesh, primitive, reader.Lengths(mesh, primitive, index), weight);
                }
            return part.Close().Moves ? part : null;
        }

        static IEnumerable<(int Node, int Index, double Weight)> Binds(Dictionary<string, object> expression)
        {
            foreach (var bind in (JsonAccess.List(expression, "morphTargetBinds") ?? new List<object>()).OfType<Dictionary<string, object>>())
                yield return (Convert.ToInt32(bind["node"]), Convert.ToInt32(bind["index"]),
                    bind.TryGetValue("weight", out var weight) ? Math.Abs(Convert.ToDouble(weight)) : 1.0);
        }

        // The morph targets each expression animation moves (schema 2 points).
        static Dictionary<string, List<ExpressionAnimationData.MorphReference>> AnimatedMorphs(Dictionary<string, object> json)
        {
            var result = new Dictionary<string, List<ExpressionAnimationData.MorphReference>>(StringComparer.Ordinal);
            if (!(JsonAccess.Object(json, "extensions") is Dictionary<string, object> extensions) ||
                !extensions.TryGetValue(ExpressionAnimationData.Extension, out var raw)) return result;
            foreach (var animation in ExpressionAnimationData.ReadDocument(raw).Animations)
            {
                if (animation.Expression == null) continue;
                if (!result.TryGetValue(animation.Expression, out var morphs)) result.Add(animation.Expression, morphs = new List<ExpressionAnimationData.MorphReference>());
                foreach (var point in animation.Channels.SelectMany(channel => channel.Points))
                {
                    // A point that names its target (schema 1) cannot be placed.
                    if (point.Target != null) throw new InvalidDataException("表情アニメーションの変形を番号で特定できません: " + animation.Expression);
                    if (point.Morph != null) morphs.Add(point.Morph);
                }
            }
            return result;
        }

        sealed class FacePart
        {
            readonly Dictionary<(int Mesh, int Primitive), float[]> largest = new Dictionary<(int, int), float[]>();
            readonly Dictionary<int, float> limit = new Dictionary<int, float>();

            internal bool Moves => limit.Values.Any(value => value > 0);

            internal void Add(int mesh, int primitive, float[] lengths, double weight)
            {
                if (!largest.TryGetValue((mesh, primitive), out var values)) largest.Add((mesh, primitive), values = new float[lengths.Length]);
                if (values.Length != lengths.Length) throw new InvalidDataException("morph target の頂点数が一致しません。");
                for (var v = 0; v < lengths.Length; v++) values[v] = Math.Max(values[v], (float)(lengths[v] * weight));
            }

            // Share of each mesh's largest movement; a vertex below it is not
            // part of the part.
            internal FacePart Close()
            {
                foreach (var group in largest.GroupBy(pair => pair.Key.Mesh))
                    limit[group.Key] = group.SelectMany(pair => pair.Value).DefaultIfEmpty(0).Max() * Share;
                return this;
            }

            internal bool MovedBy(MorphReader reader, IEnumerable<(int Node, int Index, double Weight)> morphs)
            {
                foreach (var (node, index, weight) in morphs)
                {
                    if (weight <= 0) continue;
                    var mesh = reader.MeshOf(node);
                    if (!limit.TryGetValue(mesh, out var threshold) || threshold <= 0) continue;
                    foreach (var primitive in reader.DistinctPrimitives(mesh))
                    {
                        if (!largest.TryGetValue((mesh, primitive), out var part)) continue;
                        var lengths = reader.Lengths(mesh, primitive, index);
                        for (var v = 0; v < part.Length; v++)
                            if (part[v] > threshold && lengths[v] * weight > threshold) return true;
                    }
                }
                return false;
            }
        }

        // The length of each vertex's POSITION delta of a morph target, dense
        // or sparse, read once.
        sealed class MorphReader
        {
            const int Float = 5126;
            readonly GlbDocument glb;
            readonly List<object> nodes, meshes, accessors, views;
            readonly Dictionary<(int, int, int), float[]> cache = new Dictionary<(int, int, int), float[]>();
            readonly Dictionary<int, float[]> decoded = new Dictionary<int, float[]>();
            readonly Dictionary<int, List<int>> distinct = new Dictionary<int, List<int>>();

            internal MorphReader(GlbDocument glb)
            {
                this.glb = glb;
                nodes = JsonAccess.List(glb.Json, "nodes") ?? new List<object>();
                meshes = JsonAccess.List(glb.Json, "meshes") ?? new List<object>();
                accessors = JsonAccess.List(glb.Json, "accessors") ?? new List<object>();
                views = JsonAccess.List(glb.Json, "bufferViews") ?? new List<object>();
            }

            internal int MeshOf(int node)
            {
                if (node < 0 || node >= nodes.Count || !(nodes[node] is Dictionary<string, object> value) || !value.TryGetValue("mesh", out var mesh))
                    throw new InvalidDataException("表情の node に mesh がありません: " + node);
                return Convert.ToInt32(mesh);
            }

            List<object> Primitives(int mesh) => JsonAccess.List((Dictionary<string, object>)meshes[mesh], "primitives") ?? new List<object>();

            // UniVRM gives every primitive of a mesh the same vertex buffer and
            // the same morph target accessors; such primitives are read once.
            internal List<int> DistinctPrimitives(int mesh)
            {
                if (distinct.TryGetValue(mesh, out var cached)) return cached;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var result = new List<int>();
                var primitives = Primitives(mesh);
                for (var primitive = 0; primitive < primitives.Count; primitive++)
                {
                    var value = (Dictionary<string, object>)primitives[primitive];
                    var key = Convert.ToString(JsonAccess.Object(value, "attributes")?["POSITION"]) + "|" + string.Join(",",
                        (JsonAccess.List(value, "targets") ?? new List<object>()).Select(target => target is Dictionary<string, object> morph &&
                            morph.TryGetValue("POSITION", out var position) ? Convert.ToString(position) : "-"));
                    if (seen.Add(key)) result.Add(primitive);
                }
                return distinct[mesh] = result;
            }

            internal float[] Lengths(int mesh, int primitive, int target)
            {
                if (cache.TryGetValue((mesh, primitive, target), out var cached)) return cached;
                var targets = JsonAccess.List((Dictionary<string, object>)Primitives(mesh)[primitive], "targets");
                if (targets == null || target < 0 || target >= targets.Count)
                    throw new InvalidDataException("表情の morph target 番号が不正です: " + mesh + "/" + target);
                var morph = (Dictionary<string, object>)targets[target];
                var result = morph.TryGetValue("POSITION", out var position) ? Read(Convert.ToInt32(position)) : null;
                if (result == null)
                {
                    // A target that moves only normals moves no vertex.
                    var count = Convert.ToInt32(((Dictionary<string, object>)accessors[Convert.ToInt32(
                        ((Dictionary<string, object>)((Dictionary<string, object>)Primitives(mesh)[primitive])["attributes"])["POSITION"])])["count"]);
                    result = new float[count];
                }
                return cache[(mesh, primitive, target)] = result;
            }

            float[] Read(int index)
            {
                if (decoded.TryGetValue(index, out var known)) return known;
                return decoded[index] = Decode(index);
            }

            float[] Decode(int index)
            {
                var accessor = (Dictionary<string, object>)accessors[index];
                if (Convert.ToInt32(accessor["componentType"]) != Float || accessor["type"] as string != "VEC3" ||
                    accessor.TryGetValue("normalized", out var normalized) && normalized is bool flag && flag)
                    throw new InvalidDataException("morph target の POSITION が float の VEC3 ではありません: " + index);
                var count = Convert.ToInt32(accessor["count"]);
                var result = new float[count];
                if (accessor.TryGetValue("bufferView", out var dense))
                {
                    var (start, stride) = Start(dense, accessor, 12);
                    for (var v = 0; v < count; v++) result[v] = Length(start + v * stride);
                }
                if (JsonAccess.Object(accessor, "sparse") is Dictionary<string, object> sparse)
                {
                    var indices = (Dictionary<string, object>)sparse["indices"];
                    var values = (Dictionary<string, object>)sparse["values"];
                    var size = Convert.ToInt32(indices["componentType"]) == 5121 ? 1 : Convert.ToInt32(indices["componentType"]) == 5123 ? 2 : 4;
                    var (indexStart, _) = Start(indices["bufferView"], indices, size);
                    var (valueStart, _) = Start(values["bufferView"], values, 12);
                    for (var k = 0; k < Convert.ToInt32(sparse["count"]); k++)
                    {
                        var at = indexStart + size * k;
                        var vertex = size == 1 ? glb.Binary[at] : size == 2 ? BitConverter.ToUInt16(glb.Binary, at) : (int)BitConverter.ToUInt32(glb.Binary, at);
                        if (vertex >= count) throw new InvalidDataException("morph target の sparse の番号が範囲外です: " + index);
                        result[vertex] = Length(valueStart + 12 * k);
                    }
                }
                return result;
            }

            (int Start, int Stride) Start(object view, Dictionary<string, object> part, int size)
            {
                var value = (Dictionary<string, object>)views[Convert.ToInt32(view)];
                var start = (value.TryGetValue("byteOffset", out var offset) ? Convert.ToInt32(offset) : 0) +
                    (part.TryGetValue("byteOffset", out var own) ? Convert.ToInt32(own) : 0);
                var stride = value.TryGetValue("byteStride", out var rawStride) ? Convert.ToInt32(rawStride) : size;
                return (start, stride);
            }

            float Length(int at)
            {
                if (at < 0 || at + 12 > glb.Binary.Length) throw new InvalidDataException("morph target のデータが範囲外です。");
                double x = BitConverter.ToSingle(glb.Binary, at), y = BitConverter.ToSingle(glb.Binary, at + 4), z = BitConverter.ToSingle(glb.Binary, at + 8);
                return (float)Math.Sqrt(x * x + y * y + z * z);
            }
        }
    }
}
