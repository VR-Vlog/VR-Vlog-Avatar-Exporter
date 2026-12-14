using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarConstraints;
using AnimatorAvatar = VRVlog.LilToonExporter.Tests.AvatarAnimatorCaptureTests.AnimatorAvatar;

namespace VRVlog.LilToonExporter.Tests
{
    // A menu that moves goggles between the eyes and the top of the head by
    // switching the source weights of their parent constraint in FX
    // (VR-Vlog/VR-Vlog#4981). The app switches no weight: before, the
    // goggles stayed on the source the weights gave at export.
    public sealed class ConstraintPoseSwitchTests
    {
        sealed class Goggles
        {
            internal AnimatorAvatar Avatar;
            internal Transform Head, Eyes, Up, Part;
            internal ParentConstraint Constraint;
        }

        // Goggles under the avatar root on a parent constraint with the eyes
        // (weight 1) and the top of the head (weight 0), both under the Head,
        // placed where the constraint puts them.
        static Goggles Make(AnimatorAvatar avatar, Transform second = null, string name = "Glasses")
        {
            var head = avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var prefix = name == "Glasses" ? "" : name + " ";
            var eyes = Child(head, prefix + "Eyes anchor");
            eyes.position = new Vector3(0, 1.8f, .1f);
            var up = second != null ? second : Child(head, prefix + "Up anchor");
            if (second == null)
            {
                up.position = new Vector3(0, 1.95f, 0);
                up.rotation = Quaternion.Euler(-50, 0, 0);
            }
            var part = avatar.Source.transform.Find(name);
            part.SetPositionAndRotation(eyes.position, eyes.rotation);
            var constraint = part.gameObject.AddComponent<ParentConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = eyes, weight = 1 });
            constraint.AddSource(new ConstraintSource { sourceTransform = up, weight = 0 });
            constraint.translationAtRest = part.localPosition;
            constraint.rotationAtRest = part.localEulerAngles;
            constraint.weight = 1; constraint.locked = true; constraint.constraintActive = true;
            return new Goggles { Avatar = avatar, Head = head, Eyes = eyes, Up = up, Part = part, Constraint = constraint };
        }

        static AnimationClip Raise(AnimatorAvatar avatar)
        {
            var clip = avatar.Clip("Raise");
            foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(0, 1f / 60, weight));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            return clip;
        }

        // What the fixture's FX leaves out as other before the goggles' curves.
        static int OtherBefore(AnimatorAvatar avatar) =>
            AvatarAnimatorCaptureTests.Omitted(AvatarAnimatorCaptureTests.Read(AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(new List<string>(), null)))), "other");

        static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        static int NodeIndex(Dictionary<string, object> json, string name) =>
            ((List<object>)json["nodes"]).FindIndex(node => (string)((Dictionary<string, object>)node)["name"] == name);

        static int ParentIndex(Dictionary<string, object> json, int child) =>
            ((List<object>)json["nodes"]).FindIndex(node => ((Dictionary<string, object>)node).TryGetValue("children", out var children) &&
                ((List<object>)children).Any(c => System.Convert.ToInt32(c) == child));

        static double Value(AvatarAnimatorData data, AvatarAnimatorData.Clip clip, int node, string property, string channel) =>
            clip.Tracks.Single(t => data.Targets[t.Target].Node == node && data.Targets[t.Target].Property == property && data.Targets[t.Target].Channel == channel)
                .Curves.Single().Keys.First().Value;

        // The goggles move under the Head, where both places hang, and the
        // clip that switches the weights moves them to the top of the head
        // by translation and rotation curves the app plays (1.2.9 and later).
        // The rest stays at the eyes, and the weight curves are no longer
        // counted as left out.
        [Test]
        public void AWeightSwitchMovesThePartByPoseCurves()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            var other = OtherBefore(avatar);
            Raise(avatar);
            var warnings = new List<string>();
            var report = new ExportRecoveryReport();
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, report)));
            var data = AvatarAnimatorCaptureTests.Read(json);

            var node = NodeIndex(json, "Glasses");
            Assert.That(ParentIndex(json, node), Is.EqualTo(NodeIndex(json, goggles.Head.name)));
            var clip = AvatarAnimatorCaptureTests.ClipOf(data, "Raise");
            Assert.That(clip.Tracks.Count(t => data.Targets[t.Target].Node == node), Is.EqualTo(7));
            // A constant pose needs one key a channel, whatever the weight curves hold.
            Assert.That(clip.Tracks.Where(t => data.Targets[t.Target].Node == node).All(t => t.Curves.Single().Keys.Count == 1), Is.True);
            var position = new Vector3((float)Value(data, clip, node, "translation", "x"), (float)Value(data, clip, node, "translation", "y"),
                (float)Value(data, clip, node, "translation", "z"));
            var rotation = new Quaternion((float)Value(data, clip, node, "rotation", "x"), (float)Value(data, clip, node, "rotation", "y"),
                (float)Value(data, clip, node, "rotation", "z"), (float)Value(data, clip, node, "rotation", "w"));
            // The extension's Transform channels are Unity's local values.
            var up = goggles.Head.InverseTransformPoint(goggles.Up.position);
            var turn = Quaternion.Inverse(goggles.Head.rotation) * goggles.Up.rotation;
            Assert.That(Vector3.Distance(position, up), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(rotation, turn), Is.LessThan(.1f));
            var rest = data.Targets.Single(t => t.Node == node && t.Property == "translation" && t.Channel == "y").Rest;
            Assert.That(rest, Is.EqualTo(goggles.Head.InverseTransformPoint(goggles.Eyes.position).y).Within(1e-4));
            Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other));
            Assert.That(report.Fallbacks.Results.Single(r => r.Category == ConstraintExport.Category).Reason, Is.EqualTo(ConstraintPoseSwitch.Reason));
            Assert.That(warnings.Any(w => w.StartsWith(ExporterLocalization.T(ConstraintPoseSwitch.Unswitched))), Is.False, string.Join("\n", warnings));
        }

        // A place on the hand moves apart from the head: the poses are not
        // fixed in one bone, so the goggles are exported as before (under
        // the source the weights give now) and the warning names them.
        [Test]
        public void APlaceOnAnotherBoneIsExportedAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            var hand = Child(avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftHand), "Hand anchor");
            var goggles = Make(avatar, hand);
            var other = OtherBefore(avatar);
            Raise(avatar);
            var warnings = new List<string>();
            var report = new ExportRecoveryReport();
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, report)));
            var data = AvatarAnimatorCaptureTests.Read(json);

            var node = NodeIndex(json, "Glasses");
            Assert.That(ParentIndex(json, node), Is.EqualTo(NodeIndex(json, goggles.Eyes.name)));
            Assert.That(data.Targets.Any(t => t.Node == node && t.Property == "translation"), Is.False);
            Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other + 2));
            Assert.That(report.Fallbacks.Results.Single(r => r.Category == ConstraintExport.Category).Reason, Is.EqualTo(ConstraintExport.KeptParent));
            Assert.That(warnings.Count(w => w.StartsWith(ExporterLocalization.T(ConstraintPoseSwitch.Unswitched)) && w.Contains("Glasses")), Is.EqualTo(1), string.Join("\n", warnings));
        }

        // Two parts switched in one clip that another curve has nearly filled:
        // each part's seven keys fit alone but not both. The one that does not
        // fit is decided before the conversion, so it stays under the source
        // the weights give now, its result line says so, and the warning names it.
        [Test]
        public void PartsThatDoNotFitAClipTogetherLeaveTheLaterAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            var glasses = Make(avatar);
            // The fixture's hat is off at rest; a part off at rest is not switched.
            avatar.Source.transform.Find("Hat").gameObject.SetActive(true);
            var hat = Make(avatar, name: "Hat");
            var clip = avatar.Clip("Raise");
            foreach (var part in new[] { "Glasses", "Hat" })
                foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(part, typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                        AnimationCurve.Constant(0, 1f / 60, weight));
            Child(avatar.Source.transform, "Spinner");
            var filled = AvatarAnimatorData.MaximumKeysPerClip - 10;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Spinner", typeof(Transform), "m_LocalPosition.x"),
                new AnimationCurve(Enumerable.Range(0, filled).Select(i => new Keyframe(i / 60f, i % 2, 0, 0)).ToArray()));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var warnings = new List<string>();
            var report = new ExportRecoveryReport();
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, report)));
            var data = AvatarAnimatorCaptureTests.Read(json);

            var raise = AvatarAnimatorCaptureTests.ClipOf(data, "Raise");
            var nodes = new[] { (glasses, NodeIndex(json, "Glasses")), (hat, NodeIndex(json, "Hat")) };
            var posed = nodes.Where(n => raise.Tracks.Any(t => data.Targets[t.Target].Node == n.Item2)).ToArray();
            Assert.That(posed.Length, Is.EqualTo(1));
            Assume.That(raise.Tracks.Sum(t => t.Curves.Sum(c => c.Keys.Count)), Is.EqualTo(filled + 7), "The filling curve keeps its keys.");
            var (left, node) = nodes.Single(n => n.Item2 != posed[0].Item2);
            Assert.That(ParentIndex(json, node), Is.EqualTo(NodeIndex(json, left.Eyes.name)));
            Assert.That(ParentIndex(json, posed[0].Item2), Is.EqualTo(NodeIndex(json, posed[0].Item1.Head.name)));
            var lines = report.Fallbacks.Results.Where(r => r.Category == ConstraintExport.Category).ToArray();
            Assert.That(lines.Single(r => r.Name.StartsWith(left.Part.name + " ")).Reason, Is.EqualTo(ConstraintExport.KeptParent));
            Assert.That(lines.Single(r => r.Name.StartsWith(posed[0].Item1.Part.name + " ")).Reason, Is.EqualTo(ConstraintPoseSwitch.Reason));
            Assert.That(warnings.Count(w => w.StartsWith(ExporterLocalization.T(ConstraintPoseSwitch.Unswitched)) && w.Contains(left.Part.name)), Is.EqualTo(1), string.Join("\n", warnings));
        }

        // A constraint that is not active at rest and that an FX Is Active
        // curve turns on: the table writes it active and off, and the curve
        // is the enabled track that turns it on, as Is Active does in VRChat.
        // Before, the curve was left out and the goggles never moved.
        [Test]
        public void AnIsActiveCurveTurnsOnAConstraintOffAtRest()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            goggles.Constraint.constraintActive = false;
            var other = OtherBefore(avatar);
            var clip = avatar.Clip("Follow");
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Active"), AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Follow", clip);
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(new List<string>(), null)));
            var data = AvatarAnimatorCaptureTests.Read(json);

            var table = AvatarConstraintsData.Read(((Dictionary<string, object>)json["extensions"])[AvatarConstraintsData.Extension]);
            var entry = table.Constraints.Single();
            Assert.That((entry.Node, entry.Active, entry.Enabled), Is.EqualTo((NodeIndex(json, "Glasses"), true, false)));
            var target = data.Targets.Single(t => t.Component == "constraint");
            Assert.That((target.Index, target.Rest), Is.EqualTo((0, 0d)));
            var track = AvatarAnimatorCaptureTests.ClipOf(data, "Follow").Tracks.Single(t => data.Targets[t.Target] == target);
            Assert.That(track.Curves.Single().Keys.Select(k => k.Value), Is.EqualTo(new[] { 1d, 1d }));
            Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other));
        }

        // The same with the default export settings, which leave empty objects
        // out: the anchors the constraint follows stay, or the app would turn
        // it on with nothing to follow.
        [Test]
        public void AnIsActiveSwitchKeepsWhatItFollowsWhenEmptyObjectsAreLeftOut()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            goggles.Constraint.constraintActive = false;
            var clip = avatar.Clip("Follow");
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Active"), AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Follow", clip);
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(UniVrmOneClickExporter.Export(avatar.Source, "Avatar animator", "Tests",
                warnings: new List<string>(), exporterVersion: "0.11.8", lilToonVersion: "2.3.4", gimmickOptions: new ExportGimmickOptions { AutoExclude = true },
                blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None })));

            var table = AvatarConstraintsData.Read(((Dictionary<string, object>)json["extensions"])[AvatarConstraintsData.Extension]);
            var entry = table.Constraints.Single();
            Assert.That((entry.Active, entry.Enabled), Is.EqualTo((true, false)));
            Assert.That(entry.Sources.Select(source => source.Node), Is.EqualTo(new[] { NodeIndex(json, goggles.Eyes.name), NodeIndex(json, goggles.Up.name) }));
            Assert.That(entry.Sources.All(source => source.Node >= 0), Is.True);
        }

        // Exported as before, with the warning naming the goggles.
        static void AssertAsBefore(Dictionary<string, object> json, AvatarAnimatorData data, List<string> warnings)
        {
            var node = NodeIndex(json, "Glasses");
            Assert.That(data.Targets.Any(t => t.Node == node && (t.Property == "translation" || t.Property == "rotation")), Is.False);
            Assert.That(warnings.Count(w => w.StartsWith(ExporterLocalization.T(ConstraintPoseSwitch.Unswitched)) && w.Contains("Glasses")), Is.EqualTo(1), string.Join("\n", warnings));
        }

        static (Dictionary<string, object> Json, AvatarAnimatorData Data, List<string> Warnings) Exported(AnimatorAvatar avatar)
        {
            var warnings = new List<string>();
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, new ExportRecoveryReport())));
            return (json, AvatarAnimatorCaptureTests.Read(json), warnings);
        }

        // A layer mask that names transforms but not the goggles' keeps the
        // pose curves still in the app, while VRChat switches the weights.
        [Test]
        public void AMaskThatLeavesThePartOutKeepsItAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            Raise(avatar);
            var mask = new AvatarMask { transformCount = 1 };
            mask.SetTransformPath(0, "Hat");
            mask.SetTransformActive(0, true);
            avatar.Asset(mask, "Hat.mask");
            var layers = avatar.Fx.layers;
            layers[layers.Length - 1].avatarMask = mask;
            avatar.Fx.layers = layers;
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // Equal keys whose tangents rise and fall between them: the weight
        // moves within the clip, so the clip is not one pose.
        [Test]
        public void AWeightThatMovesBetweenEqualKeysIsNotAPose()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var clip = avatar.Clip("Raise");
            foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    new AnimationCurve(new Keyframe(0, weight, 0, 3), new Keyframe(1, weight, -3, 0)));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // Two clips put the goggles at +170° and -170° about one axis from the
        // rest: each pose is near the rest, but no choice of signs blends the
        // four channels between the two the short way.
        [Test]
        public void PosesThatCannotBlendTheShortWayAreNotSwitched()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            goggles.Up.rotation = Quaternion.Euler(0, 0, 170);
            var back = Child(goggles.Head, "Back anchor");
            back.SetPositionAndRotation(new Vector3(0, 1.9f, -.1f), Quaternion.Euler(0, 0, -170));
            goggles.Constraint.AddSource(new ConstraintSource { sourceTransform = back, weight = 0 });
            foreach (var (name, on) in new[] { ("Raise", 1), ("Back", 2) })
            {
                var clip = avatar.Clip(name);
                for (var index = 0; index < 3; index++)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                        AnimationCurve.Constant(0, 1f / 60, index == on ? 1 : 0));
                AvatarAnimatorCaptureTests.AddLayer(avatar, name, clip);
            }
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // Every source at weight 0 at rest: the goggles stay where the avatar
        // holds them, not on the head, so they cannot move under it.
        [Test]
        public void APartOnNoSourceAtRestStaysAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            goggles.Constraint.SetSource(0, new ConstraintSource { sourceTransform = goggles.Eyes, weight = 0 });
            Raise(avatar);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // A weight curve whose first key is past the hour the file allows, where
        // the one key of each pose curve would go: the goggles stay as before
        // and the rest of the animator is written.
        [Test]
        public void AClipTheFileCannotHoldLeavesThePartAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var clip = avatar.Clip("Raise");
            foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(3601, 3602, weight));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var (json, data, warnings) = Exported(avatar);
            Assert.That(data.Controllers.Single().Layers.Any(l => l.Name == "Raise"), Is.True);
            AssertAsBefore(json, data, warnings);
        }

        // Clips that give the sources different totals, (1, 0) and (1, 1): a
        // blend between them mixes the weights, whose solve is not the mix of
        // the two poses, so the goggles are exported as before.
        [Test]
        public void ClipsWithDifferentTotalWeightsAreNotSwitched()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var clip = avatar.Clip("Raise");
            foreach (var index in new[] { 0, 1 })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // Goggles that hang in a spring chain: moving them under the head
        // would take their joint out from under the joint above it.
        [Test]
        public void APartInASpringChainIsNotMoved()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            var chain = Child(avatar.Source.transform, "Chain");
            chain.gameObject.AddComponent<VRVlog.LilToonExporter.Vendor.UniVRM10.VRM10SpringBoneJoint>();
            goggles.Part.SetParent(chain, true);
            goggles.Part.gameObject.AddComponent<VRVlog.LilToonExporter.Vendor.UniVRM10.VRM10SpringBoneJoint>();
            goggles.Constraint.translationAtRest = goggles.Part.localPosition;
            goggles.Constraint.rotationAtRest = goggles.Part.localEulerAngles;
            var clip = avatar.Clip("Raise");
            foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Chain/Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(0, 1f / 60, weight));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // A Gesture clip turns the same constraint off: a pose in its place
        // would lose that, so the goggles are exported as before.
        [Test]
        public void AConstraintAnotherControllerSwitchesIsNotReplaced()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            Raise(avatar);
            var off = avatar.Clip("Off");
            AnimationUtility.SetEditorCurve(off, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Enabled"), AnimationCurve.Constant(0, 1f / 60, 0));
            var gesture = avatar.Controller("Gesture");
            var layers = gesture.layers;
            layers[0].stateMachine.AddState("Off").motion = off;
            gesture.layers = layers;
            avatar.Playables(("Gesture", gesture), ("FX", avatar.Fx));
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // Half on each source is not the simple switch: a crossfade from the
        // eyes mixes the weights, whose turn is not the mix of the two poses
        // (Codex: anchors at 0 and 150 degrees). The goggles stay as before.
        [Test]
        public void AMixOfTwoSourcesIsNotASimpleSwitch()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var clip = avatar.Clip("Raise");
            foreach (var index in new[] { 0, 1 })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(0, 1f / 60, .5f));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise", clip);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // The clip is a child of a blend tree, which plays it with others and
        // mixes the poses where VRChat mixes the weights: as before.
        [Test]
        public void AClipInABlendTreeIsNotSwitched()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var clip = avatar.Clip("Raise");
            foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                    AnimationCurve.Constant(0, 1f / 60, weight));
            avatar.Fx.AddLayer("Raise");
            var layers = avatar.Fx.layers;
            layers[layers.Length - 1].defaultWeight = 1;
            avatar.Fx.layers = layers;
            avatar.Fx.CreateBlendTreeInController("Raise", out var tree, avatar.Fx.layers.Length - 1);
            tree.blendType = UnityEditor.Animations.BlendTreeType.Simple1D;
            avatar.Fx.AddParameter("Mix", AnimatorControllerParameterType.Float);
            tree.blendParameter = "Mix";
            tree.AddChild(clip, 0);
            var (json, data, warnings) = Exported(avatar);
            AssertAsBefore(json, data, warnings);
        }

        // A clip sizes the mount both places hang from: the goggles under the
        // root do not grow with it in VRChat (a Parent Constraint takes no
        // scale), but would under the mount. As before.
        [Test]
        public void ASizeCurveOnTheFrameKeepsThePartAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            var mount = Child(goggles.Head, "Mount");
            goggles.Eyes.SetParent(mount, true);
            goggles.Up.SetParent(mount, true);
            Raise(avatar);
            var grow = avatar.Clip("Grow");
            AnimationUtility.SetEditorCurve(grow, EditorCurveBinding.FloatCurve(AnimationUtility.CalculateTransformPath(mount, avatar.Source.transform),
                typeof(Transform), "m_LocalScale.x"), AnimationCurve.Constant(0, 1f / 60, 2));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Grow", grow);
            var (json, data, warnings) = Exported(avatar);
            Assert.That(data.Targets.Any(t => t.Node == NodeIndex(json, "Mount") && t.Property == "scale"), Is.True);
            AssertAsBefore(json, data, warnings);
        }

        // A VRC constraint on another object that moves the goggles: hiding
        // its holder stops it in VRChat, which the goggles' entry cannot say,
        // so its Is Active curve is left out as before and the goggles named.
        [Test]
        public void AnIsActiveSwitchOnAnotherObjectStaysAsBefore()
        {
            var type = System.AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint")).FirstOrDefault(t => t != null);
            if (type == null) Assert.Ignore("Real VRChat SDK integration test.");
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            Object.DestroyImmediate(goggles.Constraint);
            var holder = Child(avatar.Source.transform, "Holder");
            var component = holder.gameObject.AddComponent(type);
            using (var settings = new SerializedObject(component))
            {
                settings.FindProperty("IsActive").boolValue = false;
                settings.FindProperty("Locked").boolValue = true;
                settings.FindProperty("GlobalWeight").floatValue = 1;
                settings.FindProperty("TargetTransform").objectReferenceValue = goggles.Part;
                settings.FindProperty("Sources.totalLength").intValue = 2;
                settings.FindProperty("Sources.source0.SourceTransform").objectReferenceValue = goggles.Eyes;
                settings.FindProperty("Sources.source0.Weight").floatValue = 1;
                settings.FindProperty("Sources.source1.SourceTransform").objectReferenceValue = goggles.Up;
                settings.FindProperty("Sources.source1.Weight").floatValue = 0;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            var clip = avatar.Clip("Follow");
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Holder", type, "IsActive"), AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Follow", clip);
            var (_, data, warnings) = Exported(avatar);
            Assert.That(data.Targets.Any(t => t.Component == "constraint"), Is.False);
            Assert.That(warnings.Count(w => w.StartsWith(ExporterLocalization.T(ConstraintPoseSwitch.Unswitched)) && w.Contains("Glasses")), Is.EqualTo(1), string.Join("\n", warnings));
        }

        // An animator that fits the app's size only without the pose curves
        // is written without them, the goggles kept where they are, instead
        // of the whole animator being left out; the result line says so.
        // Forty menus raise the goggles, so their pose curves outweigh what
        // leaving out the parts' and BlendShape curves would save.
        [Test]
        public void AnAnimatorOverTheSizeLeavesThePosesOutFirst()
        {
            const int menus = 40;
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var other = OtherBefore(avatar);
            for (var menu = 0; menu < menus; menu++)
            {
                var clip = avatar.Clip("Raise " + menu);
                foreach (var (index, weight) in new[] { (0, 0f), (1, 1f) })
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), $"m_Sources.Array.data[{index}].weight"),
                        AnimationCurve.Constant(0, 1f / 60, weight));
                AvatarAnimatorCaptureTests.AddLayer(avatar, "Raise " + menu, clip);
            }
            var (fullJson, full, _) = Exported(avatar);
            var node = NodeIndex(fullJson, "Glasses");
            var poses = new HashSet<int>(Enumerable.Range(0, full.Targets.Count).Where(t => full.Targets[t].Node == node && (full.Targets[t].Property == "translation" || full.Targets[t].Property == "rotation")));
            Assert.That(poses.Count, Is.GreaterThan(0));
            // Without the pose tracks, and a little room for the counts left out.
            foreach (var clip in full.Clips) clip.Tracks.RemoveAll(track => poses.Contains(track.Target));
            var withoutPoses = System.Text.Encoding.UTF8.GetByteCount(JsonDom.Serialize(AvatarAnimatorData.Write(full)));
            try
            {
                AvatarAnimatorCapture.MaximumBytes = withoutPoses + 64;
                var warnings = new List<string>();
                var report = new ExportRecoveryReport();
                var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, report)));
                Assert.That(((Dictionary<string, object>)json["extensions"]).ContainsKey(AvatarAnimatorData.Extension), Is.True, string.Join("\n", warnings));
                var data = AvatarAnimatorCaptureTests.Read(json);
                Assert.That(data.Controllers.Single().Layers.Count(l => l.Name.StartsWith("Raise ")), Is.EqualTo(menus));
                AssertAsBefore(json, data, warnings);
                Assert.That(report.Fallbacks.Results.Single(r => r.Category == ConstraintExport.Category).Reason, Is.EqualTo(ConstraintPoseSwitch.Fixed));
                // The weight curves count as left out again.
                Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other + 2 * menus));
            }
            finally { AvatarAnimatorCapture.MaximumBytes = AvatarAnimatorCapture.MaximumMegabytes * 1024 * 1024; }
        }
    }
}
