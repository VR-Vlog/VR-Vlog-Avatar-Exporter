using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarConstraints;
using AnimatorAvatar = VRVlog.LilToonExporter.Tests.AvatarAnimatorCaptureTests.AnimatorAvatar;

namespace VRVlog.LilToonExporter.Tests
{
    public sealed class ParentConstraintSwitchTests
    {
        byte[] before;
        readonly List<string> warnings = new List<string>();

        [SetUp]
        public void Observe()
        {
            before = null;
            warnings.Clear();
            ExportTestHooks.BeforeParentSwitches = bytes => before = bytes;
        }

        [TearDown]
        public void Reset()
        {
            ExportTestHooks.BeforeParentSwitches = null;
            ExportTestHooks.TableFaultInjection = null;
            AvatarAnimatorCapture.MaximumBytes = AvatarAnimatorCapture.MaximumMegabytes * 1024 * 1024;
            AvatarAnimatorCapture.AppJsonBytes = AvatarAnimatorCapture.AppJsonMegabytes * 1024 * 1024;
        }

        byte[] Export(AnimatorAvatar avatar) =>
            UniVrmOneClickExporter.Export(avatar.Source, "Avatar animator", "Tests", warnings: warnings,
                exporterVersion: "0.11.8", lilToonVersion: "2.3.4", gimmickOptions: new ExportGimmickOptions { AutoExclude = true },
                blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None });

        static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        // The second anchor is empty and ordinarily pruned. The first is
        // the parent after the normal conversion, except with Is Active off.
        // Offsets are in each anchor's frame; the part starts at the first.
        static (Transform Up, AnimationClip Clip) Make(AnimatorAvatar avatar, bool activeSwitch = false,
            Vector3 eyesOffset = default, Vector3 upOffset = default, bool underEyes = false)
        {
            var head = avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var eyes = Child(head, "Eyes anchor");
            var up = Child(head, "Up anchor");
            eyes.localPosition = new Vector3(0, 0, .1f);
            up.localPosition = new Vector3(.02f, .15f, 0);
            up.localRotation = Quaternion.Euler(-50, 0, 0);
            var part = avatar.Source.transform.Find("Glasses");
            if (underEyes) part.SetParent(eyes, false);
            part.SetPositionAndRotation(eyes.TransformPoint(eyesOffset), eyes.rotation);
            var constraint = part.gameObject.AddComponent<ParentConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = eyes, weight = 1 });
            constraint.AddSource(new ConstraintSource { sourceTransform = up, weight = 0 });
            constraint.SetTranslationOffset(0, eyesOffset);
            constraint.SetTranslationOffset(1, upOffset);
            constraint.translationAtRest = part.localPosition;
            constraint.rotationAtRest = part.localEulerAngles;
            constraint.weight = 1;
            constraint.locked = true;
            constraint.constraintActive = !activeSwitch;
            var clip = avatar.Clip("Raise");
            var path = AnimationUtility.CalculateTransformPath(part, avatar.Source.transform);
            void Set(string property, float value) => AnimationUtility.SetEditorCurve(clip,
                EditorCurveBinding.FloatCurve(path, typeof(ParentConstraint), property), AnimationCurve.Constant(0, 1f / 60, value));
            if (activeSwitch) Set("m_Active", 1);
            else
            {
                Set("m_Sources.Array.data[0].weight", 0);
                Set("m_Sources.Array.data[1].weight", 1);
            }
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            return (up, clip);
        }

        static AvatarAnimatorData AnimatorOf(byte[] bytes) =>
            AvatarAnimatorData.Read(AvatarAnimatorPacking.Document(GlbDocument.Read(bytes)));

        static AvatarConstraintsData ConstraintsOf(byte[] bytes) =>
            AvatarConstraintsData.Read(GlbDocument.Read(bytes).Find("extensions", AvatarConstraintsData.Extension));

        static void Lamp(AnimatorAvatar avatar, AnimationClip clip)
        {
            Child(avatar.Source.transform, "Lamp").gameObject.AddComponent<Light>().lightmapBakeType = LightmapBakeType.Realtime;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Lamp", typeof(Light), "m_Enabled"),
                AnimationCurve.Constant(0, 1f / 60, 0));
        }

        [Test]
        public void WeightsUseTheOriginalSlotsAndOnlyAppendAPrivateSource()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var bytes = Export(avatar);
            var entry = ConstraintsOf(bytes).Constraints.Single();
            var data = AnimatorOf(bytes);
            var targets = data.Targets.Where(t => t.Property == "constraintWeight").OrderBy(t => t.Source).ToArray();
            Assert.That(targets.Select(t => (t.Node, t.Index, t.Source, t.Rest)), Is.EqualTo(new[]
                { (entry.Node, 0, 0, 1d), (entry.Node, 0, 1, 0d) }));
            var clip = AvatarAnimatorCaptureTests.ClipOf(data, "Raise");
            Assert.That(targets.Select(target => clip.Tracks.Single(t => data.Targets[t.Target] == target).Curves.Single().Keys.First().Value),
                Is.EqualTo(new[] { 0d, 1d }));
            var count = ((List<object>)GlbDocument.Read(before).Json["nodes"]).Count;
            var nodes = (List<object>)GlbDocument.Read(bytes).Json["nodes"];
            Assert.That(nodes.Count, Is.EqualTo(count + 1));
            Assert.That(entry.Sources[1].Node, Is.EqualTo(count));
            var added = (Dictionary<string, object>)nodes[count];
            Assert.That(Convert.ToDouble(((List<object>)added["translation"])[0]), Is.EqualTo(-.02).Within(1e-5));
            Assert.That(AnimatorOf(before).Targets.Any(t => t.Property == "constraintWeight"), Is.False);
        }

        // mkc1370 on #939: the app adds a source's position offset without
        // the display scale. Shown at half size, the part sits where the
        // scaled avatar puts it, at rest and in every state a written switch
        // reaches. With an offset the file is the ordinary one, unchanged;
        // without one the switch is still written.
        [TestCase(0f, 0f, false, false, true)]
        [TestCase(.1f, 0f, false, false, false)]
        [TestCase(0f, .1f, false, false, false)]
        [TestCase(.1f, 0f, true, false, false)]
        [TestCase(.1f, 0f, false, true, false)]
        public async System.Threading.Tasks.Task AnOffsetPartStaysWithTheAvatarShownAtAnotherScale(
            float eyesOffset, float upOffset, bool underEyes, bool activeSwitch, bool written)
        {
            using var avatar = new AnimatorAvatar();
            var raise = new Vector3(0, 0, upOffset);
            var (up, _) = Make(avatar, activeSwitch, new Vector3(0, 0, eyesOffset), raise, underEyes);
            var root = avatar.Source.transform;
            var part = root.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Glasses");
            var expected = new[] { root.InverseTransformPoint(part.position), root.InverseTransformPoint(up.TransformPoint(raise)) };
            var bytes = Export(avatar);
            var added = !bytes.SequenceEqual(before);
            var raw = GlbDocument.Read(bytes).Find("extensions", AvatarConstraintsData.Extension);
            var entry = raw == null ? null : AvatarConstraintsData.Read(raw).Constraints.SingleOrDefault(c => c.Type == "parent");
            VRVlog.LilToonExporter.Vendor.UniVRM10.Vrm10Instance imported = null;
            try
            {
                imported = await VRVlog.LilToonExporter.Vendor.UniVRM10.Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: false,
                    awaitCaller: new VRVlog.LilToonExporter.Vendor.UniGLTF.ImmediateCaller());
                imported.transform.localScale = Vector3.one * .5f;
                var shown = imported.transform;
                // Not written: the ordinary file, where nothing solves this
                // part at rest (no entry, or one turned off).
                if (!added)
                {
                    Assert.That(entry == null || !entry.Active, Is.True);
                    var copy = shown.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Glasses");
                    Assert.That(Vector3.Distance(copy.position, shown.TransformPoint(expected[0])), Is.LessThan(1e-4f));
                }
                else
                {
                    Assert.That(entry, Is.Not.Null);
                    var nodes = imported.GetComponent<VRVlog.LilToonExporter.Vendor.UniGLTF.RuntimeGltfInstance>().Nodes;
                    for (var i = 0; i < expected.Length; i++)
                    {
                        var source = nodes[entry.Sources[i].Node];
                        var offset = entry.Sources[i].PositionOffset ?? new double[3];
                        var solved = source.position + source.rotation * new Vector3((float)offset[0], (float)offset[1], (float)offset[2]);
                        Assert.That(Vector3.Distance(solved, shown.TransformPoint(expected[i])), Is.LessThan(1e-4f), $"source {i}");
                    }
                }
            }
            finally
            {
                if (imported != null) UnityEngine.Object.DestroyImmediate(imported.gameObject);
            }
            Assert.That(added, Is.EqualTo(written));
        }

        // The ordinary file already holds this blend, its empty anchor lost
        // (no sources, so the app keeps the rest pose). Filling the sources
        // in would have the app start adding the offset unscaled.
        [Test]
        public void AnOffsetBlendTheFileHoldsAtRestIsLeftAsIs()
        {
            using var avatar = new AnimatorAvatar();
            var (_, clip) = Make(avatar, eyesOffset: new Vector3(0, 0, .1f));
            var constraint = avatar.Source.transform.Find("Glasses").GetComponent<ParentConstraint>();
            constraint.SetSource(0, new ConstraintSource { sourceTransform = constraint.GetSource(0).sourceTransform, weight = .8f });
            constraint.SetSource(1, new ConstraintSource { sourceTransform = constraint.GetSource(1).sourceTransform, weight = .2f });
            void Set(int source, float value) => AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses",
                typeof(ParentConstraint), $"m_Sources.Array.data[{source}].weight"), AnimationCurve.Constant(0, 1f / 60, value));
            Set(0, .2f);
            Set(1, .8f);
            var bytes = Export(avatar);
            Assert.That(bytes, Is.EqualTo(before));
            Assert.That(AnimatorOf(bytes).Targets.Any(t => t.Property == "constraintWeight"), Is.False);
        }

        [Test]
        public void DefaultOffIsActiveStartsDisabledAndTheTrackTurnsItOn()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar, true);
            var bytes = Export(avatar);
            var entry = ConstraintsOf(bytes).Constraints.Single();
            Assert.That((entry.Active, entry.Enabled, entry.Sources.Count), Is.EqualTo((true, false, 2)));
            var data = AnimatorOf(bytes);
            var target = data.Targets.Single(t => t.Component == "constraint");
            Assert.That((target.Node, target.Index, target.Rest), Is.EqualTo((entry.Node, 0, 0d)));
            Assert.That(AvatarAnimatorCaptureTests.ClipOf(data, "Raise").Tracks.Single(t => data.Targets[t.Target] == target)
                .Curves.Single().Keys.First().Value, Is.EqualTo(1));
        }

        [Test]
        public void VrcGlobalWeightReferencesTheExistingEntryWithoutChangingItsRest()
        {
            var type = OptionalTools.Require("VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint", "VRChat SDK");
            using var avatar = new AnimatorAvatar();
            var glasses = avatar.Source.transform.Find("Glasses");
            var head = avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            using (var settings = new SerializedObject(glasses.gameObject.AddComponent(type)))
            {
                settings.FindProperty("IsActive").boolValue = true;
                settings.FindProperty("Locked").boolValue = true;
                settings.FindProperty("GlobalWeight").floatValue = .5f;
                settings.FindProperty("Sources.totalLength").intValue = 1;
                settings.FindProperty("Sources.source0.SourceTransform").objectReferenceValue = head;
                settings.FindProperty("Sources.source0.Weight").floatValue = 1;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            var clip = avatar.Clip("Follow");
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", type, "GlobalWeight"),
                AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Follow", clip);
            var bytes = Export(avatar);
            var target = AnimatorOf(bytes).Targets.Single(t => t.Property == "constraintWeight");
            Assert.That((target.Source, target.Rest), Is.EqualTo((-1, .5d)));
            Assert.That(ConstraintsOf(bytes).Constraints[target.Index].Node, Is.EqualTo(target.Node));
            Assert.That(JsonDom.Serialize(AvatarConstraintsData.Write(ConstraintsOf(bytes))),
                Is.EqualTo(JsonDom.Serialize(AvatarConstraintsData.Write(ConstraintsOf(before)))));
        }

        [Test]
        public void TheOriginalRestFrameIsRequiredToTurnTheWeightOff()
        {
            using var avatar = new AnimatorAvatar();
            var (_, clip) = Make(avatar);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Weight"),
                AnimationCurve.Constant(0, 1f / 60, 0));
            var bytes = Export(avatar);
            Assert.That(bytes, Is.EqualTo(before));
            Assert.That(AnimatorOf(bytes).Targets.Any(t => t.Property == "constraintWeight"), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AOneShotEffectsFailureIsNotRetriedOrForgotten(bool rejectSwitch)
        {
            using var avatar = new AnimatorAvatar();
            Lamp(avatar, Make(avatar).Clip);
            var attempts = 0;
            ExportTestHooks.TableFaultInjection = name =>
            {
                if (name == AvatarEffectsExport.Extension && ++attempts == 1) throw new InvalidOperationException("once only");
            };
            if (rejectSwitch) ExportTestHooks.BeforeParentSwitches = bytes =>
            {
                before = bytes;
                AvatarAnimatorCapture.AppJsonBytes = (int)BitConverter.ToUInt32(bytes, 12);
            };
            var result = Export(avatar);
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(warnings.Count(w => w.Contains("once only")), Is.EqualTo(1));
            Assert.That(GlbDocument.Read(result).Find("extensions", AvatarEffectsExport.Extension), Is.Null);
            Assert.That(AnimatorOf(result).Targets.Any(t => t.Property == "constraintWeight"), Is.EqualTo(!rejectSwitch));
            if (rejectSwitch) Assert.That(result, Is.EqualTo(before));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void APrunedAnchorsCurveCannotCrowdOutTheLight(int shortBy)
        {
            using var avatar = new AnimatorAvatar();
            var (up, clip) = Make(avatar);
            Lamp(avatar, clip);
            var path = AnimationUtility.CalculateTransformPath(up, avatar.Source.transform);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(GameObject), "m_IsActive"),
                AnimationCurve.Constant(0, 1f / 60, 1));
            // Four switch keys, two light keys. There is no room for the
            // missing anchor's two keys, even in the exact-fit case.
            var count = AvatarAnimatorData.MaximumKeysPerClip - 6 + shortBy;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Hat", typeof(Transform), "m_LocalPosition.x"),
                new AnimationCurve(Enumerable.Range(0, count).Select(i => new Keyframe(i / 60f, i % 2, 0, 0)).ToArray()));
            var bytes = Export(avatar);
            var data = AnimatorOf(bytes);
            var lamp = data.Targets.Single(t => !t.Known && (string)t.Fields["component"] == "light");
            var written = AvatarAnimatorCaptureTests.ClipOf(data, "Raise");
            Assert.That(written.Tracks.Any(t => data.Targets[t.Target] == lamp), Is.True);
            Assert.That(AvatarAnimatorCaptureTests.PartTargets(data), Is.EqualTo(AvatarAnimatorCaptureTests.PartTargets(AnimatorOf(before))));
            Assert.That(data.Targets.Count(t => t.Property == "constraintWeight"), Is.EqualTo(shortBy == 0 ? 2 : 0));
            if (shortBy != 0) Assert.That(bytes, Is.EqualTo(before));
        }

        [Test]
        public void AnotherScaleConstraintCannotAcquireThePrivateSource()
        {
            using var avatar = new AnimatorAvatar();
            var (up, _) = Make(avatar);
            var hat = avatar.Source.transform.Find("Hat").gameObject;
            hat.SetActive(true);
            var scale = hat.AddComponent<ScaleConstraint>();
            scale.AddSource(new ConstraintSource { sourceTransform = up, weight = 1 });
            scale.weight = 1;
            scale.locked = true;
            scale.constraintActive = true;
            var bytes = Export(avatar);
            var parent = ConstraintsOf(bytes).Constraints.Single(c => c.Type == "parent");
            Assert.That(parent.Sources.Count, Is.EqualTo(2));
            string Other(byte[] file) => JsonDom.Serialize(((List<object>)GlbDocument.Read(file)
                .Find("extensions", AvatarConstraintsData.Extension)["constraints"]).Cast<Dictionary<string, object>>()
                .Single(c => (string)c["type"] == "scale"));
            Assert.That(Other(bytes), Is.EqualTo(Other(before)));
            Assert.That(ConstraintsOf(bytes).Constraints.Single(c => c.Type == "scale").Sources, Is.Empty);
        }

        [TestCase(2)]
        [TestCase(11)]
        public void AnImageAfterTheAnimatorKeepsItsViewAndPayload(int size)
        {
            var prefix = new byte[] { 1, 2, 3, 4 };
            var image = new byte[] { 11, 12, 13 };
            var glb = GlbDocument.Create(new Dictionary<string, object>
            {
                ["buffers"] = new List<object> { new Dictionary<string, object> { ["byteLength"] = 4L } },
                ["bufferViews"] = new List<object>
                {
                    new Dictionary<string, object> { ["buffer"] = 0L, ["byteLength"] = 4L },
                    new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = 4L, ["byteLength"] = 5L },
                    new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = 12L, ["byteLength"] = 3L }
                }
            }, prefix);
            glb.AppendBinaryBatch(new[] { new byte[5], image });
            glb.PlaceExtension(AvatarAnimatorData.Extension, AvatarAnimatorData.Packed(1));
            var read = GlbDocument.Read(glb.Write());
            ParentConstraintSwitches.ReplaceAnimator(read, Enumerable.Repeat((byte)9, size).ToArray());
            var result = GlbDocument.Read(read.Write());
            Assert.That(result.Binary.Take(4), Is.EqualTo(prefix));
            Assert.That(AvatarAnimatorData.BufferViewRange(result.Json, 1), Is.EqualTo((4, size)));
            var (start, length) = AvatarAnimatorData.BufferViewRange(result.Json, 2);
            Assert.That(start % 4, Is.Zero);
            Assert.That(result.Binary.Skip(start).Take(length), Is.EqualTo(image));
            Assert.That(Convert.ToInt32(result.EmbeddedBuffer()["byteLength"]), Is.EqualTo(start + length));
        }

        [Test]
        public void WithNoDocumentRoomTheWholeFileIsIdentical()
        {
            using var avatar = new AnimatorAvatar();
            Lamp(avatar, Make(avatar).Clip);
            ExportTestHooks.BeforeParentSwitches = bytes =>
            {
                before = bytes;
                AvatarAnimatorCapture.MaximumBytes = Encoding.UTF8.GetByteCount(JsonDom.Serialize(AvatarAnimatorPacking.Document(GlbDocument.Read(bytes))));
            };
            var bytes = Export(avatar);
            Assert.That(bytes, Is.EqualTo(before));
            Assert.That(AvatarAnimatorCaptureTests.PartTargets(AnimatorOf(bytes)).Any(t => t.Item1 == "light"), Is.True);
        }
    }
}
