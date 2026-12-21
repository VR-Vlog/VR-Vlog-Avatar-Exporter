using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using VRVlog.AvatarAnimator;
using VRVlog.Expressions;
using VRVlog.LilToonExporter.Vendor.UniGLTF;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // The automatic mesh merge with the installed AAO and NDMF, through the
    // public export: the face and a toggled hat stay separate, the rest becomes
    // one renderer, and the shape stays where it was.
    public sealed class InstalledAaoMeshMergeExportTests
    {
        sealed class Fixture : IDisposable
        {
            internal readonly AttachmentConnectionTests.Fixture Avatar = new AttachmentConnectionTests.Fixture();
            internal readonly string Folder = TempAssetFolder.Create("__AaoMeshMerge_");
            readonly List<Object> owned = new List<Object>();
            internal SkinnedMeshRenderer Face;

            // traceAndOptimize: false leaves the avatar without any AAO
            // component, as most avatars are; the merge still applies.
            // removesUnused: that Trace and Optimize also removes what is unused.
            internal Fixture(bool traceAndOptimize = true, bool removesUnused = false)
            {
                var descriptorType = OptionalTools.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
                var traceType = OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize");
                var head = Avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                Face = Skin("Face", head, Vector3.forward * .1f, "Blink");
                Skin("Hat", head, Vector3.up * .2f);
                var controller = AnimatorController.CreateAnimatorControllerAtPath(Folder + "/FX.controller");
                var clip = new AnimationClip { name = "Hat off" }; AssetDatabase.AddObjectToAsset(clip, controller);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Hat", typeof(GameObject), "m_IsActive"), AnimationCurve.Constant(0, 1, 0));
                var machine = controller.layers[0].stateMachine;
                machine.defaultState = machine.AddState("On");
                machine.AddState("Off").motion = clip;
                using (var data = new SerializedObject(Avatar.Source.AddComponent(descriptorType)))
                {
                    data.FindProperty("customizeAnimationLayers").boolValue = true;
                    var layers = data.FindProperty("baseAnimationLayers"); layers.arraySize = 1;
                    var layer = layers.GetArrayElementAtIndex(0); var kind = layer.FindPropertyRelative("type");
                    kind.enumValueIndex = Array.IndexOf(kind.enumNames, "FX");
                    layer.FindPropertyRelative("isDefault").boolValue = false;
                    layer.FindPropertyRelative("animatorController").objectReferenceValue = controller;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                if (!traceAndOptimize) return;
                // Trace and Optimize marks the avatar as an AAO avatar. Its own
                // automatic merge is off so that only the exporter's merge counts.
                // Its cleanup is off too unless a test is about it.
                using (var trace = new SerializedObject(Avatar.Source.AddComponent(traceType)))
                {
                    trace.FindProperty("mergeSkinnedMesh").boolValue = false;
                    trace.FindProperty("removeUnusedObjects").boolValue = removesUnused;
                    trace.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            internal SkinnedMeshRenderer Skin(string name, Transform bone, Vector3 offset, params string[] shapes)
            {
                var node = new GameObject(name).transform; node.SetParent(Avatar.Source.transform, false);
                var mesh = new Mesh { name = name };
                var center = bone.position + offset;
                mesh.vertices = new[] { center + Vector3.left * .05f, center + Vector3.right * .05f, center + Vector3.up * .05f };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
                mesh.normals = Enumerable.Repeat(Vector3.forward, 3).ToArray();
                mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
                mesh.bindposes = new[] { bone.worldToLocalMatrix };
                foreach (var shape in shapes) mesh.AddBlendShapeFrame(shape, 100, Enumerable.Repeat(Vector3.down * .02f, 3).ToArray(), null, null);
                var skin = node.gameObject.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh; skin.bones = new[] { bone }; skin.rootBone = bone;
                skin.sharedMaterial = Avatar.Source.transform.Find("Front").GetComponent<SkinnedMeshRenderer>().sharedMaterial;
                owned.Add(mesh);
                return skin;
            }

            public void Dispose()
            {
                Avatar.Dispose();
                foreach (var item in owned) Object.DestroyImmediate(item);
                AssetDatabase.DeleteAsset(Folder);
            }
        }

        static void RequireInstalledTools()
        {
            if (OptionalTools.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor") == null ||
                OptionalTools.Find("Anatawa12.AvatarOptimizer.MergeSkinnedMesh") == null ||
                OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize") == null || OptionalTools.Find("nadena.dev.ndmf.BuildContext") == null)
                Assert.Ignore("Install the real VRChat SDK, AAO and NDMF for this native integration test.");
            Assert.That(ExportMeshMerge.Available, Is.True, "The AAO adapter registers the merge.");
        }

        static async Task<(Vrm10Instance Imported, ExportRecoveryReport Report)> Export(Fixture fixture, bool merge, bool lenient = true)
        {
            var (imported, report, _) = await ExportBytes(fixture, merge, lenient);
            return (imported, report);
        }

        static async Task<(Vrm10Instance Imported, ExportRecoveryReport Report, byte[] Bytes)> ExportBytes(Fixture fixture, bool merge,
            bool lenient = true, params AnimationClip[] faces)
        {
            var report = new ExportRecoveryReport { ContinueOnStageFailure = lenient };
            var blink = new BlinkExportOptions { Mode = BlinkExportMode.Manual };
            blink.Both.Add(new BlinkShapeBinding { Renderer = fixture.Face, Shape = "Blink" });
            var bytes = UniVrmOneClickExporter.Export(fixture.Avatar.Source, "AAO mesh merge", "Tests", warnings: new List<string>(),
                exporterVersion: "0.11.8", lilToonVersion: "2.3.4",
                blinkOptions: blink, recoveryReport: report, mergeMeshes: merge,
                listFaces: faces.Length == 0 ? null : faces.Select(face => (face.name, face, 0f)).ToList());
            var imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller());
            imported.Runtime.Process();
            return (imported, report, bytes);
        }

        static IEnumerable<ExportStage?> Stages(ExportRecoveryReport report) =>
            report.Fallbacks.Results.Where(result => result.Stage != null).Select(result => result.Stage);

        static string Reasons(ExportRecoveryReport report) =>
            string.Join("\n", report.Fallbacks.Results.Where(result => result.Stage != null).Select(result => result.Stage + ": " + result.Reason));

        // AAO reads the vertex buffers back from the GPU (MeshInfo2), so
        // without one Optimizing fails: the export leaves it out, and with it
        // the merge, and still succeeds.
        static void IgnoreWithoutGraphics(params (Vrm10Instance Imported, ExportRecoveryReport Report)[] exports)
        {
            if (!NoGraphicsDevice.Missing) return;
            foreach (var (imported, report) in exports)
            {
                Assert.That(report.Succeeded, Is.True);
                Assert.That(Stages(report), Does.Contain(ExportStage.Optimizing));
                Assert.That(Renderers(imported), Does.Not.Contain(ExportMeshMerge.MergedName));
            }
            Assert.Ignore("Avatar Optimizer reads the vertex buffers back from the GPU; without one Optimizing is left out.");
        }

        static string[] Renderers(Vrm10Instance imported) =>
            imported.GetComponentsInChildren<SkinnedMeshRenderer>().Select(skin => skin.name).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        static List<Vector3> Triangles(Vrm10Instance imported)
        {
            var result = new List<Vector3>(); var baked = new Mesh();
            try
            {
                foreach (var skin in imported.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    skin.BakeMesh(baked); var vertices = baked.vertices;
                    result.AddRange(baked.triangles.Select(index => skin.transform.TransformPoint(vertices[index])));
                }
                return result;
            }
            finally { Object.DestroyImmediate(baked); }
        }

        static void SameShape(List<Vector3> actual, List<Vector3> expected, string message)
        {
            Assert.That(actual.Count, Is.EqualTo(expected.Count), message);
            var unmatched = expected.ToList();
            foreach (var point in actual)
            {
                var index = unmatched.FindIndex(value => Vector3.Distance(value, point) < .0001f);
                Assert.That(index, Is.GreaterThanOrEqualTo(0), message + ": unexpected vertex " + point.ToString("G9"));
                unmatched.RemoveAt(index);
            }
        }

        [Test]
        public async Task TheFaceAndTheToggledHatStaySeparateAndTheRestBecomesOne()
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture();
            Vrm10Instance separate = null, merged = null;
            try
            {
                ExportRecoveryReport separateReport, mergedReport;
                (separate, separateReport) = await Export(fixture, false);
                (merged, mergedReport) = await Export(fixture, true);
                IgnoreWithoutGraphics((separate, separateReport), (merged, mergedReport));
                foreach (var report in new[] { separateReport, mergedReport })
                    Assert.That(Stages(report), Is.Empty, "Both exports keep the optimizer.");
                Assert.That(Renderers(separate), Is.EqualTo(new[] { "Back", "Face", "Front", "Hat" }));
                Assert.That(Renderers(merged), Is.EqualTo(new[] { "Face", "Hat", ExportMeshMerge.MergedName }));
                SameShape(Triangles(merged), Triangles(separate), "The merge must not move any vertex");
                foreach (var imported in new[] { separate, merged })
                {
                    Assert.That(imported.Vrm.Expression.Blink, Is.Not.Null, "The blink still reaches the face.");
                    var before = Triangles(imported);
                    imported.Runtime.Expression.SetWeight(ExpressionKey.Blink, 1); imported.Runtime.Process();
                    var after = Triangles(imported);
                    imported.Runtime.Expression.SetWeight(ExpressionKey.Blink, 0); imported.Runtime.Process();
                    Assert.That(before.Zip(after, (a, b) => Vector3.Distance(a, b)).Count(distance => distance > .001f), Is.EqualTo(3),
                        "The blink moves the three face vertices and nothing else.");
                }
                // The source keeps its renderers; only the export copy is merged.
                Assert.That(fixture.Avatar.Source.transform.Find(ExportMeshMerge.MergedName), Is.Null);
                Assert.That(fixture.Avatar.Source.transform.Find("Front"), Is.Not.Null);
            }
            finally
            {
                if (separate != null) Object.DestroyImmediate(separate.gameObject);
                if (merged != null) Object.DestroyImmediate(merged.gameObject);
            }
        }

        // AAO is a dependency of the exporter, so an avatar that authored
        // nothing for AAO or NDMF is merged too: the export runs the NDMF build
        // for the merge alone. Without the merge it does not run it.
        [Test]
        public async Task AnAvatarWithoutAaoComponentsIsMergedToo()
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture(traceAndOptimize: false);
            Assert.That(NdmfExportPreparation.NeedsProcessing(fixture.Avatar.Source), Is.False);
            Assert.That(ExportMeshMerge.MayApply(fixture.Avatar.Source), Is.True);
            Vrm10Instance separate = null, merged = null;
            try
            {
                ExportRecoveryReport separateReport, mergedReport;
                (separate, separateReport) = await Export(fixture, false);
                (merged, mergedReport) = await Export(fixture, true);
                Assert.That(Stages(separateReport), Is.Empty);
                Assert.That(Renderers(separate), Is.EqualTo(new[] { "Back", "Face", "Front", "Hat" }));
                IgnoreWithoutGraphics((merged, mergedReport));
                Assert.That(Stages(mergedReport), Is.Empty, "The merge keeps the optimizer.\n" + Reasons(mergedReport));
                Assert.That(Renderers(merged), Is.EqualTo(new[] { "Face", "Hat", ExportMeshMerge.MergedName }));
                SameShape(Triangles(merged), Triangles(separate), "The merge must not move any vertex");
                Assert.That(fixture.Avatar.Source.transform.Find(ExportMeshMerge.MergedName), Is.Null);
            }
            finally
            {
                if (separate != null) Object.DestroyImmediate(separate.gameObject);
                if (merged != null) Object.DestroyImmediate(merged.gameObject);
            }
        }

        static string[] Nodes(Vrm10Instance imported) =>
            imported.GetComponentsInChildren<Transform>(true).Select(node => node.name).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        static string[] Shapes(Vrm10Instance imported) => imported.GetComponentsInChildren<SkinnedMeshRenderer>()
            .SelectMany(skin => Enumerable.Range(0, skin.sharedMesh.blendShapeCount).Select(index => skin.name + "/" + skin.sharedMesh.GetBlendShapeName(index)))
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();

        static string Part(byte[] bytes, string key) =>
            GlbDocument.Read(bytes).Json.TryGetValue(key, out var value) ? JsonDom.Serialize(value) : null;

        static int Targets(byte[] bytes)
        {
            var glb = GlbDocument.Read(bytes);
            return AvatarAnimatorPacking.Document(glb) is object document ? AvatarAnimatorData.Read(document).Targets.Count : -1;
        }

        // An avatar without its own Trace and Optimize gets one at Max: a bone
        // that nothing moves is joined into its parent and leaves the file,
        // and nothing that shows or moves changes. (The exporter drops a bone
        // nothing refers to by itself, so the bone here has a mesh on it.) The
        // same export with the Trace and Optimize left out is the reference:
        // same meshes, shapes, materials, textures, blink and FX targets.
        [Test]
        public async Task TraceAndOptimizeRemovesOnlyWhatNothingUses()
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture(traceAndOptimize: false);
            var head = fixture.Avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var pin = new GameObject("Unmoved bone").transform;
            pin.SetParent(head, false);
            pin.localPosition = Vector3.up * .05f;
            fixture.Skin("Pin", pin, Vector3.right * .1f);
            Assert.That(ExportTraceAndOptimize.MayApply(fixture.Avatar.Source), Is.True);
            Vrm10Instance plain = null, traced = null;
            try
            {
                ExportRecoveryReport plainReport, tracedReport;
                byte[] plainBytes, tracedBytes;
                ExportTestHooks.FaultInjection = stage =>
                {
                    if (stage == ExportStage.TraceAndOptimize) throw new InvalidOperationException("Injected Trace and Optimize failure");
                };
                try { (plain, plainReport, plainBytes) = await ExportBytes(fixture, true); }
                finally { ExportTestHooks.FaultInjection = null; }
                (traced, tracedReport, tracedBytes) = await ExportBytes(fixture, true);
                IgnoreWithoutGraphics((plain, plainReport), (traced, tracedReport));
                Assert.That(Stages(plainReport), Is.EqualTo(new ExportStage?[] { ExportStage.TraceAndOptimize }));
                Assert.That(Stages(tracedReport), Is.Empty, "Trace and Optimize keeps the merge and the optimizer.\n" + Reasons(tracedReport));
                Assert.That(Renderers(traced), Is.EqualTo(new[] { "Face", "Hat", ExportMeshMerge.MergedName }));
                Assert.That(Renderers(traced), Is.EqualTo(Renderers(plain)));
                Assert.That(Nodes(plain), Does.Contain("Unmoved bone"));
                Assert.That(Nodes(traced), Does.Not.Contain("Unmoved bone"));
                // The fixture's hair rig hangs from the avatar root and nothing
                // moves it, so it joins the root, which the export writes as a joint.
                Assert.That(Nodes(traced).Except(new[] { "VR Vlog exported root joint" }), Is.SubsetOf(Nodes(plain)));
                var animator = traced.GetComponent<Animator>();
                foreach (var bone in new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
                             HumanBodyBones.LeftUpperArm, HumanBodyBones.RightHand, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightFoot })
                    Assert.That(animator.GetBoneTransform(bone), Is.Not.Null, bone + " stays a humanoid bone.");
                SameShape(Triangles(traced), Triangles(plain), "Trace and Optimize must not move any vertex");
                Assert.That(Shapes(traced), Is.EqualTo(Shapes(plain)), "Every shape keeps its name and its mesh.");
                Assert.That(Part(tracedBytes, "materials"), Is.EqualTo(Part(plainBytes, "materials")));
                Assert.That(Part(tracedBytes, "textures"), Is.EqualTo(Part(plainBytes, "textures")));
                Assert.That(Part(tracedBytes, "images"), Is.EqualTo(Part(plainBytes, "images")));
                Assert.That(Targets(tracedBytes), Is.EqualTo(Targets(plainBytes)).And.GreaterThan(0), "The hat's toggle stays in the FX copy.");
                foreach (var imported in new[] { plain, traced })
                {
                    var before = Triangles(imported);
                    imported.Runtime.Expression.SetWeight(ExpressionKey.Blink, 1); imported.Runtime.Process();
                    var after = Triangles(imported);
                    imported.Runtime.Expression.SetWeight(ExpressionKey.Blink, 0); imported.Runtime.Process();
                    Assert.That(before.Zip(after, (a, b) => Vector3.Distance(a, b)).Count(distance => distance > .001f), Is.EqualTo(3),
                        "The blink moves the three face vertices and nothing else.");
                }
                // Only the export copy gets it.
                Assert.That(fixture.Avatar.Source.GetComponent(OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize")), Is.Null);
                Assert.That(head.Find("Unmoved bone"), Is.Not.Null);
            }
            finally
            {
                if (plain != null) Object.DestroyImmediate(plain.gameObject);
                if (traced != null) Object.DestroyImmediate(traced.gameObject);
            }
        }

        // A face the FX does not play moves bones AAO sees no use for. They
        // and their parents stay, so the face writes the same motion as in the
        // export without Trace and Optimize.
        [Test]
        public async Task AFaceOutsideTheFxKeepsTheBonesItMoves()
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var transforms = new ExpressionTransformsSwitch(true);
            using var fixture = new Fixture(traceAndOptimize: false);
            var root = fixture.Avatar.Source.transform;
            var head = fixture.Avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            Transform Bone(string name, Transform parent, Vector3 position)
            {
                var bone = new GameObject(name).transform;
                bone.SetParent(parent, false); bone.localPosition = position;
                return bone;
            }
            // Two parents: one that only moves what is below it, one that does nothing.
            var holder = Bone("Ear holder", head, Vector3.up * .05f);
            holder.localRotation = Quaternion.Euler(0, 30, 0);
            var group = Bone("Ear group", holder, Vector3.zero);
            var ear = Bone("Ear", group, Vector3.right * .02f);
            fixture.Skin("Ear mesh", ear, Vector3.right * .05f);
            fixture.Skin("Pin", Bone("Unmoved bone", head, Vector3.up * .08f), Vector3.right * .1f);
            var bow = new AnimationClip { name = "Bow" };
            var path = AnimationUtility.CalculateTransformPath(ear, root);
            AnimationUtility.SetEditorCurve(bow, EditorCurveBinding.FloatCurve(path, typeof(Transform), "localEulerAnglesRaw.z"), AnimationCurve.Linear(0, 0, 1, 30));
            AnimationUtility.SetEditorCurve(bow, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .03f));
            AssetDatabase.CreateAsset(bow, fixture.Folder + "/Bow.anim");
            Vrm10Instance plain = null, traced = null;
            try
            {
                ExportRecoveryReport plainReport, tracedReport;
                byte[] plainBytes, tracedBytes;
                ExportTestHooks.FaultInjection = stage =>
                {
                    if (stage == ExportStage.TraceAndOptimize) throw new InvalidOperationException("Injected Trace and Optimize failure");
                };
                try { (plain, plainReport, plainBytes) = await ExportBytes(fixture, true, true, bow); }
                finally { ExportTestHooks.FaultInjection = null; }
                (traced, tracedReport, tracedBytes) = await ExportBytes(fixture, true, true, bow);
                IgnoreWithoutGraphics((plain, plainReport), (traced, tracedReport));
                Assert.That(Stages(tracedReport), Is.Empty, Reasons(tracedReport));
                Assert.That(Nodes(traced), Is.SupersetOf(new[] { "Ear holder", "Ear group", "Ear" }).And.Not.Contain("Unmoved bone"));
                var moved = Motion(tracedBytes);
                Assert.That(moved.Select(track => track.Split(' ')[0]).Distinct(), Is.EqualTo(new[] { "Ear" }));
                Assert.That(moved, Is.EqualTo(Motion(plainBytes)));
            }
            finally
            {
                if (plain != null) Object.DestroyImmediate(plain.gameObject);
                if (traced != null) Object.DestroyImmediate(traced.gameObject);
            }
        }

        // Every bone a face moves, with the property and its values over time.
        static string[] Motion(byte[] bytes)
        {
            var json = GlbDocument.Read(bytes).Json;
            var extension = (Dictionary<string, object>)((Dictionary<string, object>)json["extensions"])[ExpressionAnimationData.Extension];
            var nodes = (List<object>)json["nodes"];
            return ExpressionAnimationData.ReadTransforms(extension, ExpressionAnimationData.ReadDocument(extension)).SelectMany(face => face.Tracks)
                .Select(track => ((Dictionary<string, object>)nodes[track.Node])["name"] + " " + track.Property + " " +
                                 string.Join(" ", new[] { 0, .25, .5, 1 }.SelectMany(time => track.Curves.Select(curve => curve.Evaluate(time).ToString("F5")))))
                .OrderBy(track => track, StringComparer.Ordinal).ToArray();
        }

        // An avatar's own Trace and Optimize may remove what is unused too. The
        // humanoid bones no mesh is weighted to stay, so the optimizer is not
        // left out, with and without the exporter's merge.
        [TestCase(false)]
        [TestCase(true)]
        public async Task TheAvatarsOwnTraceAndOptimizeKeepsTheHumanoid(bool merge)
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture(removesUnused: true);
            Vrm10Instance imported = null;
            try
            {
                ExportRecoveryReport report;
                (imported, report) = await Export(fixture, merge);
                IgnoreWithoutGraphics((imported, report));
                Assert.That(Stages(report), Is.Empty, Reasons(report));
                var animator = imported.GetComponent<Animator>();
                var source = fixture.Avatar.Source.GetComponent<Animator>();
                foreach (var bone in Enumerable.Range(0, (int)HumanBodyBones.LastBone).Select(index => (HumanBodyBones)index))
                    Assert.That(animator.GetBoneTransform(bone) != null, Is.EqualTo(source.GetBoneTransform(bone) != null), bone.ToString());
            }
            finally { if (imported != null) Object.DestroyImmediate(imported.gameObject); }
        }

        // Each failure leaves out one more step: first the added Trace and
        // Optimize, then the merge. After that nothing of AAO runs on an avatar
        // that authored nothing for it; on one with its own Trace and Optimize
        // the rest of the optimizer goes next. A strict export (保存) leaves out
        // the two the export added.
        [TestCase(false, 1, true)]
        [TestCase(false, 2, true)]
        [TestCase(true, 2, true)]
        [TestCase(false, 1, false)]
        [TestCase(false, 2, false)]
        public async Task EachFailureLeavesOutOneMoreStep(bool own, int times, bool lenient)
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture(traceAndOptimize: own);
            // A strict export converts only lilToon materials.
            foreach (var skin in fixture.Avatar.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial.shader = Shader.Find("lilToon");
            Vrm10Instance imported = null;
            var failures = 0;
            ExportTestHooks.ConversionFaultInjection = copy =>
            {
                if (failures++ < times) throw new InvalidOperationException("Injected conversion failure");
            };
            try
            {
                ExportRecoveryReport report;
                (imported, report) = await Export(fixture, true, lenient);
                IgnoreWithoutGraphics((imported, report));
                Assert.That(report.Succeeded, Is.True);
                var steps = own ? new ExportStage?[] { ExportStage.MeshMerge, ExportStage.Optimizing } : new ExportStage?[] { ExportStage.TraceAndOptimize, ExportStage.MeshMerge };
                Assert.That(Stages(report), Is.EqualTo(steps.Take(times)));
                Assert.That(Renderers(imported), Is.EqualTo(times == 1 ? new[] { "Face", "Hat", ExportMeshMerge.MergedName } : new[] { "Back", "Face", "Front", "Hat" }));
            }
            finally
            {
                ExportTestHooks.ConversionFaultInjection = null;
                if (imported != null) Object.DestroyImmediate(imported.gameObject);
            }
        }

        // A failure after the merge was added leaves out the merge first and
        // keeps the rest of the optimizer, for a strict export (保存) too: the
        // merge is the export's own.
        [TestCase(true)]
        [TestCase(false)]
        public async Task AFailureAfterTheMergeLeavesOutOnlyTheMerge(bool lenient)
        {
            RequireInstalledTools();
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new Fixture();
            // A strict export converts only lilToon materials.
            foreach (var skin in fixture.Avatar.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial.shader = Shader.Find("lilToon");
            Vrm10Instance imported = null;
            var failures = 0;
            ExportTestHooks.ConversionFaultInjection = copy =>
            {
                if (failures++ == 0) throw new InvalidOperationException("Injected conversion failure");
            };
            try
            {
                ExportRecoveryReport report;
                (imported, report) = await Export(fixture, true, lenient);
                IgnoreWithoutGraphics((imported, report));
                Assert.That(report.Succeeded, Is.True);
                Assert.That(Stages(report), Is.EqualTo(new ExportStage?[] { ExportStage.MeshMerge }));
                Assert.That(Renderers(imported), Is.EqualTo(new[] { "Back", "Face", "Front", "Hat" }));
            }
            finally
            {
                ExportTestHooks.ConversionFaultInjection = null;
                if (imported != null) Object.DestroyImmediate(imported.gameObject);
            }
        }
    }
}
