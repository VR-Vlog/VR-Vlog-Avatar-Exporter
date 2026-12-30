using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRVlog.LilToonExporter.Vendor.UniGLTF;
using VRVlog.LilToonExporter.Vendor.UniVRM10;

namespace VRVlog.LilToonExporter.Tests
{
    // A mesh of an imported model can hold several BlendShapes of one name
    // (separator shapes that are all named alike). Unity resolves the name to
    // the first of them, and a mesh built through its API cannot hold two.
    public sealed class RepeatedBlendShapeNameTests
    {
        // Gives shape the name of sameAs. Unity's API joins frames added under
        // one name into one shape, so the shape is added under another name and
        // renamed in the serialized mesh, which is what the import leaves.
        static void Rename(Mesh mesh, int shape, int sameAs)
        {
            using var serialized = new SerializedObject(mesh);
            var channels = serialized.FindProperty("m_Shapes.channels");
            var from = channels.GetArrayElementAtIndex(sameAs);
            var to = channels.GetArrayElementAtIndex(shape);
            to.FindPropertyRelative("name").stringValue = from.FindPropertyRelative("name").stringValue;
            to.FindPropertyRelative("nameHash").longValue = from.FindPropertyRelative("nameHash").longValue;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.AreEqual(mesh.GetBlendShapeName(sameAs), mesh.GetBlendShapeName(shape));
        }

        // Adds one shape per entry, each moving vertex 0 by Move at weight 100.
        // A name that repeats an earlier entry's becomes a second shape of it.
        static void AddShapes(Mesh mesh, params (string Name, Vector3 Move)[] shapes)
        {
            var start = mesh.blendShapeCount;
            for (var i = 0; i < shapes.Length; i++)
            {
                var first = System.Array.FindIndex(shapes, entry => entry.Name == shapes[i].Name);
                var moves = new Vector3[mesh.vertexCount];
                moves[0] = shapes[i].Move;
                mesh.AddBlendShapeFrame(first == i ? shapes[i].Name : "placeholder " + i, 100, moves, new Vector3[moves.Length], new Vector3[moves.Length]);
                if (first != i) Rename(mesh, start + i, start + first);
            }
        }

        static Mesh Triangle()
        {
            var mesh = new Mesh { name = "Repeated names" };
            mesh.vertices = new[] { new Vector3(1, 0, 0), Vector3.up, Vector3.forward };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.normals = Enumerable.Repeat(Vector3.back, 3).ToArray();
            mesh.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 3).ToArray();
            return mesh;
        }

        static string[] Names(Mesh mesh) => Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray();

        static Vector3 Move(Mesh mesh, int shape, int frame = 0)
        {
            var moves = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(shape, frame, moves, null, null);
            return moves[0];
        }

        static void AssertNear(Vector3 expected, Vector3 actual, string message) =>
            Assert.That(Vector3.Distance(expected, actual), Is.LessThan(0.0001f), $"{message} expected {expected}, got {actual}");

        // Shapes 0, 1 and 3 share a name, next to each other and apart, and
        // shape 4 already has the name the second one would get.
        static readonly (string Name, Vector3 Move)[] Separators =
        {
            ("dummy", Vector3.zero), ("dummy", Vector3.zero), ("Smile", new Vector3(4, 0, 0)),
            ("dummy", new Vector3(0, 2, 0)), ("dummy_2", new Vector3(0, 0, 1)),
        };
        static readonly string[] RebuiltSeparators = { "dummy", "dummy_3", "Smile", "dummy_4", "dummy_2" };

        [Test] public void RebuiltNamesKeepTheFirstShapeOfANameAndNumberTheLaterOnes()
        {
            var mesh = Triangle();
            var plain = BaseShapeFixture.Create();
            try
            {
                AddShapes(mesh, Separators);
                CollectionAssert.AreEqual(new[] { "dummy", "dummy", "Smile", "dummy", "dummy_2" }, Names(mesh));
                Assert.AreEqual(0, mesh.GetBlendShapeIndex("dummy"));
                CollectionAssert.AreEqual(RebuiltSeparators, AvatarBaseShape.RebuiltShapeNames(mesh));
                CollectionAssert.AreEqual(Names(plain), AvatarBaseShape.RebuiltShapeNames(plain), "Names that do not repeat stay as they are.");
            }
            finally { Object.DestroyImmediate(mesh); Object.DestroyImmediate(plain); }
        }

        // Every shape keeps its index, its value in the base and its own
        // residual, and the source mesh keeps its repeated names.
        [Test] public void RebaseKeepsEveryShapeOfARepeatedName()
        {
            var mesh = Triangle();
            Mesh baked = null;
            try
            {
                AddShapes(mesh, Separators);
                baked = Object.Instantiate(mesh);
                var kept = AvatarBaseShape.Rebase(mesh, baked, new[] { 0f, 0f, 50f, 25f, 100f });
                Assert.That(kept, Is.Empty);
                CollectionAssert.AreEqual(RebuiltSeparators, Names(baked));
                Assert.AreEqual(0, baked.GetBlendShapeIndex("dummy"), "The name still reaches the first shape.");
                AssertNear(new Vector3(3, .5f, 1), baked.vertices[0], "The base holds half the smile, a quarter of the third dummy and dummy_2.");
                AssertNear(Vector3.zero, Move(baked, 0), "The first dummy");
                AssertNear(Vector3.zero, Move(baked, 1), "The second dummy");
                AssertNear(new Vector3(2, 0, 0), Move(baked, 2), "The smile ends where it did");
                AssertNear(new Vector3(0, 1.5f, 0), Move(baked, 3), "The third dummy ends where it did");
                AssertNear(Vector3.zero, Move(baked, 4), "dummy_2 is already at its end");
                CollectionAssert.AreEqual(new[] { "dummy", "dummy", "Smile", "dummy", "dummy_2" }, Names(mesh));
                Assert.AreEqual(new Vector3(1, 0, 0), mesh.vertices[0]);
            }
            finally { Object.DestroyImmediate(baked); Object.DestroyImmediate(mesh); }
        }

        // Shapes copied as authored keep all their frames: frames of the
        // second shape do not join the first of the same name.
        [Test] public void RebaseKeepsTheFramesOfRepeatedNamesCopiedAsAuthored()
        {
            var mesh = Triangle();
            Mesh baked = null;
            try
            {
                var empty = new Vector3[3];
                foreach (var name in new[] { "Unusual frames", "placeholder" })
                {
                    mesh.AddBlendShapeFrame(name, -50, new[] { new Vector3(-1, 0, 0), Vector3.zero, Vector3.zero }, empty, empty);
                    mesh.AddBlendShapeFrame(name, 0, new[] { new Vector3(1, 0, 0), Vector3.zero, Vector3.zero }, empty, empty);
                    mesh.AddBlendShapeFrame(name, 100, new[] { new Vector3(2, 0, 0), Vector3.zero, Vector3.zero }, empty, empty);
                }
                Rename(mesh, 1, 0);
                baked = Object.Instantiate(mesh);
                var kept = AvatarBaseShape.Rebase(mesh, baked, new[] { 25f, 30f });
                CollectionAssert.AreEqual(new[] { 0, 1 }, kept);
                CollectionAssert.AreEqual(new[] { "Unusual frames", "Unusual frames_2" }, Names(baked));
                for (var shape = 0; shape < 2; shape++)
                {
                    Assert.AreEqual(3, baked.GetBlendShapeFrameCount(shape));
                    CollectionAssert.AreEqual(new[] { -50f, 0f, 100f }, Enumerable.Range(0, 3).Select(frame => baked.GetBlendShapeFrameWeight(shape, frame)));
                    AssertNear(new Vector3(2, 0, 0), Move(baked, shape, 2), "The last frame is as authored");
                }
                Assert.AreEqual(new Vector3(1, 0, 0), baked.vertices[0]);
            }
            finally { Object.DestroyImmediate(baked); Object.DestroyImmediate(mesh); }
        }

        // The adjusted face of a renderer whose mesh repeats a name is stored
        // in the base like any other, on a copy of the mesh.
        [Test] public void PreserveStoresTheAdjustedShapesOfAMeshWithRepeatedNames()
        {
            var avatar = new GameObject("Avatar");
            var mesh = Triangle();
            var temporary = new List<Mesh>();
            try
            {
                AddShapes(mesh, Separators);
                var face = new GameObject("Face");
                face.transform.SetParent(avatar.transform, false);
                var skin = face.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.SetBlendShapeWeight(2, 50); skin.SetBlendShapeWeight(3, 25);
                var warnings = new List<string>();
                Assert.DoesNotThrow(() => AvatarBaseShape.Preserve(avatar, avatar, temporary, warnings));
                var baked = skin.sharedMesh;
                Assert.AreNotSame(mesh, baked);
                CollectionAssert.AreEqual(RebuiltSeparators, Names(baked));
                AssertNear(new Vector3(3, .5f, 0), baked.vertices[0], "The base shows the adjusted face.");
                for (var shape = 0; shape < baked.blendShapeCount; shape++) Assert.AreEqual(0f, skin.GetBlendShapeWeight(shape));
                Assert.AreEqual(1, warnings.Count, string.Join("\n", warnings));
                CollectionAssert.AreEqual(new[] { "dummy", "dummy", "Smile", "dummy", "dummy_2" }, Names(mesh));
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                foreach (var item in temporary) Object.DestroyImmediate(item);
                Object.DestroyImmediate(mesh);
            }
        }

        // The whole export of an avatar whose mesh repeats names, with the
        // renderers' shapes adjusted (the base is rebuilt) or all at 0 (the
        // mesh is written as it is, and the import renames a later shape of a
        // name). Either way the file loads showing the avatar as it stood, the
        // list face binds the shape it animates by its index in the file, and
        // JawOpen, a name the app drives, is the first shape of that name.
        [TestCase(true)]
        [TestCase(false)]
        public async Task ExportOfAMeshWithRepeatedNamesLoadsAndKeepsTheFirstShapeOfAName(bool adjusted)
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            // After the fixture's "Hair detail" (index 0).
            AddShapes(fixture.Mesh, ("dummy", Vector3.zero), ("dummy", Vector3.zero), ("JawOpen", Vector3.right * .03f),
                ("dummy", Vector3.zero), ("JawOpen", Vector3.up * .05f), ("dummy", Vector3.zero));
            var skins = fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>();
            var shader = Shader.Find("lilToon");
            Assert.That(shader, Is.Not.Null, "The real lilToon package is required.");
            foreach (var skin in skins)
            {
                skin.sharedMaterial.shader = shader;
                skin.SetBlendShapeWeight(0, adjusted ? 35 : 0);
            }
            var sourceNames = Names(fixture.Mesh);
            var shown = skins.ToDictionary(skin => skin.name, TestObjects.WorldVertices);
            // A list face binds the fixture morph on both meshes, so it stays in the file.
            var face = new AnimationClip { name = "Hair detail face" };
            foreach (var skin in skins)
                AnimationUtility.SetEditorCurve(face, EditorCurveBinding.FloatCurve(skin.name, typeof(SkinnedMeshRenderer), "blendShape.Hair detail"), AnimationCurve.Constant(0, 1, 100));
            Vrm10Instance imported = null;
            try
            {
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Repeated names", "Tests", exporterVersion: null, lilToonVersion: null,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, listFaces: new[] { (face.name, face, 0f) });
                imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller());
                Assert.That(imported, Is.Not.Null);
                var binds = imported.Vrm.Expression.Clips.Select(entry => entry.Clip).Single(clip => clip.name == face.name).MorphTargetBindings;
                foreach (var name in new[] { "Front", "Back" })
                {
                    var loaded = imported.GetComponentsInChildren<SkinnedMeshRenderer>().Single(s => s.name == name);
                    var mesh = loaded.sharedMesh;
                    var names = Names(mesh);
                    CollectionAssert.AllItemsAreUnique(names, string.Join(", ", names));
                    var hair = mesh.GetBlendShapeIndex("Hair detail");
                    Assert.That(hair, Is.GreaterThanOrEqualTo(0), string.Join(", ", names));
                    var bound = binds.Where(bind => bind.RelativePath == name).Select(bind => bind.Index).ToArray();
                    CollectionAssert.AreEqual(new[] { hair }, bound, $"{name}: the list face binds Hair detail among {string.Join(", ", names)}");
                    // At rest the file shows the renderer as the source did, adjusted shape included.
                    var rest = TestObjects.WorldVertices(loaded);
                    Assert.AreEqual(shown[name].Length, rest.Length);
                    foreach (var vertex in shown[name])
                        Assert.That(rest.Min(other => Vector3.Distance(vertex, other)), Is.LessThan(0.0005f), $"{name}: no vertex at {vertex:F4}");
                    var jaw = mesh.GetBlendShapeIndex("JawOpen");
                    Assert.That(jaw, Is.GreaterThanOrEqualTo(0), string.Join(", ", names));
                    var moves = new Vector3[mesh.vertexCount];
                    mesh.GetBlendShapeFrameVertices(jaw, 0, moves, null, null);
                    AssertNear(Vector3.right * .03f, moves.OrderByDescending(move => move.magnitude).First(), "JawOpen is the first shape of the name");
                }
                CollectionAssert.AreEqual(sourceNames, Names(fixture.Mesh), "The source mesh is unchanged.");
                Assert.That(skins.All(skin => skin.sharedMesh == fixture.Mesh), Is.True);
            }
            finally { if (imported != null) Object.DestroyImmediate(imported.gameObject); Object.DestroyImmediate(face); }
        }
    }
}
