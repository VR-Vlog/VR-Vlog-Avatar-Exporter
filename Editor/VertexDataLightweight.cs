using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VRVlog.AvatarAnimator;

namespace VRVlog.LilToonExporter
{
    // 自動で軽量化する, on the finished VRM: leaves out the vertex colours
    // (COLOR_0) of a mesh none of whose materials reads them, writes float
    // bone weights (WEIGHTS_0) as normalized unsigned shorts, joint numbers
    // (JOINTS_0) that fit as bytes, and 32-bit draw and morph (sparse) indices
    // that fit as unsigned shorts, and leaves out the bytes of a morph target
    // attribute that moves nothing. What the app
    // draws does not change. The accessors and bufferViews nothing uses any
    // more go with UnusedMorphTargets.RemoveAccessors. A file this class
    // cannot fully account for is returned unchanged.
    // Kept free of Unity types like UnusedMorphTargets.
    internal static class VertexDataLightweight
    {
        // Logged to the Console only: the file is kept unchanged.
        internal const string UnknownExtensionWarning = "Kept the vertex data because the file has extensions this step has not checked: {0}";
        internal const string StorageWarning = "Kept the vertex data because the file's binary data is not one GLB chunk this step can pack again";

        const long Float = 5126, UnsignedByte = 5121, UnsignedShort = 5123, UnsignedInt = 5125;

        // The extensions UnusedMorphTargets checked, and the lilToon ones: the
        // full one points to bufferViews (moved like any other) and to meshes
        // and materials by index, never to an accessor; the ones for
        // the materials only the menu sets and for AudioLink point to
        // materials and to the full one's textures by index, and the one for
        // the high quality tier to the full one's textures by index and to
        // bufferViews of its own.
        static readonly string[] KnownExtensions = UnusedMorphTargets.KnownExtensions
            .Append(LilToon.LilToonFullContract.ExtensionName).Append(LilToon.LilToonFullContract.UnboundExtensionName)
            .Append(LilToon.LilToonFullContract.AudioLinkExtensionName).Append(LilToon.LilToonQualityContract.ExtensionName).ToArray();

        // Returns the input array itself when nothing changes. saved receives
        // how many bytes the file lost. menuMaterials holds, by node, the
        // materials the menu may put on that node's mesh (MenuMaterials): the
        // FX is written after this step, so the file does not tell them yet.
        // A negative index (no material, not written) is left out.
        // menuValues holds, by material, the values the menu may give its
        // float properties (MenuValues).
        internal static byte[] Apply(byte[] bytes, ICollection<string> warnings, out long saved,
            IReadOnlyDictionary<int, IReadOnlyCollection<int>> menuMaterials = null,
            IReadOnlyDictionary<int, IReadOnlyDictionary<string, IReadOnlyCollection<double>>> menuValues = null)
        {
            saved = 0;
            if (bytes == null) return bytes;
            var glb = GlbDocument.Read(bytes);
            var json = glb.Json;
            var unknown = new SortedSet<string>(StringComparer.Ordinal);
            UnusedMorphTargets.CollectUnknownExtensions(json, unknown, KnownExtensions);
            if (unknown.Count > 0)
            {
                warnings?.Add(string.Format(UnknownExtensionWarning, string.Join(", ", unknown)));
                return bytes;
            }
            if (!(json.TryGetValue("meshes", out var rawMeshes) && rawMeshes is List<object> meshes) || meshes.Count == 0) return bytes;
            if (!UnusedMorphTargets.StorageIsPlain(glb))
            {
                warnings?.Add(StorageWarning);
                return bytes;
            }
            var removed = RemoveColors(json, meshes, menuMaterials, menuValues);
            var replacedViews = PackAttribute(glb, "WEIGHTS_0", Quantize, UnsignedShort, normalized: true);
            replacedViews.UnionWith(PackAttribute(glb, "JOINTS_0", NarrowJoints, UnsignedByte, normalized: false));
            replacedViews.UnionWith(ShareZeroMorphs(glb, removed));
            replacedViews.UnionWith(PackIndices(glb));
            replacedViews.UnionWith(PackSparseIndices(glb));
            if (removed.Count == 0 && replacedViews.Count == 0) return bytes;
            UnusedMorphTargets.RemoveAccessors(glb, removed, replacedViews);
            var result = glb.Write();
            if (result.Length >= bytes.Length) return bytes;
            saved = bytes.Length - result.Length;
            return result;
        }

        // The line of the result list; null when nothing was saved.
        internal static string ResultLine(long saved) => saved <= 0 ? null :
            string.Format(CultureInfo.InvariantCulture, ExporterLocalization.T(ExportNoteText.VertexDataLightened), TexelDensity.Plan.Megabytes(saved));

        // The materials the FX's material slot targets may set, by node: the
        // rest and every key. Null without the FX.
        internal static Dictionary<int, IReadOnlyCollection<int>> MenuMaterials(AvatarAnimatorData data)
        {
            if (data == null) return null;
            var result = new Dictionary<int, HashSet<int>>();
            var slots = new Dictionary<int, HashSet<int>>();
            for (var t = 0; t < data.Targets.Count; t++)
            {
                var target = data.Targets[t];
                if (target.Property != "materialSlot") continue;
                if (!result.TryGetValue(target.Node, out var materials)) result[target.Node] = materials = new HashSet<int>();
                materials.Add((int)target.Rest);
                slots[t] = materials;
            }
            foreach (var clip in data.Clips)
                foreach (var track in clip.Tracks)
                    if (slots.TryGetValue(track.Target, out var materials))
                        foreach (var curve in track.Curves)
                            foreach (var key in curve.Keys) materials.Add((int)key.Value);
            return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyCollection<int>)pair.Value);
        }

        // The values the FX's materialFloat targets may give, by material and
        // property: the rest and every key. Null without the FX.
        internal static Dictionary<int, IReadOnlyDictionary<string, IReadOnlyCollection<double>>> MenuValues(AvatarAnimatorData data)
        {
            if (data == null) return null;
            var result = new Dictionary<int, Dictionary<string, HashSet<double>>>();
            var moved = new Dictionary<int, HashSet<double>>();
            for (var t = 0; t < data.Targets.Count; t++)
            {
                var target = data.Targets[t];
                if (target.Property != "materialFloat" || target.Name == null) continue;
                if (!result.TryGetValue(target.Material, out var properties)) result[target.Material] = properties = new Dictionary<string, HashSet<double>>(StringComparer.Ordinal);
                if (!properties.TryGetValue(target.Name, out var values)) properties[target.Name] = values = new HashSet<double>();
                values.Add(target.Rest);
                moved[t] = values;
            }
            foreach (var clip in data.Clips)
                foreach (var track in clip.Tracks)
                    if (moved.TryGetValue(track.Target, out var values))
                        foreach (var curve in track.Curves)
                            foreach (var key in curve.Keys) values.Add(key.Value);
            return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, IReadOnlyCollection<double>>)pair.Value
                .ToDictionary(entry => entry.Key, entry => (IReadOnlyCollection<double>)entry.Value, StringComparer.Ordinal));
        }

        // Takes COLOR_0 off every primitive of a mesh whose materials, and
        // those the menu may put on it, all leave it unread; the primitives
        // of a mesh share their attribute accessors. Returns the accessors
        // taken off.
        static HashSet<int> RemoveColors(Dictionary<string, object> json, List<object> meshes, IReadOnlyDictionary<int, IReadOnlyCollection<int>> menuMaterials,
            IReadOnlyDictionary<int, IReadOnlyDictionary<string, IReadOnlyCollection<double>>> menuValues)
        {
            var materials = List(json, "materials") ?? new List<object>();
            var records = new Dictionary<int, Dictionary<string, object>>();
            var extension = Object(Object(json, "extensions"), LilToon.LilToonFullContract.ExtensionName);
            foreach (var record in Objects(List(extension, "materials")))
                if (record.TryGetValue("materialIndex", out var raw) && Index(raw) is int index) records[index] = record;
            var removed = new HashSet<int>();
            IReadOnlyDictionary<string, IReadOnlyCollection<double>> Moved(int index) =>
                menuValues != null && menuValues.TryGetValue(index, out var values) ? values : null;
            bool Reads(int index) => ReadsVertexColor(materials[index] as Dictionary<string, object>, records.TryGetValue(index, out var record) ? record : null, Moved(index));
            // A material only the menu sets is drawn on a mesh the file does
            // not name; when one reads the colours, every mesh keeps them.
            var unbound = Object(Object(json, "extensions"), LilToon.LilToonFullContract.UnboundExtensionName);
            foreach (var record in Objects(List(unbound, "materials")))
                if (!(record.TryGetValue("materialIndex", out var raw) && Index(raw) is int index && index < materials.Count) ||
                    ReadsVertexColor(materials[index] as Dictionary<string, object>, record, Moved(index)))
                    return removed;
            // A node's mesh can show any material the menu sets on that node;
            // a negative one is an empty slot or one the file does not write.
            var swapped = new Dictionary<int, List<int>>();
            var nodes = List(json, "nodes") ?? new List<object>();
            if (menuMaterials != null)
                foreach (var pair in menuMaterials)
                    if (pair.Key >= 0 && pair.Key < nodes.Count && nodes[pair.Key] is Dictionary<string, object> node &&
                        node.TryGetValue("mesh", out var rawMesh) && Index(rawMesh) is int index)
                    {
                        if (!swapped.TryGetValue(index, out var list)) swapped[index] = list = new List<int>();
                        list.AddRange(pair.Value.Where(material => material >= 0));
                    }
            for (var m = 0; m < meshes.Count; m++)
            {
                if (!(meshes[m] is Dictionary<string, object> mesh)) continue;
                var primitives = Objects(List(mesh, "primitives")).ToList();
                if (!primitives.Any(p => Object(p, "attributes")?.ContainsKey("COLOR_0") == true)) continue;
                // A morph target of the colours would be left without them.
                if (primitives.Any(p => Objects(List(p, "targets")).Any(t => t.ContainsKey("COLOR_0")))) continue;
                if (primitives.Any(p => !(p.TryGetValue("material", out var raw) && Index(raw) is int index && index < materials.Count) || Reads(index)))
                    continue;
                if (swapped.TryGetValue(m, out var set) && set.Any(index => index >= materials.Count || Reads(index)))
                    continue;
                foreach (var primitive in primitives)
                {
                    var attributes = Object(primitive, "attributes");
                    if (attributes == null || !attributes.TryGetValue("COLOR_0", out var color)) continue;
                    removed.Add((int)Index(color));
                    attributes.Remove("COLOR_0");
                }
            }
            return removed;
        }

        // Whether the app reads COLOR_0 for a material. lilToon 2.3.4 reads it
        // for the outline width and direction (_OutlineVertexR2Width 1 or 2:
        // the outline passes, and the forward pass that hides a vertex of zero
        // width with _OutlineDeleteMesh) and for the fur direction
        // (_VertexColor2FurVector). lilToonMulti chooses its outline by
        // keyword, so any _OutlineVertexR2Width counts. A property the shader
        // does not declare is 0. A property the menu moves (moved, by name:
        // MenuValues) counts with every value it may take. The app's MToon
        // never reads COLOR_0; a material with neither (unlit, PBR) counts as
        // reading it even with a lilToon record, as does a primitive with no
        // material.
        internal static bool ReadsVertexColor(Dictionary<string, object> material, Dictionary<string, object> record,
            IReadOnlyDictionary<string, IReadOnlyCollection<double>> moved = null)
        {
            if (material == null) return true;
            if (Object(Object(material, "extensions"), "VRMC_materials_mtoon") == null) return true;
            if (record == null) return false;
            bool Set(string name) => Value(record, name) != 0 || moved != null && moved.TryGetValue(name, out var values) && values.Any(value => value != 0);
            if (Set("_VertexColor2FurVector")) return true;
            if (!Set("_OutlineVertexR2Width")) return false;
            if (Set("_OutlineDeleteMesh")) return true;
            if (!(record.TryGetValue("sourceShader", out var shader) && shader is string name) || name.IndexOf("lilToonMulti", StringComparison.Ordinal) >= 0) return true;
            if (!(record.TryGetValue("passes", out var raw) && raw is List<object> passes)) return true;
            return Objects(passes).Any(pass => pass.TryGetValue("name", out var passName) && passName is string text &&
                                                text.IndexOf("OUTLINE", StringComparison.Ordinal) >= 0 &&
                                                !(pass.TryGetValue("enabled", out var enabled) && enabled is bool on && !on));
        }

        // The first component of a recorded value: 0 when the record has no
        // such property, NaN when it cannot be read.
        static double Value(Dictionary<string, object> record, string name)
        {
            var entry = Objects(List(record, "values")).FirstOrDefault(value => value.TryGetValue("name", out var n) && n as string == name);
            if (entry == null) return 0;
            var components = List(entry, "value");
            return components != null && components.Count > 0 && Number(components[0]) is double number ? number : double.NaN;
        }

        // Rewrites each accessor that only the named vertex attribute uses,
        // and whose bufferView only it uses, into a new bufferView of
        // componentType with the bytes convert returns (null: left as is).
        // Returns the bufferViews it no longer uses.
        static HashSet<int> PackAttribute(GlbDocument glb, string name, Func<Dictionary<string, object>, Dictionary<string, object>, byte[], byte[]> convert,
            long componentType, bool normalized)
        {
            var json = glb.Json;
            var accessors = List(json, "accessors");
            var views = List(json, "bufferViews");
            var replaced = new HashSet<int>();
            if (accessors == null || views == null) return replaced;
            // An accessor counts only when every reference to it is this attribute.
            var attributeUses = new Dictionary<int, int>();
            foreach (var mesh in Objects(List(json, "meshes")))
                foreach (var primitive in Objects(List(mesh, "primitives")))
                    if (Object(primitive, "attributes") is Dictionary<string, object> attributes && attributes.TryGetValue(name, out var raw))
                        Count(attributeUses, (int)Index(raw));
            var uses = new Dictionary<int, int>();
            UnusedMorphTargets.ForEachAccessorReference(json, (owner, key) => Count(uses, (int)Index(owner[key])));
            var viewUses = new Dictionary<int, int>();
            UnusedMorphTargets.ForEachViewReference(json, (owner, key) => Count(viewUses, (int)Index(owner[key])));
            var payloads = new List<(Dictionary<string, object> Accessor, int View, int Data)>();
            // Values the export already shares between meshes keep sharing
            // their bytes, so the file never grows.
            var unique = new List<byte[]>();
            var seen = new Dictionary<byte[], int>(new SameBytes());
            foreach (var pair in attributeUses.OrderBy(pair => pair.Key))
            {
                var index = pair.Key;
                if (index >= accessors.Count || uses[index] != pair.Value || !(accessors[index] is Dictionary<string, object> accessor)) continue;
                if (!(accessor.TryGetValue("bufferView", out var rawView) && Index(rawView) is int view) || view >= views.Count || viewUses[view] != 1) continue;
                var data = convert(accessor, (Dictionary<string, object>)views[view], glb.Binary);
                if (data == null) continue;
                if (!seen.TryGetValue(data, out var at))
                {
                    at = unique.Count;
                    unique.Add(data);
                    seen.Add(data, at);
                }
                payloads.Add((accessor, view, at));
            }
            if (payloads.Count == 0) return replaced;
            var offsets = glb.AppendBinaryBatch(unique.ToArray());
            for (var i = 0; i < payloads.Count; i++)
            {
                var (accessor, view, at) = payloads[i];
                var old = (Dictionary<string, object>)views[view];
                var added = new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", (long)offsets[at] }, { "byteLength", (long)unique[at].Length } };
                if (old.TryGetValue("target", out var target)) added["target"] = target;
                views.Add(added);
                accessor["bufferView"] = (long)(views.Count - 1);
                if (accessor.ContainsKey("byteOffset")) accessor["byteOffset"] = 0L;
                accessor["componentType"] = componentType;
                if (normalized) accessor["normalized"] = true;
                replaced.Add(view);
            }
            return replaced;
        }

        // Rewrites each 32-bit index accessor that only primitive indices use,
        // whose bufferView only it uses and whose largest index is at most
        // 65534, into a new bufferView of unsigned shorts. 65535 is left out:
        // glTF reserves it (primitive restart). Returns the bufferViews it no
        // longer uses.
        static HashSet<int> PackIndices(GlbDocument glb)
        {
            var json = glb.Json;
            var accessors = List(json, "accessors");
            var views = List(json, "bufferViews");
            if (accessors == null || views == null) return new HashSet<int>();
            var indexUses = new Dictionary<int, int>();
            foreach (var mesh in Objects(List(json, "meshes")))
                foreach (var primitive in Objects(List(mesh, "primitives")))
                    if (primitive.TryGetValue("indices", out var raw) && Index(raw) is int index) Count(indexUses, index);
            var uses = new Dictionary<int, int>();
            UnusedMorphTargets.ForEachAccessorReference(json, (owner, key) => Count(uses, (int)Index(owner[key])));
            var viewUses = ViewUses(json);
            var payloads = new List<(Dictionary<string, object> Owner, int View, byte[] Data)>();
            foreach (var pair in indexUses.OrderBy(pair => pair.Key))
            {
                var index = pair.Key;
                if (index >= accessors.Count || uses[index] != pair.Value || !(accessors[index] is Dictionary<string, object> accessor)) continue;
                if (accessor.ContainsKey("sparse") || !(accessor.TryGetValue("type", out var shape) && shape as string == "SCALAR")) continue;
                if (!(accessor.TryGetValue("bufferView", out var rawView) && Index(rawView) is int view) || view >= views.Count || viewUses[view] != 1) continue;
                var bufferView = (Dictionary<string, object>)views[view];
                if (bufferView.TryGetValue("byteStride", out var stride) && Index(stride) != 4) continue;
                var offset = accessor.TryGetValue("byteOffset", out var rawOffset) ? Index(rawOffset) ?? -1 : 0;
                if (!(accessor.TryGetValue("count", out var rawCount) && Index(rawCount) is int count) || count == 0) continue;
                var data = Narrow(accessor, glb.Binary, Offset(bufferView), offset, count, Index(bufferView["byteLength"]) ?? 0, MaximumDrawIndex);
                if (data != null) payloads.Add((accessor, view, data));
            }
            return Replace(glb, payloads, keepTarget: true);
        }

        // Rewrites the 32-bit indices of each sparse accessor (UniVRM writes
        // morph targets sparse) as unsigned shorts when every index is at most
        // 65535 and nothing else uses their bufferView. Only sparse.indices
        // changes; the values and the accessor's own componentType stay.
        static HashSet<int> PackSparseIndices(GlbDocument glb)
        {
            var json = glb.Json;
            var accessors = List(json, "accessors");
            var views = List(json, "bufferViews");
            if (accessors == null || views == null) return new HashSet<int>();
            var viewUses = ViewUses(json);
            var payloads = new List<(Dictionary<string, object> Owner, int View, byte[] Data)>();
            foreach (var accessor in Objects(accessors))
            {
                var sparse = Object(accessor, "sparse");
                var indices = Object(sparse, "indices");
                if (indices == null || !(sparse.TryGetValue("count", out var rawCount) && Index(rawCount) is int count) || count == 0) continue;
                if (!(indices.TryGetValue("bufferView", out var rawView) && Index(rawView) is int view) || view >= views.Count || viewUses[view] != 1) continue;
                var bufferView = (Dictionary<string, object>)views[view];
                if (bufferView.ContainsKey("byteStride")) continue;
                var offset = indices.TryGetValue("byteOffset", out var rawOffset) ? Index(rawOffset) ?? -1 : 0;
                var data = Narrow(indices, glb.Binary, Offset(bufferView), offset, count, Index(bufferView["byteLength"]) ?? 0, ushort.MaxValue);
                if (data != null) payloads.Add((indices, view, data));
            }
            return Replace(glb, payloads, keepTarget: false);
        }

        // The largest draw index an unsigned short accessor may hold.
        internal const int MaximumDrawIndex = ushort.MaxValue - 1;

        // count tightly packed 32-bit values as unsigned shorts, or null when
        // owner's componentType is not UNSIGNED_INT, the values do not lie
        // inside the view, or one is above limit.
        internal static byte[] Narrow(Dictionary<string, object> owner, byte[] binary, int viewOffset, int offset, int count, int viewLength, int limit)
        {
            if (!(owner.TryGetValue("componentType", out var type) && Number(type) == UnsignedInt)) return null;
            if (offset < 0 || offset % 4 != 0 || offset + (long)count * 4 > viewLength) return null;
            var start = viewOffset + offset;
            var result = new byte[checked(count * 2)];
            for (var i = 0; i < count; i++)
            {
                var value = BitConverter.ToUInt32(binary, start + i * 4);
                if (value > limit) return null;
                result[i * 2] = (byte)value;
                result[i * 2 + 1] = (byte)(value >> 8);
            }
            return result;
        }

        // Every reference to each bufferView: accessors, sparse indices and
        // values, images and the lilToon extension.
        static Dictionary<int, int> ViewUses(Dictionary<string, object> json)
        {
            var viewUses = new Dictionary<int, int>();
            UnusedMorphTargets.ForEachViewReference(json, (owner, key) => Count(viewUses, (int)Index(owner[key])));
            return viewUses;
        }

        // Writes each payload to a new bufferView, points its owner (an
        // accessor or sparse.indices) there as unsigned shorts and returns the
        // bufferViews it replaced. A new view of draw indices keeps the old
        // target; one of sparse indices must have none.
        static HashSet<int> Replace(GlbDocument glb, List<(Dictionary<string, object> Owner, int View, byte[] Data)> payloads, bool keepTarget)
        {
            var replaced = new HashSet<int>();
            if (payloads.Count == 0) return replaced;
            var views = List(glb.Json, "bufferViews");
            var offsets = glb.AppendBinaryBatch(payloads.Select(p => p.Data).ToArray());
            for (var i = 0; i < payloads.Count; i++)
            {
                var (owner, view, data) = payloads[i];
                var old = (Dictionary<string, object>)views[view];
                var added = new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", (long)offsets[i] }, { "byteLength", (long)data.Length } };
                if (keepTarget && old.TryGetValue("target", out var target)) added["target"] = target;
                views.Add(added);
                owner["bufferView"] = (long)(views.Count - 1);
                if (owner.ContainsKey("byteOffset")) owner["byteOffset"] = 0L;
                owner["componentType"] = UnsignedShort;
                replaced.Add(view);
            }
            return replaced;
        }

        // The weights as unsigned shorts, or null when the accessor is not a
        // plain float VEC4 one or a vertex's weights are not ones that add up
        // to 1. Each weight is rounded to 1/65535 and what is left over goes to
        // the largest, so a vertex adds up to exactly 65535. A zero stays zero.
        internal static byte[] Quantize(Dictionary<string, object> accessor, Dictionary<string, object> view, byte[] binary)
        {
            if (!(accessor.TryGetValue("componentType", out var type) && Number(type) == Float) ||
                !(accessor.TryGetValue("type", out var shape) && shape as string == "VEC4")) return null;
            if (accessor.ContainsKey("sparse") || accessor.ContainsKey("min") || accessor.ContainsKey("max")) return null;
            if (accessor.TryGetValue("normalized", out var normalized) && !(normalized is bool flag && !flag)) return null;
            if (!(accessor.TryGetValue("count", out var rawCount) && Index(rawCount) is int count) || count == 0) return null;
            var stride = view.TryGetValue("byteStride", out var rawStride) ? Index(rawStride) ?? 0 : 16;
            var offset = accessor.TryGetValue("byteOffset", out var rawOffset) ? Index(rawOffset) ?? -1 : 0;
            // StorageIsPlain checked that the view lies inside the binary chunk.
            if (stride < 16 || offset < 0 || offset + (long)stride * (count - 1) + 16 > Index(view["byteLength"])) return null;
            var start = Offset(view) + offset;
            var result = new byte[checked(count * 8)];
            var weights = new double[4];
            var values = new int[4];
            for (var v = 0; v < count; v++)
            {
                var sum = 0;
                var largest = 0;
                for (var c = 0; c < 4; c++)
                {
                    var weight = (double)BitConverter.ToSingle(binary, start + v * stride + c * 4);
                    if (double.IsNaN(weight) || weight < 0 || weight > 1.0001) return null;
                    weights[c] = weight;
                    values[c] = (int)Math.Round(Math.Min(weight, 1) * ushort.MaxValue, MidpointRounding.AwayFromZero);
                    sum += values[c];
                    if (weight > weights[largest]) largest = c;
                }
                if (weights[largest] > 0)
                {
                    // Rounding four weights is off by 2 at most; more means
                    // they do not add up to 1.
                    var rest = ushort.MaxValue - sum;
                    if (Math.Abs(rest) > 2) return null;
                    values[largest] += rest;
                }
                for (var c = 0; c < 4; c++)
                {
                    result[v * 8 + c * 2] = (byte)values[c];
                    result[v * 8 + c * 2 + 1] = (byte)(values[c] >> 8);
                }
            }
            return result;
        }

        // The joint numbers as bytes, or null when the accessor is not a plain
        // unsigned short VEC4 one or a number is above 255.
        internal static byte[] NarrowJoints(Dictionary<string, object> accessor, Dictionary<string, object> view, byte[] binary)
        {
            if (!(accessor.TryGetValue("componentType", out var type) && Number(type) == UnsignedShort) ||
                !(accessor.TryGetValue("type", out var shape) && shape as string == "VEC4")) return null;
            if (accessor.ContainsKey("sparse") || accessor.ContainsKey("min") || accessor.ContainsKey("max")) return null;
            if (accessor.TryGetValue("normalized", out var normalized) && !(normalized is bool flag && !flag)) return null;
            if (!(accessor.TryGetValue("count", out var rawCount) && Index(rawCount) is int count) || count == 0) return null;
            var stride = view.TryGetValue("byteStride", out var rawStride) ? Index(rawStride) ?? 0 : 8;
            var offset = accessor.TryGetValue("byteOffset", out var rawOffset) ? Index(rawOffset) ?? -1 : 0;
            if (stride < 8 || offset < 0 || offset + (long)stride * (count - 1) + 8 > Index(view["byteLength"])) return null;
            var start = Offset(view) + offset;
            var result = new byte[checked(count * 4)];
            for (var v = 0; v < count; v++)
                for (var c = 0; c < 4; c++)
                {
                    var at = start + v * stride + c * 2;
                    if (binary[at + 1] != 0) return null;
                    result[v * 4 + c] = binary[at];
                }
            return result;
        }

        // The morph target attributes that are zero at every vertex (a shape
        // that moves no vertex of its mesh, or does not turn its normals) all
        // read one run of zeros, as long as the longest of them. The ones that
        // are alike share one accessor; the others go to removed. The targets,
        // their order, names and counts stay. An accessor without a bufferView
        // reads as zeros too, but some readers refuse the whole file for it.
        // Returns the bufferViews they no longer use.
        static HashSet<int> ShareZeroMorphs(GlbDocument glb, HashSet<int> removed)
        {
            var json = glb.Json;
            var accessors = List(json, "accessors");
            var views = List(json, "bufferViews");
            var replaced = new HashSet<int>();
            if (accessors == null || views == null) return replaced;
            var targets = Objects(List(json, "meshes")).SelectMany(mesh => Objects(List(mesh, "primitives")))
                .SelectMany(primitive => Objects(List(primitive, "targets"))).ToList();
            var morphUses = new Dictionary<int, int>();
            foreach (var target in targets)
                foreach (var raw in target.Values) Count(morphUses, (int)Index(raw));
            var uses = new Dictionary<int, int>();
            UnusedMorphTargets.ForEachAccessorReference(json, (owner, key) => Count(uses, (int)Index(owner[key])));
            var zeros = new List<(int Index, Dictionary<string, object> Accessor)>();
            foreach (var pair in morphUses.OrderBy(pair => pair.Key))
            {
                var index = pair.Key;
                if (index >= accessors.Count || uses[index] != pair.Value || !(accessors[index] is Dictionary<string, object> accessor)) continue;
                if (!(accessor.TryGetValue("bufferView", out var rawView) && Index(rawView) is int view) || view >= views.Count) continue;
                if (!AllZero(accessor, (Dictionary<string, object>)views[view], glb.Binary)) continue;
                replaced.Add(view);
                zeros.Add((index, accessor));
            }
            if (zeros.Count == 0) return replaced;
            var run = new byte[checked(zeros.Max(zero => (int)Index(zero.Accessor["count"])) * 12)];
            // glTF asks for a byteStride where accessors share a bufferView.
            views.Add(new Dictionary<string, object>
            {
                { "buffer", 0L }, { "byteOffset", (long)glb.AppendBinaryBatch(new[] { run })[0] }, { "byteLength", (long)run.Length }, { "byteStride", 12L }
            });
            var first = new Dictionary<string, int>(StringComparer.Ordinal);
            var shared = new Dictionary<int, int>();
            foreach (var (index, accessor) in zeros)
            {
                accessor["bufferView"] = (long)(views.Count - 1);
                accessor.Remove("byteOffset");
                var alike = JsonDom.Serialize(accessor);
                if (!first.TryGetValue(alike, out var kept)) { first.Add(alike, index); continue; }
                shared[index] = kept;
                removed.Add(index);
            }
            foreach (var target in targets)
                foreach (var key in target.Keys.ToList())
                    if (shared.TryGetValue((int)Index(target[key]), out var kept)) target[key] = (long)kept;
            return replaced;
        }

        // Whether a plain float VEC3 accessor holds nothing but zeros. Minus
        // zero counts: the axis the export turns around writes it, and adding
        // it to a vertex moves nothing either.
        static bool AllZero(Dictionary<string, object> accessor, Dictionary<string, object> view, byte[] binary)
        {
            if (!(accessor.TryGetValue("componentType", out var type) && Number(type) == Float) ||
                !(accessor.TryGetValue("type", out var shape) && shape as string == "VEC3") || accessor.ContainsKey("sparse")) return false;
            if (!(accessor.TryGetValue("count", out var rawCount) && Index(rawCount) is int count) || count == 0) return false;
            var stride = view.TryGetValue("byteStride", out var rawStride) ? Index(rawStride) ?? 0 : 12;
            var offset = accessor.TryGetValue("byteOffset", out var rawOffset) ? Index(rawOffset) ?? -1 : 0;
            if (stride < 12 || offset < 0 || offset + (long)stride * (count - 1) + 12 > Index(view["byteLength"])) return false;
            var start = Offset(view) + offset;
            for (var v = 0; v < count; v++)
                for (var c = 0; c < 3; c++)
                    if (BitConverter.ToSingle(binary, start + v * stride + c * 4) != 0) return false;
            return true;
        }

        sealed class SameBytes : IEqualityComparer<byte[]>
        {
            public bool Equals(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

            public int GetHashCode(byte[] bytes)
            {
                var hash = unchecked((int)2166136261);
                foreach (var b in bytes) hash = unchecked((hash ^ b) * 16777619);
                return hash;
            }
        }

        static void Count(Dictionary<int, int> counts, int index) => counts[index] = counts.TryGetValue(index, out var count) ? count + 1 : 1;

        static int Offset(Dictionary<string, object> view) =>
            view.TryGetValue("byteOffset", out var raw) && Index(raw) is int offset ? offset : 0;

        static double? Number(object value)
        {
            if (value is long l) return l;
            if (value is int i) return i;
            if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)) return d;
            return null;
        }

        static int? Index(object value)
        {
            if (value is long l && l >= 0 && l <= int.MaxValue) return (int)l;
            if (value is int i && i >= 0) return i;
            if (value is double d && d >= 0 && d <= int.MaxValue && d == Math.Floor(d)) return (int)d;
            return null;
        }

        static Dictionary<string, object> Object(Dictionary<string, object> owner, string key) =>
            owner != null && owner.TryGetValue(key, out var value) ? value as Dictionary<string, object> : null;

        static List<object> List(Dictionary<string, object> owner, string key) =>
            owner != null && owner.TryGetValue(key, out var value) ? value as List<object> : null;

        static IEnumerable<Dictionary<string, object>> Objects(List<object> list) =>
            list?.OfType<Dictionary<string, object>>() ?? Enumerable.Empty<Dictionary<string, object>>();
    }
}
