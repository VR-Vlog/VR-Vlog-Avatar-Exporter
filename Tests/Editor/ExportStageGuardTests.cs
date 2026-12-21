using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarConstraints;
using VRVlog.AvatarContacts;
using VRVlog.AvatarPhysBones;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using VRVlog.Poses;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    public sealed class ExportStageGuardTests
    {
        [TearDown]
        public void ResetFaultInjection()
        {
            ExportTestHooks.FaultInjection = null;
            ExportTestHooks.TableFaultInjection = null;
        }

        // Stage names, since the internal enum cannot be a public test parameter.
        static IEnumerable<string> Stages => Enum.GetNames(typeof(ExportStage));

        [TestCaseSource(nameof(Stages))]
        public void EveryStageCanFailAndTheFileIsStillWritten(string stageName)
        {
            NoGraphicsDevice.AllowErrorLogs();
            var stage = (ExportStage)Enum.Parse(typeof(ExportStage), stageName);
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Guarded" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                AddTableEntry(fixture.Source, stage);
                var roots = SceneManager.GetActiveScene().rootCount;
                var children = fixture.Source.GetComponentsInChildren<Transform>(true).Length;
                var fired = 0;
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current != stage) return;
                    fired++;
                    throw new InvalidOperationException("injected " + current);
                };
                var report = new ExportRecoveryReport { ContinueOnStageFailure = true };
                var warnings = new List<string>();
                var bytes = Export(fixture.Source, report, warnings);

                Assert.That(fired, Is.EqualTo(1), "The fixture must reach the stage, and a left-out stage must not run again.");
                Assert.That(bytes, Is.Not.Null.And.Not.Empty);
                var extensions = (Dictionary<string, object>)GlbDocument.Read(bytes).Json["extensions"];
                Assert.That(extensions.ContainsKey("VRMC_vrm"), Is.True, "The file must stay a VRM.");
                Assert.DoesNotThrow(() => LilToonGlbExtension.Validate(bytes), "The save check must accept the file.");
                Assert.That(report.Succeeded, Is.True);
                Assert.That(report.BuildSupportText(), Does.Contain("Error: none"), "A left-out stage must not show up as the export's error.");
                var entry = report.Fallbacks.Results.Single(result => result.Stage != null);
                Assert.That(entry.Stage, Is.EqualTo(stage));
                Assert.That(entry.Reason, Is.EqualTo("injected " + stage));
                Assert.That(entry.Outcome, Is.EqualTo(ExportStageGuard.Outcome(stage)));
                Assert.That(report.Fallbacks.Items.Single(item => item.Kind == ExportFallbackKind.StageOmitted).Names,
                    Is.EqualTo(new[] { ExportStageGuard.DisplayName(stage) }));
                Assert.That(warnings.Count(warning => warning.Contains("injected " + stage)), Is.EqualTo(1),
                    "Warnings of a discarded attempt must not be repeated.");
                var list = ExportResultList.Build(report.Fallbacks, warnings);
                Assert.That(list.Rows.Single(row => row.Stage == stage).Group, Is.EqualTo(ExportStageGuard.DisplayName(stage)));
                Assert.That(list.Rows.Any(row => row.Outcome == null && row.Content.Contains("injected " + stage)), Is.False,
                    "The omission warning is the same item as the stage line, not another notice.");

                // Non-destructive: the copy and its temporary objects are gone.
                Assert.That(SceneManager.GetActiveScene().rootCount, Is.EqualTo(roots));
                Assert.That(fixture.Source.GetComponentsInChildren<Transform>(true).Length, Is.EqualTo(children));
                Assert.That(fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>().All(skin => skin.sharedMaterial == material), Is.True);
                Assert.That(material.shader.name, Is.EqualTo("lilToon"));
            }
            finally { Object.DestroyImmediate(material); }
        }

        // Something for the table of a stage to write: a constraint left in its
        // pose, a PhysBone, a realtime light, a Receiver. Trace and Optimize is
        // added only to a VRChat avatar, so its stage gets the descriptor.
        static void AddTableEntry(GameObject avatar, ExportStage stage)
        {
            var animator = avatar.GetComponent<Animator>();
            if (stage == ExportStage.TraceAndOptimize) VrcAvatar.AddDescriptor(avatar);
            if (stage == ExportStage.AvatarConstraints)
            {
                // Scale has no VRM constraint, so ConstraintExport keeps it in its pose.
                var constraint = animator.GetBoneTransform(HumanBodyBones.Neck).gameObject.AddComponent<ScaleConstraint>();
                constraint.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = animator.GetBoneTransform(HumanBodyBones.Chest), weight = 1 });
                constraint.weight = 1; constraint.locked = true; constraint.constraintActive = true;
            }
            if (stage == ExportStage.AvatarPhysBones)
            {
                var tail = new GameObject("Tail").transform;
                tail.SetParent(animator.GetBoneTransform(HumanBodyBones.Head), false);
                tail.position = new Vector3(0, 1.75f, -.1f);
                var tip = new GameObject("Tail tip").transform;
                tip.SetParent(tail, false);
                tip.position = new Vector3(0, 1.6f, -.15f);
                var physBone = tail.gameObject.AddComponent(OptionalTools.Require(PhysBoneSpringExport.PhysBoneType, "Install the real VRChat SDK for PhysBones."));
                AvatarPhysBonesExportTests.Set(physBone, "parameter", "Tail");
            }
            if (stage == ExportStage.AvatarEffects)
            {
                var light = new GameObject("Lamp").AddComponent<Light>();
                light.lightmapBakeType = LightmapBakeType.Realtime;
                light.transform.SetParent(avatar.transform, false);
            }
            if (stage == ExportStage.AvatarContacts)
                new GameObject("Pad").AddComponent(OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test."))
                    .transform.SetParent(avatar.transform, false);
        }

        // AvatarAnimator and the tables its targets and parameters name only
        // add data that earlier files did not have, so a strict export leaves
        // them out instead of stopping (ExportStageGuard.Optional).
        static readonly string[] OptionalStages =
        {
            nameof(ExportStage.AvatarAnimator), nameof(ExportStage.AvatarConstraints), nameof(ExportStage.AvatarPhysBones),
            nameof(ExportStage.AvatarEffects), nameof(ExportStage.AvatarContacts),
        };
        // The mesh merge and the Trace and Optimize of 最大, the default, are
        // not asked for by the avatar either: without them the file is the one
        // 標準 writes.
        static readonly string[] StagesAStrictExportLeavesOut = OptionalStages.Append(nameof(ExportStage.MeshMerge))
            .Append(nameof(ExportStage.TraceAndOptimize)).ToArray();
        static IEnumerable<string> StagesThatStopAStrictExport => Stages.Where(name => !StagesAStrictExportLeavesOut.Contains(name));

        [TestCaseSource(nameof(StagesAStrictExportLeavesOut))]
        public void AStrictExportLeavesOutAStageThatOnlyAddsData(string stageName)
        {
            NoGraphicsDevice.AllowErrorLogs();
            var stage = (ExportStage)Enum.Parse(typeof(ExportStage), stageName);
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Strict optional" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                AddTableEntry(fixture.Source, stage);
                var fired = 0;
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current != stage) return;
                    fired++;
                    throw new InvalidOperationException("injected " + current);
                };
                var report = new ExportRecoveryReport();
                var warnings = new List<string>();
                var bytes = Export(fixture.Source, report, warnings);

                Assert.That(fired, Is.EqualTo(1), "The fixture must reach the stage, and a left-out stage must not run again.");
                Assert.That(report.Succeeded, Is.True);
                Assert.DoesNotThrow(() => LilToonGlbExtension.Validate(bytes), "The save check must accept the file.");
                if (stage == ExportStage.AvatarAnimator)
                    Assert.That(((Dictionary<string, object>)GlbDocument.Read(bytes).Json["extensions"]).ContainsKey(AvatarAnimatorData.Extension), Is.False);
                var entry = report.Fallbacks.Results.Single(result => result.Stage != null);
                Assert.That(entry.Stage, Is.EqualTo(stage));
                Assert.That(entry.Reason, Is.EqualTo("injected " + stage));
                Assert.That(warnings.Count(warning => warning.Contains("injected " + stage)), Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(material); }
        }

        // A table a strict export writes, failing when written, is left out on
        // its own: the export succeeds without its extension, and its stage
        // is the one line in the result list.
        static readonly object[] Tables =
        {
            new object[] { nameof(ExportStage.AvatarConstraints), AvatarConstraintsData.Extension },
            new object[] { nameof(ExportStage.AvatarPhysBones), AvatarPhysBonesData.Extension },
            new object[] { nameof(ExportStage.AvatarEffects), AvatarEffectsExport.Extension },
            new object[] { nameof(ExportStage.AvatarContacts), AvatarContactsData.Extension },
        };

        [TestCaseSource(nameof(Tables))]
        public void AStrictExportLeavesOutATableItCannotWrite(string stageName, string extension)
        {
            NoGraphicsDevice.AllowErrorLogs();
            var stage = (ExportStage)Enum.Parse(typeof(ExportStage), stageName);
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Strict table" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                AddTableEntry(fixture.Source, stage);
                Dictionary<string, object> Extensions(byte[] bytes) => (Dictionary<string, object>)GlbDocument.Read(bytes).Json["extensions"];
                Assert.That(Extensions(Export(fixture.Source, new ExportRecoveryReport(), new List<string>())).ContainsKey(extension), Is.True,
                    "The fixture must give the table something to write.");

                ExportTestHooks.TableFaultInjection = name => { if (name == extension) throw new InvalidOperationException("injected " + name); };
                var report = new ExportRecoveryReport();
                var warnings = new List<string>();
                var written = Export(fixture.Source, report, warnings);

                Assert.That(report.Succeeded, Is.True);
                Assert.DoesNotThrow(() => LilToonGlbExtension.Validate(written), "The save check must accept the file.");
                Assert.That(Extensions(written).ContainsKey(extension), Is.False);
                Assert.That(Extensions(written).ContainsKey("VRMC_vrm"), Is.True);
                var entry = report.Fallbacks.Results.Single(result => result.Stage != null);
                Assert.That(entry.Stage, Is.EqualTo(stage));
                Assert.That(entry.Reason, Is.EqualTo("injected " + extension));
                Assert.That(warnings.Count(warning => warning.Contains(ExportStageGuard.DisplayName(stage)) && warning.Contains("injected " + extension)), Is.EqualTo(1),
                    string.Join("\n", warnings));
                var list = ExportResultList.Build(report.Fallbacks, warnings);
                Assert.That(list.Rows.Single(row => row.Stage == stage).Group, Is.EqualTo(ExportStageGuard.DisplayName(stage)));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [TestCaseSource(nameof(StagesThatStopAStrictExport))]
        public void StrictExportsStillStopAtTheFirstFailure(string stageName)
        {
            NoGraphicsDevice.AllowErrorLogs();
            var stage = (ExportStage)Enum.Parse(typeof(ExportStage), stageName);
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Strict" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                AddTableEntry(fixture.Source, stage);
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current == stage) throw new InvalidOperationException("injected " + current);
                };
                var report = new ExportRecoveryReport();
                var error = Assert.Throws<InvalidOperationException>(() => Export(fixture.Source, report, new List<string>()));
                Assert.That(error.Message, Is.EqualTo("injected " + stage), "The original error must not be wrapped.");
                Assert.That(report.Succeeded, Is.False);
                Assert.That(report.Fallbacks.Results.Any(result => result.Stage != null), Is.False);
            }
            finally { Object.DestroyImmediate(material); }
        }

        // Our own steps that run inside the build callback must name their
        // stage; otherwise their failure is blamed on the build passes and the
        // file is written again without them (and without the outfits).
        // These stages had no step inside the callback before, so the fault
        // only fires there once the steps name them.
        [TestCase(nameof(ExportStage.OptimizerEvidence))]
        [TestCase(nameof(ExportStage.TrackingOutput))]
        [TestCase(nameof(ExportStage.ObjectToggles))]
        public void AFailureInsideTheBuildCallbackKeepsTheBuildPasses(string stageName)
        {
            NoGraphicsDevice.AllowErrorLogs();
            var stage = (ExportStage)Enum.Parse(typeof(ExportStage), stageName);
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Callback" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                var fired = 0;
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current != stage || fired > 0) return;
                    if (!Environment.StackTrace.Contains(nameof(NdmfExportPreparation) + ".")) return;
                    fired++;
                    throw new InvalidOperationException("injected " + current);
                };
                var report = new ExportRecoveryReport { ContinueOnStageFailure = true };
                var bytes = Export(fixture.Source, report, new List<string>());

                Assert.That(fired, Is.EqualTo(1), "The stage must be reached inside the build callback.");
                Assert.That(bytes, Is.Not.Null.And.Not.Empty);
                Assert.That(report.Succeeded, Is.True);
                var stages = report.Fallbacks.Results.Where(result => result.Stage != null).Select(result => result.Stage).ToList();
                Assert.That(stages, Is.EqualTo(new ExportStage?[] { stage }));
                Assert.That(stages.Contains(ExportStage.BuildProcess), Is.False, "The build passes must not be left out.");
            }
            finally { Object.DestroyImmediate(material); }
        }

        // Without the build passes the optimizer never runs, so its components
        // left on the copy must not make the retry wait for its mapping.
        [Test]
        public void LeavingOutTheBuildPassesWritesAnOptimizedAvatar()
        {
            var optimizer = OptionalTools.Find("Anatawa12.AvatarOptimizer.TraceAndOptimize");
            if (optimizer == null || OptionalTools.Find("nadena.dev.ndmf.BuildContext") == null)
                Assert.Ignore("Install supported Avatar Optimizer and NDMF to run the optimizer integration fixture.");
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Optimized" };
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                fixture.Source.AddComponent(optimizer);
                var fired = 0;
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current != ExportStage.BuildProcess || fired > 0) return;
                    fired++;
                    throw new InvalidOperationException("injected " + current);
                };
                var report = new ExportRecoveryReport { ContinueOnStageFailure = true };
                var bytes = Export(fixture.Source, report, new List<string>());

                Assert.That(fired, Is.EqualTo(1));
                Assert.That(bytes, Is.Not.Null.And.Not.Empty);
                Assert.That(report.Succeeded, Is.True);
                Assert.That(report.Fallbacks.Results.Where(result => result.Stage != null).Select(result => result.Stage),
                    Is.EqualTo(new ExportStage?[] { ExportStage.BuildProcess }));
            }
            finally { Object.DestroyImmediate(material); }
        }

        // An expression the optimizer lost feeds the menu, blink, Lip Sync and
        // tracking output, so a lenient export writes the file again without
        // Optimizing instead of stopping, and keeps the other build passes.
        [Test]
        public void AnExpressionLostByTheOptimizerLeavesOutOnlyOptimizing()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Lost" };
            var authored = new List<Object>();
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                var fired = 0;
                // The routes exist once the build callback captured them; the
                // check after the build then finds the expression gone.
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current != ExportStage.Optimizing || fired > 0) return;
                    var route = Resources.FindObjectsOfTypeAll<ExportOptimizationMarker>()
                        .SelectMany(marker => marker.Morphs).FirstOrDefault(value => !value.NoOp);
                    if (route == null) return;
                    fired++;
                    route.Removed = true;
                };
                var report = new ExportRecoveryReport { ContinueOnStageFailure = true };
                var bytes = UniVrmOneClickExporter.Export(fixture.Source, "Stage guard", "Tests", warnings: new List<string>(),
                    exporterVersion: "0.11.8", lilToonVersion: "2.3.4",
                    blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, recoveryReport: report,
                    authorCopyExpressions: (clone, _) =>
                    {
                        var settings = ScriptableObject.CreateInstance<VRM10Object>(); authored.Add(settings);
                        settings.LookAt = null; settings.FirstPerson = null;
                        var expression = ScriptableObject.CreateInstance<VRM10Expression>(); authored.Add(expression);
                        expression.MorphTargetBindings = new[] { new MorphTargetBinding("Front", 0, 1f) };
                        settings.Expression.Happy = expression;
                        clone.AddComponent<Vrm10Instance>().Vrm = settings;
                    });

                Assert.That(fired, Is.EqualTo(1), "The authored expression must be captured as a route.");
                Assert.That(bytes, Is.Not.Null.And.Not.Empty);
                Assert.That(report.Succeeded, Is.True);
                var entry = report.Fallbacks.Results.Single(result => result.Stage != null);
                Assert.That(entry.Stage, Is.EqualTo(ExportStage.Optimizing));
                Assert.That(entry.Reason, Does.StartWith("最適化で書き出し用の表情が失われました"));
            }
            finally
            {
                Object.DestroyImmediate(material);
                foreach (var asset in authored) Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void EveryStageBelongsToAPhase()
        {
            foreach (ExportStage stage in Enum.GetValues(typeof(ExportStage)))
                Assert.DoesNotThrow(() => ExportStageGuard.Phase(stage), stage.ToString());
        }

        [Test]
        public void CancellationIsNeverLeftOut()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon"));
            try
            {
                foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
                ExportTestHooks.FaultInjection = current =>
                {
                    if (current == ExportStage.PhysBone) throw new OperationCanceledException();
                };
                var report = new ExportRecoveryReport { ContinueOnStageFailure = true };
                Assert.Throws<OperationCanceledException>(() => Export(fixture.Source, report, null));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void ACancellationWrappedByAnotherToolIsNeverLeftOut()
        {
            var guard = new ExportStageGuard(true);
            var attempts = 0;
            var error = Assert.Throws<InvalidOperationException>(() => guard.Retry(() =>
            {
                attempts++;
                guard.Watch(ExportStage.BuildProcess, () =>
                {
                    try { guard.Step(ExportStage.Expressions, () => throw new InvalidOperationException("inner")); }
                    catch (Exception inner) { throw new InvalidOperationException("build failed", new AggregateException(new OperationCanceledException(), inner)); }
                });
                return true;
            }, null));
            Assert.That(error.Message, Is.EqualTo("build failed"));
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(guard.Omissions, Is.Empty);
        }

        [Test]
        public void TheStandardVrmIsCheckedAgainstTheAppLimits()
        {
            static byte[] Glb(int materials, int textures) => GlbDocument.Create(new Dictionary<string, object>
            {
                ["asset"] = new Dictionary<string, object> { ["version"] = "2.0" },
                ["materials"] = Enumerable.Range(0, materials).Select(i => (object)new Dictionary<string, object>()).ToList(),
                ["textures"] = Enumerable.Range(0, textures).Select(i => (object)new Dictionary<string, object> { ["source"] = (long)i }).ToList(),
            }, new byte[0]).Write();
            Assert.That(LilToonGlbExtension.StandardCounts(Glb(3, 5)), Is.EqualTo((3, 5)));
            Assert.DoesNotThrow(() => LilToonGlbExtension.RequireWithinLimits(Glb(LilToonMobileProfile.MaximumMaterials, LilToonMobileProfile.MaximumTextures)));
            Assert.Throws<InvalidOperationException>(() => LilToonGlbExtension.RequireWithinLimits(Glb(LilToonMobileProfile.MaximumMaterials + 1, 0)));
            Assert.Throws<InvalidOperationException>(() => LilToonGlbExtension.RequireWithinLimits(Glb(0, LilToonMobileProfile.MaximumTextures + 1)));
        }

        [Test]
        public void StagesThatChangeTheCopyRestartFromAFreshCopy()
        {
            var guard = new ExportStageGuard(true);
            var attempts = 0;
            var result = guard.Retry(() =>
            {
                attempts++;
                guard.Step(ExportStage.PhysBone, () => throw new InvalidOperationException("first"));
                return guard.Step(ExportStage.LookAt, () => attempts == 2 ? throw new InvalidOperationException("second") : "done", () => "skipped");
            }, null);
            Assert.That(result, Is.EqualTo("skipped"));
            Assert.That(attempts, Is.EqualTo(3));
            Assert.That(guard.Omissions.Select(omission => omission.Stage), Is.EqualTo(new[] { ExportStage.PhysBone, ExportStage.LookAt }));
            Assert.That(guard.Omissions.Select(omission => omission.Error.Message), Is.EqualTo(new[] { "first", "second" }));
        }

        [Test]
        public void AStageWrappedByAnotherToolIsStillFound()
        {
            var guard = new ExportStageGuard(true);
            var attempts = 0;
            guard.Retry(() =>
            {
                attempts++;
                // Build tools report callback failures inside their own summary.
                guard.Watch(ExportStage.BuildProcess, () =>
                {
                    try { guard.Step(ExportStage.Expressions, () => throw new InvalidOperationException("inner")); }
                    catch (Exception error) { throw new InvalidOperationException("build failed", new AggregateException(error)); }
                });
                return true;
            }, null);
            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(guard.Omissions.Single().Stage, Is.EqualTo(ExportStage.Expressions), "The outer build stage must stay in the file.");
        }

        [Test]
        public void ANoPoseSessionCollectsNothing()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            using var session = PoseExportSession.None(fixture.Source);
            session.CollectPrepared(fixture.Copy);
            Assert.That(session.Entries, Is.Empty);
            var bytes = new byte[] { 1, 2, 3 };
            Assert.That(session.Inject(bytes, Vector3.one), Is.SameAs(bytes));
        }

        [Test]
        public void TheResultListCountsEachOutcome()
        {
            var report = new ExportFallbackReport();
            report.Add(ExportFallbackKind.Blink);
            report.Add(ExportFallbackKind.MaterialApproximated, "Body", reason: "unreadable");
            report.Add(ExportFallbackKind.MaterialApproximated, "Body", reason: "unreadable");
            report.AddStage(ExportStage.LookAt, "broken");
            report.Record(ExportOutcome.Kept, "lilToonの表現", "Hair", count: 3);
            var summary = report.Summary();
            Assert.That(summary[ExportOutcome.Omitted], Is.EqualTo(2));
            Assert.That(summary[ExportOutcome.Approximated], Is.EqualTo(1), "The same material is listed once.");
            Assert.That(summary[ExportOutcome.Kept], Is.EqualTo(3));
            Assert.That(summary[ExportOutcome.Baked], Is.Zero);
            Assert.That(report.Results.Single(result => result.Name == "Body").Reason, Is.EqualTo("unreadable"));
            Assert.That(report.Results.Single(result => result.Stage == ExportStage.LookAt).Category, Is.EqualTo(ExportStageGuard.Label(ExportStage.LookAt)));
            report.Clear();
            Assert.That(report.Results, Is.Empty);
        }

        static byte[] Export(GameObject source, ExportRecoveryReport report, ICollection<string> warnings) =>
            UniVrmOneClickExporter.Export(source, "Stage guard", "Tests", warnings: warnings,
                exporterVersion: "0.11.8", lilToonVersion: "2.3.4",
                blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, recoveryReport: report, mergeMeshes: true);
    }
}
