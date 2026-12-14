using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarConstraints;
using AnimatorAvatar = VRVlog.LilToonExporter.Tests.AvatarAnimatorCaptureTests.AnimatorAvatar;

namespace VRVlog.LilToonExporter.Tests
{
    // A menu that turns on a constraint that is not active at rest, so that
    // goggles start following the top of the head (VR-Vlog/VR-Vlog#4981).
    // The app switches only the constraint's enabled: before, the Is Active
    // curve was left out and the goggles never moved.
    public sealed class ConstraintActiveSwitchTests
    {
        sealed class Goggles
        {
            internal Transform Eyes, Up, Part;
            internal ParentConstraint Constraint;
        }

        // Goggles under the avatar root on a parent constraint with the eyes
        // (weight 1) and the top of the head (weight 0), both under the Head,
        // placed where the constraint puts them, and not active.
        static Goggles Make(AnimatorAvatar avatar)
        {
            var head = avatar.Source.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var eyes = Child(head, "Eyes anchor");
            eyes.position = new Vector3(0, 1.8f, .1f);
            var up = Child(head, "Up anchor");
            up.position = new Vector3(0, 1.95f, 0);
            up.rotation = Quaternion.Euler(-50, 0, 0);
            var part = avatar.Source.transform.Find("Glasses");
            part.SetPositionAndRotation(eyes.position, eyes.rotation);
            var constraint = part.gameObject.AddComponent<ParentConstraint>();
            constraint.AddSource(new ConstraintSource { sourceTransform = eyes, weight = 1 });
            constraint.AddSource(new ConstraintSource { sourceTransform = up, weight = 0 });
            constraint.translationAtRest = part.localPosition;
            constraint.rotationAtRest = part.localEulerAngles;
            constraint.weight = 1; constraint.locked = true; constraint.constraintActive = false;
            return new Goggles { Eyes = eyes, Up = up, Part = part, Constraint = constraint };
        }

        // A layer of its own that turns the goggles' constraint on.
        static void Follow(AnimatorAvatar avatar, string name = "Follow")
        {
            var clip = avatar.Clip(name);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Active"), AnimationCurve.Constant(0, 1f / 60, 1));
            AvatarAnimatorCaptureTests.AddLayer(avatar, name, clip);
        }

        static Transform Child(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        static int NodeIndex(Dictionary<string, object> json, string name) =>
            ((List<object>)json["nodes"]).FindIndex(node => (string)((Dictionary<string, object>)node)["name"] == name);

        static AvatarConstraintsData Table(Dictionary<string, object> json) =>
            AvatarConstraintsData.Read(((Dictionary<string, object>)json["extensions"])[AvatarConstraintsData.Extension]);

        static (Dictionary<string, object> Json, AvatarAnimatorData Data, List<string> Warnings) Exported(AnimatorAvatar avatar)
        {
            var warnings = new List<string>();
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(avatar.Export(warnings, new ExportRecoveryReport())));
            return (json, AvatarAnimatorCaptureTests.Read(json), warnings);
        }

        // What the fixture's FX leaves out as other before the goggles' curves.
        static int OtherBefore(AnimatorAvatar avatar) => AvatarAnimatorCaptureTests.Omitted(Exported(avatar).Data, "other");

        static int Bytes(AvatarAnimatorData data) => Encoding.UTF8.GetByteCount(JsonDom.Serialize(AvatarAnimatorData.Write(data)));

        static IEnumerable<AvatarAnimatorData.Track> ConstraintTracks(AvatarAnimatorData data) =>
            data.Clips.SelectMany(clip => clip.Tracks).Where(track => data.Targets[track.Target].Component == "constraint");

        // The table writes the constraint active and off, and the curve is
        // the enabled track that turns it on, as Is Active does in VRChat.
        // It no longer counts as left out.
        [Test]
        public void AnIsActiveCurveTurnsOnAConstraintOffAtRest()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var other = OtherBefore(avatar);
            Follow(avatar);
            var (json, data, _) = Exported(avatar);

            var entry = Table(json).Constraints.Single();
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
            Follow(avatar);
            var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(UniVrmOneClickExporter.Export(avatar.Source, "Avatar animator", "Tests",
                warnings: new List<string>(), exporterVersion: "0.11.8", lilToonVersion: "2.3.4", gimmickOptions: new ExportGimmickOptions { AutoExclude = true },
                blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None })));

            var entry = Table(json).Constraints.Single();
            Assert.That((entry.Active, entry.Enabled), Is.EqualTo((true, false)));
            Assert.That(entry.Sources.Select(source => source.Node), Is.EqualTo(new[] { NodeIndex(json, goggles.Eyes.name), NodeIndex(json, goggles.Up.name) }));
            Assert.That(entry.Sources.All(source => source.Node >= 0), Is.True);
        }

        // An Is Active curve on a constraint that is active at rest (one that
        // turns it off) stays as before: left out as other, the entry as written.
        [Test]
        public void AnIsActiveCurveOnAnActiveConstraintStaysAsBefore()
        {
            using var avatar = new AnimatorAvatar();
            var goggles = Make(avatar);
            goggles.Constraint.constraintActive = true;
            var other = OtherBefore(avatar);
            var clip = avatar.Clip("Stop");
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Glasses", typeof(ParentConstraint), "m_Active"), AnimationCurve.Constant(0, 1f / 60, 0));
            AvatarAnimatorCaptureTests.AddLayer(avatar, "Stop", clip);
            var (_, data, warnings) = Exported(avatar);

            Assert.That(ConstraintTracks(data), Is.Empty);
            Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other + 1));
            Assert.That(warnings.Any(w => w.StartsWith(ExporterLocalization.T(AvatarAnimatorCapture.ActiveUnswitched))), Is.False);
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
            Assert.That(warnings.Count(w => w.StartsWith(ExporterLocalization.T(AvatarAnimatorCapture.ActiveUnswitched)) && w.EndsWith("Glasses")), Is.EqualTo(1),
                string.Join("\n", warnings));
        }

        const int Menus = 40;

        // An animator that fits the app's size only without the Is Active
        // tracks is written without them, before the parts' and BlendShape
        // curves go: the goggles stay off, as before.
        [Test]
        public void AnAnimatorOverTheSizeLeavesTheIsActiveTracksOutFirst()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            var other = OtherBefore(avatar);
            for (var menu = 0; menu < Menus; menu++) Follow(avatar, "Follow " + menu);
            var (_, full, _) = Exported(avatar);
            Assert.That(ConstraintTracks(full).Count(), Is.EqualTo(Menus));
            try
            {
                AvatarAnimatorCapture.MaximumBytes = Bytes(full) - 1;
                var (json, data, warnings) = Exported(avatar);
                Assert.That(((Dictionary<string, object>)json["extensions"]).ContainsKey(AvatarAnimatorData.Extension), Is.True, string.Join("\n", warnings));
                Assert.That(data.Controllers.Single().Layers.Count(l => l.Name.StartsWith("Follow ")), Is.EqualTo(Menus));
                Assert.That(data.Targets.Any(t => t.Component == "constraint"), Is.False);
                Assert.That(data.Targets.Count(t => t.Property == "morph"), Is.EqualTo(full.Targets.Count(t => t.Property == "morph")));
                Assert.That(data.Targets.Count, Is.EqualTo(full.Targets.Count - 1));
                Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other + Menus));
                Assert.That(Table(json).Constraints.Single().Enabled, Is.False);
            }
            finally { AvatarAnimatorCapture.MaximumBytes = AvatarAnimatorCapture.MaximumMegabytes * 1024 * 1024; }
        }

        // The ways into a face are added after that check: when they take the
        // animator over the size, the Is Active tracks go and the animator is
        // written with the face, instead of being left out whole.
        [Test]
        public void TheWaysIntoAFaceOverTheSizeLeaveTheIsActiveTracksOut()
        {
            using var avatar = new AnimatorAvatar();
            Make(avatar);
            for (var menu = 0; menu < Menus; menu++) Follow(avatar, "Follow " + menu);
            var smile = avatar.Clip("Smile");
            AnimationUtility.SetEditorCurve(smile, EditorCurveBinding.FloatCurve("Front", typeof(SkinnedMeshRenderer), "blendShape.Hair detail"),
                AnimationCurve.Constant(0, 1f / 60, 100));
            avatar.Fx.AddLayer("Face");
            var layerIndex = avatar.Fx.layers.Length - 1;
            var faceLayers = avatar.Fx.layers;
            faceLayers[layerIndex].defaultWeight = 1;
            avatar.Fx.layers = faceLayers;
            var machine = avatar.Fx.layers[layerIndex].stateMachine;
            var neutral = machine.AddState("Neutral");
            var smiling = machine.AddState("Smiling");
            smiling.motion = smile;
            machine.defaultState = neutral;
            machine.AddEntryTransition(smiling).AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");
            machine.AddAnyStateTransition(smiling).AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");

            (Dictionary<string, object> Json, AvatarAnimatorData Data, List<string> Warnings) Export()
            {
                var warnings = new List<string>();
                var json = AvatarAnimatorCaptureTests.Unpacked(GlbDocument.Read(UniVrmOneClickExporter.Export(avatar.Source, "Avatar animator", "Tests", warnings: warnings,
                    exporterVersion: "0.11.8", lilToonVersion: "2.3.4", gimmickOptions: new ExportGimmickOptions { AutoExclude = false },
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, inferEmotionPresets: false,
                    listFaces: new[] { ("Face A", smile, 0f) })));
                var extensions = (Dictionary<string, object>)json["extensions"];
                return (json, extensions.ContainsKey(AvatarAnimatorData.Extension) ? AvatarAnimatorCaptureTests.Read(json) : null, warnings);
            }

            var (_, full, fullWarnings) = Export();
            Assert.That(full.Expressions, Has.Count.EqualTo(1), string.Join("\n", fullWarnings));
            Assert.That(ConstraintTracks(full).Count(), Is.EqualTo(Menus));
            var other = AvatarAnimatorCaptureTests.Omitted(full, "other");
            // Between the size the check before the faces measures and the
            // size with the face's ways in.
            var faces = full.Expressions.ToList();
            full.Expressions.Clear();
            var withoutFaces = Bytes(full);
            full.Expressions.AddRange(faces);
            var withFaces = Bytes(full);
            Assert.That(withFaces, Is.GreaterThan(withoutFaces + 1));
            try
            {
                AvatarAnimatorCapture.MaximumBytes = (withoutFaces + withFaces) / 2;
                var (json, data, warnings) = Export();
                Assert.That(data, Is.Not.Null, string.Join("\n", warnings));
                Assert.That(data.Expressions, Has.Count.EqualTo(1));
                Assert.That(ConstraintTracks(data), Is.Empty);
                Assert.That(data.Targets.Count(t => t.Component == "constraint"), Is.EqualTo(1));
                Assert.That(data.Targets.Count, Is.EqualTo(full.Targets.Count));
                Assert.That(AvatarAnimatorCaptureTests.Omitted(data, "other"), Is.EqualTo(other + Menus));
                Assert.That(Table(json).Constraints.Single().Enabled, Is.False);
            }
            finally { AvatarAnimatorCapture.MaximumBytes = AvatarAnimatorCapture.MaximumMegabytes * 1024 * 1024; }
        }
    }
}
