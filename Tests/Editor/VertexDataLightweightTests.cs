using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRVlog.LilToonExporter.Vendor.UniGLTF;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using VRVlog.AvatarAnimator;
using VRVlog.Expressions;
using F = VRVlog.LilToon.LilToonFullContract;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // 自動で軽量化する: vertex colours no material reads are left out, bone
    // weights are written as normalized unsigned shorts, and draw and morph
    // indices that fit are written as unsigned shorts.
    public sealed class VertexDataLightweightTests
    {
        const int Vertices = 3;

        // The lilToon record decides: the outline width from the colours with an
        // outline pass drawn, the vertex hidden by _OutlineDeleteMesh, or the fur
        // direction. lilToonMulti and a record without passes count as reading.
        [TestCase("Hidden/lilToonOutline", 0f, 0f, 0f, true, false)]
        [TestCase("Hidden/lilToonOutline", 1f, 0f, 0f, true, true)]
        [TestCase("Hidden/lilToonOutline", 2f, 0f, 0f, true, true)]
        [TestCase("Hidden/lilToonOutline", 1f, 0f, 0f, false, false)]
        [TestCase("Hidden/lilToonOutline", 1f, 1f, 0f, false, true)]
        [TestCase("Hidden/lilToonFur", 0f, 0f, 1f, true, true)]
        [TestCase("Hidden/lilToonFur", 0f, 0f, 0f, true, false)]
        [TestCase("_lil/lilToonMulti", 1f, 0f, 0f, false, true)]
        [TestCase("lilToon", 0f, 0f, 0f, true, false)]
        public void TheRecordTellsWhetherTheColoursAreRead(string shader, float width, float deleteMesh, float fur, bool outlineDrawn, bool reads)
        {
            var record = Record(shader, width, deleteMesh, fur, outlineDrawn);
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), record), Is.EqualTo(reads));
        }

        // Only MToon is known never to read them, with or without a lilToon record; a
        // missing record field or an unreadable value counts as reading.
        [Test]
        public void AnythingNotKnownCountsAsReading()
        {
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), null), Is.False);
            Assert.That(VertexDataLightweight.ReadsVertexColor(new Dictionary<string, object> { { "name", "unlit" } }, null), Is.True);
            Assert.That(VertexDataLightweight.ReadsVertexColor(null, null), Is.True);
            Assert.That(VertexDataLightweight.ReadsVertexColor(new Dictionary<string, object> { { "name", "unlit" } }, Record("lilToon", 0, 0, 0, true)), Is.True);
            var withoutPasses = Record("Hidden/lilToonOutline", 1, 0, 0, false);
            withoutPasses.Remove("passes");
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), withoutPasses), Is.True);
            var withoutShader = Record("Hidden/lilToonOutline", 1, 0, 0, false);
            withoutShader.Remove("sourceShader");
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), withoutShader), Is.True);
            var unreadable = Record("lilToon", 0, 0, 0, true);
            ((List<object>)unreadable["values"]).Add(new Dictionary<string, object> { { "name", "_VertexColor2FurVector" }, { "value", new List<object> { "x" } } });
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), unreadable), Is.True);
        }

        // A mesh keeps COLOR_0 on every primitive when one of its materials
        // reads it, and loses it on every primitive otherwise; the accessor and
        // bufferView go only when nothing else uses them.
        [TestCase(false, false, false)]
        [TestCase(true, false, true)]
        [TestCase(false, true, true)]
        public void AMeshLosesItsColoursOnlyWhenNoMaterialReadsThem(bool firstReads, bool secondReads, bool kept)
        {
            var source = Build(new[] { Record("Hidden/lilToonOutline", firstReads ? 1 : 0, 0, 0, true), Record("Hidden/lilToonOutline", secondReads ? 2 : 0, 0, 0, true) });
            var warnings = new List<string>();
            var result = VertexDataLightweight.Apply(source, warnings, out var saved);
            Assert.That(warnings, Is.Empty);
            Assert.That(saved, Is.EqualTo(source.Length - result.Length));
            Assert.That(saved, Is.GreaterThan(0), "The weights are packed either way.");
            var glb = Consistent(source, result);
            foreach (var primitive in AllPrimitives(glb))
                Assert.That(Attributes(primitive).ContainsKey("COLOR_0"), Is.EqualTo(kept));
            Assert.That(F.List(glb.Json, "accessors").Count, Is.EqualTo(kept ? 4 : 3));
        }

        // A colour accessor something else also uses stays with its bufferView.
        [Test]
        public void AColourAccessorAnotherMeshUsesStays()
        {
            var source = Build(new[] { Record("lilToon", 0, 0, 0, true), Record("Hidden/lilToonOutline", 1, 0, 0, true) }, splitMeshes: true);
            var result = VertexDataLightweight.Apply(source, null, out _);
            var glb = Consistent(source, result);
            var meshes = F.List(glb.Json, "meshes").Select(F.Object).ToList();
            Assert.That(Attributes(Primitives(meshes[0]).Single()).ContainsKey("COLOR_0"), Is.False);
            Assert.That(Attributes(Primitives(meshes[1]).Single()).ContainsKey("COLOR_0"), Is.True);
            Assert.That(F.List(glb.Json, "accessors").Count, Is.EqualTo(4));
        }

        // The menu may put material 1 on node 0, whose mesh draws material 0:
        // when material 1 reads the colours, mesh 0 keeps them too.
        [TestCase(false)]
        [TestCase(true)]
        public void AMaterialTheMenuSetsOnAnotherMeshCounts(bool readsColours)
        {
            var glb = GlbDocument.Read(Build(new[] { Record("lilToon", 0, 0, 0, true), Record("Hidden/lilToonOutline", readsColours ? 1 : 0, 0, 0, true) }, splitMeshes: true));
            glb.Json["nodes"] = new List<object> { new Dictionary<string, object> { { "mesh", 0L } }, new Dictionary<string, object> { { "mesh", 1L } } };
            var source = glb.Write();
            var menu = new Dictionary<int, IReadOnlyCollection<int>> { { 0, new[] { 0, 1, -1 } } };
            var result = VertexDataLightweight.Apply(source, null, out _, menu);
            var after = Consistent(source, result);
            foreach (var primitive in AllPrimitives(after))
                Assert.That(Attributes(primitive).ContainsKey("COLOR_0"), Is.EqualTo(readsColours));
        }

        // A value the menu moves counts with every value it may take: an
        // outline width or fur direction the menu turns on keeps the colours
        // a material at rest leaves unread.
        [TestCase("Hidden/lilToonOutline", "_OutlineVertexR2Width", new[] { 0d }, false)]
        [TestCase("Hidden/lilToonOutline", "_OutlineVertexR2Width", new[] { 0d, 1d }, true)]
        [TestCase("Hidden/lilToonOutline", "_OutlineDeleteMesh", new[] { 0d, 1d }, false)]
        [TestCase("Hidden/lilToonFur", "_VertexColor2FurVector", new[] { 0d, 1d }, true)]
        [TestCase("lilToon", "_OutlineVertexR2Width", new[] { 0d, 2d }, false)]
        public void AValueTheMenuMovesCountsWithEveryValue(string shader, string name, double[] values, bool reads)
        {
            var moved = new Dictionary<string, IReadOnlyCollection<double>> { { name, values } };
            Assert.That(VertexDataLightweight.ReadsVertexColor(MToonMaterial(), Record(shader, 0, 0, 0, true), moved), Is.EqualTo(reads));
        }

        // The menu may turn on the outline width of material 1, which reads no
        // colours at rest: the mesh drawing it keeps them.
        [TestCase(false)]
        [TestCase(true)]
        public void AMeshKeepsTheColoursAValueTheMenuMovesReads(bool widthMoves)
        {
            var source = Build(new[] { Record("lilToon", 0, 0, 0, true), Record("Hidden/lilToonOutline", 0, 0, 0, true) });
            var values = new Dictionary<int, IReadOnlyDictionary<string, IReadOnlyCollection<double>>>
            {
                { 1, new Dictionary<string, IReadOnlyCollection<double>> { { "_OutlineVertexR2Width", widthMoves ? new[] { 0d, 1d } : new[] { 0d } } } },
            };
            var result = VertexDataLightweight.Apply(source, null, out _, null, values);
            var after = Consistent(source, result);
            foreach (var primitive in AllPrimitives(after))
                Assert.That(Attributes(primitive).ContainsKey("COLOR_0"), Is.EqualTo(widthMoves));
        }

        // The rest and every key of each materialFloat target, by its material
        // and name; other targets add nothing.
        [Test]
        public void MenuValuesAreTheFloatTargetsRestAndKeys()
        {
            var data = new AvatarAnimatorData();
            data.Targets.Add(new AvatarAnimatorData.Target { Node = -1, Property = "materialFloat", Material = 2, Name = "_OutlineVertexR2Width", Rest = 0 });
            data.Targets.Add(new AvatarAnimatorData.Target { Node = 3, Property = "materialSlot", Slot = 0, Rest = 2 });
            var clip = new AvatarAnimatorData.Clip();
            foreach (var t in new[] { 0, 1 })
            {
                var track = new AvatarAnimatorData.Track { Target = t };
                var curve = new ExpressionAnimationData.Curve();
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = 0, Value = 1 });
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = 1, Value = 2 });
                track.Curves.Add(curve);
                clip.Tracks.Add(track);
            }
            data.Clips.Add(clip);
            var menu = VertexDataLightweight.MenuValues(data);
            Assert.That(menu.Keys, Is.EquivalentTo(new[] { 2 }));
            Assert.That(menu[2].Keys, Is.EquivalentTo(new[] { "_OutlineVertexR2Width" }));
            Assert.That(menu[2]["_OutlineVertexR2Width"], Is.EquivalentTo(new[] { 0d, 1d, 2d }));
            Assert.That(VertexDataLightweight.MenuValues(null), Is.Null);
        }

        // Through the export: an outline that reads no colours at rest, whose
        // width the menu sets from them, keeps the colours as authored; with
        // the width left alone they go.
        [TestCase(false)]
        [TestCase(true)]
        public void TheExportKeepsTheColoursAnOutlineTheMenuTurnsOnReads(bool menuMovesWidth)
        {
            if (VrcAvatar.ComponentType("VRCAvatarDescriptor") == null) Assert.Ignore("Install the real VRChat SDK.");
            var shader = OptionalTools.RequireShader("Hidden/lilToonOutline", "Install lilToon for the outline shader.");
            var folder = TempAssetFolder.Create("__VertexColorMenu_");
            var colors = new[] { new Color(0, 1, 1, 1), Color.white, new Color(.5f, 1, 1, 1) };
            var materials = new List<Material>();
            try
            {
                using var fixture = new AttachmentConnectionTests.Fixture();
                fixture.Mesh.colors = colors;
                foreach (var renderer in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    var material = new Material(shader) { name = renderer.name + " outline" };
                    material.SetFloat("_OutlineVertexR2Width", 0);
                    materials.Add(material);
                    renderer.sharedMaterials = new[] { material };
                }
                var fx = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(folder + "/FX.controller");
                fx.AddParameter("Outline", AnimatorControllerParameterType.Bool);
                var off = FxGraph.StartState(fx.layers[0].stateMachine, "Off");
                var clip = new AnimationClip { name = "Outline from colours" };
                foreach (var path in new[] { "Front", "Back" })
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer),
                        "material." + (menuMovesWidth ? "_OutlineVertexR2Width" : "_OutlineWidth")), AnimationCurve.Constant(0, 1, 1));
                AssetDatabase.AddObjectToAsset(clip, fx);
                FxGraph.Transition(off, FxGraph.State(fx.layers[0].stateMachine, "On", clip), "Outline", UnityEditor.Animations.AnimatorConditionMode.If, 0);
                var descriptor = fixture.Source.AddComponent(VrcAvatar.ComponentType("VRCAvatarDescriptor"));
                using (var data = new SerializedObject(descriptor))
                {
                    data.FindProperty("customizeAnimationLayers").boolValue = true;
                    var layers = data.FindProperty("baseAnimationLayers"); layers.arraySize = 1;
                    var layer = layers.GetArrayElementAtIndex(0); var type = layer.FindPropertyRelative("type");
                    type.enumValueIndex = Array.IndexOf(type.enumNames, "FX");
                    layer.FindPropertyRelative("isDefault").boolValue = false;
                    layer.FindPropertyRelative("animatorController").objectReferenceValue = fx;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                var warnings = new List<string>();
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Vertex colour menu", "Tests", exporterVersion: "tests", lilToonVersion: "2.3.4", warnings: warnings,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, autoLightweight: true);
                var glb = GlbDocument.Read(bytes);
                var primitives = AllPrimitives(glb).ToList();
                Assert.That(primitives, Is.Not.Empty);
                Assert.That(F.List(F.Object(F.Object(glb.Json["extensions"])[F.ExtensionName]), "materials"), Is.Not.Empty, "The lilToon records are written.");
                foreach (var primitive in primitives)
                    Assert.That(Attributes(primitive).ContainsKey("COLOR_0"), Is.EqualTo(menuMovesWidth), string.Join("\n", warnings));
            }
            finally
            {
                foreach (var material in materials) Object.DestroyImmediate(material);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // The rest and every key of each material slot target, by its node;
        // other targets add nothing.
        [Test]
        public void MenuMaterialsAreTheSlotTargetsRestAndKeys()
        {
            var data = new AvatarAnimatorData();
            data.Targets.Add(new AvatarAnimatorData.Target { Node = 3, Property = "materialSlot", Slot = 1, Rest = 2 });
            data.Targets.Add(new AvatarAnimatorData.Target { Node = 4, Property = "active", Rest = 1 });
            var clip = new AvatarAnimatorData.Clip();
            foreach (var t in new[] { 0, 1 })
            {
                var track = new AvatarAnimatorData.Track { Target = t };
                var curve = new ExpressionAnimationData.Curve();
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = 0, Value = 5 });
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = 1, Value = -1 });
                track.Curves.Add(curve);
                clip.Tracks.Add(track);
            }
            data.Clips.Add(clip);
            var menu = VertexDataLightweight.MenuMaterials(data);
            Assert.That(menu.Keys, Is.EquivalentTo(new[] { 3 }));
            Assert.That(menu[3], Is.EquivalentTo(new[] { 2, 5, -1 }));
            Assert.That(VertexDataLightweight.MenuMaterials(null), Is.Null);
        }

        // Each vertex adds up to exactly 65535, a zero stays zero, and each
        // weight is within 1/65535 of the float one when at most three are not
        // zero. With four the remainder put on the largest reaches 1.5/65535.
        [TestCase(1f, 0f, 0f, 0f)]
        [TestCase(.5f, .5f, 0f, 0f)]
        [TestCase(.3f, .7f, 0f, 0f)]
        [TestCase(1f / 3, 1f / 3, 1f / 3, 0f)]
        [TestCase(.1f, .2f, .3f, .4f)]
        [TestCase(.25f, .25f, .25f, .25f)]
        [TestCase(0f, 0f, 0f, 0f)]
        public void WeightsAddUpToExactly65535(float a, float b, float c, float d)
        {
            var weights = new[] { a, b, c, d };
            var packed = Quantize(weights);
            Assert.That(packed, Is.Not.Null);
            var values = Enumerable.Range(0, 4).Select(i => (int)BitConverter.ToUInt16(packed, i * 2)).ToArray();
            Assert.That(values.Sum(), Is.EqualTo(weights.All(w => w == 0) ? 0 : 65535));
            var bound = weights.Count(w => w > 0) <= 3 ? 1d : 1.5d;
            for (var i = 0; i < 4; i++)
            {
                if (weights[i] == 0) Assert.That(values[i], Is.Zero);
                Assert.That(values[i] / 65535d, Is.EqualTo((double)weights[i]).Within(bound / 65535 + 1e-6), i.ToString(CultureInfo.InvariantCulture));
            }
        }

        // Many random vertices of two or three bones stay within 1/65535.
        [Test]
        public void RandomWeightsRoundTripWithin1Over65535()
        {
            var random = new System.Random(549);
            for (var vertex = 0; vertex < 2000; vertex++)
            {
                var bones = 2 + vertex % 2;
                var raw = Enumerable.Range(0, bones).Select(_ => (float)random.NextDouble() + 1e-3f).ToArray();
                var total = raw.Sum();
                var weights = raw.Select(w => w / total).Concat(Enumerable.Repeat(0f, 4 - bones)).ToArray();
                var packed = Quantize(weights);
                var values = Enumerable.Range(0, 4).Select(i => (int)BitConverter.ToUInt16(packed, i * 2)).ToArray();
                Assert.That(values.Sum(), Is.EqualTo(65535));
                for (var i = 0; i < 4; i++)
                    Assert.That(values[i] / 65535d, Is.EqualTo((double)weights[i]).Within(1d / 65535 + 1e-6));
            }
        }

        // Weights that are not ones adding up to 1, or a float accessor with a
        // range, stay as they are.
        [Test]
        public void WeightsThatDoNotAddUpTo1StayFloat()
        {
            Assert.That(Quantize(new[] { .5f, 0f, 0f, 0f }), Is.Null);
            Assert.That(Quantize(new[] { 1.2f, -.2f, 0f, 0f }), Is.Null);
            Assert.That(Quantize(new[] { float.NaN, 1f, 0f, 0f }), Is.Null);
            var (accessor, view, binary) = WeightAccessor(new[] { 1f, 0f, 0f, 0f });
            accessor["max"] = new List<object> { 1d, 0d, 0d, 0d };
            Assert.That(VertexDataLightweight.Quantize(accessor, view, binary), Is.Null);
        }

        // Nothing to change returns the input array itself, and an extension
        // this step has not checked keeps the file with a Console message.
        [Test]
        public void AFileWithNothingToChangeOrAnUnknownExtensionIsKept()
        {
            var source = Build(new[] { Record("Hidden/lilToonOutline", 1, 0, 0, true), Record("lilToon", 0, 0, 0, true) }, weights: false);
            Assert.That(VertexDataLightweight.Apply(source, null, out var saved), Is.SameAs(source));
            Assert.That(saved, Is.Zero);
            var glb = GlbDocument.Read(Build(new[] { Record("lilToon", 0, 0, 0, true), Record("lilToon", 0, 0, 0, true) }));
            glb.Json["extensionsUsed"] = new List<object> { F.ExtensionName, "EXT_unknown" };
            var unknown = glb.Write();
            var warnings = new List<string>();
            Assert.That(VertexDataLightweight.Apply(unknown, warnings, out saved), Is.SameAs(unknown));
            Assert.That(saved, Is.Zero);
            Assert.That(warnings, Is.EqualTo(new[] { string.Format(VertexDataLightweight.UnknownExtensionWarning, "EXT_unknown") }));
        }

        // The extension for the materials only the menu sets does not keep
        // the file, and its record is written as it was. Its material is on
        // no primitive and has no record in the full extension; the menu can
        // put it on any mesh, so when it reads the colours every mesh keeps
        // them, while the weights are packed either way.
        [TestCase(false)]
        [TestCase(true)]
        public void TheExtensionForMaterialsOnlyTheMenuSetsDoesNotKeepTheFile(bool readsColours)
        {
            var glb = GlbDocument.Read(Build(new[] { Record("lilToon", 0, 0, 0, true), Record("lilToon", 0, 0, 0, true) }));
            F.List(glb.Json, "materials").Add(MToonMaterial());
            var record = Record("Hidden/lilToonOutline", readsColours ? 1 : 0, 0, 0, true);
            record["materialIndex"] = 2L;
            record["textures"] = new List<object>();
            F.Object(glb.Json["extensions"])[F.UnboundExtensionName] = new Dictionary<string, object> { { "schemaVersion", 1L }, { "materials", new List<object> { record } } };
            glb.Json["extensionsUsed"] = new List<object> { "VRMC_materials_mtoon", F.ExtensionName, F.UnboundExtensionName };
            var source = glb.Write();
            var warnings = new List<string>();
            var result = VertexDataLightweight.Apply(source, warnings, out var saved);
            Assert.That(warnings, Is.Empty);
            Assert.That(saved, Is.EqualTo(source.Length - result.Length).And.GreaterThan(0));
            var after = Consistent(source, result);
            foreach (var primitive in AllPrimitives(after))
                Assert.That(Attributes(primitive).ContainsKey("COLOR_0"), Is.EqualTo(readsColours));
            Assert.That(JsonDom.Serialize(F.Object(after.Json["extensions"])[F.UnboundExtensionName]),
                Is.EqualTo(JsonDom.Serialize(F.Object(glb.Json["extensions"])[F.UnboundExtensionName])));
        }

        // Through the exporter and back through the vendored importer. Off, the
        // file keeps the float weights and the colours and lists no line. On,
        // the weights load within 1/65535 of the source, the
        // colours go unless the outline width comes from them, the draw indices
        // are unsigned shorts, the joint numbers bytes, a tracking shape that
        // moves nothing loads as one that moves nothing, and the result list
        // has the line. The vendored importer fills missing colours with white, so the loaded
        // colours are compared only where the file keeps them.
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task TheExportPacksVertexDataOnlyWhenTheOptionIsOn(bool on, bool outlineWidthFromColours)
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Find(outlineWidthFromColours ? "Hidden/lilToonOutline" : "lilToon")) { name = "Vertex data material" };
            Vrm10Instance imported = null;
            try
            {
                if (outlineWidthFromColours) material.SetFloat("_OutlineVertexR2Width", 1);
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                // Enough vertices that the packed file is smaller even when the
                // colours stay. Each vertex has one or two weights.
                const int count = 30;
                var mesh = fixture.Mesh;
                var bindposes = mesh.bindposes;
                mesh.Clear();
                mesh.vertices = Enumerable.Range(0, count).Select(i => new Vector3(-.1f + i * .01f, 1.7f + i % 3 * .1f, .08f)).ToArray();
                mesh.triangles = Enumerable.Range(0, count).ToArray();
                mesh.uv = Enumerable.Range(0, count).Select(i => new Vector2(i / (float)count, i % 3 / 2f)).ToArray();
                mesh.normals = Enumerable.Repeat(Vector3.forward, count).ToArray();
                var colors = Enumerable.Range(0, count).Select(i => new Color(i / (float)count, .5f, .25f, 1 - i / (float)count)).ToArray();
                mesh.colors = colors;
                var source = Enumerable.Range(0, count).Select(i => i % 10 / 9f).ToArray();
                mesh.boneWeights = source.Select(w => new BoneWeight { boneIndex0 = 1, weight0 = w, boneIndex1 = 0, weight1 = 1 - w }).ToArray();
                mesh.bindposes = bindposes;
                var still = new Vector3[count];
                var opens = Enumerable.Range(0, count).Select(i => new Vector3(0, i % 2 * .01f, 0)).ToArray();
                mesh.AddBlendShapeFrame("jawLeft", 100, still, still, null);
                mesh.AddBlendShapeFrame("jawOpen", 100, opens, still, null);
                var warnings = new List<string>();
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Vertex data", "Tests", warnings: warnings,
                    exporterVersion: "tests", lilToonVersion: "2.3.4", blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None },
                    autoLightweight: on);
                var glb = GlbDocument.Read(bytes);
                var accessors = F.List(glb.Json, "accessors").Select(F.Object).ToList();
                var primitives = F.List(glb.Json, "meshes").Select(F.Object).SelectMany(Primitives).ToList();
                Assert.That(primitives, Is.Not.Empty);
                // The export may add a shape of its own to one of the meshes.
                foreach (var owner in F.List(glb.Json, "meshes").Select(F.Object))
                foreach (var primitive in Primitives(owner))
                {
                    var attributes = Attributes(primitive);
                    Assert.That(attributes.ContainsKey("COLOR_0"), Is.EqualTo(!on || outlineWidthFromColours));
                    var weights = accessors[F.Int(attributes, "WEIGHTS_0")];
                    Assert.That(F.Int(weights, "componentType"), Is.EqualTo(on ? 5123 : 5126));
                    Assert.That(weights.TryGetValue("normalized", out var normalized) && normalized is bool flag && flag, Is.EqualTo(on));
                    Assert.That(F.Int(accessors[F.Int(primitive, "indices")], "componentType"), Is.EqualTo(on ? 5123 : 5125));
                    Assert.That(F.Int(accessors[F.Int(attributes, "JOINTS_0")], "componentType"), Is.EqualTo(on ? 5121 : 5123));
                    var targets = F.List(primitive, "targets").Select(F.Object).ToList();
                    var shapes = F.List(F.Object((owner.TryGetValue("extras", out _) ? owner : primitive)["extras"]), "targetNames").Cast<string>().ToList();
                    Assert.That(targets.Count, Is.EqualTo(shapes.Count));
                    // Both empty attributes read the one run of zeros, which
                    // has a stride; the moving one does not.
                    var views = F.List(glb.Json, "bufferViews").Select(F.Object).ToList();
                    bool ReadsTheRun(string shape, string attribute)
                    {
                        var accessor = accessors[F.Int(targets[shapes.IndexOf(shape)], attribute)];
                        return accessor.ContainsKey("bufferView") && views[F.Int(accessor, "bufferView")].ContainsKey("byteStride");
                    }
                    Assert.That(ReadsTheRun("jawLeft", "POSITION"), Is.EqualTo(on));
                    Assert.That(ReadsTheRun("jawLeft", "NORMAL"), Is.EqualTo(on));
                    Assert.That(ReadsTheRun("jawOpen", "POSITION"), Is.False);
                }
                var prefix = ExportNoteText.VertexDataLightened.Substring(0, ExportNoteText.VertexDataLightened.IndexOf("{0}", StringComparison.Ordinal));
                Assert.That(warnings.Count(w => w.StartsWith(prefix, StringComparison.Ordinal)), Is.EqualTo(on ? 1 : 0));
                imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller());
                Assert.That(imported, Is.Not.Null);
                foreach (var skin in imported.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    var loadedMesh = skin.sharedMesh;
                    Assert.That(loadedMesh.vertexCount, Is.EqualTo(count), skin.name);
                    Assert.That(loadedMesh.triangles, Is.EqualTo(Enumerable.Range(0, count).ToArray()), skin.name);
                    if (!on || outlineWidthFromColours)
                        for (var v = 0; v < count; v++)
                            Assert.That(Vector4.Distance(loadedMesh.colors[v], colors[v]), Is.LessThan(1e-4f), skin.name + " " + v);
                    var deltas = new Vector3[count];
                    foreach (var (shape, expected) in new[] { ("jawLeft", still), ("jawOpen", opens) })
                    {
                        loadedMesh.GetBlendShapeFrameVertices(loadedMesh.GetBlendShapeIndex(shape), 0, deltas, null, null);
                        for (var v = 0; v < count; v++)
                            Assert.That(Vector3.Distance(deltas[v], expected[v]), Is.LessThan(1e-5f), skin.name + " " + shape + " " + v);
                    }
                    var loaded = loadedMesh.boneWeights;
                    for (var v = 0; v < count; v++)
                    {
                        // By bone: the importer may order a vertex's bones differently.
                        var got = new float[skin.bones.Length];
                        got[loaded[v].boneIndex0] += loaded[v].weight0; got[loaded[v].boneIndex1] += loaded[v].weight1;
                        got[loaded[v].boneIndex2] += loaded[v].weight2; got[loaded[v].boneIndex3] += loaded[v].weight3;
                        Assert.That(got[1], Is.EqualTo(source[v]).Within(1d / 65535 + 1e-6), skin.name + " " + v);
                        Assert.That(got[0], Is.EqualTo(1 - source[v]).Within(1d / 65535 + 1e-6), skin.name + " " + v);
                        Assert.That(got.Sum(), Is.EqualTo(1f).Within(1e-6));
                    }
                }
            }
            finally
            {
                if (imported != null) Object.DestroyImmediate(imported.gameObject);
                Object.DestroyImmediate(material);
            }
        }

        // Draw indices become unsigned shorts only when the largest is at most
        // 65534 (65535 is glTF's primitive restart). The values, min and max
        // and the target stay; an accessor offset into the view is read and
        // dropped.
        [TestCase(65534u, 0, true)]
        [TestCase(65534u, 8, true)]
        [TestCase(65535u, 0, false)]
        [TestCase(70000u, 0, false)]
        public void DrawIndicesBecomeUnsignedShortsOnlyUpTo65534(uint largest, int offset, bool packed)
        {
            var values = Enumerable.Range(0, IndexCount - 1).Select(i => (uint)(i % 3)).Append(largest).ToArray();
            var source = BuildIndexed(values, offset, sparse: null, sharedIndexView: false);
            var result = VertexDataLightweight.Apply(source, null, out var saved);
            if (!packed)
            {
                Assert.That(result, Is.SameAs(source));
                return;
            }
            Assert.That(saved, Is.GreaterThan(0));
            var glb = GlbDocument.Read(result);
            var primitive = AllPrimitives(glb).Single();
            var accessor = F.Object(F.List(glb.Json, "accessors")[F.Int(primitive, "indices")]);
            Assert.That(F.Int(accessor, "componentType"), Is.EqualTo(5123));
            Assert.That(accessor.TryGetValue("byteOffset", out var at) ? Convert.ToInt64(at) : 0, Is.Zero);
            Assert.That(F.List(accessor, "max").Single(), Is.EqualTo((double)largest));
            var view = F.Object(F.List(glb.Json, "bufferViews")[F.Int(accessor, "bufferView")]);
            Assert.That(F.Int(view, "target"), Is.EqualTo(34963));
            Assert.That(Shorts(glb, view, values.Length), Is.EqualTo(values));
            AssertChunkIntact(glb);
        }

        // Morph (sparse) indices become unsigned shorts up to 65535; only
        // sparse.indices changes and its new view has no target.
        [TestCase(65535u, true)]
        [TestCase(65536u, false)]
        public void SparseMorphIndicesBecomeUnsignedShortsUpTo65535(uint largest, bool packed)
        {
            var indices = Enumerable.Range(0, IndexCount - 1).Select(i => (uint)i).Append(largest).ToArray();
            var source = BuildIndexed(new uint[] { 0, 1, 2 }, 0, indices, sharedIndexView: false);
            var result = VertexDataLightweight.Apply(source, null, out var saved);
            var glb = GlbDocument.Read(result);
            var morph = F.Object(F.List(glb.Json, "accessors")[F.Int(F.Object(F.List(AllPrimitives(glb).Single(), "targets")[0]), "POSITION")]);
            var sparse = F.Object(F.Object(morph["sparse"])["indices"]);
            Assert.That(F.Int(morph, "componentType"), Is.EqualTo(5126));
            Assert.That(F.Int(sparse, "componentType"), Is.EqualTo(packed ? 5123 : 5125));
            if (!packed) return;
            Assert.That(saved, Is.GreaterThan(0));
            var view = F.Object(F.List(glb.Json, "bufferViews")[F.Int(sparse, "bufferView")]);
            Assert.That(view.ContainsKey("target"), Is.False);
            Assert.That(Shorts(glb, view, indices.Length), Is.EqualTo(indices));
            var values = F.Object(F.List(glb.Json, "bufferViews")[F.Int(F.Object(F.Object(morph["sparse"])["values"]), "bufferView")]);
            Assert.That(glb.Binary.Skip(F.Int(values, "byteOffset")).Take(12).ToArray(), Is.EqualTo(Floats(.25f, .5f, .75f)));
            AssertChunkIntact(glb);
        }

        // Indices whose bufferView another accessor also reads stay 32-bit.
        [Test]
        public void IndicesInAViewAnotherAccessorReadsStay()
        {
            var source = BuildIndexed(new uint[] { 0, 1, 2 }, 0, sparse: null, sharedIndexView: true);
            Assert.That(VertexDataLightweight.Apply(source, null, out var saved), Is.SameAs(source));
            Assert.That(saved, Is.Zero);
        }

        // Joint numbers become bytes only when every one is at most 255. The
        // numbers stay, and what they number (the skin) is not touched.
        [TestCase(255, true)]
        [TestCase(256, false)]
        public void JointNumbersBecomeBytesOnlyUpTo255(int largest, bool packed)
        {
            const int count = 600;
            var joints = Enumerable.Range(0, count * 4 - 1).Select(i => (ushort)(i % 7)).Append((ushort)largest).ToArray();
            var glb = GlbDocument.Read(BuildIndexed(new uint[] { 0, 1, 2 }, 0, sparse: null, sharedIndexView: false));
            var primitive = AllPrimitives(glb).Single();
            Attributes(primitive)["JOINTS_0"] = Add(glb, joints.SelectMany(BitConverter.GetBytes).ToArray(), 5123, "VEC4", count, 34962);
            var source = glb.Write();
            var result = GlbDocument.Read(VertexDataLightweight.Apply(source, null, out var saved));
            var accessor = F.Object(F.List(result.Json, "accessors")[F.Int(Attributes(AllPrimitives(result).Single()), "JOINTS_0")]);
            Assert.That(F.Int(accessor, "componentType"), Is.EqualTo(packed ? 5121 : 5123));
            Assert.That(F.Int(accessor, "count"), Is.EqualTo(count));
            Assert.That(accessor.ContainsKey("normalized"), Is.False);
            var view = F.Object(F.List(result.Json, "bufferViews")[F.Int(accessor, "bufferView")]);
            Assert.That(F.Int(view, "target"), Is.EqualTo(34962));
            Assert.That(F.Int(view, "byteLength"), Is.EqualTo(joints.Length * (packed ? 1 : 2)));
            var after = Enumerable.Range(0, joints.Length).Select(i => packed
                ? result.Binary[Offset(view) + i] : BitConverter.ToUInt16(result.Binary, Offset(view) + i * 2)).ToArray();
            Assert.That(after, Is.EqualTo(joints));
            if (packed) Assert.That(saved, Is.GreaterThan(joints.Length - 100));
            AssertChunkIntact(result);
        }

        // A morph target attribute that is zero at every vertex loses its
        // bytes and keeps its place: the targets, their order, their names and
        // the moving ones stay, and the empty ones that are alike share one
        // accessor. All of them read one run of zeros, also one with a count of
        // its own; one whose accessor the mesh itself draws stays as it is, and
        // so does one that is not zero everywhere: moved at one vertex, not a
        // number, or beside other values in an interleaved view.
        [Test]
        public void MorphsThatMoveNothingShareOneRunOfZeros()
        {
            const int count = 600;
            var glb = GlbDocument.Read(BuildIndexed(new uint[] { 0, 1, 2 }, 0, sparse: null, sharedIndexView: false));
            // As the export writes them: the turned axis is minus zero.
            long Zeros(int vertices) => Add(glb, Floats(Enumerable.Range(0, vertices * 3).Select(i => i % 3 == 0 ? -0f : 0f).ToArray()), 5126, "VEC3", vertices, null, range: true);
            var moved = Enumerable.Range(0, count * 3).Select(i => i == 77 ? .25f : 0).ToArray();
            var moving = Add(glb, Floats(moved), 5126, "VEC3", count, null);
            moved[77] = float.NaN;
            var unknown = Add(glb, Floats(moved), 5126, "VEC3", count, null);
            moved[77] = .25f;
            // Zeros, with another value after each.
            var beside = Add(glb, Floats(Enumerable.Range(0, count * 4).Select(i => i % 4 == 3 ? 1f : 0).ToArray()), 5126, "VEC3", count, null, range: true);
            F.Object(F.List(glb.Json, "bufferViews")[F.Int(F.Object(F.List(glb.Json, "accessors")[(int)beside]), "bufferView")])["byteStride"] = 16L;
            // Not zeros: what a reader of the view as packed would take for them.
            var last = Add(glb, Floats(Enumerable.Range(0, count * 4).Select(i => i == count * 4 - 2 ? 1f : 0).ToArray()), 5126, "VEC3", count, null);
            F.Object(F.List(glb.Json, "bufferViews")[F.Int(F.Object(F.List(glb.Json, "accessors")[(int)last]), "bufferView")])["byteStride"] = 16L;
            var drawn = Zeros(count);
            var primitive = AllPrimitives(glb).Single();
            Attributes(primitive)["NORMAL"] = drawn;
            primitive["targets"] = new List<object>
            {
                new Dictionary<string, object> { { "POSITION", Zeros(count) }, { "NORMAL", Zeros(count) } },
                new Dictionary<string, object> { { "POSITION", moving }, { "NORMAL", Zeros(count) } },
                new Dictionary<string, object> { { "POSITION", Zeros(count + 1) }, { "NORMAL", drawn } },
                new Dictionary<string, object> { { "POSITION", unknown }, { "NORMAL", beside } },
                new Dictionary<string, object> { { "POSITION", last } },
            };
            F.Object(F.List(glb.Json, "meshes")[0])["extras"] = new Dictionary<string, object> { { "targetNames", new List<object> { "still", "moves", "other", "unknown", "last" } } };
            var source = glb.Write();
            var result = GlbDocument.Read(VertexDataLightweight.Apply(source, null, out var saved));
            Assert.That(saved, Is.GreaterThan(4 * count * 12));
            var accessors = F.List(result.Json, "accessors").Select(F.Object).ToList();
            var targets = F.List(AllPrimitives(result).Single(), "targets").Select(F.Object).ToList();
            Assert.That(F.List(F.Object(F.Object(F.List(result.Json, "meshes")[0])["extras"]), "targetNames"), Is.EqualTo(new[] { "still", "moves", "other", "unknown", "last" }));
            Assert.That(targets.Count, Is.EqualTo(5));
            var empty = F.Int(targets[0], "POSITION");
            Assert.That(new[] { F.Int(targets[0], "NORMAL"), F.Int(targets[1], "NORMAL"), F.Int(targets[3], "NORMAL") }, Is.EqualTo(new[] { empty, empty, empty }));
            var zeros = F.Int(accessors[empty], "bufferView");
            var run = F.Object(F.List(result.Json, "bufferViews")[zeros]);
            Assert.That(F.Int(run, "byteStride"), Is.EqualTo(12), "Accessors that share a view need its stride.");
            Assert.That(result.Binary.Skip(Offset(run)).Take(F.Int(run, "byteLength")), Is.EqualTo(new byte[(count + 1) * 12]));
            foreach (var (index, vertices) in new[] { (empty, count), (F.Int(targets[2], "POSITION"), count + 1) })
            {
                Assert.That(F.Int(accessors[index], "bufferView"), Is.EqualTo(zeros));
                Assert.That(accessors[index].ContainsKey("byteOffset"), Is.False);
                Assert.That(F.Int(accessors[index], "count"), Is.EqualTo(vertices));
                Assert.That(F.Int(accessors[index], "componentType"), Is.EqualTo(5126));
                Assert.That(F.List(accessors[index], "min"), Is.EqualTo(new[] { 0d, 0d, 0d }));
                Assert.That(F.List(accessors[index], "max"), Is.EqualTo(new[] { 0d, 0d, 0d }));
            }
            Assert.That(F.Int(targets[2], "NORMAL"), Is.EqualTo(F.Int(Attributes(AllPrimitives(result).Single()), "NORMAL")));
            foreach (var index in new[] { F.Int(targets[2], "NORMAL"), F.Int(targets[1], "POSITION"), F.Int(targets[3], "POSITION"), F.Int(targets[4], "POSITION") })
                Assert.That(F.Int(accessors[index], "bufferView"), Is.Not.EqualTo(zeros));
            var view = F.Object(F.List(result.Json, "bufferViews")[F.Int(accessors[F.Int(targets[1], "POSITION")], "bufferView")]);
            Assert.That(result.Binary.Skip(Offset(view)).Take(count * 12).ToArray(), Is.EqualTo(Floats(moved)));
            AssertChunkIntact(result);
            // Again changes nothing.
            var once = result.Write();
            Assert.That(VertexDataLightweight.Apply(once, null, out _), Is.SameAs(once));
        }

        // Adds an accessor on a bufferView of its own and returns its index.
        static long Add(GlbDocument glb, byte[] data, long componentType, string type, int count, long? target, bool range = false)
        {
            var offset = glb.AppendBinaryBatch(new[] { data })[0];
            var view = new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", (long)offset }, { "byteLength", (long)data.Length } };
            if (target != null) view["target"] = target.Value;
            var views = F.List(glb.Json, "bufferViews");
            views.Add(view);
            var accessor = new Dictionary<string, object> { { "bufferView", (long)(views.Count - 1) }, { "componentType", componentType }, { "type", type }, { "count", (long)count } };
            if (range) foreach (var key in new[] { "min", "max" }) accessor[key] = new List<object> { 0d, 0d, 0d };
            var accessors = F.List(glb.Json, "accessors");
            accessors.Add(accessor);
            return accessors.Count - 1;
        }

        [Test]
        public void TheTextFollowsTheWordingRulesAndExistsInEveryLocale()
        {
            var text = ExportNoteText.VertexDataLightened;
            Assert.That(System.Text.RegularExpressions.Regex.IsMatch(text, "[。、！!\n]|ください|できます|\\d \\S"), Is.False, text);
            Assert.That(VertexDataLightweight.ResultLine(0), Is.Null);
            Assert.That(string.Format(CultureInfo.InvariantCulture, text, TexelDensity.Plan.Megabytes(1)),
                Is.EqualTo("メッシュの頂点データを詰めてVRMを0.1MB小さくしました"));
            var guid = AssetDatabase.FindAssets("ExporterLocale_en t:TextAsset").Single();
            var directory = Path.GetDirectoryName(AssetDatabase.GUIDToAssetPath(guid));
            foreach (var locale in new[] { "en", "ko", "zh-Hans", "zh-Hant" })
                Assert.That(File.ReadAllText(Path.Combine(directory, "ExporterLocale_" + locale + ".json")),
                    Does.Contain("{\"source\":\"" + text + "\",\"translated\":\""), locale);
        }

        const int IndexCount = 3000;

        // One primitive of three positions with 32-bit indices (preceded by
        // offset bytes in their view) and, with sparse, a morph target whose
        // sparse indices are those values. The extension has one chunk, so a
        // moved bufferView shows in the chunk's bytes. sharedIndexView adds a
        // second accessor on the indices' view.
        static byte[] BuildIndexed(uint[] indices, int offset, uint[] sparse, bool sharedIndexView)
        {
            var parts = new List<byte[]>
            {
                Floats(0, 0, 0, 1, 0, 0, 0, 1, 0),
                new byte[offset].Concat(indices.SelectMany(BitConverter.GetBytes)).ToArray(),
                new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 },
            };
            if (sparse != null)
            {
                parts.Add(sparse.SelectMany(BitConverter.GetBytes).ToArray());
                parts.Add(Enumerable.Range(0, sparse.Length).SelectMany(_ => Floats(.25f, .5f, .75f)).ToArray());
            }
            var binary = new List<byte>();
            var views = new List<object>();
            foreach (var part in parts)
            {
                views.Add(new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", (long)binary.Count }, { "byteLength", (long)part.Length } });
                binary.AddRange(part);
                while (binary.Count % 4 != 0) binary.Add(0);
            }
            ((Dictionary<string, object>)views[1])["target"] = 34963L;
            var index = new Dictionary<string, object>
            {
                { "bufferView", 1L }, { "componentType", 5125L }, { "type", "SCALAR" }, { "count", (long)indices.Length },
                { "min", new List<object> { (double)indices.Min() } }, { "max", new List<object> { (double)indices.Max() } },
            };
            if (offset != 0) index["byteOffset"] = (long)offset;
            var accessors = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "bufferView", 0L }, { "componentType", 5126L }, { "type", "VEC3" }, { "count", (long)Vertices },
                    { "min", new List<object> { 0d, 0d, 0d } }, { "max", new List<object> { 1d, 1d, 0d } },
                },
                index,
            };
            var primitive = new Dictionary<string, object> { { "attributes", new Dictionary<string, object> { { "POSITION", 0L } } }, { "indices", 1L }, { "material", 0L } };
            if (sparse != null)
            {
                accessors.Add(new Dictionary<string, object>
                {
                    { "componentType", 5126L }, { "type", "VEC3" }, { "count", (long)sparse.Max() + 1 },
                    { "sparse", new Dictionary<string, object>
                    {
                        { "count", (long)sparse.Length },
                        { "indices", new Dictionary<string, object> { { "bufferView", 3L }, { "componentType", 5125L } } },
                        { "values", new Dictionary<string, object> { { "bufferView", 4L } } },
                    } },
                });
                primitive["targets"] = new List<object> { new Dictionary<string, object> { { "POSITION", 2L } } };
            }
            var meshes = new List<object> { Mesh(primitive) };
            if (sharedIndexView)
            {
                accessors.Add(new Dictionary<string, object> { { "bufferView", 1L }, { "componentType", 5125L }, { "type", "SCALAR" }, { "count", (long)indices.Length } });
                meshes.Add(Mesh(new Dictionary<string, object> { { "attributes", new Dictionary<string, object> { { "POSITION", 0L } } }, { "indices", (long)(accessors.Count - 1) }, { "material", 0L } }));
            }
            var record = Record("lilToon", 0, 0, 0, true);
            record["materialIndex"] = 0L;
            var json = new Dictionary<string, object>
            {
                { "asset", new Dictionary<string, object> { { "version", "2.0" } } },
                { "extensionsUsed", new List<object> { "VRMC_materials_mtoon", F.ExtensionName } },
                { "buffers", new List<object> { new Dictionary<string, object> { { "byteLength", (long)binary.Count } } } },
                { "bufferViews", views }, { "accessors", accessors }, { "meshes", meshes }, { "materials", new List<object> { MToonMaterial() } },
                { "extensions", new Dictionary<string, object> { { F.ExtensionName, new Dictionary<string, object>
                {
                    { "materials", new List<object> { record } },
                    { "chunks", new List<object> { new Dictionary<string, object> { { "bufferView", 2L }, { "decodedBytes", 8L }, { "codec", "deflate" } } } },
                } } } },
            };
            return GlbDocument.Create(json, binary.ToArray()).Write();
        }

        static uint[] Shorts(GlbDocument glb, Dictionary<string, object> view, int count)
        {
            var start = view.TryGetValue("byteOffset", out var at) ? Convert.ToInt32(at) : 0;
            Assert.That(F.Int(view, "byteLength"), Is.EqualTo(count * 2));
            return Enumerable.Range(0, count).Select(i => (uint)BitConverter.ToUInt16(glb.Binary, start + i * 2)).ToArray();
        }

        static void AssertChunkIntact(GlbDocument glb)
        {
            var chunk = F.Object(F.List(F.Object(F.Object(glb.Json["extensions"])[F.ExtensionName]), "chunks")[0]);
            var view = F.Object(F.List(glb.Json, "bufferViews")[F.Int(chunk, "bufferView")]);
            var start = view.TryGetValue("byteOffset", out var at) ? Convert.ToInt32(at) : 0;
            Assert.That(glb.Binary.Skip(start).Take(8).ToArray(), Is.EqualTo(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }));
        }

        static Shader Find(string name)
        {
            var shader = Shader.Find(name);
            Assert.That(shader, Is.Not.Null, name);
            return shader;
        }

        static Dictionary<string, object> MToonMaterial() => new Dictionary<string, object>
        {
            { "name", "material" }, { "extensions", new Dictionary<string, object> { { "VRMC_materials_mtoon", new Dictionary<string, object>() } } },
        };

        // A lilToon record with the values the rule reads. The fur shader
        // declares no outline width and the others no fur direction.
        static Dictionary<string, object> Record(string shader, float width, float deleteMesh, float fur, bool outlineDrawn)
        {
            Dictionary<string, object> Value(string name, float value) => new Dictionary<string, object>
            {
                { "name", name }, { "type", "Float" }, { "value", new List<object> { (double)value, 0d, 0d, 0d } },
            };
            Dictionary<string, object> Pass(string name, string lightMode, bool enabled) => new Dictionary<string, object>
            {
                { "name", name }, { "lightMode", lightMode }, { "enabled", enabled },
            };
            var values = new List<object>();
            if (shader.Contains("Fur")) values.Add(Value("_VertexColor2FurVector", fur));
            else { values.Add(Value("_OutlineVertexR2Width", width)); values.Add(Value("_OutlineDeleteMesh", deleteMesh)); }
            var passes = new List<object> { Pass("FORWARD", "ForwardBase", true) };
            if (shader.Contains("Outline")) passes.Add(Pass("FORWARD_OUTLINE", "Always", outlineDrawn));
            return new Dictionary<string, object> { { "sourceShader", shader }, { "values", values }, { "passes", passes } };
        }

        static byte[] Quantize(float[] weights)
        {
            var (accessor, view, binary) = WeightAccessor(weights);
            return VertexDataLightweight.Quantize(accessor, view, binary);
        }

        static (Dictionary<string, object>, Dictionary<string, object>, byte[]) WeightAccessor(float[] weights)
        {
            var binary = new byte[8 + 16];
            for (var i = 0; i < 4; i++) Buffer.BlockCopy(BitConverter.GetBytes(weights[i]), 0, binary, 8 + i * 4, 4);
            var accessor = new Dictionary<string, object> { { "bufferView", 0L }, { "componentType", 5126L }, { "type", "VEC4" }, { "count", 1L } };
            var view = new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", 8L }, { "byteLength", 16L } };
            return (accessor, view, binary);
        }

        // One mesh of two primitives sharing POSITION, COLOR_0, WEIGHTS_0 and
        // JOINTS_0, or with splitMeshes two meshes of one primitive each that
        // share them. Each material has a lilToon record and the extension
        // has one chunk, so a moved bufferView shows in the chunk's bytes.
        static byte[] Build(Dictionary<string, object>[] records, bool splitMeshes = false, bool weights = true)
        {
            var parts = new List<byte[]>
            {
                Floats(0, 0, 0, 1, 0, 0, 0, 1, 0),
                Floats(1, .5f, .25f, 1, .2f, .4f, .6f, .8f, 1, 1, 1, 1),
                weights ? Floats(.7f, .3f, 0, 0, 1, 0, 0, 0, .5f, .25f, .25f, 0) : new byte[] { 0, 0, 0, 0 },
                new byte[] { 0, 1, 0, 0, 1, 0, 0, 0, 0, 1, 2, 0 },
                new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 },
            };
            var binary = new List<byte>();
            var views = new List<object>();
            foreach (var part in parts)
            {
                views.Add(new Dictionary<string, object> { { "buffer", 0L }, { "byteOffset", (long)binary.Count }, { "byteLength", (long)part.Length } });
                binary.AddRange(part);
                while (binary.Count % 4 != 0) binary.Add(0);
            }
            Dictionary<string, object> Accessor(int view, long type, string shape) => new Dictionary<string, object>
            {
                { "bufferView", (long)view }, { "componentType", type }, { "type", shape }, { "count", (long)Vertices },
            };
            var accessors = new List<object>
            {
                Accessor(0, 5126, "VEC3"), Accessor(1, 5126, "VEC4"), weights ? Accessor(2, 5126, "VEC4") : Accessor(3, 5121, "VEC4"), Accessor(3, 5121, "VEC4"),
            };
            ((Dictionary<string, object>)accessors[0])["min"] = new List<object> { 0d, 0d, 0d };
            ((Dictionary<string, object>)accessors[0])["max"] = new List<object> { 1d, 1d, 0d };
            Dictionary<string, object> Primitive(int material) => new Dictionary<string, object>
            {
                { "attributes", new Dictionary<string, object> { { "POSITION", 0L }, { "COLOR_0", 1L }, { "WEIGHTS_0", 2L }, { "JOINTS_0", 3L } } },
                { "material", (long)material },
            };
            var meshes = splitMeshes
                ? new List<object> { Mesh(Primitive(0)), Mesh(Primitive(1)) }
                : new List<object> { Mesh(Primitive(0), Primitive(1)) };
            var materials = records.Select((record, index) => { record["materialIndex"] = (long)index; return (object)MToonMaterial(); }).ToList();
            var json = new Dictionary<string, object>
            {
                { "asset", new Dictionary<string, object> { { "version", "2.0" } } },
                { "extensionsUsed", new List<object> { "VRMC_materials_mtoon", F.ExtensionName } },
                { "buffers", new List<object> { new Dictionary<string, object> { { "byteLength", (long)binary.Count } } } },
                { "bufferViews", views }, { "accessors", accessors }, { "meshes", meshes }, { "materials", materials },
                { "extensions", new Dictionary<string, object> { { F.ExtensionName, new Dictionary<string, object>
                {
                    { "materials", records.Cast<object>().ToList() },
                    { "chunks", new List<object> { new Dictionary<string, object> { { "bufferView", 4L }, { "decodedBytes", 8L }, { "codec", "deflate" } } } },
                } } } },
            };
            return GlbDocument.Create(json, binary.ToArray()).Write();
        }

        static Dictionary<string, object> Mesh(params Dictionary<string, object>[] primitives) =>
            new Dictionary<string, object> { { "primitives", primitives.Cast<object>().ToList() } };

        static byte[] Floats(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

        static IEnumerable<Dictionary<string, object>> Primitives(Dictionary<string, object> mesh) => F.List(mesh, "primitives").Select(F.Object);

        static Dictionary<string, object> Attributes(Dictionary<string, object> primitive) => F.Object(primitive["attributes"]);

        static IEnumerable<Dictionary<string, object>> AllPrimitives(GlbDocument glb) =>
            F.List(glb.Json, "meshes").Select(F.Object).SelectMany(Primitives);

        // Every accessor and bufferView index is in range, every view lies in
        // the binary chunk, and POSITION, COLOR_0, JOINTS_0 and the chunk keep
        // their bytes. Packed weights decode to the source within 1/65535.
        static GlbDocument Consistent(byte[] source, byte[] result)
        {
            var before = GlbDocument.Read(source);
            var after = GlbDocument.Read(result);
            var views = F.List(after.Json, "bufferViews").Select(F.Object).ToList();
            var accessors = F.List(after.Json, "accessors").Select(F.Object).ToList();
            Assert.That(F.Int(F.Object(F.List(after.Json, "buffers")[0]), "byteLength"), Is.EqualTo(after.Binary.Length));
            foreach (var view in views)
                Assert.That(Offset(view) + F.Int(view, "byteLength"), Is.LessThanOrEqualTo(after.Binary.Length));
            foreach (var accessor in accessors) Assert.That(F.Int(accessor, "bufferView"), Is.LessThan(views.Count));
            byte[] Bytes(GlbDocument glb, Dictionary<string, object> view) =>
                glb.Binary.Skip(Offset(view)).Take(F.Int(view, "byteLength")).ToArray();
            byte[] Data(GlbDocument glb, int accessor) =>
                Bytes(glb, F.Object(F.List(glb.Json, "bufferViews")[F.Int(F.Object(F.List(glb.Json, "accessors")[accessor]), "bufferView")]));
            var sourcePrimitives = AllPrimitives(before).ToList();
            var resultPrimitives = AllPrimitives(after).ToList();
            for (var p = 0; p < resultPrimitives.Count; p++)
            {
                var was = Attributes(sourcePrimitives[p]);
                var now = Attributes(resultPrimitives[p]);
                Assert.That(F.Int(resultPrimitives[p], "material"), Is.EqualTo(F.Int(sourcePrimitives[p], "material")));
                foreach (var name in new[] { "POSITION", "COLOR_0", "JOINTS_0" })
                    if (now.ContainsKey(name))
                    {
                        Assert.That(F.Int(now, name), Is.LessThan(accessors.Count), name);
                        Assert.That(Data(after, F.Int(now, name)), Is.EqualTo(Data(before, F.Int(was, name))), name);
                    }
                Assert.That(now.ContainsKey("POSITION") && now.ContainsKey("JOINTS_0") && now.ContainsKey("WEIGHTS_0"), Is.True);
                var weights = accessors[F.Int(now, "WEIGHTS_0")];
                Assert.That(F.Int(weights, "componentType"), Is.EqualTo(5123));
                Assert.That(weights["normalized"], Is.EqualTo(true));
                var packed = Data(after, F.Int(now, "WEIGHTS_0"));
                var floats = Data(before, F.Int(was, "WEIGHTS_0"));
                Assert.That(packed.Length, Is.EqualTo(Vertices * 8));
                for (var v = 0; v < Vertices; v++)
                {
                    Assert.That(Enumerable.Range(0, 4).Sum(c => BitConverter.ToUInt16(packed, v * 8 + c * 2)), Is.EqualTo(65535));
                    for (var c = 0; c < 4; c++)
                        Assert.That(BitConverter.ToUInt16(packed, v * 8 + c * 2) / 65535d,
                            Is.EqualTo((double)BitConverter.ToSingle(floats, v * 16 + c * 4)).Within(1d / 65535 + 1e-6));
                }
            }
            var chunk = F.Int(F.Object(F.List(F.Root(after.Json), "chunks")[0]), "bufferView");
            Assert.That(Bytes(after, views[chunk]), Is.EqualTo(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }));
            return after;
        }

        static int Offset(Dictionary<string, object> view) => view.ContainsKey("byteOffset") ? F.Int(view, "byteOffset") : 0;
    }
}
