using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using VRVlog.LilToonExporter.Vendor.UniGLTF;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    public sealed class PhysBoneSpringExportTests
    {
        static Component PhysBone(GameObject target)
        {
            var type = OptionalTools.Require(PhysBoneSpringExport.PhysBoneType, "Real VRChat SDK integration test; SDK-free export is covered separately.");
            return target.AddComponent(type);
        }
        static Transform Child(Transform root, string name, Vector3 position)
        { var t = new GameObject(name).transform; t.SetParent(root, false); t.localPosition = position; return t; }
        static void AssertUniqueJoints(GameObject avatar)
        {
            var joints = avatar.GetComponent<Vrm10Instance>().SpringBone.Springs.SelectMany(s => s.Joints).ToArray();
            Assert.That(joints.Distinct().Count(), Is.EqualTo(joints.Length), "VRM also prohibits sharing terminal joints.");
        }
        static void References(Component component, string name, params Object[] values)
        {
            using var data = new SerializedObject(component);
            var list = data.FindProperty(name); list.arraySize = values.Length;
            for (var i = 0; i < values.Length; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
            data.ApplyModifiedPropertiesWithoutUndo();
        }
        static void Set(Component component, string name, object value)
        {
            using var data = new SerializedObject(component);
            var p = data.FindProperty(name);
            // VRChat SDK 3.7.x has no such field and always behaves as true, the exporter's fallback.
            if (p == null && name == "ignoreOtherPhysBones") Assert.Ignore("ignoreOtherPhysBones needs VRChat SDK 3.8.0 or later.");
            Assert.That(p, Is.Not.Null, name);
            if (value is Vector3 v) p.vector3Value = v;
            else if (value is float f) p.floatValue = f;
            else if (value is bool b) p.boolValue = b;
            else if (value is int n) p.intValue = n;
            else if (value is AnimationCurve curve) p.animationCurveValue = curve;
            else if (value is Object reference) p.objectReferenceValue = reference;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        // Real VRChat avatars select NDMF's VRChat platform. Fill the playable
        // layers as the SDK inspector does for a new avatar (all default), so
        // AAO 1.7 reads its default controllers instead of a null layer.

        // A real avatar body is skinned to its humanoid bones. Weight one
        // triangle to each mapped bone so the body, not the test, owns them.
        static SkinnedMeshRenderer AddWeightedBody(GameObject root, Material material)
        {
            var animator = root.GetComponent<Animator>();
            var bones = Enumerable.Range(0, (int)HumanBodyBones.LastBone).Select(bone => animator.GetBoneTransform((HumanBodyBones)bone))
                .Where(bone => bone != null).ToArray();
            Assert.That(UniVrmOneClickExporter.RequiredHumanBones.All(bone => bones.Contains(animator.GetBoneTransform(bone))), Is.True);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            var vertices = new List<Vector3>(); var weights = new List<BoneWeight>(); var triangles = new List<int>();
            for (var i = 0; i < bones.Length; i++)
            {
                var center = root.transform.InverseTransformPoint(bones[i].position);
                triangles.AddRange(new[] { vertices.Count, vertices.Count + 1, vertices.Count + 2 });
                vertices.AddRange(new[] { center + new Vector3(-.02f, 0, .02f), center + new Vector3(.02f, 0, .02f), center + new Vector3(0, .03f, .02f) });
                weights.AddRange(Enumerable.Repeat(new BoneWeight { boneIndex0 = i, weight0 = 1 }, 3));
            }
            var mesh = new Mesh { name = "Weighted humanoid body" };
            mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0);
            mesh.SetNormals(Enumerable.Repeat(Vector3.forward, vertices.Count).ToList());
            mesh.SetUVs(0, Enumerable.Repeat(Vector2.zero, vertices.Count).ToList());
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = bones.Select(bone => bone.worldToLocalMatrix * body.transform.localToWorldMatrix).ToArray();
            body.sharedMesh = mesh; body.bones = bones; body.rootBone = bones[0];
            body.sharedMaterials = new[] { material };
            return body;
        }

        sealed class OwnedMesh : IDisposable
        {
            internal readonly Mesh Mesh;
            internal OwnedMesh(Mesh mesh) => Mesh = mesh;
            public void Dispose() { if (Mesh != null) Object.DestroyImmediate(Mesh); }
        }

        [Test]
        public void PreparedCopyWithoutRequiredHumanBonesOrRootAnimatorStopsAndNamesThem()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidatePreparedHumanoid(fixture.Source, fixture.Copy));
            var copyAnimator = fixture.Copy.GetComponent<Animator>();
            Object.DestroyImmediate(copyAnimator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).gameObject);
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidatePreparedHumanoid(fixture.Source, fixture.Copy));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.LostRequiredHumanBones + "LeftUpperLeg, LeftLowerLeg, LeftFoot"));
            Assert.That(error.Message, Does.Contain("元のアバターは変更していません"));
            Assert.That(fixture.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftFoot) != null, Is.True,
                "Only the disposable copy may lose bones.");
            Object.DestroyImmediate(copyAnimator);
            error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidatePreparedHumanoid(fixture.Source, fixture.Copy));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.LostHumanoidAnimator));
            Assert.That(error.Message, Does.Contain("元のアバターは変更していません"));
        }

        [Test]
        public void PreparedCopyWithBonesOutOfHumanoidOrderStopsAndNamesThem()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var copyAnimator = fixture.Copy.GetComponent<Animator>();
            var spine = copyAnimator.GetBoneTransform(HumanBodyBones.Spine);
            var driver = new GameObject("driver").transform;
            driver.SetParent(fixture.Copy.transform, false);
            spine.SetParent(driver, true);
            Assert.That(copyAnimator.GetBoneTransform(HumanBodyBones.Spine), Is.SameAs(spine));
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidatePreparedHumanoid(fixture.Source, fixture.Copy));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.MovedHumanBones + "Spine"));
            Assert.That(error.Message, Does.Contain("元のアバターは変更していません"));
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidatePreparedHumanoid(fixture.Source, fixture.Source));
        }

        [Test]
        public void NonHumanoidSourceStopsBeforeExportAndNamesMissingBones()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidateSourceHumanoid(fixture.Source));
            var animator = fixture.Source.GetComponent<Animator>();
            Object.DestroyImmediate(animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).gameObject);
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateSourceHumanoid(fixture.Source));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.SourceMissingHumanBones + "LeftUpperLeg, LeftLowerLeg, LeftFoot"));
            var avatar = animator.avatar;
            animator.avatar = null;
            error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateSourceHumanoid(fixture.Source));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.SourceNotHumanoid));
            animator.avatar = avatar;
            Object.DestroyImmediate(animator);
            error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateSourceHumanoid(fixture.Source));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.SourceNotHumanoid));
        }

        // A humanoid whose only renderer has no MeshFilter used to be saved as a
        // VRM with no mesh. The check the board's export runs rejects it; where
        // the check sits in the export is not covered here.
        [Test]
        public void MeshRendererWithoutMeshFilterSourceStopsBeforeExport()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Object.DestroyImmediate(skin);
            var body = new GameObject("Body");
            body.transform.SetParent(fixture.Source.transform, false);
            body.AddComponent<MeshRenderer>();
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidateSourceHumanoid(fixture.Source));
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateSourceHasMesh(fixture.Source));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.SourceHasNoMesh));
        }

        [Test]
        public void NullSkinnedMeshSourceStopsBeforeExport()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var skins = fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Object.DestroyImmediate(skins[1]);
            skins[0].sharedMesh = null;
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateSourceHasMesh(fixture.Source));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.SourceHasNoMesh));
        }

        [Test]
        public void MeshOnInactiveChildPassesSourceMeshCheck()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var skins = fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Object.DestroyImmediate(skins[1]);
            skins[0].gameObject.SetActive(false);
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidateSourceHasMesh(fixture.Source));
        }

        [Test]
        public void OutputWithoutMeshIsRejected()
        {
            var asset = new Dictionary<string, object> { ["version"] = "2.0" };
            var empty = GlbDocument.Create(new Dictionary<string, object> { ["asset"] = asset }, null).Write();
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateOutputHasMesh(empty));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.OutputHasNoMesh));
            var withMesh = GlbDocument.Create(new Dictionary<string, object>
                { ["asset"] = asset, ["meshes"] = new List<object> { new Dictionary<string, object>() } }, null).Write();
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidateOutputHasMesh(withMesh));
        }

        [Test]
        public void OutputWithBonesOutOfHumanoidOrderIsRejected()
        {
            // nodes: 0 root, 1 hips, 2 spine, 3 head, 4 a copy of the skeleton outside the hips.
            byte[] Vrm(long spineParent)
            {
                var nodes = new List<object>();
                for (var i = 0; i < 5; i++) nodes.Add(new Dictionary<string, object> { ["name"] = "n" + i });
                void Child(long parent, long child) => ((Dictionary<string, object>)nodes[(int)parent])["children"] = new List<object> { child };
                ((Dictionary<string, object>)nodes[0])["children"] = new List<object> { 1L, 4L };
                Child(spineParent, 2);
                Child(2, 3);
                Dictionary<string, object> Bone(long node) => new Dictionary<string, object> { ["node"] = node };
                var vrm = new Dictionary<string, object> { ["humanoid"] = new Dictionary<string, object> { ["humanBones"] =
                    new Dictionary<string, object> { ["hips"] = Bone(1), ["spine"] = Bone(2), ["head"] = Bone(3) } } };
                return GlbDocument.Create(new Dictionary<string, object> { ["asset"] = new Dictionary<string, object> { ["version"] = "2.0" },
                    ["nodes"] = nodes, ["extensions"] = new Dictionary<string, object> { ["VRMC_vrm"] = vrm } }, null).Write();
            }
            Assert.DoesNotThrow(() => UniVrmOneClickExporter.ValidateOutputHumanoid(Vrm(1)));
            var error = Assert.Throws<InvalidOperationException>(() => UniVrmOneClickExporter.ValidateOutputHumanoid(Vrm(4)));
            Assert.That(error.Message, Is.EqualTo(UniVrmOneClickExporter.MovedHumanBones + "Spine"));
        }

        // A generic AAO avatar uses its root Animator controller, unlike a
        // VRChat descriptor or authored Vrm10Instance. Give the synthetic
        // generic fixture a real idle controller without altering AAO settings.
        sealed class StaticAnimatorController : IDisposable
        {
            internal readonly AnimatorController Controller;
            readonly Animator animator;
            readonly RuntimeAnimatorController previous;
            readonly AnimatorStateMachine machine;
            readonly AnimatorState idle;

            internal StaticAnimatorController(Animator target)
            {
                animator = target; previous = target.runtimeAnimatorController;
                Controller = new AnimatorController { name = "PhysBone generic fixture controller" };
                Controller.AddLayer("Base Layer");
                machine = Controller.layers[0].stateMachine;
                idle = machine.AddState("Idle"); idle.writeDefaultValues = false;
                machine.defaultState = idle;
                animator.runtimeAnimatorController = Controller;
            }

            public void Dispose()
            {
                if (animator != null) animator.runtimeAnimatorController = previous;
                Object.DestroyImmediate(idle); Object.DestroyImmediate(machine); Object.DestroyImmediate(Controller);
            }
        }

        [Test]
        public void HumanoidBonesStayOutOfChainsAndWhatHangsFromThemStillSwings()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var animator = fixture.Copy.GetComponent<Animator>();
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var strap = Child(animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg), "Strap", new Vector3(-.2f, .8f, 0));
            var strapTip = Child(strap, "Strap tip", new Vector3(-.2f, .6f, 0));
            PhysBone(hips.gameObject);
            var warnings = new List<string>();
            PhysBoneSpringExport.Convert(fixture.Source, fixture.Copy, warnings);
            var joints = fixture.Copy.GetComponent<Vrm10Instance>().SpringBone.Springs
                .SelectMany(spring => spring.Joints).Select(joint => joint.transform).ToArray();
            var humanoid = Enumerable.Range(0, (int)HumanBodyBones.LastBone)
                .Select(bone => animator.GetBoneTransform((HumanBodyBones)bone)).Where(bone => bone != null);
            Assert.That(joints.Intersect(humanoid), Is.Empty);
            Assert.That(joints, Has.Member(strap).And.Member(strapTip));
            Assert.That(warnings, Has.Some.Contains("Humanoidのボーン"));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void BonesBetweenHumanoidBonesStayOutOfChains(int multi)
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var animator = fixture.Copy.GetComponent<Animator>();
            var neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            var between = Child(animator.GetBoneTransform(HumanBodyBones.Chest), "Between", neck.localPosition);
            neck.SetParent(between, true);
            var cape = Child(between, "Cape", Vector3.back * .1f);
            cape.SetAsFirstSibling();
            Child(cape, "Cape tip", Vector3.down * .1f);
            var pb = PhysBone(animator.GetBoneTransform(HumanBodyBones.Hips).gameObject);
            Set(pb, "multiChildType", multi);
            PhysBoneSpringExport.Convert(fixture.Source, fixture.Copy, new List<string>());
            var joints = fixture.Copy.GetComponent<Vrm10Instance>().SpringBone.Springs
                .SelectMany(spring => spring.Joints).Select(joint => joint.transform).ToArray();
            Assert.That(joints, Has.No.Member(between));
            Assert.That(joints, Has.Member(cape));
        }

        [Test]
        public void AHumanoidRootThatNeverMovedDoesNotWarn()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var head = fixture.Copy.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var left = Child(head, "Hair left", Vector3.left * .1f);
            Child(left, "Hair left tip", Vector3.down * .1f);
            var right = Child(head, "Hair right", Vector3.right * .1f);
            Child(right, "Hair right tip", Vector3.down * .1f);
            PhysBone(head.gameObject);
            var warnings = new List<string>();
            PhysBoneSpringExport.Convert(fixture.Source, fixture.Copy, warnings);
            Assert.That(fixture.Copy.GetComponent<Vrm10Instance>().SpringBone.Springs, Has.Count.EqualTo(2));
            Assert.That(warnings, Has.None.Contains("Humanoidのボーン"));
        }

        [TestCase(0, 2)]
        [TestCase(1, 2)]
        [TestCase(2, 3)]
        public void BranchesAndVirtualEndpointsHaveOneOwnerAndKeepSource(int multi, int expectedChains)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Root", Vector3.zero);
                Child(root, "a", new Vector3(-.1f, -.1f, 0));
                Child(root, "b", new Vector3(.1f, -.1f, 0));
                var pb = PhysBone(root.gameObject);
                Set(pb, "multiChildType", multi); Set(pb, "endpointPosition", new Vector3(0, -.1f, 0));
                copy = Object.Instantiate(source);
                var report = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(report.Chains, Is.EqualTo(expectedChains));
                var springs = copy.GetComponent<Vrm10Instance>().SpringBone.Springs;
                var moving = springs.SelectMany(s => s.Joints.Take(s.Joints.Count - 1)).ToArray();
                Assert.That(moving.Distinct().Count(), Is.EqualTo(moving.Length));
                AssertUniqueJoints(copy);
                Assert.That(springs.All(s => s.Center == null), Is.True);
                Assert.That(source.GetComponentsInChildren<Transform>().Length, Is.EqualTo(4));
                Assert.That(source.GetComponentsInChildren<VRM10SpringBoneJoint>(), Is.Empty);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase(true, .2f, VRM10SpringBoneColliderTypes.SphereInside)]
        [TestCase(true, .19f, VRM10SpringBoneColliderTypes.SphereInside)]
        [TestCase(true, 0f, VRM10SpringBoneColliderTypes.SphereInside)]
        [TestCase(true, .21f, VRM10SpringBoneColliderTypes.CapsuleInside)]
        [TestCase(false, .2f, VRM10SpringBoneColliderTypes.Capsule)]
        public void AnInsideCapsuleWithoutLengthGoesOutAsASphere(bool inside, float height, VRM10SpringBoneColliderTypes expected)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                var scaled = Child(source.transform, "Scaled", new Vector3(.1f, .2f, .3f));
                scaled.localScale = Vector3.one * 2;
                var collider = scaled.gameObject.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "shapeType", 1); Set(collider, "insideBounds", inside);
                Set(collider, "radius", .1f); Set(collider, "height", height); Set(collider, "position", new Vector3(.4f, .5f, .6f));
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("colliders"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
                }
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var output = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().ColliderGroups.Single().Colliders.Single();
                Assert.That(output.ColliderType, Is.EqualTo(expected));
                Assert.That(output.Radius, Is.EqualTo(inside ? .2f : .1f).Within(.0001));
                if (expected == VRM10SpringBoneColliderTypes.SphereInside)
                    Assert.That(Vector3.Distance(output.Offset, new Vector3(.4f, .5f, .6f)), Is.LessThan(.0001f));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public async Task InsideColliderRadiusComesBackFromTheFileUnchanged()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var head = fixture.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var hair = Child(head, "Hair", Vector3.forward * .1f);
            Child(hair, "Hair tip", Vector3.down * .1f);
            var pb = PhysBone(hair.gameObject);
            var scaled = Child(head, "Scaled", Vector3.zero);
            scaled.localScale = Vector3.one * 10;
            var collider = scaled.gameObject.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
            Set(collider, "shapeType", 0); Set(collider, "insideBounds", true); Set(collider, "radius", .1f);
            using (var data = new SerializedObject(pb))
            {
                var list = data.FindProperty("colliders"); list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
            }
            foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial.shader = Shader.Find("lilToon");
            Vrm10Instance imported = null;
            try
            {
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Inside collider", "Tests", exporterVersion: null,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None });
                imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller());
                var restored = imported.SpringBone.Springs.Single().ColliderGroups.Single().Colliders.Single();
                Assert.That(restored.Radius, Is.EqualTo(1f).Within(.00001));
                Assert.That(restored.transform.lossyScale.x, Is.EqualTo(10f).Within(.001));
            }
            finally { if (imported != null) Object.DestroyImmediate(imported.gameObject); }
        }

        [Test]
        public void InsideCollidersUseTheScaleOfTheirRootTransform()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                var holder = Child(source.transform, "Holder", Vector3.zero);
                holder.localScale = Vector3.one * 3;
                var scaled = Child(source.transform, "Scaled", Vector3.zero);
                scaled.localScale = Vector3.one * 10;
                var collider = holder.gameObject.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "shapeType", 0); Set(collider, "insideBounds", true); Set(collider, "radius", .1f);
                using (var data = new SerializedObject(collider))
                {
                    data.FindProperty("rootTransform").objectReferenceValue = scaled; data.ApplyModifiedPropertiesWithoutUndo();
                }
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("colliders"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
                }
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var output = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().ColliderGroups.Single().Colliders.Single();
                Assert.That(output.Radius, Is.EqualTo(1f).Within(.001));
            }
            finally { Object.DestroyImmediate(source); if (copy != null) Object.DestroyImmediate(copy); }
        }

        [TestCase(0, true, 1f)]
        [TestCase(1, true, .95f)]
        [TestCase(0, false, .1f)]
        [TestCase(1, false, .1f)]
        public void InsideCollidersKeepTheirWorldSizeOnAScaledRootTransform(int shape, bool inside, float expectedRadius)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                var scaled = Child(source.transform, "Scaled", Vector3.zero);
                scaled.localScale = shape == 0 ? Vector3.one * 10 : new Vector3(-9.5f, 2, 1);
                var collider = scaled.gameObject.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "shapeType", shape); Set(collider, "insideBounds", inside);
                Set(collider, "radius", .1f); Set(collider, "height", .4f);
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("colliders"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
                }
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var output = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().ColliderGroups.Single().Colliders.Single();
                Assert.That(output.Radius, Is.EqualTo(expectedRadius).Within(.001));
                // The capsule's ends stay in the collider's own units: the node's scale moves them.
                if (shape == 1) Assert.That(Vector3.Distance(output.Offset, output.Tail), Is.EqualTo(.2f).Within(.001));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void CurvesCollidersAndLimitsUseRealSdkSerializedValues()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                Set(pb, "endpointPosition", Vector3.down * .1f);
                Set(pb, "pull", .4f); Set(pb, "pullCurve", AnimationCurve.Linear(0, 1, 1, .5f));
                Set(pb, "radius", .02f); Set(pb, "limitType", 1); Set(pb, "maxAngleX", 30f);
                var collider = source.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "shapeType", 1); Set(collider, "height", .3f); Set(collider, "radius", .05f);
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("colliders"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
                }
                copy = Object.Instantiate(source);
                var report = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(report.Colliders, Is.EqualTo(1));
                var spring = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single();
                Assert.That(spring.Joints[0].m_stiffnessForce, Is.EqualTo(2.8235f).Within(.001));
                Assert.That(spring.Joints[1].m_stiffnessForce, Is.LessThan(spring.Joints[0].m_stiffnessForce));
                Assert.That(spring.Joints[0].m_pitch, Is.EqualTo(30 * Mathf.Deg2Rad).Within(.001));
                var output = spring.ColliderGroups.Single().Colliders.Single();
                Assert.That(output.ColliderType, Is.EqualTo(VRM10SpringBoneColliderTypes.Capsule));
                Assert.That(Vector3.Distance(output.Offset, output.Tail), Is.EqualTo(.2f).Within(.001));
                Assert.That(output.transform.parent, Is.EqualTo(copy.transform));
                Assert.That(output.transform.localToWorldMatrix, Is.EqualTo(copy.transform.localToWorldMatrix));
                Assert.That(source.GetComponentsInChildren<VRM10SpringBoneCollider>(), Is.Empty);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        const string AllMotionImmobileWarning = ": Immobile（All Motion）は割合に応じて硬さを上げて近似しました。";
        const string WorldImmobileWarning = ": Immobile（World）はアプリの安定化（揺れの基準をモデルのルートにする）に委ねました。";

        // World is left to the app, which centres exported springs on the
        // model root; only All Motion raises the exported stiffness.
        [TestCase(0, 7.0588f)]
        [TestCase(1, 2.8235f)]
        public void AllMotionImmobileRaisesStiffnessWhileWorldIsLeftToTheApp(int immobileType, float stiffness)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                Set(pb, "endpointPosition", Vector3.down * .1f);
                Set(pb, "pull", .4f); Set(pb, "spring", .2f); Set(pb, "gravity", 0f);
                Set(pb, "immobileType", immobileType); Set(pb, "immobile", .6f); Set(pb, "gravityFalloff", .5f);
                copy = Object.Instantiate(source);
                var warnings = new List<string>();
                PhysBoneSpringExport.Convert(source, copy, warnings);
                var joint = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints[0];
                Assert.That(joint.m_stiffnessForce, Is.EqualTo(stiffness).Within(.001));
                Assert.That(joint.m_dragForce, Is.EqualTo(.7059f).Within(.001));
                Assert.That(warnings.Contains("Hair" + AllMotionImmobileWarning), Is.EqualTo(immobileType == 0));
                Assert.That(warnings.Contains("Hair" + WorldImmobileWarning), Is.EqualTo(immobileType != 0));
                Assert.That(warnings.Contains("Hair: Gravity Falloffは書き出し時の角度と揺れの大きさから重力と硬さに換算しました。"), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void FullAllMotionImmobileStopsAtTheHoldingForce()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                Set(pb, "endpointPosition", Vector3.down * .1f);
                Set(pb, "pull", .4f); Set(pb, "spring", 0f);
                Set(pb, "immobileType", 0); Set(pb, "immobile", 1f);
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var joint = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints[0];
                Assert.That(joint.m_stiffnessForce, Is.EqualTo(PhysBoneMotionMapping.HoldingForce(.1f)).Within(.001));
                Assert.That(joint.m_dragForce, Is.EqualTo(1f).Within(.001));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        // The solver writes back the last joint's stored rotation, so without a
        // tail the last bone would not turn with the swing of its parent.
        [Test]
        public void ALastBoneScaledToZeroGetsNoFollowingTail()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                var tip = Child(root, "HairTip", Vector3.down * .1f);
                var end = Child(tip, "HairEnd", Vector3.down * .2f);
                end.localScale = Vector3.zero;
                PhysBone(root.gameObject);
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var joints = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints;
                Assert.That(joints.Select(j => j.name), Is.EqualTo(new[] { "Hair", "HairTip", "HairEnd" }));
            }
            finally
            {
                Object.DestroyImmediate(source);
                if (copy != null) Object.DestroyImmediate(copy);
            }
        }

        [Test]
        public void ARealLastBoneGetsAShortTailThatFollowsItsParent()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                var tip = Child(root, "HairTip", Vector3.down * .1f);
                Child(tip, "HairEnd", Vector3.down * .2f);
                var pb = PhysBone(root.gameObject);
                copy = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var joints = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints;
                Assert.That(joints.Take(3).Select(j => j.name), Is.EqualTo(new[] { "Hair", "HairTip", "HairEnd" }));
                Assert.That(joints.Count, Is.EqualTo(4));
                var end = joints[2];
                var tail = joints[3].transform;
                Assert.That(tail.parent, Is.SameAs(end.transform));
                Assert.That(Vector3.Distance(tail.localPosition, Vector3.down * .05f), Is.LessThan(1e-6));
                Assert.That(end.m_stiffnessForce, Is.EqualTo(PhysBoneMotionMapping.HoldingForce(.05f)).Within(1e-3));
                Assert.That(end.m_dragForce, Is.EqualTo(1));
                Assert.That(end.m_gravityPower, Is.EqualTo(0));
                Assert.That(joints[1].m_dragForce, Is.LessThan(1), "The bones before the tail keep their own motion.");
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase(2, true)][TestCase(7, false)]
        public void PlaneInsideBoundsAndUnknownShapesDoNotStopConversion(int shape, bool inside)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "Hair", Vector3.zero);
                Child(root, "HairTip", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject);
                Set(pb, "endpointPosition", Vector3.down * .1f);
                var holder = Child(source.transform, "Collider_plane", Vector3.zero);
                var collider = holder.gameObject.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "shapeType", shape); Set(collider, "insideBounds", inside);
                References(pb, "colliders", collider);
                copy = Object.Instantiate(source);
                var warnings = new List<string>();
                var fallbacks = new ExportFallbackReport();
                var report = PhysBoneSpringExport.Convert(source, copy, warnings, fallbacks);
                var spring = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single();
                Assert.That(spring.Joints, Is.Not.Empty);
                // The same pass that warns also records what the confirmation dialog lists.
                var fallback = fallbacks.Items.Single();
                Assert.That(fallback.Kind, Is.EqualTo(shape == 2 ? ExportFallbackKind.PlaneInsideBounds : ExportFallbackKind.ColliderSkipped));
                Assert.That(fallback.Names, Is.EqualTo(new[] { "Collider_plane" }));
                Assert.That(fallback.Paths, Is.EqualTo(new[] { "Collider_plane" }));
                Assert.That(ExportFallbackConfirmation.Targets(fallbacks, source), Is.EqualTo(new[] { holder.gameObject }));
                if (shape == 2)
                {
                    Assert.That(report.Colliders, Is.EqualTo(1));
                    Assert.That(spring.ColliderGroups.Single().Colliders.Single().ColliderType, Is.EqualTo(VRM10SpringBoneColliderTypes.Plane));
                    Assert.That(warnings.Any(w => w.Contains("Inside Bounds") && w.Contains("Collider_plane")), Is.True);
                }
                else
                {
                    Assert.That(report.Colliders, Is.EqualTo(0));
                    Assert.That(spring.ColliderGroups, Is.Empty);
                    Assert.That(warnings.Any(w => w.Contains("当たり判定から外しました") && w.Contains("Collider_plane")), Is.True);
                }
                Assert.That(source.GetComponentsInChildren<VRM10SpringBoneCollider>(), Is.Empty);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void ExistingVrmSettingsWinAndRemovedExplicitRootsDoNotAnimateTheBody()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var hair = Child(source.transform, "Hair", Vector3.up);
                var pb = PhysBone(source); Set(pb, "rootTransform", hair);
                Set(pb, "endpointPosition", Vector3.up * .1f);
                copy = Object.Instantiate(source);
                var copiedHair = copy.transform.Find("Hair");
                var instance = copy.AddComponent<Vrm10Instance>();
                var authored = copiedHair.gameObject.AddComponent<VRM10SpringBoneJoint>(); authored.m_dragForce = .123f;
                var tip = Child(copiedHair, "Tip", Vector3.up * .1f).gameObject.AddComponent<VRM10SpringBoneJoint>();
                instance.SpringBone.Springs.Add(new Vrm10InstanceSpringBone.Spring("authored") { Joints = { authored, tip } });
                Assert.That(PhysBoneSpringExport.Convert(source, copy, new List<string>()).Converted, Is.Zero);
                Assert.That(authored.m_dragForce, Is.EqualTo(.123f));
                PhysBoneSpringExport.PruneRemovedRoots(copy, t => t == copiedHair, new List<string>());
                Assert.That(copy.GetComponents<Component>().Any(PhysBoneSpringExport.IsPhysBone), Is.False);
                Assert.That(source.GetComponents<Component>().Any(PhysBoneSpringExport.IsPhysBone), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void AbsentSdkAndRigidModelsRemainValidWithoutInventedSprings()
        {
            var source = new GameObject("rigid"); var copy = Object.Instantiate(source);
            try
            {
                Assert.That(PhysBoneSpringExport.Convert(source, copy, new List<string>()).Sources, Is.Zero);
                Assert.That(copy.GetComponent<Vrm10Instance>(), Is.Null);
                Assert.Throws<InvalidOperationException>(() => PhysBoneSpringExport.Convert(source, source, null));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void IgnoredSubtreesDisabledBonesAndOverlappingOwnersAreExplicit()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.zero);
                var ignored = Child(root, "ignored", Vector3.left);
                Child(ignored, "ignoredTip", Vector3.down);
                var kept = Child(root, "kept", Vector3.right);
                Child(kept, "keptTip", Vector3.down);
                var pb = PhysBone(root.gameObject);
                Set(pb, "endpointPosition", Vector3.down * .1f);
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("ignoreTransforms"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = ignored;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                var disabled = PhysBone(Child(source.transform, "disabled", Vector3.zero).gameObject);
                ((Behaviour)disabled).enabled = false;
                copy = Object.Instantiate(source);
                var warnings = new List<string>();
                var report = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(report.Converted, Is.EqualTo(1)); Assert.That(report.Skipped, Is.EqualTo(1));
                Assert.That(copy.transform.Find("root/ignored").GetComponentsInChildren<VRM10SpringBoneJoint>(), Is.Empty);
                Assert.That(warnings.Any(w => w.Contains("無効または非表示")), Is.True);
                Object.DestroyImmediate(copy);
                var second = PhysBone(source); Set(second, "rootTransform", root);
                copy = Object.Instantiate(source);
                report = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(report.Converted, Is.EqualTo(2), "The second PB can retain the first PB's ignored branch.");
                AssertUniqueJoints(copy);
                Assert.That(warnings.Any(w => w.Contains("優先対象")), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        // VRChat collects every other PhysBone's root for Ignore Other Phys Bones,
        // enabled or not. Turning a nested PB off must not hand its bones to the
        // PB above, which would swing them with its settings.
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        public void AnInactiveNestedPhysBoneStaysOutOfAParentThatIgnoresOthers(bool hiddenHolder, bool ignoreOthers)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var parentRoot = Child(source.transform, "parent", Vector3.up);
                var middle = Child(parentRoot, "middle", Vector3.down * .1f);
                var childRoot = Child(middle, "child", Vector3.down * .1f);
                Child(childRoot, "childTip", Vector3.down * .1f);
                var parent = PhysBone(parentRoot.gameObject);
                Set(parent, "ignoreOtherPhysBones", ignoreOthers);
                var holder = Child(source.transform, "holder", Vector3.zero);
                var child = PhysBone(holder.gameObject); Set(child, "rootTransform", childRoot);
                if (hiddenHolder) holder.gameObject.SetActive(false); else ((Behaviour)child).enabled = false;
                copy = Object.Instantiate(source); var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Skipped, Is.EqualTo(1));
                Assert.That(warnings.Any(w => w.Contains("無効または非表示")), Is.True);
                var spring = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single();
                Assert.That(spring.Joints.Take(2).Select(j => j.name), Is.EqualTo(new[] { "parent", "middle" }));
                var nested = new[] { "parent/middle/child", "parent/middle/child/childTip" }
                    .Select(path => copy.transform.Find(path).GetComponent<VRM10SpringBoneJoint>() != null);
                Assert.That(nested, Is.EqualTo(new[] { !ignoreOthers, !ignoreOthers }),
                    "Without Ignore Other Phys Bones the parent moves them in VRChat too.");
                AssertUniqueJoints(copy);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NestedOwnersKeepRestShapeForcesAndCollidersRegardlessOfComponentTraversal(bool childComponentFirst)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "parent", Vector3.up);
                root.localRotation = Quaternion.Euler(10, 20, 30); root.localScale = new Vector3(1.2f, .8f, 1.1f);
                var middle = Child(root, "middle", Vector3.down * .12f);
                var childRoot = Child(middle, "child", Vector3.down * .17f);
                Child(childRoot, "authoredEnd", Vector3.down * .21f);
                var parent = PhysBone(root.gameObject);
                var child = PhysBone(childComponentFirst ? source : childRoot.gameObject);
                Set(child, "rootTransform", childRoot);
                foreach (var pb in new[] { parent, child })
                { Set(pb, "ignoreOtherPhysBones", false); Set(pb, "endpointPosition", Vector3.down * .2f); }
                Set(parent, "pull", .4f); Set(parent, "pullCurve", AnimationCurve.Linear(0, 1, 1, .5f));
                Set(parent, "limitType", 1); Set(parent, "maxAngleX", 30f);
                Set(child, "pull", .8f); Set(child, "limitType", 1); Set(child, "maxAngleX", 65f);
                var colliderType = OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider");
                var a = Child(source.transform, "parentCollider", Vector3.left).gameObject.AddComponent(colliderType);
                var b = Child(source.transform, "childCollider", Vector3.right).gameObject.AddComponent(colliderType);
                Set(a, "radius", .025f); Set(b, "radius", .045f);
                References(parent, "colliders", a); References(child, "colliders", b);
                var sourceState = source.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => t.localToWorldMatrix);
                var sourceParent = EditorJsonUtility.ToJson(parent); var sourceChild = EditorJsonUtility.ToJson(child);
                copy = Object.Instantiate(source);
                var copiedState = copy.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => t.localToWorldMatrix);
                var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Converted, Is.EqualTo(2)); Assert.That(result.Chains, Is.EqualTo(2));
                Assert.That(result.Joints, Is.EqualTo(4)); AssertUniqueJoints(copy);
                var springs = copy.GetComponent<Vrm10Instance>().SpringBone.Springs;
                var parentSpring = springs.Single(s => s.Joints[0].name == "parent");
                var childSpring = springs.Single(s => s.Joints[0].name == "child");
                Assert.That(parentSpring.Joints.Select(j => j.name).Take(2), Is.EqualTo(new[] { "parent", "middle" }));
                var parentTail = parentSpring.Joints.Last().transform;
                var copiedChild = copy.transform.Find("parent/middle/child");
                Assert.That(parentTail, Is.Not.SameAs(copiedChild));
                Assert.That(parentTail.parent, Is.SameAs(copiedChild.parent));
                Assert.That(Vector3.Distance(parentTail.position, copiedChild.position), Is.LessThan(1e-6));
                Assert.That(Vector3.Distance(parentTail.position, parentTail.parent.position),
                    Is.EqualTo(Vector3.Distance(childRoot.position, middle.position)).Within(1e-6));
                Assert.That(parentSpring.Joints[1].m_stiffnessForce, Is.EqualTo(2.6444f).Within(1e-3), "Keep original depth 1/4 after splitting.");
                Assert.That(childSpring.Joints[0].m_stiffnessForce, Is.EqualTo(14.9333f).Within(1e-3));
                Assert.That(parentSpring.Joints[0].m_pitch, Is.EqualTo(30 * Mathf.Deg2Rad).Within(1e-5));
                Assert.That(childSpring.Joints[0].m_pitch, Is.EqualTo(65 * Mathf.Deg2Rad).Within(1e-5));
                Assert.That(parentSpring.ColliderGroups.Single().Colliders.Single().Radius, Is.EqualTo(.025f));
                Assert.That(childSpring.ColliderGroups.Single().Colliders.Single().Radius, Is.EqualTo(.045f));
                foreach (var pair in sourceState) Assert.That(pair.Key.localToWorldMatrix, Is.EqualTo(pair.Value));
                foreach (var pair in copiedState) Assert.That(pair.Key.localToWorldMatrix, Is.EqualTo(pair.Value));
                Assert.That(EditorJsonUtility.ToJson(parent), Is.EqualTo(sourceParent));
                Assert.That(EditorJsonUtility.ToJson(child), Is.EqualTo(sourceChild));
                Assert.That(warnings.Any(w => w.Contains("より局所")), Is.True);
                Assert.That(warnings.Any(w => w.Contains("専用末端")), Is.True);
                Assert.That(source.GetComponentsInChildren<VRM10SpringBoneJoint>(), Is.Empty);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SameRootPrefersAttachedComponentThenStableComponentOrder(bool bothAttached)
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.down);
                var remoteOrFirst = PhysBone(bothAttached ? root.gameObject : source);
                var attachedOrSecond = PhysBone(root.gameObject);
                Set(remoteOrFirst, "rootTransform", root);
                Set(remoteOrFirst, "pull", .2f); Set(attachedOrSecond, "pull", .7f);
                foreach (var pb in new[] { remoteOrFirst, attachedOrSecond }) Set(pb, "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source); var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Skipped, Is.EqualTo(1));
                Assert.That(copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints[0].m_stiffnessForce,
                    Is.EqualTo(bothAttached ? 1.1429f : 7.6364f).Within(1e-3));
                AssertUniqueJoints(copy);
                Assert.That(warnings.Any(w => w.Contains("同じRoot")), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void PreexistingVrmImplicitJointsAndTerminalsWinWhileDisjointSegmentsSurvive()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.up);
                var existingRoot = Child(root, "existing", Vector3.down * .1f);
                var implicitJoint = Child(existingRoot, "implicit", Vector3.down * .1f);
                var existingTip = Child(implicitJoint, "existingTip", Vector3.down * .1f);
                var free = Child(existingTip, "free", Vector3.down * .1f);
                Child(free, "leaf", Vector3.down * .1f);
                var a = existingRoot.gameObject.AddComponent<VRM10SpringBoneJoint>(); a.m_stiffnessForce = .123f;
                var b = existingTip.gameObject.AddComponent<VRM10SpringBoneJoint>(); b.m_dragForce = .234f;
                source.AddComponent<Vrm10Instance>().SpringBone.Springs.Add(new Vrm10InstanceSpringBone.Spring("authored") { Joints = { a, b } });
                var pb = PhysBone(root.gameObject); Set(pb, "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source); var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Chains, Is.EqualTo(2));
                Assert.That(result.Joints, Is.EqualTo(3)); AssertUniqueJoints(copy);
                var original = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single(s => s.Name == "authored");
                Assert.That(original.Joints[0].m_stiffnessForce, Is.EqualTo(.123f));
                Assert.That(original.Joints[1].m_dragForce, Is.EqualTo(.234f));
                Assert.That(copy.transform.Find("root/existing/implicit").GetComponent<VRM10SpringBoneJoint>(), Is.Null);
                Assert.That(warnings.Any(w => w.Contains("既存VRM")), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void GeneratedEndpointsDoNotTurnAnInertNestedPhysBoneIntoAnotherDriver()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.up);
                var leaf = Child(root, "leaf", Vector3.down * .1f);
                var parent = PhysBone(root.gameObject); Set(parent, "ignoreOtherPhysBones", false);
                Set(parent, "endpointPosition", Vector3.down * .1f);
                PhysBone(leaf.gameObject);
                copy = Object.Instantiate(source);
                var result = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Skipped, Is.EqualTo(1));
                Assert.That(result.Joints, Is.EqualTo(2)); AssertUniqueJoints(copy);
                Assert.That(copy.GetComponentsInChildren<Transform>().Count(t => t.name.EndsWith(PhysBoneSpringExport.EndpointName)), Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void GeneratedEndpointsGetUniqueDeterministicNamesWithoutRenamingTheAvatar()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var preferred = "Tip-" + PhysBoneSpringExport.EndpointName;
                // Same-named leaves and an authored node that already holds the preferred name.
                Child(source.transform, preferred, Vector3.zero);
                var skirt = Child(source.transform, "Skirt.L", Vector3.up);
                Child(Child(skirt, "Skirt_A.L", new Vector3(-.1f, -.1f, 0)), "Tip", Vector3.down * .1f);
                Child(Child(skirt, "Skirt_B.L", new Vector3(.1f, -.1f, 0)), "Tip", Vector3.down * .1f);
                var hair = Child(source.transform, "Hair_01", Vector3.up * 1.5f);
                Set(PhysBone(skirt.gameObject), "endpointPosition", Vector3.down * .1f);
                Set(PhysBone(hair.gameObject), "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source);
                var authored = copy.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToArray();
                var result = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(result.Chains, Is.EqualTo(3)); AssertUniqueJoints(copy);
                var tails = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Select(s => s.Joints.Last().transform).ToArray();
                Assert.That(tails.Select(t => t.name), Is.EqualTo(new[] { preferred + " 2", preferred + " 3", "Hair_01-" + PhysBoneSpringExport.EndpointName }));
                var names = copy.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToArray();
                Assert.That(names.Except(authored), Is.EquivalentTo(tails.Select(t => t.name)), "Only generated endpoints are new.");
                Assert.That(names.Count(n => n.Contains(PhysBoneSpringExport.EndpointName)), Is.EqualTo(names.Where(n => n.Contains(PhysBoneSpringExport.EndpointName)).Distinct().Count()));
                Assert.That(copy.transform.Find(preferred).GetComponent<VRM10SpringBoneJoint>(), Is.Null);
                var again = Object.Instantiate(source);
                try
                {
                    PhysBoneSpringExport.Convert(source, again, new List<string>());
                    Assert.That(again.GetComponent<Vrm10Instance>().SpringBone.Springs.Select(s => s.Joints.Last().transform.name),
                        Is.EqualTo(tails.Select(t => t.name)), "A second export names the endpoints the same way.");
                }
                finally { Object.DestroyImmediate(again); }
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void AParentTailCannotShareTheChildOwnersFirstJoint()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.up);
                var child = Child(root, "child", Vector3.down * .17f);
                var parent = PhysBone(root.gameObject); Set(parent, "ignoreOtherPhysBones", false);
                var local = PhysBone(child.gameObject); Set(local, "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source);
                var result = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(result.Converted, Is.EqualTo(2)); Assert.That(result.Joints, Is.EqualTo(2));
                AssertUniqueJoints(copy);
                var parentTail = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.First().Joints.Last().transform;
                Assert.That(Vector3.Distance(parentTail.position, child.position), Is.LessThan(1e-6));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void ZeroLengthPairsKeepBonesAndOriginalDepthForTheRemainingChain()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.up);
                var coincident = Child(root, "coincident", Vector3.zero);
                Child(coincident, "leaf", Vector3.down * .1f);
                var pb = PhysBone(root.gameObject); Set(pb, "endpointPosition", Vector3.down * .1f);
                Set(pb, "pull", .6f); Set(pb, "pullCurve", AnimationCurve.Linear(0, 1, 1, 0));
                copy = Object.Instantiate(source); var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Joints, Is.EqualTo(2));
                Assert.That(copy.transform.Find("root").GetComponent<VRM10SpringBoneJoint>(), Is.Null);
                var first = copy.GetComponent<Vrm10Instance>().SpringBone.Springs.Single().Joints[0];
                Assert.That(first.name, Is.EqualTo("coincident"));
                Assert.That(first.m_stiffnessForce, Is.EqualTo(2.8235f).Within(1e-3), "Original curve coordinate remains 1/3.");
                Assert.That(copy.transform.Find("root/coincident").localPosition, Is.EqualTo(Vector3.zero));
                Assert.That(warnings.Any(w => w.Contains("長さゼロ")), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        // Two chains side by side: "Broken" gets the value under test, "Whole" never does.
        static GameObject TwoChains(out Component broken, out Component whole)
        {
            var source = new GameObject("source");
            Component Chain(string name, Vector3 position)
            {
                var root = Child(source.transform, name, position);
                Child(Child(root, name + " middle", Vector3.down * .1f), name + " tip", Vector3.down * .1f);
                return PhysBone(root.gameObject);
            }
            broken = Chain("Broken", Vector3.left); whole = Chain("Whole", Vector3.right);
            return source;
        }

        // Every number the conversion wrote for the chains of one PhysBone.
        static string Written(GameObject copy, string name) => string.Join("\n", copy.GetComponent<Vrm10Instance>().SpringBone.Springs
            .Where(spring => spring.Name == name).SelectMany(spring => spring.Joints).Select(joint => string.Join(" ",
                joint.name, joint.m_stiffnessForce.ToString("R"), joint.m_dragForce.ToString("R"), joint.m_gravityPower.ToString("R"), joint.m_gravityDir.ToString("R"),
                joint.m_jointRadius.ToString("R"), joint.m_anglelimitType, joint.m_pitch.ToString("R"), joint.m_yaw.ToString("R"), joint.m_limitSpaceOffset.ToString("R"))));

        static void SkipWithoutField(Component component, string name)
        {
            using var data = new SerializedObject(component);
            if (data.FindProperty(name) == null) Assert.Ignore(name + " needs a later VRChat SDK.");
        }

        // The file has no stretch, so a stretch value that is not a number changes nothing in it.
        [TestCase("maxStretch", float.NaN)][TestCase("maxStretch", float.PositiveInfinity)][TestCase("maxStretch", float.NegativeInfinity)]
        [TestCase("maxSquish", float.NaN)][TestCase("maxSquish", float.PositiveInfinity)][TestCase("maxSquish", float.NegativeInfinity)]
        [TestCase("stretchMotion", float.NaN)][TestCase("stretchMotion", float.PositiveInfinity)][TestCase("stretchMotion", float.NegativeInfinity)]
        public void AStretchValueThatIsNotANumberCountsAsZero(string field, float value)
        {
            var source = TwoChains(out var broken, out _); GameObject copy = null, expected = null;
            try
            {
                SkipWithoutField(broken, field);
                Set(broken, field, 0f);
                expected = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, expected, new List<string>());
                Set(broken, field, value);
                copy = Object.Instantiate(source);
                var warnings = new List<string>(); var fallbacks = new ExportFallbackReport();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings, fallbacks);
                Assert.That(result.Converted, Is.EqualTo(2)); Assert.That(result.Skipped, Is.Zero);
                foreach (var name in new[] { "Broken", "Whole" })
                    Assert.That(Written(copy, name), Is.Not.Empty.And.EqualTo(Written(expected, name)), name);
                var label = ObjectNames.NicifyVariableName(field);
                Assert.That(warnings.Where(w => w.Contains("数値でない値")).Single(), Does.StartWith("Broken: " + label + "が").And.Contains("0として扱いました"));
                Assert.That(warnings, Has.None.EqualTo(ExportNoteText.Spring("Broken", ExportNoteText.SpringStretch)), "0 does not stretch.");
                Assert.That(fallbacks.Count, Is.Zero, "Nothing was left out.");
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(expected); Object.DestroyImmediate(source); }
        }

        [Test]
        public void EveryBrokenStretchValueIsNamed()
        {
            var source = TwoChains(out var broken, out _); GameObject copy = null;
            try
            {
                Set(broken, "maxStretch", float.NaN); Set(broken, "immobile", float.NaN); Set(broken, "immobileType", 1);
                copy = Object.Instantiate(source);
                var warnings = new List<string>();
                Assert.That(PhysBoneSpringExport.Convert(source, copy, warnings).Converted, Is.EqualTo(2), "Immobile (World) is not written either.");
                Assert.That(warnings, Has.Some.StartsWith("Broken: Max Stretchが").And.Some.StartsWith("Broken: Immobileが"));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        // A value the swing is made of cannot be guessed: that PhysBone stays still and the others are untouched.
        [TestCase("pull", "Pull")][TestCase("spring", "Spring")][TestCase("stiffness", "Stiffness")][TestCase("gravity", "Gravity")]
        [TestCase("gravityFalloff", "Gravity Falloff")][TestCase("immobile", "Immobile")][TestCase("radius", "Radius")]
        [TestCase("endpointPosition", "Endpoint Position")][TestCase("maxAngleX", "Max Angle X")][TestCase("limitRotation", "Limit Rotation")]
        [TestCase("pullCurve", "Pull Curve")][TestCase("radiusCurve", "Radius Curve")][TestCase("limitRotationXCurve", "Limit Rotation")]
        public void AValueThatIsNotANumberLeavesOutOnlyItsPhysBone(string field, string label)
        {
            var source = TwoChains(out var broken, out _); GameObject copy = null, expected = null;
            try
            {
                Set(broken, "limitType", 1);
                expected = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, expected, new List<string>());
                // Unity drops a key that is not a number, so a curve only gets there by overflowing.
                if (field.EndsWith("Curve")) Set(broken, field, AnimationCurve.Constant(0, 1, float.MaxValue));
                else if (field == "endpointPosition" || field == "limitRotation") Set(broken, field, new Vector3(float.NaN, 0, 0));
                else Set(broken, field, float.NaN);
                if (field == "pullCurve") Set(broken, "pull", 10f);
                if (field == "radiusCurve") Set(broken, "radius", 10f);
                if (field == "limitRotationXCurve") Set(broken, "limitRotation", new Vector3(10, 0, 0));
                copy = Object.Instantiate(source);
                var bones = copy.GetComponentsInChildren<Transform>(true).Length;
                var warnings = new List<string>(); var fallbacks = new ExportFallbackReport();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings, fallbacks);
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.Skipped, Is.EqualTo(1));
                Assert.That(Written(copy, "Whole"), Is.Not.Empty.And.EqualTo(Written(expected, "Whole")));
                Assert.That(copy.transform.Find("Broken").GetComponentsInChildren<VRM10SpringBoneJoint>(true), Is.Empty, "It does not swing.");
                Assert.That(copy.transform.Find("Broken/Broken middle/Broken tip"), Is.Not.Null, "Its bones stay.");
                Assert.That(warnings.Single(w => w.Contains("数値でない値")), Does.StartWith("Broken: PhysBoneを省略 — " + label + "が").And.Contains("揺らさずに書き出しました"));
                var entry = fallbacks.Results.Single();
                Assert.That((entry.Outcome, entry.Category, entry.Name, entry.Path), Is.EqualTo((ExportOutcome.Omitted, "揺れ物", "Broken", "Broken")));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(expected); Object.DestroyImmediate(source); }
        }

        // Another PhysBone over the same bones must not take over the ones left still.
        [TestCase("pull", false)][TestCase("endpointPosition", false)][TestCase("pull", true)][TestCase("endpointPosition", true)]
        public void TheBonesOfAPhysBoneLeftOutAreNotMovedByAnother(string field, bool sameRoot)
        {
            var source = new GameObject("source"); GameObject copy = null, expected = null;
            try
            {
                var outer = Child(source.transform, "Outer", Vector3.zero);
                var inner = Child(Child(outer, "Outer middle", Vector3.down * .1f), "Inner", Vector3.down * .1f);
                Child(inner, "Inner tip", Vector3.down * .1f);
                var whole = PhysBone(outer.gameObject); if (!sameRoot) Set(whole, "ignoreOtherPhysBones", false);
                Component broken;
                if (sameRoot)
                {
                    // The component on the root itself owns the bones, so that is the broken one.
                    broken = whole; whole = PhysBone(Child(source.transform, "Holder", Vector3.up).gameObject); Set(whole, "rootTransform", outer);
                }
                else broken = PhysBone(inner.gameObject);
                expected = Object.Instantiate(source);
                PhysBoneSpringExport.Convert(source, expected, new List<string>());
                if (field == "endpointPosition") Set(broken, field, new Vector3(float.NaN, 0, 0)); else Set(broken, field, float.NaN);
                copy = Object.Instantiate(source);
                var warnings = new List<string>();
                PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(Written(expected, broken.name), Is.Not.Empty);
                Assert.That(Written(copy, broken.name), Is.Empty);
                Assert.That(Written(copy, whole.name), Is.EqualTo(Written(expected, whole.name)));
                Assert.That(warnings, Has.Some.Contains("揺らさずに書き出しました"));
                Assert.That(warnings.Where(w => w.StartsWith(broken.name + ": ")), Has.None.Contains("残る連鎖"), "Nothing of it remains.");
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(expected); Object.DestroyImmediate(source); }
        }

        // The Inspector hides the angles without a limit, and the file has none.
        [TestCase("maxAngleX")][TestCase("maxAngleZ")]
        public void AnAngleWithoutALimitDoesNotStopTheSwing(string field)
        {
            var source = TwoChains(out var broken, out _); GameObject copy = null;
            try
            {
                Set(broken, "limitType", 0); Set(broken, field, float.NaN);
                copy = Object.Instantiate(source);
                Assert.That(PhysBoneSpringExport.Convert(source, copy, new List<string>()).Converted, Is.EqualTo(2));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase("radius", 0)][TestCase("height", 1)][TestCase("position", 0)][TestCase("rotation", 1)]
        public void AColliderWithAValueThatIsNotANumberIsLeftOutAlone(string field, int shape)
        {
            var source = TwoChains(out var broken, out _); GameObject copy = null;
            try
            {
                Component Collider(string name)
                {
                    var collider = Child(source.transform, name, Vector3.up).gameObject.AddComponent(OptionalTools.Require(PhysBoneSpringExport.ColliderType, "Real VRChat SDK integration test."));
                    Set(collider, "shapeType", shape); Set(collider, "radius", .1f); Set(collider, "height", 1f);
                    return collider;
                }
                var bad = Collider("Bad collider"); var good = Collider("Good collider");
                using (var data = new SerializedObject(bad))
                {
                    var property = data.FindProperty(field);
                    if (field == "position") property.vector3Value = new Vector3(0, float.NaN, 0);
                    else if (field == "rotation") property.quaternionValue = new Quaternion(float.NaN, 0, 0, 1);
                    else property.floatValue = float.NaN;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                References(broken, "colliders", bad, good);
                copy = Object.Instantiate(source);
                var warnings = new List<string>(); var fallbacks = new ExportFallbackReport();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings, fallbacks);
                Assert.That(result.Converted, Is.EqualTo(2)); Assert.That(result.Colliders, Is.EqualTo(1));
                Assert.That(copy.GetComponentsInChildren<VRM10SpringBoneCollider>().Single().name, Is.EqualTo("Good collider"));
                Assert.That(warnings.Single(w => w.Contains("数値でない値")), Does.StartWith("Broken: ").And.Contains("Bad collider"));
                Assert.That(fallbacks.Items.Single().Kind, Is.EqualTo(ExportFallbackKind.ColliderSkipped));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [TestCase("rootTransform")]
        [TestCase("multiChildType")]
        public void MalformedPhysBoneDataStillStopsConversion(string field)
        {
            var source = new GameObject("source"); var outside = new GameObject("outside"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.up);
                var pb = PhysBone(root.gameObject); Set(pb, "endpointPosition", Vector3.down * .1f);
                if (field == "rootTransform") Set(pb, field, outside.transform);
                else Set(pb, field, 99);
                copy = Object.Instantiate(source);
                Assert.Throws<InvalidOperationException>(() => PhysBoneSpringExport.Convert(source, copy, new List<string>()));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(outside); Object.DestroyImmediate(source); }
        }

        [Test]
        public void EmptyOrTruncatedSerializedSpringsPreventSaving()
        {
            var result = new PhysBoneSpringExport.Result { Converted = 1, Chains = 1, Joints = 2 };
            var document = GlbDocument.Create(new Dictionary<string, object>(), null);
            Assert.Throws<InvalidOperationException>(() => PhysBoneSpringExport.VerifyOutput(document.Write(), result));
            document.Json["extensions"] = new Dictionary<string, object>
            {
                ["VRMC_springBone"] = new Dictionary<string, object>
                { ["springs"] = new List<object> { new Dictionary<string, object> { ["joints"] = new List<object>() } } }
            };
            Assert.Throws<InvalidOperationException>(() => PhysBoneSpringExport.VerifyOutput(document.Write(), result));
        }

        [Test]
        public void InactiveExplicitRootsChildrenAndColliderRootsAreSkipped()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var hidden = Child(source.transform, "hidden", Vector3.up); hidden.gameObject.SetActive(false);
                Child(hidden, "tip", Vector3.down);
                var externalHost = PhysBone(source); Set(externalHost, "rootTransform", hidden);
                var active = Child(source.transform, "active", Vector3.zero);
                var pb = PhysBone(active.gameObject); Set(pb, "endpointPosition", Vector3.down * .1f);
                var hiddenChild = Child(active, "hiddenChild", Vector3.down); hiddenChild.gameObject.SetActive(false);
                var collider = source.AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
                Set(collider, "rootTransform", hidden);
                using (var data = new SerializedObject(pb))
                {
                    var list = data.FindProperty("colliders"); list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = collider; data.ApplyModifiedPropertiesWithoutUndo();
                }
                copy = Object.Instantiate(source); var warnings = new List<string>();
                var result = PhysBoneSpringExport.Convert(source, copy, warnings);
                Assert.That(result.Skipped, Is.EqualTo(1)); Assert.That(result.Chains, Is.EqualTo(1));
                Assert.That(result.Colliders, Is.Zero);
                Assert.That(copy.transform.Find("hidden").GetComponentsInChildren<VRM10SpringBoneJoint>(true), Is.Empty);
                Assert.That(copy.transform.Find("active/hiddenChild").GetComponent<VRM10SpringBoneJoint>(), Is.Null);
                Assert.That(warnings.Any(w => w.Contains("Root Transformが非表示")), Is.True);
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public void ExistingTerminalFieldsAndVerificationBaselinesAreProtected()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.zero);
                var terminal = Child(root, "terminal", Vector3.down);
                var a = root.gameObject.AddComponent<VRM10SpringBoneJoint>();
                var b = terminal.gameObject.AddComponent<VRM10SpringBoneJoint>(); b.m_dragForce = .123f; b.m_pitch = .234f;
                source.AddComponent<Vrm10Instance>().SpringBone.Springs.Add(new Vrm10InstanceSpringBone.Spring("authored") { Joints = { a, b } });
                source.AddComponent<VRM10SpringBoneCollider>();
                var pb = PhysBone(terminal.gameObject); Set(pb, "endpointPosition", Vector3.down * .1f);
                var independent = Child(source.transform, "independent", Vector3.right);
                var other = PhysBone(independent.gameObject); Set(other, "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source);
                var result = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                var kept = copy.transform.Find("root/terminal").GetComponent<VRM10SpringBoneJoint>();
                Assert.That(kept.m_dragForce, Is.EqualTo(.123f)); Assert.That(kept.m_pitch, Is.EqualTo(.234f));
                Assert.That(result.Converted, Is.EqualTo(1)); Assert.That(result.ExistingChains, Is.EqualTo(1));
                Assert.That(result.ExistingJoints, Is.EqualTo(1)); Assert.That(result.ExistingColliders, Is.EqualTo(1));
                // A serialized old chain alone must not mask the newly converted chain disappearing.
                var document = GlbDocument.Create(new Dictionary<string, object> {
                    ["extensions"] = new Dictionary<string, object> {
                        ["VRMC_springBone"] = new Dictionary<string, object> {
                            ["springs"] = new List<object> { new Dictionary<string, object> {
                                ["joints"] = new List<object> { new Dictionary<string, object>(), new Dictionary<string, object>() } } },
                            ["colliders"] = new List<object> { new Dictionary<string, object>() }
                        } } }, null);
                Assert.Throws<InvalidOperationException>(() => PhysBoneSpringExport.VerifyOutput(document.Write(), result));
            }
            finally { Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        // The "+" of the inspector's list repeats its last entry.
        [Test]
        public void AJointListedTwiceInAuthoredChainDoesNotStopConversion()
        {
            var source = new GameObject("source"); GameObject copy = null;
            try
            {
                var root = Child(source.transform, "root", Vector3.zero);
                var tip = Child(root, "tip", Vector3.down);
                var a = root.gameObject.AddComponent<VRM10SpringBoneJoint>();
                var b = tip.gameObject.AddComponent<VRM10SpringBoneJoint>();
                source.AddComponent<Vrm10Instance>().SpringBone.Springs.Add(new Vrm10InstanceSpringBone.Spring("authored") { Joints = { a, a, b } });
                var independent = Child(source.transform, "independent", Vector3.right);
                Set(PhysBone(independent.gameObject), "endpointPosition", Vector3.down * .1f);
                copy = Object.Instantiate(source);
                var result = PhysBoneSpringExport.Convert(source, copy, new List<string>());
                Assert.That(result.Converted, Is.EqualTo(1));
                Assert.That(result.ExistingChains, Is.EqualTo(1));
            }
            finally { if (copy != null) Object.DestroyImmediate(copy); Object.DestroyImmediate(source); }
        }

        [Test]
        public async Task AuthoredRootColliderSurvivesWithoutAnyPhysBoneOrSdkDependency()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var hair = fixture.Source.transform.Find("Independent hair/Head");
            var head = fixture.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            hair.parent.SetParent(head, true);
            var authored = fixture.Source.AddComponent<Vrm10Instance>();
            var joint = hair.gameObject.AddComponent<VRM10SpringBoneJoint>();
            var tip = Child(hair, "Authored tip", Vector3.down * .15f).gameObject.AddComponent<VRM10SpringBoneJoint>();
            var collider = fixture.Source.AddComponent<VRM10SpringBoneCollider>();
            collider.Radius = .025f; collider.Offset = Vector3.left;
            var group = fixture.Source.AddComponent<VRM10SpringBoneColliderGroup>(); group.Colliders.Add(collider);
            authored.SpringBone.ColliderGroups.Add(group);
            authored.SpringBone.Springs.Add(new Vrm10InstanceSpringBone.Spring("authored") {
                Joints = { joint, tip }, ColliderGroups = { group }
            });
            foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial.shader = Shader.Find("lilToon");
            Vrm10Instance imported = null;
            try
            {
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Authored spring", "Tests", exporterVersion: null,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None });
                imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller());
                var restored = imported.SpringBone.Springs.Single().ColliderGroups.Single().Colliders.Single();
                Assert.That(restored.Radius, Is.EqualTo(collider.Radius).Within(.00001));
                Assert.That(Vector3.Distance(restored.transform.TransformPoint(restored.Offset),
                    collider.transform.TransformPoint(collider.Offset)), Is.LessThan(.00001));
                Assert.That(fixture.Source.GetComponent<VRM10SpringBoneCollider>(), Is.SameAs(collider));
                Assert.That(group.Colliders.Single(), Is.SameAs(collider));
                Assert.That(fixture.Source.transform.Find("VRVlog Spring Colliders"), Is.Null);
            }
            finally { if (imported != null) Object.DestroyImmediate(imported.gameObject); }
        }

        [TestCase(false, false, false)]
        [TestCase(true, true, false)]
        [TestCase(true, false, true)]
        public Task ActualExportImportsSpringsAndMovesHairWithoutChangingOriginal(bool full, bool modularAvatar, bool rootCollider) =>
            ExportImportsSpringsAndMovesHair(full, modularAvatar, rootCollider, false);

        [TestCase(false)]
        public Task ActualExportImportsNestedOwnersWithoutSharedJointsOrChangedAppearance(bool full) =>
            ExportImportsSpringsAndMovesHair(full, false, false, false, true);

        [TestCase(false)]
        [TestCase(true)]
        public async Task InstalledAvatarOptimizerPreservesSpringMotionAndCollisionsAfterFullExport(bool full)
        {
            if (OptionalTools.Package("com.anatawa12.avatar-optimizer") == null)
                Assert.Ignore("Optional AAO integration requires the real registered Avatar Optimizer package.");
            var optimizer = OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize");
            Assert.That(optimizer, Is.Not.Null, "The installed AAO package must load its real component assembly.");
            Assert.That(OptionalTools.Find("nadena.dev.ndmf.BuildContext"), Is.Not.Null, "Installed AAO requires its NDMF dependency.");
            Assert.That(ExportOptimizationMarker.AvatarOptimizerAdapterAvailable, Is.True,
                "The installed AAO compatibility adapter must compile and register.");
            // UTF 1.4.6 cannot handle a synchronously thrown IgnoreException in
            // a Task-returning test. An async test reports the real missing
            // dependency instead of returning null to its task wrapper.
            await ExportImportsSpringsAndMovesHair(full, false, false, true);
        }

        [Test]
        public async Task InstalledAvatarOptimizerWithoutAvatarDescriptorStopsInsteadOfSavingAVrmWithoutHumanoid()
        {
            var package = OptionalTools.Package("com.anatawa12.avatar-optimizer");
            // Keep the async wrapper for the UTF 1.4.6 IgnoreException caveat above.
            if (package == null) Assert.Ignore("Optional AAO integration requires the real registered Avatar Optimizer package.");
            Assert.That(OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize"), Is.Not.Null, "The installed AAO package must load its real component assembly.");
            Assert.That(OptionalTools.Find("nadena.dev.ndmf.BuildContext"), Is.Not.Null, "Installed AAO requires its NDMF dependency.");
            Assert.That(ExportOptimizationMarker.AvatarOptimizerAdapterAvailable, Is.True,
                "The installed AAO compatibility adapter must compile and register.");
            Assert.That(OptionalTools.TryVersion(package, out var version), Is.True, "AAO must report a numeric package version.");
            // Without a descriptor NDMF selects its generic platform. AAO 1.9+
            // runs there and removes the root Animator; older AAO skips its
            // passes, so the optimized expression mapping is never applied.
            await ExportImportsSpringsAndMovesHair(false, false, false, true, expectedFailure: version >= new Version(1, 9)
                ? UniVrmOneClickExporter.LostHumanoidAnimator : "最適化後の表情の移動情報を取得できませんでした。");
        }

        async Task ExportImportsSpringsAndMovesHair(bool full, bool modularAvatar, bool rootCollider, bool avatarOptimizer, bool nestedPhysBones = false,
            string expectedFailure = null)
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            using var controller = avatarOptimizer ? new StaticAnimatorController(fixture.Source.GetComponent<Animator>()) : null;
            var hair = fixture.Source.transform.Find("Independent hair/Head");
            var head = fixture.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            if (modularAvatar)
            {
                var proxyType = OptionalTools.Find("nadena.dev.modular_avatar.core.ModularAvatarBoneProxy");
                var markerType = OptionalTools.Find("nadena.dev.ndmf.runtime.components.NDMFAvatarRoot");
                if (proxyType == null || markerType == null) Assert.Ignore("Optional MA integration requires MA/NDMF.");
                fixture.Source.AddComponent(markerType);
                var proxy = hair.parent.gameObject.AddComponent(proxyType);
                proxyType.GetProperty("target").SetValue(proxy, head);
                var mode = proxyType.GetField("attachmentMode");
                mode.SetValue(proxy, Enum.Parse(mode.FieldType, "AsChildKeepWorldPose"));
            }
            else hair.parent.SetParent(head, true);
            var originalTip = Child(hair, "Spring tip", Vector3.down * .15f);
            var pb = PhysBone(hair.gameObject);
            Set(pb, "pull", .25f); Set(pb, "spring", .6f); Set(pb, "gravity", 0f);
            Set(pb, "immobile", 0f); Set(pb, "limitType", 1); Set(pb, "maxAngleX", 60f);
            Component nested = null;
            if (nestedPhysBones)
            {
                Child(originalTip, "Nested tip", Vector3.down * .1f);
                nested = PhysBone(originalTip.gameObject);
                Set(pb, "ignoreOtherPhysBones", false);
                Set(nested, "endpointPosition", Vector3.down * .1f);
                Set(nested, "pull", .35f); Set(nested, "spring", .5f); Set(nested, "gravity", 0f);
            }
            var collider = (rootCollider ? fixture.Source : head.gameObject).AddComponent(OptionalTools.Find("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider"));
            Set(collider, "radius", .025f); Set(collider, "position", Vector3.left);
            Component duplicateCollider = null;
            SkinnedMeshRenderer body = null;
            if (avatarOptimizer)
            {
                // Real VRChat avatars select NDMF's VRChat platform. On the
                // generic platform AAO < 1.9 skips its passes and 1.9 can
                // remove the root Animator before UniVRM reads the humanoid.
                if (expectedFailure == null) VrcAvatar.AddDescriptor(fixture.Source);
                duplicateCollider = head.gameObject.AddComponent(collider.GetType());
                Set(duplicateCollider, "radius", .025f); Set(duplicateCollider, "position", Vector3.left);
                fixture.Source.AddComponent(OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize"));
                Assert.That(NdmfExportPreparation.NeedsProcessing(fixture.Source), Is.True,
                    "AAO authoring alone must start the NDMF build.");
                Assert.That(fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>().All(skin =>
                    skin.bones[0] == hair && skin.sharedMesh.boneWeights.All(weight => weight.boneIndex0 == 0 && weight.weight0 == 1)), Is.True,
                    "The PhysBone must drive weighted visible geometry, so AAO cannot discard it as unused.");
                if (expectedFailure == null)
                    body = AddWeightedBody(fixture.Source, fixture.Source.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial);
            }
            using var bodyMesh = new OwnedMesh(body != null ? body.sharedMesh : null);
            using (var data = new SerializedObject(pb))
            {
                var list = data.FindProperty("colliders"); list.arraySize = avatarOptimizer ? 2 : 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = collider;
                if (avatarOptimizer) list.GetArrayElementAtIndex(1).objectReferenceValue = duplicateCollider;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial.shader = Shader.Find("lilToon");
            // A scene-root collider must survive on an identity child; an
            // exported bone's orphan is serialized even without a group.
            if (!avatarOptimizer)
            {
                fixture.Source.AddComponent<VRM10SpringBoneCollider>().Radius = .123f;
                head.gameObject.AddComponent<VRM10SpringBoneCollider>().Radius = .234f;
            }
            var positions = fixture.Source.GetComponentsInChildren<Transform>().Select(t => t.localPosition).ToArray();
            var originalParent = hair.parent.parent;
            var sourceSkins = fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>().Where(skin => skin != body).ToArray();
            var sourceBones = sourceSkins.Select(skin => skin.bones).ToArray();
            var bodyBones = body != null ? body.bones : null;
            var bodyWeights = body != null ? body.sharedMesh.boneWeights : null;
            var bodyVertices = body != null ? body.sharedMesh.vertices : null;
            var sourceVertices = fixture.Mesh.vertices;
            var sourceWeights = fixture.Mesh.boneWeights;
            var sourceBinds = fixture.Mesh.bindposes;
            var sourcePhysBone = EditorJsonUtility.ToJson(pb);
            var sourceNested = nested != null ? EditorJsonUtility.ToJson(nested) : null;
            var sourceCollider = EditorJsonUtility.ToJson(collider);
            var sourceDuplicate = duplicateCollider != null ? EditorJsonUtility.ToJson(duplicateCollider) : null;
            var warnings = new List<string>(); Vrm10Instance imported = null;
            if (expectedFailure != null)
            {
                string[] ExportFolders() => AssetDatabase.GetSubFolders("Assets")
                    .Where(path => path.StartsWith("Assets/VRVlogExportTemp-", StringComparison.Ordinal)).ToArray();
                var temporaryFolders = ExportFolders();
                byte[] failed = null;
                var error = Assert.Throws<InvalidOperationException>(() => failed = UniVrmOneClickExporter.Export(fixture.Source, "Spring test", "Tests", warnings: warnings,
                    exporterVersion: full ? "test" : null, lilToonVersion: full ? "2.3.4" : null,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }));
                Assert.That(failed, Is.Null, "An optimization that loses the humanoid must never produce an apparently usable VRM.");
                Assert.That(error.Message, Is.EqualTo(expectedFailure));
                Assert.That(fixture.Source.GetComponent<Animator>().runtimeAnimatorController, Is.SameAs(controller.Controller));
                Assert.That(EditorJsonUtility.ToJson(pb), Is.EqualTo(sourcePhysBone));
                Assert.That(fixture.Source.GetComponent<ExportOptimizationMarker>(), Is.Null);
                Assert.That(ExportFolders(), Is.SubsetOf(temporaryFolders), "A stopped export must release every exporter temporary asset folder.");
                return;
            }
            try
            {
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Spring test", "Tests", warnings: warnings,
                    exporterVersion: full ? "test" : null, lilToonVersion: full ? "2.3.4" : null,
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None });
                var motionSolver = new Vrm10FastSpringboneRuntimeStandalone();
                using (motionSolver)
                {
                    imported = await Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false, awaitCaller: new ImmediateCaller(), springboneRuntime: motionSolver);
                    Assert.That(imported.SpringBone.Springs.Count, Is.EqualTo(nestedPhysBones ? 2 : 1));
                    AssertUniqueJoints(imported.gameObject);
                    Assert.That(imported.GetComponentsInChildren<VRM10SpringBoneCollider>().Length, Is.EqualTo(avatarOptimizer ? 1 : 3),
                        avatarOptimizer ? "AAO must actually merge the two referenced equivalent colliders before VRM conversion." :
                        "Both authored unreferenced colliders and the converted collider must survive export.");
                    imported.UpdateType = Vrm10Instance.UpdateTypes.None;
                    Assert.That(motionSolver.ReconstructSpringBone(), Is.True);
                    for (var i = 0; i < 30; i++) motionSolver.Process(1f / 60);
                    var joint = imported.SpringBone.Springs.Single(s => s.Name == pb.name).Joints[0].transform;
                    Assert.That(joint.GetComponent<VRM10SpringBoneJoint>().m_pitch, Is.EqualTo(60 * Mathf.Deg2Rad).Within(.001));
                    var rest = joint.localRotation;
                    Assert.That(imported.TryGetBoneTransform(HumanBodyBones.Head, out var importedHead), Is.True);
                    importedHead.localRotation *= Quaternion.Euler(0, 0, 25);
                    motionSolver.Process(1f / 60);
                    Assert.That(Quaternion.Angle(rest, joint.localRotation), Is.GreaterThan(1), "A serialized count alone does not prove secondary motion.");
                    for (var i = 0; i < 240; i++) motionSolver.Process(1f / 60);
                    Assert.That(Quaternion.Angle(rest, joint.localRotation), Is.LessThan(1), "Hair must settle after the parent stops.");
                }
                Assert.That(motionSolver.m_bufferCombiner.Combined, Is.Null, "The motion solver must release its combined native buffers.");
                var importedParent = imported.SpringBone.Springs.Single(s => s.Name == pb.name);
                var importedCollider = importedParent.ColliderGroups.Single().Colliders.Single();
                Assert.That(importedCollider.Radius, Is.EqualTo(.025f).Within(.00001),
                    "Omitted scene-root components must not shift the group's collider index.");
                var tip = importedParent.Joints.Last().transform;
                importedCollider.Offset = importedCollider.transform.InverseTransformPoint(tip.position + Vector3.right * .01f);
                // The pinned UniVRM rebuild backs up the previous buffer after
                // disposing it. Give the changed collider a cold, owned solver
                // so no removed model can acquire orphaned backup allocations.
                var collisionSolver = new Vrm10FastSpringboneRuntimeStandalone();
                using (collisionSolver)
                {
                    await collisionSolver.InitializeAsync(imported, new ImmediateCaller());
                    Assert.That(collisionSolver.ReconstructSpringBone(), Is.True);
                    for (var i = 0; i < 60; i++) collisionSolver.Process(1f / 60);
                    Assert.That(Vector3.Distance(tip.position, importedCollider.transform.TransformPoint(importedCollider.Offset)),
                        Is.GreaterThan(.024f), "Imported sphere must push the hair endpoint outside its radius.");
                }
                Assert.That(collisionSolver.m_bufferCombiner.Combined, Is.Null, "The collision solver must release its combined native buffers.");
                Assert.That(fixture.Source.GetComponentsInChildren<Transform>().Select(t => t.localPosition), Is.EqualTo(positions));
                Assert.That(hair.parent.parent, Is.EqualTo(originalParent));
                Assert.That(sourceSkins.All(skin => skin.sharedMesh == fixture.Mesh), Is.True);
                for (var i = 0; i < sourceSkins.Length; i++) Assert.That(sourceSkins[i].bones, Is.EqualTo(sourceBones[i]));
                Assert.That(fixture.Mesh.vertices, Is.EqualTo(sourceVertices));
                Assert.That(fixture.Mesh.boneWeights, Is.EqualTo(sourceWeights));
                Assert.That(fixture.Mesh.bindposes, Is.EqualTo(sourceBinds));
                Assert.That(EditorJsonUtility.ToJson(pb), Is.EqualTo(sourcePhysBone));
                if (nested != null) Assert.That(EditorJsonUtility.ToJson(nested), Is.EqualTo(sourceNested));
                Assert.That(EditorJsonUtility.ToJson(collider), Is.EqualTo(sourceCollider));
                if (avatarOptimizer)
                {
                    Assert.That(fixture.Source.GetComponent<Animator>().runtimeAnimatorController, Is.SameAs(controller.Controller));
                    Assert.That(controller.Controller.layers.Single().stateMachine.states.Single().state.name, Is.EqualTo("Idle"));
                    Assert.That(duplicateCollider != null, Is.True);
                    Assert.That(EditorJsonUtility.ToJson(duplicateCollider), Is.EqualTo(sourceDuplicate));
                    Assert.That(fixture.Source.GetComponentsInChildren<Component>().Count(component => component != null &&
                        component.GetType() == collider.GetType()), Is.EqualTo(2), "Only the disposable clone may merge colliders.");
                    Assert.That(fixture.Source.GetComponent<ExportOptimizationMarker>(), Is.Null);
                    Assert.That(body.sharedMesh, Is.SameAs(bodyMesh.Mesh));
                    Assert.That(body.bones, Is.EqualTo(bodyBones));
                    Assert.That(bodyMesh.Mesh.boneWeights, Is.EqualTo(bodyWeights));
                    Assert.That(bodyMesh.Mesh.vertices, Is.EqualTo(bodyVertices));
                }
                Assert.That(fixture.Source.GetComponentsInChildren<VRM10SpringBoneJoint>(), Is.Empty);
                Assert.That(warnings.Any(w => w.Contains("PhysBone変換:")), Is.True);
                var artifact = Environment.GetEnvironmentVariable("VRVLOG_SPRING_FIXTURE");
                if (full && !string.IsNullOrEmpty(artifact)) System.IO.File.WriteAllBytes(artifact, bytes);
            }
            finally { if (imported != null) Object.DestroyImmediate(imported.gameObject); }
        }
    }
}
