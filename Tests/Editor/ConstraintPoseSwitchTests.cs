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
        static Goggles Make(AnimatorAvatar avatar, Transform second = null)
        {
            var head = avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var eyes = Child(head, "Eyes anchor");
            eyes.position = new Vector3(0, 1.8f, .1f);
            var up = second != null ? second : Child(head, "Up anchor");
            if (second == null)
            {
                up.position = new Vector3(0, 1.95f, 0);
                up.rotation = Quaternion.Euler(-50, 0, 0);
            }
            var part = avatar.Source.transform.Find("Glasses");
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
            Assert.That(warnings.Any(w => w.StartsWith(ConstraintPoseSwitch.Unswitched)), Is.False, string.Join("\n", warnings));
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
            Assert.That(warnings.Count(w => w.StartsWith(ConstraintPoseSwitch.Unswitched) && w.Contains("Glasses")), Is.EqualTo(1), string.Join("\n", warnings));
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
    }
}
