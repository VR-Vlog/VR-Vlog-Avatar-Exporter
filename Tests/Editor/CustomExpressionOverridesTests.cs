using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using VRVlog.Expressions;

namespace VRVlog.LilToonExporter.Tests
{
    // CustomExpressionOverrides: a menu face blocks blink and gaze only when it
    // moves the vertices the Blink presets move, and the mouth only when it
    // moves those the visemes move. Switches and overlays block nothing.
    public sealed class CustomExpressionOverridesTests
    {
        // Face mesh (node 0, 10 vertices): 0-1 eyelids, 5-6 mouth, 8-9 body.
        const int Blink = 0, Aa = 1, EyeSmile = 2, MouthSmile = 3, BodyShrink = 4, Brow = 5, EyeTrace = 6, Still = 7;
        static readonly int[][] FaceTargets =
        {
            new[] { 0, 1 }, new[] { 5, 6 }, new[] { 0, 2 }, new[] { 5 }, new[] { 8, 9 }, new[] { 3 }, new[] { 1 }, new int[0],
        };
        static readonly float[] FaceLengths = { 1, 1, .8f, .6f, 2, .5f, .01f, 0 };

        static readonly string[] Generated = { "Toggle_A", "Toggle_B", "Eyes_A", "Mouth_A", "Face_A", "Overlay_A", "Animated_A", "Trace_A" };

        [TestCase(false)]
        [TestCase(true)]
        public void EachMenuFaceBlocksOnlyThePartsItMoves(bool sparseBlink)
        {
            var result = Decide(Build(sparseBlink, withBlink: true, withMouth: true), Generated);
            Assert.That(Overrides(result, "Toggle_A"), Is.EqualTo(("none", "none", "none")), "An outfit switch on its own mesh.");
            Assert.That(Overrides(result, "Toggle_B"), Is.EqualTo(("none", "none", "none")), "A body shape on the face mesh away from the eyes and mouth.");
            Assert.That(Overrides(result, "Overlay_A"), Is.EqualTo(("none", "none", "none")), "A brow overlay moves neither part.");
            Assert.That(Overrides(result, "Eyes_A"), Is.EqualTo(("block", "block", "none")), "An eye face keeps lip sync.");
            Assert.That(Overrides(result, "Mouth_A"), Is.EqualTo(("none", "none", "block")), "A mouth face keeps blinking.");
            Assert.That(Overrides(result, "Face_A"), Is.EqualTo(("block", "block", "block")));
            Assert.That(Overrides(result, "Animated_A"), Is.EqualTo(("block", "block", "none")), "Its animation closes the eyes.");
            Assert.That(Overrides(result, "Trace_A"), Is.EqualTo(("none", "none", "none")), "Under 5% of the blink's movement is not the eyes.");
            Assert.That(Overrides(result, "Authored_A"), Is.EqualTo(("block", "block", "block")), "A custom expression the menu did not write is kept.");
        }

        [Test]
        public void APartWithoutItsPresetsKeepsWhatTheMenuWrote()
        {
            foreach (var stillBlink in new[] { false, true })
            {
                // With the blink off, the blink preset binds a morph that moves nothing.
                var result = Decide(Build(false, withBlink: stillBlink, withMouth: true, stillBlink: stillBlink), Generated);
                Assert.That(Overrides(result, "Toggle_A"), Is.EqualTo(("block", "block", "none")), "Still blink: " + stillBlink);
                Assert.That(Overrides(result, "Eyes_A"), Is.EqualTo(("block", "block", "none")), "Still blink: " + stillBlink);
                Assert.That(Overrides(result, "Mouth_A"), Is.EqualTo(("block", "block", "block")), "Still blink: " + stillBlink);
            }
            var unchanged = Build(false, withBlink: false, withMouth: false);
            Assert.That(CustomExpressionOverrides.Apply(unchanged, Generated), Is.SameAs(unchanged), "Without blink and visemes the file stays as it is.");
        }

        static Dictionary<string, object> Decide(byte[] bytes, IEnumerable<string> names) =>
            GlbDocument.Read(CustomExpressionOverrides.Apply(bytes, names)).Json;

        static (string Blink, string LookAt, string Mouth) Overrides(Dictionary<string, object> json, string name)
        {
            var custom = (Dictionary<string, object>)Path(json, "extensions", "VRMC_vrm", "expressions", "custom");
            var expression = (Dictionary<string, object>)custom[name];
            return ((string)expression["overrideBlink"], (string)expression["overrideLookAt"], (string)expression["overrideMouth"]);
        }

        static object Path(Dictionary<string, object> json, params string[] keys) =>
            keys.Aggregate((object)json, (value, key) => ((Dictionary<string, object>)value)[key]);

        // Two meshes: the face (node 0) with the targets above, and an outfit
        // (node 1, 4 vertices) with one target that moves every vertex.
        static byte[] Build(bool sparseBlink, bool withBlink, bool withMouth, bool stillBlink = false)
        {
            var binary = new List<byte>();
            var accessors = new List<object>();
            var views = new List<object>();
            int View(IEnumerable<byte> bytes, long stride = 0)
            {
                var data = bytes.ToArray();
                var view = new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = (long)binary.Count, ["byteLength"] = (long)data.Length };
                if (stride > 0) view["byteStride"] = stride;
                views.Add(view);
                binary.AddRange(data);
                while (binary.Count % 4 != 0) binary.Add(0);
                return views.Count - 1;
            }
            IEnumerable<byte> Floats(IEnumerable<float> values) => values.SelectMany(BitConverter.GetBytes);
            // As UniVRM writes them: a strided view, here behind one padding vertex.
            int Dense(float[] lengths)
            {
                accessors.Add(new Dictionary<string, object>
                {
                    ["bufferView"] = (long)View(Floats(new[] { 9f, 9f, 9f }.Concat(lengths.SelectMany(length => new[] { 0f, length, 0f }))), 12),
                    ["byteOffset"] = 12L, ["componentType"] = 5126L, ["count"] = (long)lengths.Length, ["type"] = "VEC3"
                });
                return accessors.Count - 1;
            }
            int Sparse(float[] lengths)
            {
                var moved = Enumerable.Range(0, lengths.Length).Where(v => lengths[v] != 0).ToArray();
                accessors.Add(new Dictionary<string, object>
                {
                    ["componentType"] = 5126L, ["count"] = (long)lengths.Length, ["type"] = "VEC3",
                    ["sparse"] = new Dictionary<string, object>
                    {
                        ["count"] = (long)moved.Length,
                        ["indices"] = new Dictionary<string, object> { ["bufferView"] = (long)View(moved.SelectMany(v => BitConverter.GetBytes((uint)v))), ["componentType"] = 5125L },
                        ["values"] = new Dictionary<string, object> { ["bufferView"] = (long)View(Floats(moved.SelectMany(v => new[] { lengths[v], 0f, 0f }))) },
                    }
                });
                return accessors.Count - 1;
            }
            float[] Lengths(int count, int[] vertices, float length) =>
                Enumerable.Range(0, count).Select(v => vertices.Contains(v) ? length : 0f).ToArray();

            var faceTargets = FaceTargets.Select((vertices, target) => (object)new Dictionary<string, object>
            {
                ["POSITION"] = (long)(target == Blink && sparseBlink ? Sparse(Lengths(10, vertices, FaceLengths[target])) : Dense(Lengths(10, vertices, FaceLengths[target])))
            }).ToList();
            var outfitTargets = new List<object> { new Dictionary<string, object> { ["POSITION"] = (long)Dense(Lengths(4, new[] { 0, 1, 2, 3 }, 1)) } };
            // The face has two materials sharing one vertex buffer and its targets.
            Dictionary<string, object> Mesh(int vertices, List<object> targets, int materials)
            {
                var position = (long)Dense(new float[vertices]);
                return new Dictionary<string, object>
                {
                    ["primitives"] = Enumerable.Range(0, materials).Select(_ => (object)new Dictionary<string, object>
                    {
                        ["attributes"] = new Dictionary<string, object> { ["POSITION"] = position }, ["targets"] = targets
                    }).ToList()
                };
            }
            var meshes = new List<object> { Mesh(10, faceTargets, 2), Mesh(4, outfitTargets, 1) };

            Dictionary<string, object> Bind(long node, long index, double weight = 1) =>
                new Dictionary<string, object> { ["node"] = node, ["index"] = index, ["weight"] = weight };
            Dictionary<string, object> Face(params Dictionary<string, object>[] binds) => new Dictionary<string, object>
            {
                ["morphTargetBinds"] = binds.Cast<object>().ToList(), ["isBinary"] = true,
                ["overrideBlink"] = "block", ["overrideMouth"] = "block", ["overrideLookAt"] = "block"
            };
            var presets = new Dictionary<string, object>();
            if (withBlink) presets["blink"] = new Dictionary<string, object> { ["morphTargetBinds"] = new List<object> { Bind(0, stillBlink ? Still : Blink) } };
            if (withMouth) presets["aa"] = new Dictionary<string, object> { ["morphTargetBinds"] = new List<object> { Bind(0, Aa) } };
            var custom = new Dictionary<string, object>
            {
                ["Toggle_A"] = Face(Bind(1, 0)),
                ["Toggle_B"] = Face(Bind(0, BodyShrink)),
                ["Eyes_A"] = Face(Bind(0, EyeSmile)),
                ["Mouth_A"] = Face(Bind(0, MouthSmile, .5)),
                ["Face_A"] = Face(Bind(0, EyeSmile), Bind(0, MouthSmile)),
                ["Overlay_A"] = Face(Bind(0, Brow), Bind(1, 0)),
                // A zero marker; the animation moves the eyelids.
                ["Animated_A"] = Face(Bind(0, BodyShrink, 0)),
                ["Trace_A"] = Face(Bind(0, EyeTrace)),
                ["Authored_A"] = Face(Bind(1, 0)),
            };
            var animation = new ExpressionAnimationData { Expression = "Animated_A", Duration = 1 };
            var curve = new ExpressionAnimationData.Curve();
            curve.Keys.Add(new ExpressionAnimationData.Key { Time = 0, Value = 0 });
            curve.Keys.Add(new ExpressionAnimationData.Key { Time = 1, Value = 1 });
            var channel = new ExpressionAnimationData.Channel { Curve = curve };
            channel.Points.Add(new ExpressionAnimationData.Point { Value = 0 });
            channel.Points.Add(new ExpressionAnimationData.Point { Value = 1, Morph = new ExpressionAnimationData.MorphReference { Node = 0, Index = Blink } });
            animation.Channels.Add(channel);
            var document = new ExpressionAnimationDocument();
            foreach (var name in Generated) document.Expressions.Add(new ExpressionSource { Expression = name, Source = ExpressionSource.Menu });
            document.Animations.Add(animation);

            var json = new Dictionary<string, object>
            {
                ["asset"] = new Dictionary<string, object> { ["version"] = "2.0" },
                ["buffers"] = new List<object> { new Dictionary<string, object> { ["byteLength"] = (long)binary.Count } },
                ["bufferViews"] = views, ["accessors"] = accessors, ["meshes"] = meshes,
                ["nodes"] = new List<object> { new Dictionary<string, object> { ["mesh"] = 0L }, new Dictionary<string, object> { ["mesh"] = 1L } },
                ["extensions"] = new Dictionary<string, object>
                {
                    ["VRMC_vrm"] = new Dictionary<string, object> { ["expressions"] = new Dictionary<string, object> { ["preset"] = presets, ["custom"] = custom } },
                    [ExpressionAnimationData.Extension] = ExpressionAnimationData.WriteDocument(document),
                },
            };
            return GlbDocument.Create(json, binary.ToArray()).Write();
        }
    }
}
