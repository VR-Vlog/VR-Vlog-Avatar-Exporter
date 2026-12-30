using System;
using System.Collections.Generic;
using System.Linq;
using VRVlog.ObjectToggles;
using VRVlog.LilToonExporter.Vendor.UniGLTF;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using VRVlog.LilToonExporter.Vendor.UniGLTF.Extensions.VRMC_vrm;
using UnityEngine;
using VRVlog.LilToonExporter.Vendor.VRM10.MToon10;
using static VRVlog.LilToonExporter.MobileMaterialMath;

namespace VRVlog.LilToonExporter
{
    internal static class UniVrmOneClickExporter
    {
        internal const string LostHumanoidAnimator = "NDMF / 最適化ツールの処理でヒューマノイドに必要なルートの Animator が失われたため、書き出しを止めました。元のアバターは変更していません。アバターのルートに VRChat の Avatar Descriptor を付けるか、Animator を削除しない最適化設定にしてください。";
        internal const string EmptyMeshRenderersOmitted = "メッシュが空のRendererを書き出しから外しました: ";
        internal const string OutsideBonesDropped = "アバターの外にあるボーンへの参照を外して書き出しました。これらのメッシュは一部が正しく動かない場合があります: ";
        internal const string EmptySlotsMagenta = "マテリアルが空のスロットがある部分を、Unityの表示と同じマゼンタで書き出しました。マテリアルを割り当てると直ります: ";
        internal const string EmptySubmeshesOmitted = "描画する三角形のないサブメッシュを省きました: ";
        internal const string LostRequiredHumanBones = "NDMF / 最適化ツールの処理でヒューマノイドに必要なボーンが失われたため、書き出しを止めました。元のアバターは変更していません。失われたボーン: ";
        internal const string MovedHumanBones = "NDMF / 最適化ツールの処理でヒューマノイドの骨の親子関係が崩れたため、書き出しを止めました。元のアバターは変更していません。このまま書き出すとアプリでポーズが付きません。書き出しに含めたポーズ用のツールがあれば外してください。親子が崩れたボーン: ";
        internal const string SourceNotHumanoid = "選んだアバターのルートにヒューマノイドの Animator がないため、VRM に書き出せません。元のアバターは変更していません。モデルの Rig を Humanoid にして、その Avatar をルートの Animator に設定してください。";
        internal const string SourceMissingHumanBones = "選んだアバターにヒューマノイドに必要なボーンがないため、VRM に書き出せません。元のアバターは変更していません。足りないボーン: ";
        internal const string SourceHasNoMesh = "書き出せるメッシュがありません\nSkinned Mesh RendererかMesh Filter付きのMesh Rendererを持つアバターを選択";
        internal const string OutputHasNoMesh = "書き出し対象のメッシュがありません\n非表示のオブジェクトと除外の設定を見直す";

        // Unity's AvatarBuilder rejects a humanoid without any of these, so a
        // VRM missing one cannot be imported again as a humanoid.
        internal static readonly HumanBodyBones[] RequiredHumanBones = {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand
        };

        internal static bool HasHumanoidAnimator(GameObject root)
        {
            var animator = root.GetComponent<Animator>();
            return animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
        }

        // The expression clips of the copy's VRM settings.
        static IEnumerable<VRM10Expression> ClipsOf(GameObject clone) =>
            clone.TryGetComponent<Vrm10Instance>(out var instance) && instance.Vrm?.Expression != null
                ? instance.Vrm.Expression.Clips.Select(entry => entry.Clip) : Enumerable.Empty<VRM10Expression>();

        // VRM 1.0 requires a humanoid. Without one every stage would run and the
        // saved file would then fail validation naming only a glTF bone key.
        internal static void ValidateSourceHumanoid(GameObject source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!HasHumanoidAnimator(source)) throw new InvalidOperationException(SourceNotHumanoid);
            // An inactive root has no bound skeleton yet, and a disabled Animator may
            // not resolve its bones either. The check on the prepared copy, whose root
            // is shown (ValidatePreparedHumanoid), still covers both cases.
            var animator = source.GetComponent<Animator>();
            if (!source.activeInHierarchy || !animator.enabled) return;
            var missing = RequiredHumanBones.Where(bone => animator.GetBoneTransform(bone) == null).ToArray();
            if (missing.Length > 0) throw new InvalidOperationException(SourceMissingHumanBones + string.Join(", ", missing));
        }

        // Without any geometry UniVRM still saves a VRM with no mesh and the
        // expression, blink and tracking stages fail one by one. Inactive objects
        // and disabled renderers count, so only a source with no mesh at all stops.
        internal static void ValidateSourceHasMesh(GameObject source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var hasMesh = source.GetComponentsInChildren<Renderer>(true).Any(renderer =>
                renderer is SkinnedMeshRenderer skin ? ExportRendererSelection.HasGeometry(skin.sharedMesh) :
                renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && ExportRendererSelection.HasGeometry(filter.sharedMesh));
            if (!hasMesh) throw new InvalidOperationException(SourceHasNoMesh);
        }

        // Hidden objects, disabled renderers and exclusions pass the source check
        // but are not written, so check the saved file itself as well.
        internal static void ValidateOutputHasMesh(byte[] glb)
        {
            var json = GlbDocument.Read(glb).Json;
            if (!json.TryGetValue("meshes", out var meshes) || !(meshes is List<object> list) || list.Count == 0)
                throw new InvalidOperationException(OutputHasNoMesh);
        }

        // A failure in NDMF's Optimizing phase, after Generating and Transforming
        // succeeded, leaves out only that phase: the retry keeps the outfit and
        // mesh edits. A pass that NDMF records as failed earlier is left out alone
        // by the preparation; any other build failure leaves out every build pass.
        // stage names what the failure leaves out first: the Trace and
        // Optimize or the merge the export added, or else Optimizing.
        private static T SeparateOptimizing<T>(ExportStageGuard guard, Func<ExportStage> stage, Func<T> prepare)
        {
            try { return prepare(); }
            catch (Exception error) when (guard.MayLeaveOut(stage()) && !guard.IsOmitted(ExportStage.Optimizing) &&
                                          !ExportStageGuard.IsCancellation(error) && ExportStageFailure.Find(error) == null &&
                                          NdmfExportPreparation.FailedInOptimizing(error))
            {
                throw new ExportStageFailure(stage(), error);
            }
        }

        // NDMF / optimizer passes may remove the root Animator or required
        // humanoid bones from the owned copy. Stop before UniVRM saves a VRM
        // that cannot be imported as a humanoid; the source is never touched.
        internal static void ValidatePreparedHumanoid(GameObject source, GameObject clone)
        {
            if (!HasHumanoidAnimator(source)) return;
            if (!HasHumanoidAnimator(clone)) throw new InvalidOperationException(LostHumanoidAnimator);
            var animator = clone.GetComponent<Animator>();
            var missing = RequiredHumanBones.Where(bone => animator.GetBoneTransform(bone) == null).ToArray();
            if (missing.Length > 0) throw new InvalidOperationException(LostRequiredHumanBones + string.Join(", ", missing));
            // A build tool that moves bones out of their humanoid order leaves
            // a VRM the app cannot pose: it stays in the T-pose.
            var moved = Enumerable.Range(0, (int)HumanBodyBones.LastBone).Select(i => (HumanBodyBones)i).Where(bone =>
            {
                var transform = animator.GetBoneTransform(bone);
                if (transform == null) return false;
                for (var parent = HumanTrait.GetParentBone((int)bone); parent >= 0; parent = HumanTrait.GetParentBone(parent))
                {
                    var parentTransform = animator.GetBoneTransform((HumanBodyBones)parent);
                    if (parentTransform != null) return transform == parentTransform || !transform.IsChildOf(parentTransform);
                }
                return false;
            }).ToArray();
            if (moved.Length > 0) throw new InvalidOperationException(MovedHumanBones + string.Join(", ", moved));
        }

        // UniVRM asks the Animator for the bones again when it writes. A build
        // tool that leaves same-named copies of the skeleton can make it bind
        // those instead, so the check above passes and the file is still out
        // of order. Check the written file as well.
        internal static void ValidateOutputHumanoid(byte[] glb)
        {
            var moved = LilToonGlbExtension.HumanBonesOutOfOrder(glb).Select(PoseSampling.HumanBone).OrderBy(bone => bone).ToArray();
            if (moved.Length > 0) throw new InvalidOperationException(MovedHumanBones + string.Join(", ", moved));
        }

        public static byte[] Export(GameObject source, string avatarName, string author, string exporterVersion, ICollection<string> warnings = null,
            bool suppressSharedTextureEmission = false, string lilToonVersion = null, bool suppressHdrTextureEmission = false,
            IEnumerable<GameObject> excludedObjects = null, ExportGimmickOptions gimmickOptions = null, BlinkExportOptions blinkOptions = null, PoseExportOptions poseOptions = null,
            ExportRecoveryOptions recoveryOptions = null, ExportRecoveryReport recoveryReport = null, AvatarLicenseOptions licenseOptions = null, bool disableAudioLink = false,
            GameObject recoverySource = null, Func<Material, Material> recoveryMaterialSource = null, Action<GameObject, ICollection<string>> authorCopyExpressions = null,
            bool inferEmotionPresets = true, VrChatVisemeExport.Captured descriptorVisemes = null,
            bool inferNeutralAndGazePresets = false, IReadOnlyCollection<string> keepEmptyPresets = null, IReadOnlyList<(string Name, AnimationClip Clip, float Time)> listFaces = null,
            IReadOnlyList<AnimationClip> listFaceSources = null, bool autoLightweight = false, IReadOnlyCollection<AnimationClip> bonesOnlyFaces = null,
            IReadOnlyCollection<AnimationClip> gestureFaces = null, IReadOnlyList<(string Preset, string Label, AnimationClip Clip)> presetBones = null,
            GazeRangeOptions gazeRange = null, bool mergeMeshes = false, bool highTier = false)
        {
            // The bar names each stage while the export holds the editor.
            using var progress = ExportProgress.Scope();
            var report = recoveryReport ?? new ExportRecoveryReport();
            report.Begin();
            report.DiagnosticSource = recoverySource;
            if (recoveryMaterialSource != null)
                foreach (var material in source.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials).Where(material => material != null).Distinct())
                    report.Track(material, recoveryMaterialSource(material));
            var guard = new ExportStageGuard(report.ContinueOnStageFailure);
            // Remedies found for each left-out stage, kept for the result list.
            var omittedDiagnostics = new Dictionary<ExportStage, List<ExportRecoveryDiagnostic>>();
            guard.OnOmit = (stage, error) =>
            {
                // Retried stages were already diagnosed by ExportCore before the
                // copy was destroyed; stages handled in place are diagnosed here.
                if (report.Diagnostics.Count == 0)
                    try { report.Fail(source, error); } catch { }
                omittedDiagnostics[stage] = report.Diagnostics.ToList();
                report.Diagnostics.Clear();
            };
            // A restarted attempt must not repeat the warnings of a discarded one.
            // A strict attempt starts from the caller's warnings, which it used
            // to add to directly, so the checks for repeated warnings see them.
            List<string> attemptWarnings = null;
            byte[] Attempt(bool bakeMatcaps) => guard.Retry(() =>
            {
                attemptWarnings = warnings == null ? null : guard.ContinueOnFailure ? new List<string>() : new List<string>(warnings);
                return ExportCore(source, avatarName, author, attemptWarnings, suppressSharedTextureEmission, exporterVersion, lilToonVersion,
                    suppressHdrTextureEmission, excludedObjects, gimmickOptions, blinkOptions, poseOptions, recoveryOptions, report, licenseOptions?.Copy(), disableAudioLink,
                    authorCopyExpressions, guard, inferEmotionPresets, descriptorVisemes, inferNeutralAndGazePresets, keepEmptyPresets, listFaces, listFaceSources, bakeMatcaps, autoLightweight, bonesOnlyFaces, gestureFaces,
                    presetBones, gazeRange, mergeMeshes, highTier);
            }, failure => report.Fallbacks.Clear());
            try
            {
                byte[] bytes;
                try { bytes = Attempt(true); }
                catch (MatcapApproximation.OverLimit)
                {
                    report.Fallbacks.Clear();
                    bytes = Attempt(false);
                }
                CopyWarnings(attemptWarnings, !guard.ContinueOnFailure, warnings);
                RecordOmissions(guard, report, warnings, omittedDiagnostics);
                ExportProgress.Finish();
                report.Stage = "完了";
                report.Phase = ExportPhase.ResultList;
                report.Succeeded = true;
                report.ClearError();
                return bytes;
            }
            catch (Exception error)
            {
                CopyWarnings(attemptWarnings, !guard.ContinueOnFailure, warnings);
                var cause = ExportStageGuard.Unwrap(error);
                // A diagnostic failure must never replace the original export error.
                if (report.Diagnostics.Count == 0)
                    try { report.Fail(source, cause); } catch { }
                if (!ReferenceEquals(cause, error)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cause).Throw();
                throw;
            }
        }

        internal const string LostMorphFollowedWarning = "ビルド処理で表情「{0}」の変形「{1}」が別のRendererへ移ったため、移動先の同じ名前の変形に付け替えました。";
        internal const string LostMorphOmittedWarning = "ビルド処理で表情「{0}」の変形「{1}」が見つからなくなったため、その変形を省略しました。";
        internal const string LostExpressionOmittedWarning = "ビルド処理で表情「{0}」の変形がすべて見つからなくなったため、この表情を省略しました。";
        internal const string LostBlinkFollowedWarning = "ビルド処理で閉眼用の変形が別のRendererへ移ったため、移動先の同じ名前の変形に付け替えました。";
        internal const string LostBlinkWarning ="ビルド処理で閉眼用の変形を追えなくなったため、瞬きなしで書き出しました。";
        internal const string LostTrackingWarning = "ビルド処理で表情トラッキング用の変形を追えなくなったため、元の変形との照合を省略しました。";
        internal const string AppDrivenNameKeptWarning = "最適化で変形「{0}」の名前が「{1}」に変わり、元の名前に戻せませんでした。アプリが名前で動かす機能ではこの変形が動きません。";
        internal const string OptimizedWeightConflictWarning = "最適化で表情「{0}」の変形「{1}」が別の変形とまとめられ適用量が食い違ったため、先に設定された適用量を使いました。";

        // The technical reason behind a lost-shape warning. Other languages show
        // it only when it has a translation, never as raw Japanese.
        static string LostDetail(string headline, string detail)
        {
            if (string.IsNullOrEmpty(detail)) return "";
            var shown = ExporterLocalization.T(detail);
            return ExporterLocalization.T(headline) == headline || shown != detail ? " (" + shown + ")" : "";
        }

        // The parts FX's enabled curves may turn (AvatarAnimatorParts.cs): the
        // effects and contacts read before the build removed objects, and the
        // PhysBones of the copy.
        internal static IEnumerable<AvatarAnimatorCapture.Part> AnimatorParts(GameObject clone, AvatarEffectsExport effects, AvatarContactsExport contacts) =>
            (effects?.Parts ?? Enumerable.Empty<AvatarAnimatorCapture.Part>())
                .Concat(contacts?.Parts ?? Enumerable.Empty<AvatarAnimatorCapture.Part>())
                .Concat(AvatarAnimatorCapture.PhysBoneParts(clone)).ToList();

        // A part's index and node in the table that wrote it; (-1, -1) for a
        // part no table wrote. A null table writes nothing.
        internal static Func<Component, (int Index, int Node)> AnimatorPartIndex(AvatarEffectsExport effects, AvatarContactsExport contacts, AvatarPhysBonesExport physBones) =>
            component =>
            {
                foreach (var found in new[] { effects?.IndexOf(component), contacts?.IndexOf(component), physBones?.IndexOf(component) })
                    if (found is (int index, int node) && index >= 0) return (index, node);
                return (-1, -1);
            };

        // Authored VRM clips and generated shapes that the build passes moved
        // or removed (lenient exports only).
        // The shapes each output shape the FX moves was made from. An output
        // with a source the export did not read has none, so its curves are
        // left out rather than written against another shape's endpoints.
        // A shape whose name another mesh also has without the FX moving it
        // there is unknown once it lands on another renderer: a merge may have
        // put that mesh's shape into the same output, which the FX never moved.
        // Avatar Optimizer's merge that renames to avoid conflicts gives each
        // mesh's shape its own name ("<length>_<renderer>__<shape>"), so one
        // renamed that way is kept apart.
        internal static Func<SkinnedMeshRenderer, string, IReadOnlyList<AvatarAnimatorCapture.MorphSource>> AnimatorMorphSources(
            IEnumerable<(int SourceRenderer, string SourceShape, SkinnedMeshRenderer Renderer, string Shape)> routes,
            IReadOnlyDictionary<(int Renderer, string Shape), float> rest,
            IReadOnlyDictionary<(int Renderer, string Shape), (double Baked, double End)> ends,
            ICollection<(int Renderer, string Shape)> shared,
            IReadOnlyDictionary<(int Renderer, string Shape), string> reverses = null)
        {
            if (routes == null || rest == null || ends == null) return null;
            var sources = new Dictionary<(SkinnedMeshRenderer, string), List<AvatarAnimatorCapture.MorphSource>>();
            var unknown = new HashSet<(SkinnedMeshRenderer, string)>();
            // Where each reverse shape ended up, found by the shape it reverses.
            var all = routes.ToList();
            var reverseNames = new HashSet<(int, string)>((reverses ?? new Dictionary<(int, string), string>()).Select(pair => (pair.Key.Renderer, pair.Value)));
            var reversed = all.Where(route => reverseNames.Contains((route.SourceRenderer, route.SourceShape)))
                .ToDictionary(route => (route.SourceRenderer, route.SourceShape), route => (route.Renderer, route.Shape));
            foreach (var (sourceRenderer, sourceShape, renderer, shape) in all)
            {
                if (reverseNames.Contains((sourceRenderer, sourceShape))) continue;
                var key = (renderer, shape);
                if (!rest.TryGetValue((sourceRenderer, sourceShape), out var weight) || !ends.TryGetValue((sourceRenderer, sourceShape), out var end) ||
                    (shared != null && shared.Contains((sourceRenderer, sourceShape)) && renderer.GetInstanceID() != sourceRenderer && !shape.EndsWith("__" + sourceShape, StringComparison.Ordinal)))
                {
                    unknown.Add(key);
                    continue;
                }
                if (!sources.TryGetValue(key, out var list)) sources[key] = list = new List<AvatarAnimatorCapture.MorphSource>();
                var reverse = reverses != null && reverses.TryGetValue((sourceRenderer, sourceShape), out var name) &&
                              reversed.TryGetValue((sourceRenderer, name), out var found) ? found : (null, null);
                list.Add(new AvatarAnimatorCapture.MorphSource(weight, end.Baked, end.End, reverse.Item1, reverse.Item2));
            }
            return (renderer, shape) => !unknown.Contains((renderer, shape)) && sources.TryGetValue((renderer, shape), out var list)
                ? list : (IReadOnlyList<AvatarAnimatorCapture.MorphSource>)Array.Empty<AvatarAnimatorCapture.MorphSource>();
        }

        // The shapes the FX moves whose name another mesh under root also has
        // where the FX does not move it.
        internal static HashSet<(int Renderer, string Shape)> SharedAnimatorMorphs(GameObject root,
            IEnumerable<(SkinnedMeshRenderer Renderer, string Shape)> driven)
        {
            var moved = new HashSet<(SkinnedMeshRenderer, string)>(driven);
            var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(skin => skin.sharedMesh != null).ToArray();
            var shared = new HashSet<(int, string)>();
            foreach (var (renderer, shape) in moved)
                if (skins.Any(other => other != renderer && other.sharedMesh.GetBlendShapeIndex(shape) >= 0 && !moved.Contains((other, shape))))
                    shared.Add((renderer.GetInstanceID(), shape));
            return shared;
        }

        static void RecordLostMorphs(NdmfExportPreparation transformed, List<PreparedExpressionBindings.LostAuthoredMorph> lost,
            ICollection<string> warnings, ExportRecoveryReport report)
        {
            foreach (var shape in transformed.LostMorphs)
                report.Fallbacks.Record(ExportOutcome.Omitted, "表情", shape, ExporterLocalization.T(NdmfExportPreparation.LostGeneratedMorphs) + shape);
            foreach (var clip in lost.GroupBy(item => item.Clip))
            {
                if (clip.Any(item => item.ClipEmptied))
                {
                    var reason = string.Format(ExporterLocalization.T(LostExpressionOmittedWarning), clip.Key);
                    warnings?.Add(reason);
                    report.Fallbacks.Record(ExportOutcome.Omitted, "表情", clip.Key, reason);
                    continue;
                }
                foreach (var item in clip)
                {
                    var reason = string.Format(ExporterLocalization.T(item.Followed ? LostMorphFollowedWarning : LostMorphOmittedWarning), clip.Key, item.Shape);
                    warnings?.Add(reason);
                    report.Fallbacks.Record(ExportOutcome.Approximated, "表情", clip.Key, reason);
                }
            }
        }

        // Menu and FaceEmo entries are already left out one by one when their
        // target is gone after the build passes. List them in the results too.
        static void RecordLostMenuExpressions(VrChatExpressionMenu.Source menu, ExportRecoveryReport report)
        {
            foreach (var entry in menu?.Entries ?? new List<VrChatExpressionMenu.Entry>())
                if (entry.Error != null && (entry.Error.Contains(NdmfExportPreparation.UnknownRendererRelocation) ||
                    entry.Error.StartsWith(PreparedExpressionBindings.LostAfterPreparation, StringComparison.Ordinal)))
                    report.Fallbacks.Record(ExportOutcome.Omitted, "表情", entry.Name ?? entry.Id ?? "", entry.Error);
        }

        // A menu expression decided from its timed transitions or terminal
        // clip key is kept, but is an approximation of the moving original.
        internal static void RecordSettledMenuExpressions(VrChatExpressionMenu.Source menu, ExportRecoveryReport report)
        {
            foreach (var entry in menu?.Entries ?? new List<VrChatExpressionMenu.Entry>())
                if (entry.Error == null)
                    foreach (var message in ExpressionSettlement.Messages.Where(entry.Messages.Contains))
                        report.Fallbacks.Record(ExportOutcome.Approximated, "表情", entry.Name ?? entry.Id ?? "", message);
        }

        // The board's own clip of a listed face clip, or null.
        internal static UnityEngine.Object ListFaceSource(IReadOnlyList<(string Name, AnimationClip Clip, float Time)> listFaces,
            IReadOnlyList<AnimationClip> listFaceSources, UnityEngine.Object clip)
        {
            if (listFaces == null || listFaceSources == null || clip == null) return null;
            for (var index = 0; index < listFaces.Count && index < listFaceSources.Count; index++)
                if (listFaces[index].Clip == clip) return listFaceSources[index];
            return null;
        }

        // The asset NDMF records value as made from; null when the registry
        // cannot be read.
        static UnityEngine.Object RegisteredOriginal(object registry, UnityEngine.Object value)
        {
            try { return NdmfExportPreparation.RegisteredOriginal(registry, value); }
            catch (System.Reflection.TargetInvocationException) { return null; }
            catch (ArgumentException) { return null; }
        }

        // An animated expression whose loop ends neutral shows no change in
        // apps that only read the VRM expression. Listed after saving.
        internal static void RecordExpressionsEndingNeutral(IEnumerable<VrmMenuExpressions.Expression> expressions, ExportRecoveryReport report)
        {
            foreach (var expression in expressions ?? Enumerable.Empty<VrmMenuExpressions.Expression>())
                if (expression.EndsNeutral) report.Fallbacks.Add(ExportFallbackKind.ExpressionEndsNeutral, expression.Name);
        }

        internal const string MergedExpressionCategory = "同じ内容の表情";
        internal const string MergedExpressionFormat = "「{0}」と同じ内容のため1つにまとめました";

        // Faces Add wrote once under an identical face's name are listed by
        // their own label; the same label again (one clip on both hands) was
        // never two faces and is not listed. The report also counts the merged
        // clips no written face plays, so the board can compare its list.
        internal static void RecordMergedExpressions(IList<VrmMenuExpressions.Expression> expressions, ExportRecoveryReport report)
        {
            var category = ExporterLocalization.T(MergedExpressionCategory);
            var written = expressions.Where(expression => expression.RegisteredName != null).ToList();
            foreach (var expression in expressions.Where(expression => expression.MergedInto != null))
            {
                var kept = written.First(item => item.RegisteredName == expression.MergedInto);
                if (expression.Name == kept.Name) continue;
                report.Fallbacks.Record(ExportOutcome.Kept, category, expression.Name,
                    string.Format(ExporterLocalization.T(MergedExpressionFormat), expression.MergedInto));
            }
            report.MergedMenuClips = expressions.Where(expression => expression.MergedInto != null && expression.Clip != null)
                .Select(expression => expression.Clip).Distinct().Count(clip => written.All(item => item.Clip != clip));
        }

        internal const string InferredPresetCategory = "名前から自動で設定";

        // Presets filled from a name or from the shapes a menu face moves
        // (emotions, mouth, neutral, gaze) are kept output the user should check.
        internal static void RecordInferredPresets(IEnumerable<(string Preset, string Source, string Format)> filled, ExportRecoveryReport report)
        {
            var category = ExporterLocalization.T(InferredPresetCategory);
            foreach (var (preset, source, format) in filled)
                report.Fallbacks.Record(ExportOutcome.Kept, category, preset,
                    string.Format(ExporterLocalization.T(format ?? VrmExpressionBindings.FilledFormat), preset, source));
        }

        internal const string UnofficialLilToonReason = "公式のlilToon 2.3.4のシェーダーではありません";
        internal const string ApproximatedLilToonReason = "lilToon 2.3.4とプロパティが合わないためMToonで近似します";
        internal const string StandardMaterialLimitWarning = "標準VRMのマテリアルが{0}個あり、アプリの上限の{1}個を超えています。アプリで読み込めない場合があります。";
        internal const string StandardTextureLimitWarning = "標準VRMの画像が{0}枚あり、アプリの上限の{1}枚を超えています。アプリで読み込めない場合があります。";

        // A file without the lilToon extension is not checked against the app's
        // limits at save time, so say so when the standard VRM is still over them.
        static void RecordStandardOverLimit(byte[] bytes, ICollection<string> warnings, ExportRecoveryReport report)
        {
            var (materials, textures) = LilToonGlbExtension.StandardCounts(bytes);
            var category = ExporterLocalization.T("上限を超えた項目");
            if (materials > LilToonMobileProfile.MaximumMaterials)
            {
                var reason = string.Format(ExporterLocalization.T(StandardMaterialLimitWarning), materials, LilToonMobileProfile.MaximumMaterials);
                warnings?.Add(reason);
                report.Fallbacks.Record(ExportOutcome.Kept, category, ExporterLocalization.T("標準VRMのマテリアル"), reason, materials);
            }
            if (textures > LilToonMobileProfile.MaximumTextures)
            {
                var reason = string.Format(ExporterLocalization.T(StandardTextureLimitWarning), textures, LilToonMobileProfile.MaximumTextures);
                warnings?.Add(reason);
                report.Fallbacks.Record(ExportOutcome.Kept, category, ExporterLocalization.T("標準VRMの画像"), reason, textures);
            }
        }

        internal const string OmittedGimmickCategory = "補助ギミック";

        // A gimmick left out by design is a result line, not a confirmation:
        // the export lost nothing the avatar shows in VRM.
        internal static void RecordOmittedGimmick(GameObject source, ExportGimmickFinding finding, ICollection<string> warnings, ExportRecoveryReport report)
        {
            // The result line is the record; a warning would repeat it as a notice.
            var path = ExportFallbackReport.RelativePath(source.transform, finding.Target.transform);
            var entry = report.Fallbacks.Record(ExportOutcome.Omitted, ExporterLocalization.T(OmittedGimmickCategory),
                string.IsNullOrEmpty(path) ? source.name : path, ExporterLocalization.T(finding.Reason));
            entry.RuleId = finding.RuleId;
            // The result list selects the object from its path, "" for the root.
            entry.Path = path ?? "";
        }

        internal const string HiddenRootWarning = "アバター本体または親が非表示だったため、書き出し用のコピーだけ表示にして書き出しました。シーンのアバターは変更していません。";

        static void RecordHiddenRoot(GameObject source, ICollection<string> warnings, ExportRecoveryReport report)
        {
            var reason = ExporterLocalization.T(HiddenRootWarning);
            warnings?.Add(reason);
            report.Fallbacks.Record(ExportOutcome.Kept, ExporterLocalization.T("非表示のアバター"), source.name, reason);
        }

        internal const string MissingShaderWarningFormat = "シェーダーが見つからないマテリアルが{0}個あります。VRMは保存しましたが、見た目を正しく再現できていません。アバターに必要なシェーダーをUnityプロジェクトに追加して、もう一度書き出してください。対象: ";

        const string MissingShaderName = "Hidden/InternalErrorShader";
        internal static bool LacksShader(Material material) => material.shader == null || material.shader.name == MissingShaderName;

        // Materials whose shader is missing from the project (Unity draws them
        // pink), each with the first renderer that uses it. Only renderers that
        // become glTF meshes count, as in UnsupportedShaderSubstitution. Empty
        // slots are left to the check for unassigned materials. On the export
        // copy, original maps a copied material back to the avatar's own, so
        // copies of one material count once and keep its name. skip leaves out
        // renderers the caller knows are not exported.
        internal static List<(Material Material, Renderer Renderer)> MissingShaderMaterials(GameObject root, Func<Material, Material> original = null, Func<Renderer, bool> skip = null)
        {
            var found = new List<(Material Material, Renderer Renderer)>();
            foreach (var renderer in ExportRendererSelection.ExportedMeshRenderers(root))
            {
                if (skip != null && skip(renderer)) continue;
                foreach (var slot in renderer.sharedMaterials)
                {
                    if (slot == null || !LacksShader(slot)) continue;
                    var material = original?.Invoke(slot) ?? slot;
                    if (!found.Any(pair => pair.Material == material)) found.Add((material, renderer));
                }
            }
            return found;
        }

        // The export goes on, but the saved VRM will not look like the avatar:
        // one result line per material and one summary sentence at the top.
        // Runs once per attempt on the export copy after exclusions and the
        // build passes, before unsupported shaders are approximated, so only
        // materials that become glTF materials count.
        static void RecordMissingShaders(GameObject clone, ICollection<string> warnings, ExportRecoveryReport report)
        {
            var missing = MissingShaderMaterials(clone, report.SourceMaterial);
            // The one count every saved surface shows; names can repeat.
            report.Fallbacks.MissingShaderCount = missing.Count;
            if (missing.Count == 0) return;
            foreach (var (material, renderer) in missing)
                report.Fallbacks.Add(ExportFallbackKind.MissingShader, material.name, clone.transform, renderer.transform);
            var warning = string.Format(ExporterLocalization.T(MissingShaderWarningFormat), missing.Count) +
                string.Join(", ", missing.Select(pair => pair.Material.name));
            if (warnings is IList<string> list) list.Insert(0, warning);
            else warnings?.Add(warning);
        }

        internal const string MissingMeshKind = "メッシュが見つからず省略";
        internal const string MissingMeshReason = "メッシュのアセットが無いため、この部分はVRMに入りません。元のモデル（FBX）がプロジェクトにあるか確かめてください。";

        // A strict attempt's list holds the caller's warnings too, and may have
        // put a warning before them, so it replaces the caller's list.
        static void CopyWarnings(List<string> attempt, bool replace, ICollection<string> warnings)
        {
            if (attempt == null || warnings == null) return;
            if (replace) warnings.Clear();
            foreach (var warning in attempt) warnings.Add(warning);
        }

        static void RecordOmissions(ExportStageGuard guard, ExportRecoveryReport report, ICollection<string> warnings,
            Dictionary<ExportStage, List<ExportRecoveryDiagnostic>> diagnostics)
        {
            foreach (var omission in guard.Omissions)
            {
                diagnostics.TryGetValue(omission.Stage, out var found);
                report.Fallbacks.AddStage(omission.Stage, omission.Error.Message, found);
                warnings?.Add(ExporterLocalization.T(StageOmittedWarning) + ": " +
                    ExportStageGuard.DisplayName(omission.Stage) + " — " + omission.Error.Message);
            }
        }

        // The bones and shown objects of each standard expression's clip, read
        // like a listed face's (ExpressionTransformCurves.Read); what the read
        // leaves out or rejects is listed under the slot's label. Name is the label for
        // the warnings of Resolve, Preset the name Add writes.
        internal static List<VrmMenuExpressions.Expression> ReadPresetBones(GameObject clone,
            IReadOnlyList<(string Preset, string Label, AnimationClip Clip)> presetBones, Func<string, bool> excludedPath, ICollection<string> warnings)
        {
            var result = new List<VrmMenuExpressions.Expression>();
            foreach (var (preset, label, clip) in presetBones)
            {
                // A clip the read rejects (a bone with both rotation forms, a
                // value that is not finite) loses only its slot's bones; its face
                // and the other expressions are written as before.
                ExpressionTransformCurves.Reading reading;
                try { reading = ExpressionTransformCurves.Read(clone, clip, excludedPath); }
                catch (InvalidOperationException error) { warnings?.Add(label + ": " + error.Message); continue; }
                foreach (var message in reading.Messages()) warnings?.Add(label + ": " + message);
                if (reading.Tracks.Count == 0) continue;
                var expression = new VrmMenuExpressions.Expression { Name = label, Preset = preset };
                expression.Transforms.AddRange(reading.Tracks);
                result.Add(expression);
            }
            return result;
        }

        static byte[] ExportCore(GameObject source, string avatarName, string author, ICollection<string> warnings, bool suppressSharedTextureEmission,
            string exporterVersion, string lilToonVersion, bool suppressHdrTextureEmission, IEnumerable<GameObject> excludedObjects,
            ExportGimmickOptions gimmickOptions, BlinkExportOptions blinkOptions, PoseExportOptions poseOptions,
            ExportRecoveryOptions recoveryOptions, ExportRecoveryReport recoveryReport, AvatarLicenseOptions licenseOptions, bool disableAudioLink,
            Action<GameObject, ICollection<string>> authorCopyExpressions, ExportStageGuard guard, bool inferEmotionPresets, VrChatVisemeExport.Captured descriptorVisemes,
            bool inferNeutralAndGazePresets, IReadOnlyCollection<string> keepEmptyPresets, IReadOnlyList<(string Name, AnimationClip Clip, float Time)> listFaces,
            IReadOnlyList<AnimationClip> listFaceSources, bool bakeMatcaps, bool autoLightweight, IReadOnlyCollection<AnimationClip> bonesOnlyFaces,
            IReadOnlyCollection<AnimationClip> gestureFaces, IReadOnlyList<(string Preset, string Label, AnimationClip Clip)> presetBones,
            GazeRangeOptions gazeRange, bool mergeMeshes, bool highTier)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (string.IsNullOrWhiteSpace(avatarName)) throw new InvalidOperationException("アバター名を取得できませんでした。");
            if (string.IsNullOrWhiteSpace(author)) throw new InvalidOperationException("作者名を入力してください。");

            // A hidden avatar or hidden parent does not stop the export. Only the
            // owned copy's root is shown; the scene object is never changed, and
            // the avatar's own inactive children stay out as usual.
            if (ExportRendererSelection.HiddenInScene(source)) RecordHiddenRoot(source, warnings, recoveryReport);
            recoveryReport.Stage = "原本検査";
            recoveryReport.Phase = ExportPhase.Precheck;
            var trackingProfile = source.GetComponentInChildren<VrmTrackingMarker>(true)?.profile;
            var manualObjects = (excludedObjects ?? Array.Empty<GameObject>()).ToArray();
            gimmickOptions = new ExportGimmickOptions
            {
                AutoExclude = gimmickOptions?.AutoExclude != false,
                IncludedObjects = (gimmickOptions?.IncludedObjects ?? Array.Empty<GameObject>()).ToArray(),
                IncludedComponents = (gimmickOptions?.IncludedComponents ?? Array.Empty<Component>()).ToArray()
            };
            using var manualExclusions = new ExportObjectExclusions(source, manualObjects);
            var findings = gimmickOptions.AutoExclude
                ? guard.Run(ExportStage.GimmickDetection, () => ExportGimmickDetection.Analyze(source, manualExclusions.Contains), () => new List<ExportGimmickFinding>())
                : new List<ExportGimmickFinding>();
            // A failed detection keeps every object instead of guessing.
            if (guard.IsOmitted(ExportStage.GimmickDetection)) gimmickOptions.AutoExclude = false;
            var automaticRoots = ExportGimmickDetection.AutomaticRoots(findings, gimmickOptions).ToArray();
            using var exclusions = new ExportObjectExclusions(source, manualObjects.Concat(automaticRoots));
            var automaticComponents = ExportGimmickDetection.AutomaticComponents(findings, gimmickOptions).ToArray();
            foreach (var finding in findings.Where(f => f.Renderer == null))
                if (automaticRoots.Contains(finding.Target) || automaticComponents.Contains(finding)) RecordOmittedGimmick(source, finding, warnings, recoveryReport);
                else if (finding.Unit == GimmickExclusionUnit.Review) warnings?.Add("自動除外せず保持: " + finding.Target.name + " — " + finding.Reason);
            // Preserve rejection of effective external/excluded source targets.
            // Only unresolved getters wait for the selected root on the copy.
            guard.Run(ExportStage.SourceValidation, () => NdmfExportPreparation.ValidateSource(source, exclusions.Contains, deferUnresolvedTargets: true));
            // Re-read the live assets on every export; a preview is never a stale
            // cached source of expression weights after the user edits a clip.
            recoveryReport.Stage = "表情メニュー読込";
            recoveryReport.Phase = ExportPhase.Expressions;
            var menu = guard.Run(ExportStage.ExpressionMenu, () =>
            {
                var read = VrChatExpressionMenu.Read(source);
                exclusions.FilterExpressions(read, warnings);
                return read;
            }, () => new VrChatExpressionMenu.Source());
            // Without the menu, later passes must not read it again either.
            var menuPolicy = guard.IsOmitted(ExportStage.ExpressionMenu) ? new VrChatMenuImportPolicy { SkipAll = true } : null;
            var sourceBlink = guard.Run(ExportStage.BlinkCapture,
                () => BlinkExportSession.CaptureForExport(source, blinkOptions, exclusions.Contains, suppressSharedTextureEmission, suppressHdrTextureEmission),
                () => BlinkExportSession.CaptureForExport(source, new BlinkExportOptions { Mode = BlinkExportMode.None }, exclusions.Contains,
                    suppressSharedTextureEmission, suppressHdrTextureEmission));
            using var poses = guard.Run(ExportStage.PoseCapture, () => new PoseExportSession(source, poseOptions, exclusions.Contains, menuPolicy),
                () => PoseExportSession.None(source));
            recoveryReport.Stage = "コピー作成";
            recoveryReport.Phase = ExportPhase.Precheck;
            var clone = NdmfExportPreparation.InstantiateOwnedCopy(source);
            clone.name = source.name;
            var temporaryMaterials = new List<Material>();
            var temporaryMeshes = new List<Mesh>();
            var temporaryTextures = new List<Texture2D>();
            var fixedRootJoints = new HashSet<Transform>();
            ExportOptimizationBindings optimizerBindings = null;
            AuthoredExpressionEndpoints authoredEndpoints = null;
            ObjectToggleCapture objectToggles = null;
            ObjectToggleData objectToggleData = null;
            VRVlog.Expressions.LipSyncData lipSync = null;
            Dictionary<GameObject, bool> animatorRest = null;
            // BlendShape weights in the scene, and the weights the export bakes
            // and shows at 1 for each shape the FX moves.
            Dictionary<(int Renderer, string Shape), float> animatorMorphRest = null;
            Dictionary<(int Renderer, string Shape), (double Baked, double End)> animatorMorphEnds = null;
            HashSet<(int Renderer, string Shape)> animatorMorphShared = null;
            // The reverse shape added for each shape whose base holds its end.
            Dictionary<(int Renderer, string Shape), string> animatorMorphReverses = null;
            AvatarAnimatorCapture avatarAnimator = null;
            VRVlog.AvatarAnimator.AvatarAnimatorData avatarAnimatorData = null;
            // The particles the VRM cannot carry, for VRVLOG_avatar_effects.
            AvatarEffectsExport effects = null;
            Dictionary<string, object> effectsData = null;
            // The Contact Senders and Receivers, for VRVLOG_avatar_contacts.
            AvatarContactsExport contacts = null;
            VRVlog.AvatarContacts.AvatarContactsData contactsData = null;
            // The constraints ConstraintExport leaves in their pose, written
            // with their settings as VRVLOG_avatar_constraints.
            var avatarConstraints = new AvatarConstraintsExport();
            VRVlog.AvatarConstraints.AvatarConstraintsData avatarConstraintsData = null;
            // The PhysBones' settings for their parameters, VRVLOG_avatar_physbones.
            AvatarPhysBonesExport physBones = null;
            VRVlog.AvatarPhysBones.AvatarPhysBonesData physBonesData = null;
            // Builds the FX extension again: with the constraint entries while
            // animatorConstraints is set, and with the PhysBone parameters
            // builtin while animatorPhysBones is, and their enabled curves while
            // animatorPhysBoneTable is, and the effects' and contacts' enabled
            // curves while animatorEffects and animatorContacts are.
            Func<Component, int> animatorConstraints = null;
            ISet<string> animatorPhysBones = null;
            AvatarPhysBonesExport animatorPhysBoneTable = null;
            AvatarEffectsExport animatorEffects = null;
            AvatarContactsExport animatorContacts = null;
            Func<VRVlog.AvatarAnimator.AvatarAnimatorData> resolveAnimator = null;
            VRVlog.AvatarFormats.HumanoidLimitData humanoidLimits = null;
            var armTPose = new Dictionary<HumanBodyBones, Quaternion>();
            // Set once the build passes have changed the copy; see the catch below.
            ExportStage? builtStage = null;
            try
            {
                ExportReferencePruning.DropLostSpringJoints(clone, warnings);
                // MA resolves against the selected avatar after detaching its
                // owned copy, just as NDMF does when it creates BuildContext.
                // Source getters can use an enclosing root or no root at all.
                guard.Step(ExportStage.CopyValidation, () => NdmfExportPreparation.ValidateCopy(source, clone,
                    target => exclusions.ContainsCopyTransform(clone, target)));
                // Read before the build removes the objects that hold particles,
                // while the copy still matches the source. A failure leaves the
                // table's stage out, and the file is written without the extension.
                effects = guard.Optional(ExportStage.AvatarEffects,
                    () => AvatarEffectsExport.Capture(clone, target => manualExclusions.ContainsCopyTransform(clone, target)), () => null);
                // The contacts too, which the gimmick removal takes with their objects.
                contacts = guard.Optional(ExportStage.AvatarContacts,
                    () => AvatarContactsExport.Capture(clone, target => manualExclusions.ContainsCopyTransform(clone, target)), () => null);
                var recovery = recoveryOptions == null || recoveryOptions.Actions.Count == 0 ? null : new ExportRecoveryCopySession(source, clone, temporaryMaterials, recoveryOptions, recoveryReport);
                using var blink = guard.Watch(ExportStage.BlinkCapture, () => sourceBlink.ForClone(source, clone));
                // Lip Sync captured before the caller removed the descriptor
                // follows this copy and the optimizer the same way as blink.
                var capturedVisemes = descriptorVisemes?.ForClone(source, clone);
                using var gimmicks = guard.Watch(ExportStage.GimmickDetection, () => new ExportGimmickSession(source, clone, gimmickOptions, findings));
                bool ExcludedBinding(string path) => exclusions.ContainsPath(path) || gimmicks.ContainsPath(path);
                using var expressionBindings = new PreparedExpressionBindings(clone, menu, excludedPath: ExcludedBinding);
                guard.Step(ExportStage.MaAppearance, () => MaAppearanceSnapshot.Apply(source, clone, temporaryMeshes, exclusions, warnings));
                PoseExportSession.RemoveAplFromCopy(source, clone);
                recovery?.Apply(warnings);
                // A material whose AudioLink the file carries keeps it until the
                // build passes end: an optimizer drops the mask of a material
                // that does not use it.
                if (disableAudioLink) DisableAudioLinkOnCopy(clone, temporaryMaterials, (copy, original) => recoveryReport.Track(copy, original),
                    exporterVersion == null ? null : new Func<Material, bool>(LilToonAudioLink.Carries));
                guard.Watch(ExportStage.GimmickDetection, () => gimmicks.Apply(null, menu, warnings));
                // All actual baking waits for the final appearance.
                if (exporterVersion == null) LilToonMainTextureBaker.ValidateAvatar(clone);
                // The automatic mesh merge and Trace and Optimize are AAO
                // components, so they need the NDMF build even on an avatar
                // that authored nothing for it.
                var buildsOptimizer = mergeMeshes && !guard.IsOmitted(ExportStage.BuildProcess) && !guard.IsOmitted(ExportStage.Optimizing);
                var mergePossible = buildsOptimizer && !guard.IsOmitted(ExportStage.MeshMerge) && ExportMeshMerge.MayApply(clone);
                var tracePossible = buildsOptimizer && !guard.IsOmitted(ExportStage.TraceAndOptimize) && ExportTraceAndOptimize.MayApply(clone);
                var requiresPreparation = mergePossible || tracePossible || NdmfExportPreparation.NeedsProcessing(clone) || NdmfExportPreparation.HasVrcFuryComponent(clone);
                if (requiresPreparation)
                    SkinnedMeshFallbackWeights.Preserve(clone, temporaryMeshes, warnings, fixedRootJoints, guard.ContinueOnFailure);
                var unifiedPreparation = trackingProfile == null ? new UnifiedExpressionPreparation(clone,
                    suppressSharedTextureEmission: suppressSharedTextureEmission, suppressHdrTextureEmission: suppressHdrTextureEmission) : null;
                var faceEmoBindings = guard.Step(ExportStage.FaceEmo, () => FaceEmoExpressions.Capture(source, clone, ExcludedBinding,
                    expressionBindings.ExcludesPreparedPath, deferPermanentOverrides: true), () => null);
                List<VrmMenuExpressions.Expression> expressions = null;
                // The bones and shown objects of the standard expressions the
                // caller filled (presetBones), written under their preset names.
                var presetExpressions = new List<VrmMenuExpressions.Expression>();
                ExpressionGestureCapture gestures = null;
                recoveryReport.Stage = "ビルド処理";
                recoveryReport.Phase = ExportPhase.Skeleton;
                // Caller-selected faces join the copy as authored VRM clips, so
                // the same identity capture, relocation and neutral baking apply.
                var sourceClips = new HashSet<VRM10Expression>(ClipsOf(clone));
                authorCopyExpressions?.Invoke(clone, warnings);
                // The clips that call added come from FX clips: a zero they key
                // resets a default face shape, unlike a zero bind authored in a VRM.
                expressionBindings.CaptureAuthoredExpressions(new HashSet<VRM10Expression>(ClipsOf(clone).Where(clip => !sourceClips.Contains(clip))));
                // Optimizing runs only when neither it nor every build pass is left
                // out. Its failures are left out first; once it is out, what the
                // optimizer would have broken leaves out the build passes.
                var optimizes = !guard.IsOmitted(ExportStage.BuildProcess) && !guard.IsOmitted(ExportStage.Optimizing);
                var optimizerStage = optimizes ? ExportStage.Optimizing : ExportStage.BuildProcess;
                // Set when the automatic mesh merge or Trace and Optimize was
                // added for AAO. A failure of the optimizer or of a later check
                // then leaves out Trace and Optimize first, the merge next and
                // Optimizing only if the export still fails.
                var merged = false;
                var traced = false;
                ExportStage AddedStage() => traced ? ExportStage.TraceAndOptimize : merged ? ExportStage.MeshMerge : ExportStage.Optimizing;
                using var preparation = guard.Watch(ExportStage.BuildProcess, () => SeparateOptimizing(guard, AddedStage, () => NdmfExportPreparation.Prepare(source, clone, warnings, (copy, original) =>
                {
                    recoveryReport.Track(copy, original);
                    recovery?.Track(copy, original);
                }, afterTransforming: transformed =>
                {
                    // activeSelf before the steps below change it; only read.
                    animatorRest = guard.Optional(ExportStage.AvatarAnimator, () => AvatarAnimatorCapture.Snapshot(clone), () => null);
                    animatorMorphRest = guard.Optional(ExportStage.AvatarAnimator, () => AvatarAnimatorCapture.MorphSnapshot(clone), () => null);
                    // A lenient export keeps the build passes: lost shapes are
                    // followed by name, and only what cannot be found is left out.
                    var lenient = guard.ContinueOnFailure;
                    expressionBindings.RebindPrepared(transformed.PreparedRendererFor);
                    var lostAuthored = lenient ? new List<PreparedExpressionBindings.LostAuthoredMorph>() : null;
                    expressionBindings.RebindAuthoredExpressions(transformed.IsolatedCopyOf, lenient ? transformed.FollowShape : null, lostAuthored);
                    if (lenient) RecordLostMorphs(transformed, lostAuthored, warnings, recoveryReport);
                    faceEmoBindings?.RebindPrepared(transformed.PreparedRendererFor,
                        transformed.ObjectRegistry, transformed.IsolatedCopyOf);
                    if (!lenient)
                    {
                        guard.Watch(ExportStage.BlinkCapture, () => blink.RebindPrepared(transformed.PreparedRendererFor));
                        capturedVisemes?.RebindPrepared(transformed.PreparedRendererFor);
                        unifiedPreparation?.RebindPrepared(transformed.PreparedRendererFor);
                        guard.Watch(ExportStage.BlinkCapture, () => blink.VerifyPreparedIdentity(clone));
                        unifiedPreparation?.VerifyIdentityAndDeformation();
                    }
                    else
                    {
                        if (!blink.FollowPrepared(clone, transformed.FollowShape, out var blinkMoved, out var blinkReason))
                        {
                            var reason = ExporterLocalization.T(LostBlinkWarning);
                            warnings?.Add(reason + LostDetail(LostBlinkWarning, blinkReason));
                            recoveryReport.Fallbacks.Add(ExportFallbackKind.Blink, reason: reason);
                        }
                        else if (blinkMoved)
                        {
                            var reason = ExporterLocalization.T(LostBlinkFollowedWarning);
                            warnings?.Add(reason);
                            recoveryReport.Fallbacks.Record(ExportOutcome.Approximated, "瞬き", "", reason);
                        }
                        // A Lip Sync mesh that cannot be followed is treated as not exported.
                        // Only names the mesh had before the build passes are followed,
                        // so one stale Lip Sync name does not lose the other mouth
                        // shapes. A renderer that survived is checked against its
                        // current mesh, so a shape a pass stripped is left out on its
                        // own; one a pass destroyed or merged away is followed by the
                        // names it had before.
                        capturedVisemes?.RebindPrepared(old => transformed.FollowShapes(old, capturedVisemes.Shapes.Values.Where(shape =>
                            !string.IsNullOrEmpty(shape) && transformed.HadShape(old, shape) &&
                            (old == null || (old.sharedMesh != null && old.sharedMesh.GetBlendShapeIndex(shape) >= 0)))));
                        var unified = unifiedPreparation;
                        try
                        {
                            unified?.RebindPrepared(old => transformed.FollowShapes(old, unified.ShapesOf(old)));
                            unified?.VerifyIdentityAndDeformation();
                        }
                        catch (Exception error) when (!(error is ExportStageFailure) && !ExportStageGuard.IsCancellation(error))
                        {
                            // Tracking is captured again from the baked copy below;
                            // only the check against the original routes is lost.
                            unifiedPreparation = null;
                            var reason = ExporterLocalization.T(LostTrackingWarning);
                            warnings?.Add(reason + LostDetail(LostTrackingWarning, error.Message));
                            recoveryReport.Fallbacks.Record(ExportOutcome.Approximated, "表情トラッキング", "", reason);
                        }
                    }
                    // After the build passes, which match clothing to the bones as
                    // authored, and before anything below reads the rest pose.
                    AvatarRestPose.AlignArms(clone.GetComponent<Animator>(), armTPose);
                    // Analyze every endpoint and neutral from the same prepared
                    // authored weights; fractional/additive FX is applied once.
                    // The faces are the board's list: its clips are read as the
                    // faces, like gesture clips, and no menu face is played. No
                    // list means no faces; the default face below is unchanged.
                    // gestureFaces are the listed clips a hand gesture enters;
                    // the others that FaceEmo does not register are written as
                    // menu faces (VrChatExpressionSampler.AddListFaces).
                    var faces = (listFaces ?? Array.Empty<(string Name, AnimationClip Clip, float Time)>())
                        .Select(face => (face.Name, (UnityEngine.Object)face.Clip, face.Time)).ToList();
                    using (ExpressionBoardTimings.Step("export.playback"))
                        menu = guard.Step(ExportStage.Expressions, () => VrChatExpressionSampler.Analyze(clone, expressionBindings.ExcludesPreparedPath,
                            faces, faceEmoBindings, gestureFaces?.Cast<UnityEngine.Object>().ToList()), () => new VrChatExpressionMenu.Source());
                    // Read on the same prepared copy as the faces above.
                    if (presetBones != null && presetBones.Count > 0)
                        presetExpressions = guard.Step(ExportStage.Expressions,
                            () => ReadPresetBones(clone, presetBones, expressionBindings.ExcludesPreparedPath, warnings), () => new List<VrmMenuExpressions.Expression>());
                    // Analyzed curves use the prepared hierarchy. Keep the
                    // earlier bindings only for authoring identity/exclusions.
                    using var preparedMenuBindings = new PreparedExpressionBindings(clone, menu,
                        excludedPath: expressionBindings.ExcludesPreparedPath);
                    guard.Watch(ExportStage.GimmickDetection, () => gimmicks.Apply(preparedMenuBindings, menu, warnings));
                    // The default face is timed in two parts around the poses.
                    using (ExpressionBoardTimings.Step("export.defaultFace"))
                        guard.Step(ExportStage.FaceEmo, () => FaceEmoExpressions.ApplyPreparedDefaultFace(clone, menu, preparedMenuBindings,
                            preparedMenuBindings.ExcludesPreparedPath, faceEmoBindings));
                    guard.Watch(ExportStage.PoseCapture, () => poses.CollectPrepared(clone, warnings, menuPolicy));
                    // Our own steps below name their stage. Unnamed, a failure here
                    // would be blamed on the build passes and retried without them.
                    // Stopping from the limit window cancels; the guard rethrows it.
                    guard.Watch(ExportStage.PoseCapture, () => PoseLimitChooser.Apply(poses, warnings, recoveryReport));
                    // Menu toggles turn their default-off meshes on here, before
                    // the base shape, neutral and optimizer captures below read
                    // the active renderers.
                    objectToggles = guard.Step(ExportStage.ObjectToggles, () => ObjectToggleCapture.Capture(clone, menuPolicy, warnings), () => null);
                    // Viseme Parameter Only reads the merged FX. A failure only warns.
                    lipSync = LipSyncCapture.Capture(clone, warnings);
                    humanoidLimits = HumanoidLimitCapture.Capture(clone.GetComponent<Animator>(), armTPose, warnings);
                    // The faces each pair of hand gestures shows, read from the
                    // prepared copy before the bake below changes it. The board's
                    // own clip of each face is kept, since the build may play a copy.
                    using (ExpressionBoardTimings.Step("export.gestures"))
                        gestures = guard.Run(ExportStage.ExpressionGestures, () => ExpressionGestureCapture.Capture(clone,
                            faces.Select((face, index) => (face.Item2, (UnityEngine.Object)(listFaceSources != null && index < listFaceSources.Count ? listFaceSources[index] : null))).ToList(),
                            transformed.IsolatedCopyOf, transformed.ObjectRegistry), () => null);
                    recoveryReport.Stage = "基準形評価";
                    recoveryReport.Phase = ExportPhase.Expressions;
                    // The normal face and body are what the FX defaults show, as in
                    // VRChat. Left out, the copy's own values stay the rest pose.
                    // Reading the FX only falls back in place; writing the values
                    // into the copy is a Step like every other change to it.
                    var fxRest = guard.Run(ExportStage.FxRest, () => NeutralShapeSampler.Sample(clone,
                        preparedMenuBindings.ExcludesPreparedPath, warnings), () => null);
                    if (fxRest != null) guard.Step(ExportStage.FxRest, () => NeutralShapeSnapshot.Apply(clone, fxRest));
                    NeutralShapeSnapshot neutral;
                    using (ExpressionBoardTimings.Step("export.defaultFace"))
                    {
                        guard.Watch(ExportStage.Expressions, () => AvatarBaseShape.NormalizeSourceWeights(clone, UnityEditor.PlayerSettings.legacyClampBlendShapeWeights));
                        guard.Watch(ExportStage.BlinkCapture, () => blink.ResolvePreparedNeutral(clone, suppressSharedTextureEmission: suppressSharedTextureEmission,
                            suppressHdrTextureEmission: suppressHdrTextureEmission));
                        if (blink.MissingAutomatic)
                        {
                            warnings?.Add(ExporterLocalization.T(BlinkExportSession.MissingAutomaticWarning));
                            recoveryReport.Fallbacks.Add(ExportFallbackKind.Blink);
                        }
                        if (blink.UnresolvedAutomatic)
                        {
                            warnings?.Add(ExporterLocalization.T(BlinkExportSession.UnresolvedAutomaticWarning) + " " + ExporterLocalization.T(blink.UnresolvedReason));
                            recoveryReport.Fallbacks.Add(ExportFallbackKind.Blink);
                        }
                        // Only the fixed sentence is translated, not the shape names after it.
                        foreach (var inference in blink.Inferences)
                        {
                            var names = inference.IndexOf(": ", StringComparison.Ordinal) + 2;
                            warnings?.Add(ExporterLocalization.T(inference.Substring(0, names)) + inference.Substring(names));
                        }
                        neutral = guard.Watch(ExportStage.Expressions, () => NeutralShapeSnapshot.Capture(clone));
                    }
                    using var bakeTiming = ExpressionBoardTimings.Step("export.bake");
                    authoredEndpoints = guard.Watch(ExportStage.Expressions, () => AuthoredExpressionEndpoints.Capture(clone, neutral, trackingProfile, warnings, expressionBindings.FxClips));
                    guard.Step(ExportStage.Expressions, () => preparedMenuBindings.Capture(menu));
                    guard.Watch(ExportStage.Expressions, () =>
                    {
                        if (lenient) RecordLostMenuExpressions(menu, recoveryReport);
                        RecordSettledMenuExpressions(menu, recoveryReport);
                    });
                    // Read before blink.Bake renames its shapes to the generated ones.
                    var defaultFace = guard.Watch(ExportStage.Expressions, () => NeutralShapeSnapshot.DefaultFace(neutral, fxRest, blink.Slots.SelectMany(slot => slot)));
                    guard.Watch(ExportStage.BlinkCapture, () => blink.Bake(clone, temporaryMeshes));
                    VrChatVisemeExport.Captured visemes = null;
                    guard.Watch(ExportStage.Expressions, () =>
                    {
                        // Lip Sync as the descriptor names it on the prepared copy,
                        // or as captured when the caller removed the descriptor.
                        visemes = capturedVisemes ?? VrChatVisemeExport.Read(clone);
                        AvatarBaseShape.Preserve(clone, clone, temporaryMeshes, warnings,
                            visemeRenderer: visemes?.Renderer, visemeShapes: visemes?.Exclusive, defaultFace: defaultFace);
                        authoredEndpoints.Bake(temporaryMeshes);
                    });
                    expressions = guard.Step(ExportStage.Expressions,
                        () => VrChatExpressionBaker.Bake(clone, menu, temporaryMeshes, warnings, preparedMenuBindings, visemes?.Renderer, visemes?.Exclusive, defaultFace), () => new List<VrmMenuExpressions.Expression>());
                    guard.Watch(ExportStage.Expressions, () => RecordExpressionsEndingNeutral(expressions, recoveryReport));
                    // Generated absolute endpoints now define the protected
                    // routes for both automatic and explicitly authored tracking.
                    unifiedPreparation = trackingProfile == null ? guard.Watch(ExportStage.TrackingOutput, () => new UnifiedExpressionPreparation(clone,
                        suppressSharedTextureEmission: suppressSharedTextureEmission, suppressHdrTextureEmission: suppressHdrTextureEmission)) : null;
                    // The shapes the FX moves, with what Rebase made of each, so
                    // the optimizer keeps a route to where each one ends up.
                    var animatorMorphs = animatorMorphRest == null ? null : guard.Optional(ExportStage.AvatarAnimator, () =>
                    {
                        animatorMorphEnds = new Dictionary<(int, string), (double, double)>();
                        animatorMorphReverses = new Dictionary<(int, string), string>();
                        var driven = new List<(SkinnedMeshRenderer Renderer, string Shape)>();
                        var held = new Dictionary<(SkinnedMeshRenderer, string), double?>();
                        var reverse = new List<(SkinnedMeshRenderer Renderer, string Shape, int Index, Mesh Original, double Baked)>();
                        foreach (var (renderer, shape) in AvatarAnimatorCapture.DrivenMorphs(clone, held))
                        {
                            var state = neutral.Get(renderer);
                            var index = state?.OriginalMesh == null ? -1 : state.OriginalMesh.GetBlendShapeIndex(shape);
                            if (index < 0 || index >= state.Weights.Length) continue;
                            driven.Add((renderer, shape));
                            // Rebase takes the other lip sync shapes and the default mouth off an
                            // exclusive shape too, which (v - baked) / (end - baked) cannot show.
                            // It keeps its route without endpoints, so the shape and any output
                            // merged from it are counted as blendShape.
                            if (AvatarBaseShape.ExclusiveShapes(renderer, state.OriginalMesh, visemes?.Renderer, visemes?.Exclusive).Contains(index)) continue;
                            // A shape of several frames need not be linear, and then no
                            // weight puts its base back: it is counted the same way.
                            if (state.OriginalMesh.GetBlendShapeFrameCount(index) > 1) continue;
                            var ends = AvatarBaseShape.MorphEndpoints(state.OriginalMesh, index, state.Weights[index]);
                            animatorMorphEnds[(renderer.GetInstanceID(), shape)] = ends;
                            // The base holds the shape at its end, so its target shows
                            // nothing: unless every curve keeps it there, add a shape that
                            // takes the base back to 0. The base is the copy Rebase made.
                            if (ends.Baked != 0 && ends.Baked == ends.End && held[(renderer, shape)] != ends.Baked &&
                                renderer.sharedMesh != state.OriginalMesh)
                                reverse.Add((renderer, shape, index, state.OriginalMesh, ends.Baked));
                        }
                        animatorMorphShared = SharedAnimatorMorphs(clone, driven);
                        var used = reverse.Count == 0 ? null : DeterministicNames.BlendShapeNames(clone);
                        foreach (var (renderer, shape, index, original, baked) in reverse)
                        {
                            var path = renderer.transform == clone.transform ? "" : UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform);
                            var name = DeterministicNames.Unique("__VRVlog_Reverse_" + DeterministicNames.Hash("Reverse", path, shape), used);
                            AvatarBaseShape.AppendAnimatedShape(original, renderer.sharedMesh, name, index, baked, 0);
                            animatorMorphReverses[(renderer.GetInstanceID(), shape)] = name;
                            driven.Add((renderer, name));
                        }
                        return driven;
                    }, () => null);
                    // Without the build passes AAO never runs, so its components
                    // on the copy promise no mapping.
                    optimizerBindings = guard.Watch(ExportStage.OptimizerEvidence, () => ExportOptimizationBindings.Capture(clone,
                        trackingProfile == null ? null : authoredEndpoints.TrackingProfile, unifiedPreparation,
                        objectRegistry: transformed.ObjectRegistry, neutral: neutral, preservePreparedNeutral: true,
                        menuMorphs: expressions.SelectMany(expression => expression.Direct.Select(direct => (direct.Renderer, direct.Shape))
                            .Concat(expression.DirectPoints.Values)),
                        keptMorphs: capturedVisemes?.Morphs(clone), optimizes: optimizes, animatorMorphs: animatorMorphs,
                        movedObjects: expressions.Concat(presetExpressions).SelectMany(expression => expression.Transforms)
                            .Select(track => track.Target as GameObject)
                            .Concat(objectToggles?.MovedTargets ?? Enumerable.Empty<GameObject>())));
                    if (mergeMeshes && optimizes && optimizerBindings != null)
                    {
                        merged = guard.Step(ExportStage.MeshMerge, () => ExportMeshMerge.Apply(clone, optimizerBindings.RoutedRenderers), () => false);
                        traced = guard.Step(ExportStage.TraceAndOptimize, () => ExportTraceAndOptimize.Apply(clone), () => false);
                    }
                }, skipProcessing: guard.IsOmitted(ExportStage.BuildProcess), tolerateLostMorphs: guard.ContinueOnFailure,
                    stopBeforeOptimizing: guard.IsOmitted(ExportStage.Optimizing), tolerateFailedPasses: guard.ContinueOnFailure,
                    processAnyway: mergePossible || tracePossible)));
                if (merged || traced) optimizerStage = AddedStage();
                if (requiresPreparation && !guard.IsOmitted(ExportStage.BuildProcess)) builtStage = optimizerStage;
                // AAO can remove the root Animator (generic platform) or
                // required humanoid bones; UniVRM would then save silently.
                // A lenient export retries without Optimizing, then without the
                // build passes; a source that already lacks them still stops.
                guard.Watch(optimizerStage, () => ValidatePreparedHumanoid(source, clone));
                // The FX, menus and parameters as the build and the optimizer
                // left them. Only read; nothing below changes the FX.
                // The faces are matched to its clips here, while the build's
                // record of the clips it copied is still open.
                // A merge that copies enablement ran only with Optimizing.
                var enabledRest = optimizes && requiresPreparation ? objectToggles?.CopiedEnablementRest : null;
                avatarAnimator = guard.Optional(ExportStage.AvatarAnimator, () => AvatarAnimatorCapture.Capture(clone, animatorRest, enabledRest, AnimatorParts(clone, effects, contacts), warnings)?.ReadFaces(expressions,
                    clip => ListFaceSource(listFaces, listFaceSources, clip), preparation != null ? preparation.IsolatedCopyOf : (Func<UnityEngine.Object, UnityEngine.Object>)null,
                    value => RegisteredOriginal(preparation?.ObjectRegistry, value)), () => null);
                // The same holds for expressions or materials the optimizer
                // lost: the routes feed the menu, blink, Lip Sync and tracking
                // output, so the file is written again without Optimizing.
                var weightConflicts = guard.ContinueOnFailure ? new List<(string Clip, string Shape)>() : null;
                guard.Watch(optimizerStage, () => optimizerBindings.ValidateAndApply((copy, original) =>
                {
                    if (!(copy is Material copiedMaterial) || !(original is Material originalMaterial)) return;
                    recoveryReport.Track(copiedMaterial, originalMaterial);
                    recovery?.Track(copiedMaterial, originalMaterial);
                }, weightConflicts));
                if (weightConflicts != null)
                    foreach (var conflict in weightConflicts)
                    {
                        var conflictReason = string.Format(ExporterLocalization.T(OptimizedWeightConflictWarning), conflict.Clip, conflict.Shape);
                        warnings?.Add(conflictReason);
                        recoveryReport.Fallbacks.Record(ExportOutcome.Approximated, "表情", conflict.Clip, conflictReason);
                    }
                guard.Watch(ExportStage.BlinkCapture, () => blink.Remap(optimizerBindings));
                capturedVisemes?.Remap(optimizerBindings);
                // Direct references stay as captured; MenuBinding resolves them later.
                guard.Step(ExportStage.Expressions, () => RemapMenuExpressions(expressions, optimizerBindings));
                // Authoring passes may restore source material references. Reapply
                // only the selected, source-identity recipe to the owned copy.
                recovery?.Apply();
                // NDMF/authoring passes can introduce materials or restore source
                // references. Disable external audio on the final owned copy too.
                var audioLinkOriginals = new Dictionary<Material, Material>();
                if (disableAudioLink) DisableAudioLinkOnCopy(clone, temporaryMaterials, (copy, original) =>
                {
                    recoveryReport.Track(copy, original);
                    audioLinkOriginals.Add(copy, original);
                });
                void KeepSlots(Renderer renderer, int[] kept)
                {
                    avatarAnimator?.KeepSlots(renderer, kept);
                    optimizerBindings.KeepSlots(renderer, kept);
                }
                if (exporterVersion != null)
                {
                    ResolveEmptyMaterialSlots(clone, temporaryMaterials, warnings, (renderer, slot) => avatarAnimator?.SetsSlot(renderer, slot) == true, KeepSlots);
                    PreserveExtraMaterialSlots(clone,temporaryMeshes);
                }
                DropEmptySubmeshes(clone, temporaryMeshes, warnings, KeepSlots);
                recoveryReport.Stage = "マテリアル保存";
                recoveryReport.Phase = ExportPhase.Materials;
                // Excluded objects are gone from the copy by now; the approximation
                // below would hide which materials had lost their shader.
                RecordMissingShaders(clone, warnings, recoveryReport);
                // Unsupported shaders become official lilToon approximations so
                // they follow the ordinary lilToon route instead of stopping.
                if (exporterVersion != null) guard.Step(ExportStage.LilToonSnapshot, () => UnsupportedShaderSubstitution.Apply(clone, temporaryMaterials, warnings, recoveryReport.Fallbacks, (copy, original) =>
                {
                    recoveryReport.Track(copy, original);
                    recovery?.Track(copy, original);
                }, temporaryTextures));
                // 自動で軽量化する: measured on the copy as it is exported, before any
                // texture is read. Off, nothing is measured and every size stays;
                // a measurement that fails also keeps every size.
                TexelDensity.Plan lightweight = null;
                // A feature switch an FX curve turns on keeps its texture slots.
                var movedFloats = avatarAnimator?.MovedMaterialFloats();
                if (autoLightweight)
                    try { lightweight = TexelDensity.Measure(clone, movedFloats); }
                    catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); }
                // モデルの品質: the textures whose halving in the light tier shows
                // keep their 最大 size, and so do those of the materials only an
                // animation sets (added below), which the check does not draw.
                if (exporterVersion != null && lightweight != null)
                {
                    IReadOnlyList<Material> unbound = Array.Empty<Material>();
                    if (avatarAnimator != null)
                        try
                        {
                            avatarAnimator.SourceOf = recoveryReport.SourceMaterial;
                            unbound = avatarAnimator.UnboundSwaps(ExportRendererSelection.ExportedMeshRenderers(clone));
                        }
                        catch (Exception error) when (!(error is OperationCanceledException))
                        {
                            // The textures of those materials cannot be listed, so none is judged and none is halved.
                            Debug.LogException(error);
                            lightweight.KeepEveryTextureFromHalving();
                        }
                    LightTierCheck.Apply(clone, lightweight, warnings, unbound);
                }
                var fullSnapshot = exporterVersion != null ? guard.Step(ExportStage.LilToonSnapshot,
                    () => LilToonFullSnapshot.Capture(clone,suppressSharedTextureEmission,suppressHdrTextureEmission, warnings, animationSource: source, lightweight: lightweight, omitInactiveSlots: autoLightweight, movedFloats: movedFloats, highTier: highTier), () => null) : null;
                // The lilToon materials only slot curves set, which no mesh draws
                // with: the file adds them at the end of the glTF materials. A
                // failure here adds none; their curves are then counted as material.
                IReadOnlyList<Material> unboundSwaps = Array.Empty<Material>();
                if (avatarAnimator != null)
                    try
                    {
                        // A slot holding the export's own copy of a material holds that material.
                        avatarAnimator.SourceOf = recoveryReport.SourceMaterial;
                        unboundSwaps = avatarAnimator.UnboundSwaps(ExportRendererSelection.ExportedMeshRenderers(clone));
                        if (fullSnapshot != null) unboundSwaps = fullSnapshot.AddUnbound(unboundSwaps, disableAudioLink);
                    }
                    catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); unboundSwaps = Array.Empty<Material>(); }
                if (disableAudioLink) fullSnapshot?.AddAudioLink(audioLinkOriginals);
                var fallbackWarnings=fullSnapshot==null?warnings:new List<string>();
                // Another lilToon version may lack a 2.3.4 property a material
                // needs. Such a material keeps the MToon approximation written
                // below and is listed as approximated, also when it is the only one.
                var approximated = new HashSet<Material>(fullSnapshot?.Approximated ?? Array.Empty<Material>());
                foreach (var material in approximated)
                {
                    var reason = ExporterLocalization.T(ApproximatedLilToonReason);
                    warnings?.Add(ExporterLocalization.T(MaterialApproximatedWarning) + material.name + " — " + reason);
                    recoveryReport.Fallbacks.Add(ExportFallbackKind.MaterialApproximated, material.name, reason: reason);
                }
                // With no lilToon material at all the lilToon extension has nothing to
                // carry. Save a plain MToon VRM that is marked as intentionally so.
                var withoutLilToon = fullSnapshot != null && fullSnapshot.IsEmpty;
                // Derived lilToon builds were approximated above. One still left here
                // could not be, and is not "no lilToon": strict exports stop there;
                // otherwise each such material becomes color-and-image MToon and is
                // listed as approximated.
                if (withoutLilToon && !guard.ContinueOnFailure &&
                    ExportRendererSelection.Enumerate(clone).SelectMany(renderer => renderer.sharedMaterials)
                        .Any(material => LilToonMaterialReader.IsLilToon(material) && !approximated.Contains(material)))
                    throw new InvalidOperationException("公式lilToonマテリアルが見つかりません。");
                if (withoutLilToon && guard.ContinueOnFailure)
                    foreach (var material in ExportRendererSelection.Enumerate(clone).SelectMany(renderer => renderer.sharedMaterials)
                                 .Where(material => material != null && LilToonMaterialReader.IsLilToon(material) && !approximated.Contains(material)).Distinct())
                    {
                        var reason = ExporterLocalization.T(UnofficialLilToonReason);
                        warnings?.Add(ExporterLocalization.T(MaterialApproximatedWarning) + material.name + " — " + reason);
                        recoveryReport.Fallbacks.Add(ExportFallbackKind.MaterialApproximated, material.name, reason: reason);
                    }
                if (withoutLilToon) { fullSnapshot = null; fallbackWarnings = warnings; }
                guard.Step(ExportStage.TextureBake, () =>
                {
                    if (fullSnapshot == null) LilToonMainTextureBaker.ValidateAvatar(clone);
                    LilToonMainTextureBaker.Prepare(clone, temporaryMaterials, temporaryTextures, fallbackWarnings, suppressSharedTextureEmission, suppressHdrTextureEmission, approximationOnly: fullSnapshot != null);
                });
                // Also cover meshes/joints newly created by authoring passes.
                SkinnedMeshFallbackWeights.Preserve(clone, temporaryMeshes, warnings, fixedRootJoints, guard.ContinueOnFailure);
                // MA has already applied its authored Merge Armature / Bone
                // Proxy connections. Independent props are not evidence of a
                // failed hair attachment and must not trigger a modal edit.
                using var attachments = guard.Step(ExportStage.Attachments,
                    () => new ExportAttachmentSession(source, clone, fixedRootJoints: fixedRootJoints), () => null);
                if (attachments != null && attachments.Parts.Count > 0)
                    warnings?.Add("本体のボーンと独立したパーツは現在の接続を保持しました: " +
                        string.Join(", ", attachments.Parts.ConvertAll(part => part.Root.name)));
                recoveryReport.Stage = "揺れ物変換";
                recoveryReport.Phase = ExportPhase.Springs;
                // Read before the conversion; a failure leaves the table's stage out.
                physBones = guard.Optional(ExportStage.AvatarPhysBones, () => AvatarPhysBonesExport.Capture(clone), () => null);
                var springs = guard.Step(ExportStage.PhysBone, () => PhysBoneSpringExport.Convert(source, clone, warnings, recoveryReport.Fallbacks), () => null);
                recoveryReport.Stage = "コンストレイント変換";
                recoveryReport.Phase = ExportPhase.Skeleton;
                // Expression tracks move bones by local values, which an aim's
                // added parent would shift; those targets keep their parent.
                var animated = (expressions ?? new List<VrmMenuExpressions.Expression>()).Concat(presetExpressions)
                    .SelectMany(expression => expression.Transforms)
                    .Where(track => track.Property != VRVlog.Expressions.ExpressionTransformAnimation.Active)
                    .Select(track => track.Target as GameObject).Where(bone => bone != null).Select(bone => bone.transform)
                    // The bones the toggles move are written by local values too.
                    .Concat((objectToggles?.MovedTargets ?? Enumerable.Empty<GameObject>()).Select(bone => bone.transform)).ToArray();
                var switches = avatarAnimator?.ParentSwitches(clone, animated);
                guard.Step(ExportStage.Constraints, () => ConstraintExport.Convert(source, clone, warnings, recoveryReport.Fallbacks, objectToggles, animated, avatarConstraints), () => null);
                recoveryReport.Stage = "マテリアル保存";
                recoveryReport.Phase = ExportPhase.Materials;
                // MToon's outline width does not follow the renderer scale that lilToon's
                // does. Measured here because texture baking swaps every lilToon slot for
                // a copy, and the scales are keyed by the material the slot holds now.
                // Only reads the copy; on failure the approximation keeps the unscaled width.
                var outlineScales = new Dictionary<Material, float>();
                try { outlineScales = OutlineRendererScale.Measure(clone, warnings); }
                catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); }
                var matcapBakes = new MatcapApproximation.Bakes(bakeMatcaps);
                // Without the lilToon snapshot the app draws the standard materials,
                // so none is hidden then (see the retry below).
                var offByDefault = OffByDefaultSlots(objectToggles, fullSnapshot);
                var hiddenFallbacks = new List<Material>();
                var replaced = ReplaceLilToonMaterials(clone, temporaryMaterials, temporaryTextures, fallbackWarnings, suppressSharedTextureEmission, convertOthers: withoutLilToon, fallbacks: recoveryReport.Fallbacks,
                    lenient: guard.ContinueOnFailure, outlineScales: outlineScales, matcapBakes: matcapBakes, unbound: unboundSwaps, offByDefault: offByDefault, hiddenFallbacks: hiddenFallbacks);
                // The copies of the materials only slot curves set, added after
                // the meshes' materials in the order the curves name them.
                var addedMaterials = unboundSwaps.Where(replaced.ContainsKey).ToDictionary(material => material, material => replaced[material]);
                if (avatarAnimator != null) avatarAnimator.AddedMaterials = addedMaterials.Count > 0 ? addedMaterials : null;
                guard.Run(ExportStage.OptimizerEvidence, () => optimizerBindings.VerifyMaterialEvidence());
                MakeRendererMeshesUnique(clone, temporaryMeshes);
                recoveryReport.Stage = "VRM変換";
                recoveryReport.Phase = ExportPhase.Export;
                var lookAt = guard.Run(ExportStage.LookAt, () => VrmLookAtExport.Capture(source, clone, warnings, gazeRange), () => null);
                DisableEmptyMeshRenderers(clone, warnings);
                DropOutsideBones(clone, warnings);
                // The root scale RootScaleBake moves into the VRM model space.
                var rootScale = clone.transform.localScale;
                // The particles hang from what the build left, as it stands now.
                // A table that cannot be measured again is left out by its stage.
                if (effects != null) effects = guard.Optional(ExportStage.AvatarEffects, () => { effects.Rebind(); return effects; }, () => null);
                if (contacts != null) contacts = guard.Optional(ExportStage.AvatarContacts, () => { contacts.Rebind(); return contacts; }, () => null);
                // Every capture above is taken; objects with nothing to write
                // would only be empty nodes. Normal output: the Console only.
                if (gimmickOptions.AutoExclude)
                {
                    var pruned = ExportEmptyNodes.Prune(clone, objectToggles?.MovedTargets);
                    if (pruned > 0) Debug.Log($"VR Vlog: left {pruned} empty objects out of the VRM.");
                }
                VrmExpressionBindings.DescriptorVisemes visemes = null;
                ExportTestHooks.ConversionFaultInjection?.Invoke(clone);
                var exported = Vrm10AppearanceExporter.Export(
                    new GltfExportSettings { ExportVertexColor = true },
                    clone,
                    materialExporter: new BuiltInVrm10MaterialExporter(),
                    textureSerializer: new MobileTextureSerializer(warnings, lightweight == null ? null : new Func<Texture, int, int>(lightweight.Maximum)),
                    vrmMeta: CreateMeta(avatarName.Trim(), author.Trim(), licenseOptions),
                    afterExport: (converter, model, storage) =>
                    {
                        if (fullSnapshot != null) guard.Step(ExportStage.LilToonSnapshot, () => fullSnapshot.Bind(converter, model, storage, addedMaterials));
                        guard.Watch(ExportStage.BlinkCapture, () => blink.Bind(converter, model, storage));
                        guard.Watch(ExportStage.PoseCapture, () => poses.Bind(converter, model, storage));
                        optimizerBindings.Bind(converter, model, storage);
                        int OutputNode(GameObject go) => converter.Nodes.TryGetValue(go, out var node) ? model.Nodes.IndexOf(node) : -1;
                        visemes = capturedVisemes != null ? capturedVisemes.Resolve(OutputNode) : VrChatVisemeExport.Capture(clone, OutputNode);
                        // Default-off meshes are already on in the copy; without the
                        // extension they would show, so a failure writes the file
                        // again without the toggles.
                        if (objectToggles != null) objectToggleData = guard.Step(ExportStage.ObjectToggles, () => objectToggles.Resolve(OutputNode, warnings,
                            avatarAnimator == null ? null : (Func<Renderer, bool>)(renderer => avatarAnimator.Switches(renderer) && OutputNode(renderer.gameObject) >= 0)), () => null);
                        // Before the FX, whose constraint enabled curves name the entries.
                        // Checked against the nodes here, so Inject has little left to fail on.
                        avatarConstraintsData = guard.Optional(ExportStage.AvatarConstraints,
                            () => AvatarConstraintsExport.Checked(avatarConstraints.Resolve(OutputNode), model.Nodes.Count), () => null);
                        switches?.Bind(OutputNode, avatarConstraints);
                        // Also before the FX, whose builtin parameters are those of its entries.
                        physBonesData = physBones == null ? null : guard.Optional(ExportStage.AvatarPhysBones,
                            () => AvatarPhysBonesExport.Checked(physBones.Resolve(OutputNode), model.Nodes.Count), () => null);
                        // The effects and contacts too, whose enabled curves name their entries.
                        effectsData = effects == null ? null : guard.Optional(ExportStage.AvatarEffects, () => effects.Resolve(OutputNode), () => null);
                        contactsData = contacts == null ? null : guard.Optional(ExportStage.AvatarContacts,
                            () => AvatarContactsExport.Checked(contacts.Resolve(OutputNode), model.Nodes.Count), () => null);
                        if (avatarAnimator != null)
                        {
                            animatorConstraints = avatarConstraintsData != null ? avatarConstraints.IndexOf : (Func<Component, int>)null;
                            animatorPhysBones = physBonesData != null ? AvatarPhysBonesExport.ParameterNames(physBonesData) : null;
                            animatorPhysBoneTable = physBonesData != null ? physBones : null;
                            animatorEffects = effectsData != null ? effects : null;
                            animatorContacts = contactsData != null ? contacts : null;
                            resolveAnimator = () => avatarAnimator.Resolve(OutputNode,
                                AnimatorMorphSources(optimizerBindings?.AnimatorMorphs, animatorMorphRest, animatorMorphEnds, animatorMorphShared,
                                    animatorMorphReverses), material => model.Materials.IndexOf(material), animatorConstraints, animatorPhysBones,
                                    AnimatorPartIndex(animatorEffects, animatorContacts, animatorPhysBoneTable));
                            avatarAnimatorData = guard.Optional(ExportStage.AvatarAnimator, resolveAnimator, () => null);
                        }
                        // Bones and visibility the faces move refer to output nodes.
                        ExpressionTransformCurves.Resolve(expressions, OutputNode, clone.transform, warnings);
                        ExpressionTransformCurves.Resolve(presetExpressions, OutputNode, clone.transform, warnings);
                    }, warnings: warnings, addedMaterials: unboundSwaps.Where(addedMaterials.ContainsKey).Select(material => addedMaterials[material]).ToList());
                guard.Watch(optimizerStage, () => ValidateOutputHumanoid(exported));
                // The MatCap images must not cost a file the lilToon extension
                // or its save: over the app's image limit, export without them.
                if (matcapBakes.Images.Count > 0 && LilToonGlbExtension.StandardCounts(exported).Textures > LilToonMobileProfile.MaximumTextures)
                    throw new MatcapApproximation.OverLimit();
                if (lightweight?.ResultLine() is string lightened) warnings?.Add(lightened);
                recoveryReport.Stage = "出力検査";
                recoveryReport.Phase = ExportPhase.Export;
                // Output stages transform finished bytes; a failing one keeps the
                // bytes it was given.
                exported = guard.Run(ExportStage.SkinRepair, () => ExportSkinRoots.Repair(exported, warnings), () => exported);
                if (lookAt != null) exported = guard.Run(ExportStage.LookAt, () => lookAt.Apply(exported), () => exported);
                // Empty emotion presets are filled from menu faces, whole-face
                // names, then the shapes an unnamed menu face moves; empty mouth,
                // neutral and gaze presets from names. Each filled preset is
                // listed in the warnings and the result list.
                exported = guard.Run(ExportStage.ExpressionOutput, () =>
                {
                    var filled = new List<(string Preset, string Source, string Format)>();
                    // Only the faces Add registered may fill an empty emotion;
                    // their names no longer carry a source prefix, so each is
                    // inferred from its menu path as before.
                    var menuOutput = VrmMenuExpressions.Add(exported, expressions, optimizerBindings, warnings, presetExpressions);
                    RecordMergedExpressions(expressions, recoveryReport);
                    // A face of the list that is a face only for its bones or
                    // visibility (bonesOnlyFaces) fills no standard preset by
                    // name: a preset carries BlendShapes only, and while bones
                    // were left out the board did not take it, so writing them
                    // adds faces without changing the standard ones.
                    var presetSources = bonesOnlyFaces == null || bonesOnlyFaces.Count == 0 ? expressions
                        : expressions.Where(expression => !(expression.Clip is AnimationClip clip && bonesOnlyFaces.Contains(clip))).ToList();
                    // Empty mouth presets take the VRChat Lip Sync shapes
                    // before the known names, as the expression board does.
                    var output = VrmExpressionBindings.AddMissing(menuOutput, warnings,
                        inferEmotions: inferEmotionPresets, filledPresets: filled,
                        emotionCandidates: VrmMenuExpressions.EmotionCandidates(presetSources),
                        emotionShapes: VrmMenuExpressions.EmotionShapes(presetSources), shapeNames: ExpressionShapeNames.Shipped,
                        descriptor: visemes, inferNeutralAndGaze: inferNeutralAndGazePresets, keepEmptyPresets: keepEmptyPresets);
                    RecordInferredPresets(filled, recoveryReport);
                    return output;
                }, () => exported);
                exported = guard.Run(ExportStage.BlinkOutput, () => blink.Apply(exported), () => exported);
                // Only the menu faces that move the eyes or the mouth stop blink,
                // gaze or the visemes; switches and overlays leave them on.
                exported = guard.Run(ExportStage.ExpressionOverrides, () => CustomExpressionOverrides.Apply(exported,
                    expressions.Select(expression => expression.RegisteredName).Where(name => name != null)), () => exported);
                exported = guard.Run(ExportStage.TrackingOutput, () =>
                {
                    var tracked = trackingProfile != null ? optimizerBindings.ApplyTracking(exported) : optimizerBindings.ApplyUnified(exported, warnings);
                    if (blink.RequiresUnifiedEvidence && !VrmUnifiedExpressions.HasUsableEvidence(tracked))
                        throw new InvalidOperationException(UnifiedExpressionPreparation.LostTracking);
                    // The app finds Blink, the visemes and the tracking shapes by
                    // name; a merge that renamed one gives the name back here.
                    var (named, kept) = optimizerBindings.RestoreAppDrivenNames(tracked);
                    foreach (var (shape, output) in kept)
                    {
                        var reason = string.Format(ExporterLocalization.T(AppDrivenNameKeptWarning), shape, output);
                        warnings?.Add(reason);
                        recoveryReport.Fallbacks.Record(ExportOutcome.Approximated,
                            shape.IndexOf("Blink", StringComparison.OrdinalIgnoreCase) >= 0 ? "瞬き" : "表情トラッキング", shape, reason);
                    }
                    return named;
                }, () => exported);
                // After every expression is bound: BlendShapes that nothing
                // binds and the app does not drive by name are left out.
                // The shapes VRVLOG_avatar_animator moves are kept and its
                // indices follow the renumbering; a file left as it was keeps them.
                var unstripped = exported;
                // A morph target on a node the file wrote no such mesh for (a
                // renderer that is off or empty) is left out before Strip keeps it.
                if (avatarAnimatorData != null)
                    avatarAnimatorData = guard.Optional(ExportStage.AvatarAnimator, () => { avatarAnimator.DropMorphsNotIn(exported); return avatarAnimatorData; }, () => null);
                var animatorBinds = avatarAnimatorData != null ? avatarAnimator.MorphBinds : null;
                var softBinds = avatarAnimatorData != null ? avatarAnimator.SoftMorphBinds : null;
                var animatorIndices = animatorBinds?.Concat(softBinds).Select(bind => bind["index"]).ToList();
                exported = guard.Run(ExportStage.UnusedMorphs, () =>
                {
                    // Normal output, not a fallback: the Console only, no
                    // warning and no result line.
                    var skipped = new List<string>();
                    var removed = new List<string>();
                    var stripped = UnusedMorphTargets.Strip(exported, skipped, removed, animatorBinds, softBinds);
                    foreach (var message in skipped) Debug.LogWarning("VR Vlog: " + message);
                    // The first 20 names only: a real avatar leaves out hundreds.
                    if (removed.Count > 0)
                        Debug.Log($"VR Vlog: left {removed.Count} unused BlendShapes out of the VRM: " + string.Join(", ", removed.Take(20)) +
                                  (removed.Count > 20 ? $" … (+{removed.Count - 20} more)" : ""));
                    return stripped;
                }, () => exported);
                if (animatorBinds != null)
                {
                    if (ReferenceEquals(exported, unstripped))
                    {
                        var all = animatorBinds.Concat(softBinds).ToList();
                        for (var i = 0; i < all.Count; i++) all[i]["index"] = animatorIndices[i];
                    }
                    avatarAnimator.RenumberMorphs();
                }
                var marked = false;
                if (fullSnapshot != null)
                {
                    // The dedicated snapshot predates fallback baking. Its binary
                    // payloads no longer depend on mutable Unity texture objects.
                    // Over the app's material or texture limit the file keeps
                    // only the standard VRM materials.
                    var injected = guard.Run(ExportStage.LilToonExtension, () =>
                    {
                        var withExtension = fullSnapshot.Inject(exported, exporterVersion, lilToonVersion);
                        // The save check would reject this file; a lenient export drops the extension instead.
                        if (guard.ContinueOnFailure) LilToonGlbExtension.RequireWithinLimits(withExtension);
                        return withExtension;
                    }, () => null);
                    marked = injected == null;
                    if (injected != null)
                    {
                        exported = injected;
                        foreach(var warning in fallbackWarnings)warnings?.Add("標準VRM表示の近似: "+warning);
                        if (fullSnapshot.InactiveSlotsLine() is string inactive) warnings?.Add(inactive);
                    }
                    else
                    {
                        // The app would draw the default-off meshes with the invisible
                        // standard materials, and showing them would show nothing:
                        // export again without hiding them. The retry leaves out the
                        // snapshot, so the extension is not written then either: the
                        // result list names that one stage, not both.
                        if (hiddenFallbacks.Count > 0)
                        {
                            var cause = guard.Omissions.LastOrDefault(omission => omission.Stage == ExportStage.LilToonExtension).Error ??
                                new InvalidOperationException(ExporterLocalization.T(StageOmittedWarning));
                            guard.Forget(ExportStage.LilToonExtension);
                            throw new ExportStageFailure(ExportStage.LilToonSnapshot, cause);
                        }
                        // The save check accepts a file without the extension only when marked.
                        exported = LilToonGlbExtension.MarkWithoutLilToon(exported);
                        foreach(var warning in fallbackWarnings)warnings?.Add(warning);
                    }
                }
                else if (marked = withoutLilToon || guard.IsOmitted(ExportStage.LilToonSnapshot)) exported = LilToonGlbExtension.MarkWithoutLilToon(exported);
                if (marked && guard.ContinueOnFailure) RecordStandardOverLimit(exported, warnings, recoveryReport);
                if (autoLightweight)
                {
                    // After the lilToon extension: Apply reads its material
                    // records, and the materials and values the FX sets from its data,
                    // which is written later. A failure keeps the file as it is.
                    try
                    {
                        var skipped = new List<string>();
                        exported = VertexDataLightweight.Apply(exported, skipped, out var saved,
                            VertexDataLightweight.MenuMaterials(avatarAnimatorData), VertexDataLightweight.MenuValues(avatarAnimatorData));
                        foreach (var message in skipped) Debug.LogWarning("VR Vlog: " + message);
                        if (VertexDataLightweight.ResultLine(saved) is string packed) warnings?.Add(packed);
                    }
                    catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); }
                    // The MToon images only other VRM apps show (and the app on a
                    // mesh with no lilToon material). A failure keeps the file as it is.
                    try
                    {
                        var skipped = new List<string>();
                        exported = FallbackImageLightweight.Apply(exported, skipped, out var count, out var saved, VertexDataLightweight.MenuMaterials(avatarAnimatorData));
                        foreach (var message in skipped) Debug.LogWarning("VR Vlog: " + message);
                        if (FallbackImageLightweight.ResultLine(count, saved) is string smaller) warnings?.Add(smaller);
                    }
                    catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); }
                }
                guard.Run(ExportStage.PhysBoneVerify, () => PhysBoneSpringExport.VerifyOutput(exported, springs));
                exported = guard.Run(ExportStage.PoseOutput, () => poses.Inject(exported, rootScale), () => exported);
                if (objectToggleData != null) exported = guard.Step(ExportStage.ObjectToggles, () => ObjectToggleCapture.Inject(exported, objectToggleData, objectToggles.Transforms), () => exported);
                exported = guard.Run(ExportStage.ExpressionGestures, () => gestures == null ? exported : gestures.Inject(exported, expressions), () => exported);
                if (lipSync != null) exported = LipSyncCapture.Inject(exported, lipSync);
                // The constraints before the FX: when they cannot be written, the
                // FX is built again without the targets that name their entries,
                // which is the file written before the extension.
                if (avatarConstraintsData != null)
                {
                    exported = guard.Optional(ExportStage.AvatarConstraints, () => AvatarConstraintsExport.Inject(exported, avatarConstraintsData), () => exported);
                    if (guard.IsOmitted(ExportStage.AvatarConstraints) && avatarAnimatorData != null && resolveAnimator != null)
                    {
                        animatorConstraints = null;
                        avatarAnimatorData = guard.Optional(ExportStage.AvatarAnimator, resolveAnimator, () => null);
                    }
                }
                // The PhysBones too: without the table, the FX is built again
                // with their parameters animator, as before the extension.
                if (physBonesData != null)
                {
                    exported = guard.Optional(ExportStage.AvatarPhysBones, () => AvatarPhysBonesExport.Inject(exported, physBonesData), () => exported);
                    if (guard.IsOmitted(ExportStage.AvatarPhysBones) && avatarAnimatorData != null && resolveAnimator != null)
                    {
                        animatorPhysBones = null;
                        animatorPhysBoneTable = null;
                        avatarAnimatorData = guard.Optional(ExportStage.AvatarAnimator, resolveAnimator, () => null);
                    }
                }
                // The FX, then the effects and contacts whose entries its
                // enabled targets name. A table that cannot be written must not
                // be named: it is left out, the FX is built again without it and
                // the three are written again on the bytes before them, until
                // every table the FX names is written (each pass leaves one more
                // out, so at most three). The FX goes first so the file keeps
                // its extension order.
                var withoutAnimator = exported;
                while (true)
                {
                    exported = withoutAnimator;
                    if (avatarAnimatorData != null) exported = guard.Optional(ExportStage.AvatarAnimator, () => AvatarAnimatorCapture.Inject(exported, avatarAnimatorData, avatarAnimator.FaceClips), () => exported);
                    if (effectsData != null) exported = guard.Optional(ExportStage.AvatarEffects, () => AvatarEffectsExport.Inject(exported, effectsData), () => exported);
                    if (contactsData != null) exported = guard.Optional(ExportStage.AvatarContacts, () => AvatarContactsExport.Inject(exported, contactsData), () => exported);
                    var unwrittenEffects = animatorEffects != null && guard.IsOmitted(ExportStage.AvatarEffects);
                    var unwrittenContacts = animatorContacts != null && guard.IsOmitted(ExportStage.AvatarContacts);
                    if (!unwrittenEffects && !unwrittenContacts || avatarAnimatorData == null || resolveAnimator == null) break;
                    if (unwrittenEffects) animatorEffects = null;
                    if (unwrittenContacts) animatorContacts = null;
                    avatarAnimatorData = guard.Optional(ExportStage.AvatarAnimator, resolveAnimator, () => null);
                }
                // What was left out of a written table, or of one with nothing
                // to write; a table left out whole is told by its stage.
                if (!guard.IsOmitted(ExportStage.AvatarEffects) && effects?.LeftOut is string effectsLeftOut) warnings?.Add(effectsLeftOut);
                if (!guard.IsOmitted(ExportStage.AvatarContacts) && contacts != null)
                    foreach (var line in contacts.LeftOut) warnings?.Add(line);
                // Before the size check below, which measures the finished file.
                if (humanoidLimits != null) exported = HumanoidLimitCapture.Inject(exported, humanoidLimits);
                // The app does not read a file whose JSON is over its limit. The
                // extension is the stage that grows with the FX, so it goes, as
                // when it is over its own limit. The check reads the finished
                // file, the required app versions written.
                if (avatarAnimatorData != null && !guard.IsOmitted(ExportStage.AvatarAnimator))
                {
                    var finished = AvatarFormatRequirements.Write(exported);
                    exported = guard.Optional(ExportStage.AvatarAnimator, () => AvatarAnimatorCapture.RequireJsonWithinApp(finished),
                        () => AvatarAnimatorCapture.Remove(finished));
                }
                // Switches can use only what the completed export left free.
                var baseline = AvatarFormatRequirements.Write(exported);
                ExportTestHooks.BeforeParentSwitches?.Invoke(baseline);
                var reported = avatarAnimatorData;
                if (switches != null && reported != null && !guard.IsOmitted(ExportStage.AvatarAnimator) &&
                    !guard.IsOmitted(ExportStage.Constraints) && !guard.IsOmitted(ExportStage.AvatarConstraints))
                    baseline = switches.Append(baseline, ref reported);
                // The curves the written extension left out, by kind.
                if (avatarAnimatorData != null && !guard.IsOmitted(ExportStage.AvatarAnimator) && AvatarAnimatorCapture.OmittedCurvesLine(reported) is string leftOut)
                    warnings?.Add(leftOut);
                // The app's player against Unity's Animator on the copy, which
                // nothing reads after this; the file is already made.
                if (avatarAnimatorData != null && !guard.IsOmitted(ExportStage.AvatarAnimator))
                    AvatarAnimatorCrossCheck.Check(clone, avatarAnimator, avatarAnimatorData, warnings);
                if (LilToonFullSnapshot.QualityResultLine(baseline) is string tiers) warnings?.Add(tiers);
                return baseline;
            }
            // The steps after the build passes, UniVRM's conversion among them,
            // have no stage of their own. What the optimizer or another build
            // tool made can still make one of them fail, so a lenient export (and
            // a strict one whose meshes the export merged) is
            // written again without Optimizing, then without the build passes,
            // as when a check above fails. A failure without them is thrown.
            catch (Exception error) when (builtStage is ExportStage failedStage && guard.MayLeaveOut(failedStage) && !(error is MatcapApproximation.OverLimit) &&
                                          !ExportStageGuard.IsCancellation(error) && ExportStageFailure.Find(error) == null)
            {
                try { recoveryReport.Fail(source, error); } catch { }
                throw new ExportStageFailure(failedStage, error);
            }
            catch (Exception error) when (!(error is MatcapApproximation.OverLimit))
            {
                // Capture Unity-object targets before temporary objects disappear.
                try { recoveryReport.Fail(source, ExportStageGuard.Unwrap(error)); } catch { }
                throw;
            }
            finally
            {
                optimizerBindings?.Dispose();
                authoredEndpoints?.Dispose();
                UnityEngine.Object.DestroyImmediate(clone);
                foreach (var material in temporaryMaterials) UnityEngine.Object.DestroyImmediate(material);
                foreach (var mesh in temporaryMeshes) UnityEngine.Object.DestroyImmediate(mesh);
                foreach (var texture in temporaryTextures) UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        // keep leaves a material as it is for now.
        internal static void DisableAudioLinkOnCopy(GameObject copy, ICollection<Material> owned,
            Action<Material, Material> copyObserver = null, Func<Material, bool> keep = null)
        {
            if (copy == null || UnityEditor.EditorUtility.IsPersistent(copy))
                throw new ArgumentException("An independent export copy is required.", nameof(copy));
            if (owned == null) throw new ArgumentNullException(nameof(owned));
            var replacements = new Dictionary<Material, Material>();
            foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                var changed = false;
                for (var i = 0; i < slots.Length; i++)
                {
                    var original = slots[i];
                    if (original == null || !LilToonAudioLink.IsOn(original) || keep != null && keep(original)) continue;
                    if (!replacements.TryGetValue(original, out var material))
                    {
                        material = LilToonAudioLink.SilentCopy(original);
                        owned.Add(material);
                        replacements.Add(original, material);
                        copyObserver?.Invoke(material, original);
                    }
                    slots[i] = material;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = slots;
            }
        }

        private static void RemapMenuExpressions(IEnumerable<VrmMenuExpressions.Expression> expressions,
            ExportOptimizationBindings bindings)
        {
            foreach (var expression in expressions)
            {
                for (var index = 0; index < expression.Targets.Count; index++)
                    expression.Targets[index] = bindings.MapGeneratedName(expression.Targets[index]);
                if (expression.Animation == null) continue;
                foreach (var channel in expression.Animation.Channels)
                    foreach (var point in channel.Points)
                        if (point.Target != null) point.Target = bindings.MapGeneratedName(point.Target);
            }
        }

        // Makes each empty material slot of the export copy look as Unity draws
        // it, so that no primitive is written without a material: the app
        // would draw that with its default metallic one over the real faces.
        // Unity draws nothing for an empty slot past the submeshes: it is left
        // out, or, when the FX fills it, holds an invisible material until then.
        // It draws the faces of an empty slot of a submesh in its magenta error
        // color, whatever the light. Runs before PreserveExtraMaterialSlots.
        // slotsKept gets, for each slot a renderer keeps, the slot it had.
        internal static void ResolveEmptyMaterialSlots(GameObject clone, ICollection<Material> owned, ICollection<string> warnings,
            Func<Renderer, int, bool> filledByAnimation = null, Action<Renderer, int[]> slotsKept = null)
        {
            Material invisible = null, magenta = null;
            Material Create(string shader, string name, Color color)
            {
                var material = new Material(Shader.Find(shader)) { name = name };
                material.SetColor("_Color", color);
                material.SetFloat("_AsUnlit", 1);
                material.SetFloat("_Cull", 0);
                owned.Add(material);
                return material;
            }
            foreach (var renderer in ExportRendererSelection.ExportedMeshRenderers(clone))
            {
                var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>().sharedMesh;
                var slots = renderer.sharedMaterials;
                if (slots.All(material => material != null)) continue;
                var submeshes = mesh.subMeshCount;
                var kept = Enumerable.Range(0, slots.Length)
                    .Where(slot => slot < submeshes || slots[slot] != null || filledByAnimation?.Invoke(renderer, slot) == true).ToArray();
                renderer.sharedMaterials = kept.Select(slot => slots[slot] != null ? slots[slot]
                    : slot < submeshes ? magenta = magenta ?? Create("lilToon", "VRVlog_EmptySlot_Magenta", UnityEngine.Color.magenta)
                    : invisible = invisible ?? Create("Hidden/lilToonCutout", "VRVlog_EmptySlot_Invisible", UnityEngine.Color.clear)).ToArray();
                if (kept.Length != slots.Length) slotsKept?.Invoke(renderer, kept);
                if (Enumerable.Range(0, Math.Min(submeshes, slots.Length)).Any(slot => slots[slot] == null && mesh.GetIndexCount(slot) > 0))
                    warnings?.Add(ExporterLocalization.T(EmptySlotsMagenta) +
                        (renderer.transform == clone.transform ? clone.name : UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform)));
            }
        }

        static void PreserveExtraMaterialSlots(GameObject avatar,ICollection<Mesh> owned)
        {
            foreach(var renderer in ExportRendererSelection.Enumerate(avatar))
            {
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                var filter=renderer.GetComponent<MeshFilter>();
                var original=renderer is SkinnedMeshRenderer skin?skin.sharedMesh:filter != null ? filter.sharedMesh : null;
                var slots=renderer.sharedMaterials.Length;
                if(original==null || original.subMeshCount==0 || slots<=original.subMeshCount)continue;
                // Unity draws the last submesh once per extra material. glTF
                // represents those additional draws as explicit primitives.
                var mesh=UnityEngine.Object.Instantiate(original);owned.Add(mesh);
                var count=mesh.subMeshCount;var indices=mesh.GetIndices(count-1);var topology=mesh.GetTopology(count-1);
                mesh.subMeshCount=slots;
                for(var slot=count;slot<slots;slot++)mesh.SetIndices(indices,topology,slot,false);
                if(renderer is SkinnedMeshRenderer skinned)skinned.sharedMesh=mesh;
                else renderer.GetComponent<MeshFilter>().sharedMesh=mesh;
            }
        }

        // UniVRM 0.131 writes one primitive per submesh and stops with "Index
        // was out of range" on a submesh without indices. Unity draws nothing
        // for it, so the export copy drops it with its material slot. Runs
        // after PreserveExtraMaterialSlots, so slots and submeshes line up.
        // A mesh whose submeshes are all empty is left to DisableEmptyMeshRenderers.
        // slotsKept gets, for each slot a renderer keeps, the slot it had.
        internal static void DropEmptySubmeshes(GameObject clone, ICollection<Mesh> owned, ICollection<string> warnings, Action<Renderer, int[]> slotsKept = null)
        {
            foreach (var renderer in ExportRendererSelection.Enumerate(clone))
            {
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin == null && renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
                var original = skin != null ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (original == null) continue;
                var count = original.subMeshCount;
                var kept = Enumerable.Range(0, count).Where(sub => original.GetIndexCount(sub) > 0).ToArray();
                if (kept.Length == 0 || kept.Length == count) continue;
                var slots = renderer.sharedMaterials;
                // Slots past the submeshes draw the last submesh again, which
                // draws nothing when that one is empty.
                var extra = original.GetIndexCount(count - 1) > 0 ? Enumerable.Range(count, Math.Max(0, slots.Length - count)) : Enumerable.Empty<int>();
                var keptSlots = kept.Where(sub => sub < slots.Length).Concat(extra).ToArray();
                var materials = keptSlots.Select(slot => slots[slot]).ToArray();
                var mesh = UnityEngine.Object.Instantiate(original);
                mesh.name = original.name;
                owned.Add(mesh);
                mesh.subMeshCount = kept.Length;
                for (var sub = 0; sub < kept.Length; sub++)
                    mesh.SetIndices(original.GetIndices(kept[sub]), original.GetTopology(kept[sub]), sub, false);
                ReplaceMesh(skin, filter, mesh);
                renderer.sharedMaterials = materials;
                slotsKept?.Invoke(renderer, keptSlots);
                warnings?.Add(ExporterLocalization.T(EmptySubmeshesOmitted) +
                    (renderer.transform == clone.transform ? clone.name : UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform)));
            }
        }

        internal static void MakeRendererMeshesUnique(GameObject clone, ICollection<Mesh> owned)
        {
            // UniVRM 0.131 keys exported skins by Mesh and throws when two
            // renderers share one. Split only the export copy's mesh references.
            var seen = new HashSet<Mesh>();
            foreach (var renderer in ExportRendererSelection.Enumerate(clone))
            {
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin == null ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = skin != null ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (mesh == null || seen.Add(mesh)) continue;
                var copy = UnityEngine.Object.Instantiate(mesh);
                copy.name = mesh.name;
                owned.Add(copy);
                ReplaceMesh(skin, filter, copy);
            }
        }

        // Puts mesh on the skin, keeping its BlendShape weights, or else on the filter.
        static void ReplaceMesh(SkinnedMeshRenderer skin, MeshFilter filter, Mesh mesh)
        {
            if (skin == null) { filter.sharedMesh = mesh; return; }
            var weights = new float[skin.sharedMesh.blendShapeCount];
            for (var i = 0; i < weights.Length; i++) weights[i] = skin.GetBlendShapeWeight(i);
            skin.sharedMesh = mesh;
            for (var i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, weights[i]);
        }

        // UniVRM 0.131 ModelExporter skips a renderer without vertices or
        // indices and logs one console warning for each. Disable only those
        // renderers on the export copy, after every authoring pass, so batch
        // logs keep the warnings that matter. Their nodes and bones are still
        // written; a material used only by such a renderer no longer is.
        // When no mesh renderer has geometry, leave the copy as it is.
        // A renderer without any mesh asset, as when an outfit prefab is in the
        // project without its model, loses a visible part, so it gets its own
        // note per renderer in the "<kind>: <path> — <reason>" form that the
        // transfer result counts. A mesh that is there but empty keeps the one line.
        internal static void DisableEmptyMeshRenderers(GameObject clone, ICollection<string> warnings)
        {
            if (clone == null || UnityEditor.EditorUtility.IsPersistent(clone))
                throw new ArgumentException("An independent export copy is required.", nameof(clone));
            var renderers = ExportRendererSelection.Enumerate(clone).Where(renderer => renderer is SkinnedMeshRenderer || renderer is MeshRenderer).ToArray();
            Mesh MeshOf(Renderer renderer) => renderer is SkinnedMeshRenderer skin ? skin.sharedMesh
                : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            var empty = renderers.Where(renderer => !ExportRendererSelection.HasGeometry(MeshOf(renderer))).ToArray();
            if (empty.Length == 0 || empty.Length == renderers.Length) return;
            foreach (var renderer in empty) renderer.enabled = false;
            string PathOf(Renderer renderer) => renderer.transform == clone.transform ? clone.name : UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform);
            foreach (var renderer in empty.Where(renderer => MeshOf(renderer) == null))
                warnings?.Add(MissingMeshKind + ": " + PathOf(renderer) + " — " + MissingMeshReason);
            var withoutGeometry = empty.Where(renderer => MeshOf(renderer) != null).ToArray();
            if (withoutGeometry.Length > 0)
                warnings?.Add(ExporterLocalization.T(EmptyMeshRenderersOmitted) + string.Join(", ", withoutGeometry.Select(PathOf)));
        }

        // UniVRM 0.131 looks up every bone and root bone among the avatar's own
        // objects and throws on one outside it. Instantiate keeps references to
        // scene objects outside the avatar, so clear only those on the export
        // copy; UniVRM writes a missing bone as node 0 and leaves out a missing root.
        internal static void DropOutsideBones(GameObject clone, ICollection<string> warnings)
        {
            bool Outside(Transform bone) => bone != null && !bone.IsChildOf(clone.transform);
            var changed = new List<SkinnedMeshRenderer>();
            foreach (var skin in ExportRendererSelection.Enumerate(clone).OfType<SkinnedMeshRenderer>())
            {
                var bones = skin.bones ?? Array.Empty<Transform>();
                if (!Outside(skin.rootBone) && !bones.Any(Outside)) continue;
                if (Outside(skin.rootBone)) skin.rootBone = null;
                skin.bones = bones.Select(bone => Outside(bone) ? null : bone).ToArray();
                changed.Add(skin);
            }
            if (changed.Count == 0) return;
            warnings?.Add(ExporterLocalization.T(OutsideBonesDropped) + string.Join(", ", changed.Select(skin =>
                skin.transform == clone.transform ? clone.name : UnityEditor.AnimationUtility.CalculateTransformPath(skin.transform, clone.transform))));
        }

        internal static VRM10ObjectMeta CreateMeta(string avatarName, string author, AvatarLicenseOptions licenseOptions = null)
        {
            // Build disclosure-sensitive metadata from the fields shown in this
            // export window. Never copy contact information, references,
            // thumbnails, or license settings from an imported VRM implicitly.
            var meta = new VRM10ObjectMeta
            {
                Name = avatarName,
                Version = "1.0",
                Authors = new List<string> { author },
                Redistribution = false,
            };
            licenseOptions?.ApplyTo(meta);
            return meta;
        }

        // The slots of meshes an Expression Menu toggle hides by default that
        // the app draws with lilToon. Viewers that read only the standard VRM
        // material would show them over the default outfit; the app shows and
        // hides them with lilToon. A slot the app draws with its standard
        // material keeps it visible, so turning the toggle on still shows it.
        internal static Func<Renderer, int, bool> OffByDefaultSlots(ObjectToggleCapture toggles, LilToonFullSnapshot snapshot)
        {
            if (toggles == null || snapshot == null) return null;
            var hidden = new HashSet<Transform>(toggles.OffByDefault.Where(target => target != null).Select(target => target.transform));
            if (hidden.Count == 0) return null;
            bool Under(Transform transform)
            {
                for (; transform != null; transform = transform.parent)
                    if (hidden.Contains(transform)) return true;
                return false;
            }
            return (renderer, slot) => Under(renderer.transform) && snapshot.Carries(renderer, slot);
        }

        // A material that shown and hidden slots share is written twice. When
        // the copies would take the file over the app's material limit, which
        // drops the lilToon extension, the shared materials stay visible.
        static Func<Renderer, int, bool> WithinMaterialLimit(GameObject clone, Func<Renderer, int, bool> offByDefault)
        {
            if (offByDefault == null) return null;
            var hidden = new HashSet<(Renderer, int)>();
            var shown = new HashSet<Material>();
            var hiddenMaterials = new HashSet<Material>();
            var all = new HashSet<Material>();
            foreach (var renderer in ExportRendererSelection.Enumerate(clone))
            {
                var slots = renderer.sharedMaterials;
                for (var i = 0; i < slots.Length; i++)
                {
                    if (slots[i] == null) continue;
                    all.Add(slots[i]);
                    if (LilToonMaterialReader.IsLilToon(slots[i]) && !HiddenInFallback(slots[i]) && offByDefault(renderer, i))
                    {
                        hidden.Add((renderer, i));
                        hiddenMaterials.Add(slots[i]);
                    }
                    else shown.Add(slots[i]);
                }
            }
            var shared = new HashSet<Material>(hiddenMaterials.Where(shown.Contains));
            if (shared.Count == 0 || all.Count + shared.Count <= LilToonMobileProfile.MaximumMaterials)
                return (renderer, slot) => hidden.Contains((renderer, slot));
            Debug.LogWarning("VR Vlog: the materials that default-off meshes share with shown ones stay visible in other VRM apps; copies would exceed the material limit.");
            return (renderer, slot) => hidden.Contains((renderer, slot)) && !shared.Contains(renderer.sharedMaterials[slot]);
        }

        internal static Dictionary<Material, Material> ReplaceLilToonMaterials(GameObject clone, List<Material> created, List<Texture2D> textures, ICollection<string> warnings, bool suppressSharedTextureEmission, bool convertOthers = false, ExportFallbackReport fallbacks = null,
            bool lenient = false, IReadOnlyDictionary<Material, float> outlineScales = null, MatcapApproximation.Bakes matcapBakes = null,
            IReadOnlyList<Material> unbound = null,
            Func<Renderer, int, bool> offByDefault = null, ICollection<Material> hiddenFallbacks = null)
        {
            var converted = new Dictionary<Material, Material>();
            // Slots of meshes a toggle hides by default get their own invisible
            // fallback, also when a shown mesh shares the material (Documentation~/decisions/2026-11-23-hide-default-off-outfits.md).
            var hiddenConverted = new Dictionary<Material, Material>();
            HashSet<string> usedNames = null;
            offByDefault = WithinMaterialLimit(clone, offByDefault);
            // Shared masks are converted once per export and owned until all
            // fallback materials have been serialized. Never cache across exports.
            var outlineMasks = new Dictionary<Texture, Texture2D>();
            matcapBakes = matcapBakes ?? new MatcapApproximation.Bakes(true);
            var others = new Dictionary<Material, Material>();
            var unassigned = new List<string>();
            var assigned = false;
            foreach (var renderer in ExportRendererSelection.Enumerate(clone))
            {
                var materials = renderer.sharedMaterials;
                var changed = false;
                for (var i = 0; i < materials.Length; i++)
                {
                    var source = materials[i];
                    if (source == null)
                    {
                        var path = renderer.transform == clone.transform ? clone.name : UnityEditor.AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform);
                        if (!unassigned.Contains(path)) unassigned.Add(path);
                        continue;
                    }
                    assigned = true;
                    if (!LilToonMaterialReader.IsLilToon(source))
                    {
                        // Other shaders left after the substitution (expression targets,
                        // failed approximations, the legacy route) keep UniVRM's own export.
                        // Only an avatar without any lilToon material gets color-and-image MToon.
                        if (!convertOthers) continue;
                        if (source.shader != null && source.shader.name == MToon10Meta.UnityShaderName) continue;
                        if (!others.TryGetValue(source, out var plain)) others.Add(source, plain = CreateMToonDefault(source, created));
                        materials[i] = plain;
                        changed = true;
                        fallbacks?.Add(ExportFallbackKind.NonLilToonMaterials, null, clone.transform, renderer.transform);
                        continue;
                    }
                    // Already invisible materials need no copy of their own.
                    var hide = offByDefault != null && !HiddenInFallback(source) && offByDefault(renderer, i);
                    var cache = hide ? hiddenConverted : converted;
                    if (!cache.TryGetValue(source, out var fallback))
                    {
                        try
                        {
                            var outlineScale = outlineScales != null && outlineScales.TryGetValue(source, out var scale) ? scale : 1f;
                            fallback = CreateMToonFallback(source, created, warnings, suppressSharedTextureEmission, textures, outlineMasks, outlineScale, matcapBakes, hide);
                        }
                        catch (Exception error) when (lenient && !(error is OperationCanceledException))
                        {
                            // One unreadable material must not cost the whole file.
                            fallback = CreateMToonDefault(source, created);
                            warnings?.Add(ExporterLocalization.T(MaterialApproximatedWarning) + source.name + " — " + error.Message);
                            fallbacks?.Add(ExportFallbackKind.MaterialApproximated, source.name, reason: error.Message);
                            if (hide) HideFallback(fallback);
                        }
                        if (hide)
                        {
                            // Expression bindings name materials; the copy must not take the shown one's.
                            usedNames = usedNames ?? new HashSet<string>(clone.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                                .Where(material => material != null).Select(material => material.name), StringComparer.Ordinal);
                            fallback.name = DeterministicNames.Unique(source.name + HiddenByDefaultSuffix, usedNames);
                            hiddenFallbacks?.Add(fallback);
                        }
                        cache.Add(source, fallback);
                    }
                    materials[i] = fallback;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
            if (others.Count > 0)
                warnings?.Add(ExporterLocalization.T(NonLilToonWarning) + string.Join(", ", others.Keys.Select(material => material.name).Distinct()));
            // A product whose material references are all broken has no shader
            // to report. Name the empty renderers instead of blaming lilToon.
            if (!lenient && !assigned && unassigned.Count > 0)
                throw new InvalidOperationException(MissingMaterialsError + string.Join(", ", unassigned.Take(5)) +
                    (unassigned.Count > 5 ? ", …" : ""));
            if (converted.Count == 0 && hiddenConverted.Count == 0 && others.Count == 0 && !lenient) throw new InvalidOperationException("選択したアバターに対応するlilToonマテリアルがありません。");
            // Materials no slot holds, which a slot curve sets, get a copy each
            // too; one that cannot be converted gets the MToon defaults rather
            // than cost the file.
            foreach (var source in unbound ?? Array.Empty<Material>())
            {
                if (source == null || converted.ContainsKey(source) || !LilToonMaterialReader.IsLilToon(source)) continue;
                Material fallback;
                try { fallback = CreateMToonFallback(source, created, warnings, suppressSharedTextureEmission, textures, outlineMasks, 1f, matcapBakes); }
                catch (Exception error) when (!(error is OperationCanceledException))
                {
                    fallback = CreateMToonDefault(source, created);
                    warnings?.Add(ExporterLocalization.T(MaterialApproximatedWarning) + source.name + " — " + error.Message);
                }
                converted.Add(source, fallback);
            }
            return converted;
        }

        internal const string HiddenByDefaultSuffix = "__VRVlog_HiddenByDefault";
        internal const string MissingMaterialsError = "表示中のメッシュにマテリアルが1つも割り当てられていないため、書き出せません。マテリアルの参照が切れている可能性があります。元のアバターでマテリアルを割り当ててください: ";
        internal const string StageOmittedWarning = "書き出しの一部を省略しました";
        internal const string MaterialApproximatedWarning = "変換できなかったマテリアルをMToonの既定値で書き出しました（色とメイン画像のみ）: ";
        internal const string NonLilToonWarning = "lilToon以外のマテリアルをMToonの既定値で書き出しました（色とメイン画像のみ）: ";

        static string MarkedProperty(Material material, UnityEngine.Rendering.ShaderPropertyFlags flag)
        {
            var shader = material.shader;
            for (var i = 0; shader != null && i < shader.GetPropertyCount(); i++)
                if ((shader.GetPropertyFlags(i) & flag) != 0) return shader.GetPropertyName(i);
            return null;
        }

        internal static Material CreateMToonDefault(Material source, List<Material> created)
        {
            var shader = Shader.Find(MToon10Meta.UnityShaderName);
            if (shader == null) throw new InvalidOperationException("UniVRMのMToon10シェーダーを利用できません。");
            var material = new Material(shader) { name = source.name };
            created.Add(material);
            // The properties the shader marks with [MainTexture]/[MainColor] come
            // first; an empty mark falls back to the common names, as the
            // substitution does.
            Texture2D main = null; string mainName = null;
            foreach (var name in new[] { MarkedProperty(source, UnityEngine.Rendering.ShaderPropertyFlags.MainTexture), "_MainTex", "_BaseMap" })
                if (name != null && source.HasProperty(name) && (main = source.GetTexture(name) as Texture2D) != null) { mainName = name; break; }
            var colorName = MarkedProperty(source, UnityEngine.Rendering.ShaderPropertyFlags.MainColor) ??
                (source.HasProperty("_Color") ? "_Color" : source.HasProperty("_BaseColor") ? "_BaseColor" : null);
            var color = colorName != null ? source.GetColor(colorName) : UnityEngine.Color.white;
            // Flat toon: the shade color equals the base color, so no shading band appears.
            var shaderName = source.shader != null ? source.shader.name : "";
            var cutout = shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("Clipping", StringComparison.OrdinalIgnoreCase) >= 0;
            var context = new MToon10Context(material)
            {
                AlphaMode = cutout ? MToon10AlphaMode.Cutout : MToon10AlphaMode.Opaque,
                AlphaCutoff = 0.5f,
                DoubleSidedMode = MToon10DoubleSidedMode.Off,
                BaseColorFactorSrgb = new UnityEngine.Color(color.r, color.g, color.b, 1f),
                BaseColorTexture = main,
                ShadeColorFactorSrgb = new UnityEngine.Color(color.r, color.g, color.b, 1f),
                ShadeColorTexture = main,
                OutlineWidthMode = MToon10OutlineMode.None,
            };
            if (main != null)
            {
                context.TextureScale = source.GetTextureScale(mainName);
                context.TextureOffset = source.GetTextureOffset(mainName);
            }
            context.Validate();
            return material;
        }

        // offByDefault: the slot is on a mesh an Expression Menu toggle hides
        // by default, which the app draws with lilToon. Its portable fallback
        // is invisible, as for HiddenInFallback, so viewers that read only
        // the standard VRM material do not show it over the default outfit.
        internal static Material CreateMToonFallback(Material source, List<Material> created, ICollection<string> warnings, bool suppressSharedTextureEmission = false, List<Texture2D> textures = null, IDictionary<Texture, Texture2D> outlineMasks = null, float outlineScale = 1f,
            MatcapApproximation.Bakes matcapBakes = null, bool offByDefault = false)
        {
            // Validate the full mobile subset before producing any fallback output.
            LilToonMaterialReader.Read(source, 0, (_, __) => 0, warnings, suppressSharedTextureEmission);
            var shader = Shader.Find(MToon10Meta.UnityShaderName);
            if (shader == null) throw new InvalidOperationException("UniVRMのMToon10シェーダーを利用できません。");
            var material = new Material(shader) { name = source.name };
            created.Add(material);
            var shadowEnabled = Enabled(source, "_UseShadow");
            var backlightEnabled = Enabled(source, "_UseBacklight");
            // A slot hidden only because its toggle is off by default draws
            // nothing in MToon either, so it carries no images: a copy shared
            // with a shown slot would otherwise add its own baked textures.
            var bare = offByDefault;
            var normalEnabled = !bare && EnabledOrTexture(source, "_UseBumpMap", "_BumpMap");
            var emissionEnabled = !bare && EnabledOrTexture(source, "_UseEmission", "_EmissionMap") &&
                !LilToonEmissionPolicy.IsSuppressed(source, suppressSharedTextureEmission);
            // Without a graphics device the mask, main-color tint and gradation
            // are not read: the emission keeps lilToon's own image and color.
            if (emissionEnabled && !GpuReadback.Available && LilToonEmissionPolicy.BakesOnGpu(source))
                warnings?.Add(source.name + ": GPUを使えないため、発光のマスク・色付け・グラデーションの焼き込みを省略しました。標準MToonの発光が元と違う場合があります。");
            var matcapAdditive = !bare && MatcapAdditive(source);
            var rimEnabled = Enabled(source, "_UseRim");
            var hidden = offByDefault || HiddenInFallback(source);
            var outlineEnabled = !hidden && LilToonMaterialReader.HasPortableOutline(source);
            var shadeTexture = bare ? null : ShadeTexture(source);
            // MToon cannot darken with its MatCap; normal and multiply MatCaps
            // are averaged into the main image (lilToon 2.3.4 lilGetMatCap).
            var baseTexture = bare ? null : (hidden ? null : MatcapApproximation.Darkened(source, textures, matcapBakes)) ?? Texture(source, "_MainTex");
            var parametricRim = FallbackColor(source, MaterialColorType.rimColor, suppressSharedTextureEmission);
            // MToon's rim image also scales its MatCap. Without a parametric rim
            // it carries the MatCap mask and main-color tint instead. A MatCap
            // mask goes in even when a rim or backlight is on: losing the mask
            // lights the whole mesh, while the rim only shrinks to the mask.
            var matcapWeight = hidden || !MatcapApproximation.Masked(source) && (rimEnabled || parametricRim.maxColorComponent > 0f)
                ? null : MatcapApproximation.Weight(source, textures, matcapBakes);
            var context = new MToon10Context(material)
            {
                AlphaMode = AlphaMode(source),
                AlphaCutoff = Float(source, "_Cutoff", 0.5f),
                // glTF/MToon cannot express front-face culling. Double-sided is
                // the safe portable approximation for lilToon's front/off modes.
                DoubleSidedMode = Float(source, "_Cull", 2f) == 2f ? MToon10DoubleSidedMode.Off : MToon10DoubleSidedMode.On,
                BaseColorFactorSrgb = FallbackColor(source, MaterialColorType.color, suppressSharedTextureEmission),
                BaseColorTexture = baseTexture,
                ShadeColorFactorSrgb = FallbackColor(source, MaterialColorType.shadeColor, suppressSharedTextureEmission),
                ShadingShiftFactor = shadowEnabled ? MobileMaterialMath.ShadowShift(Float(source, "_ShadowBorder", 0.5f), Float(source, "_ShadowBlur", 0.1f)) : 0f,
                ShadingToonyFactor = shadowEnabled ? MobileMaterialMath.ShadowToony(Float(source, "_ShadowBorder", 0.5f), Float(source, "_ShadowBlur", 0.1f)) : 0f,
                // An unset MToon shade texture is white, not the base image.
                ShadeColorTexture = shadowEnabled ? shadeTexture ?? baseTexture : baseTexture,
                NormalTexture = normalEnabled ? Texture(source, "_BumpMap") : null,
                NormalTextureScale = normalEnabled ? Float(source, "_BumpScale", 1f) : 0f,
                EmissiveFactorLinear = FallbackColor(source, MaterialColorType.emissionColor, suppressSharedTextureEmission),
                // MToon has no emission mask or main-color tint; bake them so a
                // small mask does not light the whole mesh (lilToon 2.3.4).
                EmissiveTexture = emissionEnabled ? EmissionMaskBaker.Create(source, textures) ?? Texture(source, "_EmissionMap") : null,
                MatcapColorFactorSrgb = FallbackColor(source, MaterialColorType.matcapColor, suppressSharedTextureEmission),
                MatcapTexture = matcapAdditive ? Texture(source, "_MatCapTex") : null,
                // MToon has no directional backlight. When lilToon rim light is
                // unused, its parametric rim is the closest portable fallback.
                ParametricRimColorFactorSrgb = parametricRim,
                ParametricRimFresnelPowerFactor = Mathf.Max(0f, rimEnabled
                    ? MobileMaterialMath.RimPower(Float(source, "_RimBorder", 0.5f), Float(source, "_RimFresnelPower", 1f))
                    : backlightEnabled ? Float(source, "_BacklightDirectivity", 5f) : 1f),
                ParametricRimLiftFactor = 0f,
                RimLightingMixFactor = Mathf.Clamp01(rimEnabled ? Float(source, "_RimEnableLighting", 1f) :
                    matcapAdditive ? Float(source, "_MatCapEnableLighting", 1f) : 1f),
                RimMultiplyTexture = matcapWeight ?? (rimEnabled && !bare ? Texture(source, "_RimColorTex") : null),
                OutlineWidthMode = outlineEnabled ? MToon10OutlineMode.World : MToon10OutlineMode.None,
                // lilToon stores this UI value in centimetre-like units and
                // multiplies it by 0.01 in the outline vertex shader. MToon10
                // world-coordinate width is already expressed in metres, along a
                // normalized normal, so it also takes the scale lilToon drew with.
                OutlineWidthFactor = Mathf.Max(0f, Float(source, "_OutlineWidth", 0f)) * 0.01f * outlineScale,
                // lilToon's _OutlineTex colors the outline; MToon's texture is
                // a green-channel width mask, so they are not interchangeable.
                OutlineWidthMultiplyTexture = outlineEnabled ? OutlineMaskTexture.Create(Texture(source, "_OutlineWidthMask"), textures, outlineMasks) : null,
                OutlineColorFactorSrgb = FallbackColor(source, MaterialColorType.outlineColor, suppressSharedTextureEmission),
                // lilToon's _OutlineEnableLighting (default 1) only lets scene light
                // tint the outline; MToon's mix multiplies it by the lit albedo,
                // which turns the outline nearly black. Keep the authored color.
                OutlineLightingMixFactor = 0f,
            };
            if (source.HasProperty("_MainTex"))
            {
                // lilToon 2.3.4 also samples its NoScaleOffset width mask with
                // uvMain (_MainTex_ST), not a separate _OutlineWidthMask_ST.
                context.TextureScale = source.GetTextureScale("_MainTex");
                context.TextureOffset = source.GetTextureOffset("_MainTex");
            }
            // lilToon's transparent shaders write depth by default (_ZWrite 1),
            // so a mesh hides its own far side. MToon blends without depth
            // unless TransparentWithZWrite is on.
            if (context.AlphaMode == MToon10AlphaMode.Transparent && Float(source, "_ZWrite", 0f) > 0.5f)
                context.TransparentWithZWriteMode = MToon10TransparentWithZWriteMode.On;
            context.Validate();
            // MToon has no stencil, so FakeShadow would cover the whole mesh
            // it shares geometry with, and a ColorMask 0 stencil writer would
            // draw a shell it never draws. Keep its slot (the lilToon extension
            // still references it) but make the portable fallback invisible:
            // FallbackColor gives alpha 0, which MToon blending clips.
            if (hidden) HideFallback(material);
            return material;
        }

        // Alpha 0, Transparent without depth: MToon draws nothing.
        static void HideFallback(Material material)
        {
            var context = new MToon10Context(material)
            {
                AlphaMode = MToon10AlphaMode.Transparent,
                TransparentWithZWriteMode = MToon10TransparentWithZWriteMode.Off,
                OutlineWidthMode = MToon10OutlineMode.None,
            };
            var color = context.BaseColorFactorSrgb;
            context.BaseColorFactorSrgb = new UnityEngine.Color(color.r, color.g, color.b, 0f);
            context.Validate();
        }

        // Materials that MToon cannot draw the way lilToon does; their portable
        // fallback is invisible.
        static bool HiddenInFallback(Material source) =>
            LilToonMaterialReader.IsFakeShadow(source) || LilToonMaterialReader.DrawsNoColor(source);

        // This is shared by the actual fallback and UE endpoint validation;
        // the latter must compare against this proxy rather than guessed lilToon
        // property names or the serialized linear glTF color values.
        internal static Color FallbackColor(Material source, MaterialColorType type, bool suppressSharedTextureEmission = false)
        {
            switch (type)
            {
                case MaterialColorType.color:
                    var color = Color(source, "_Color", UnityEngine.Color.white);
                    if (HiddenInFallback(source)) color.a = 0f;
                    return color;
                case MaterialColorType.shadeColor:
                    if (!Enabled(source, "_UseShadow")) return Color(source, "_Color", UnityEngine.Color.white);
                    var shade = MobileMaterialMath.Shadow2ndShade(Color(source, "_ShadowColor", UnityEngine.Color.gray), Color(source, "_Shadow2ndColor", UnityEngine.Color.clear),
                        Float(source, "_ShadowBorder", 0.5f), Float(source, "_Shadow2ndBorder", 0.15f));
                    // The shade image is the main image unless a shadow color
                    // texture replaces it; only then is the main color not a factor.
                    return ShadeTexture(source) == null
                        ? MobileMaterialMath.MultipliedShadeColor(Color(source, "_Color", UnityEngine.Color.white), shade, Float(source, "_ShadowStrength", 1f))
                        : MobileMaterialMath.ShadeColor(Color(source, "_Color", UnityEngine.Color.white), shade, Float(source, "_ShadowStrength", 1f));
                // lilToon 2.3.4 scales emission by lerp(1, invLighting, _EmissionFluorescence),
                // and invLighting is 0 under normal light. MToon emission is not
                // light-dependent, so use that lit-scene value: 1 - fluorescence.
                case MaterialColorType.emissionColor: return EnabledOrTexture(source, "_UseEmission", "_EmissionMap") && !LilToonEmissionPolicy.IsSuppressed(source, suppressSharedTextureEmission)
                    ? Color(source, "_EmissionColor", UnityEngine.Color.black).linear * Mathf.Clamp01(Float(source, "_EmissionBlend", 1f))
                        * (1f - Mathf.Clamp01(Float(source, "_EmissionFluorescence", 0f))) * LilToonEmissionPolicy.GradientFactor(source) : UnityEngine.Color.black;
                case MaterialColorType.matcapColor: return MatcapAdditive(source)
                    ? MobileMaterialMath.MatcapColor(Color(source, "_MatCapColor", UnityEngine.Color.white), Float(source, "_MatCapBlend", 1f)) : UnityEngine.Color.black;
                case MaterialColorType.rimColor: return Enabled(source, "_UseRim")
                    ? MobileMaterialMath.MatcapColor(Color(source, "_RimColor", UnityEngine.Color.black), 1f)
                    // lilToon 2.x scales backlight by its color alpha, like the rim above.
                    : Enabled(source, "_UseBacklight")
                        ? MobileMaterialMath.MatcapColor(Color(source, "_BacklightColor", UnityEngine.Color.black), 1f) : UnityEngine.Color.black;
                case MaterialColorType.outlineColor: return Color(source, "_OutlineColor", UnityEngine.Color.black);
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        private static MToon10AlphaMode AlphaMode(Material material)
        {
            var shaderName = material.shader != null ? material.shader.name : "";
            if (shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0) return MToon10AlphaMode.Cutout;
            if (shaderName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("Refraction", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("Gem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("Fur", StringComparison.OrdinalIgnoreCase) >= 0) return MToon10AlphaMode.Transparent;
            var mode = Mathf.RoundToInt(Float(material, "_TransparentMode", 0f));
            return mode == 1 ? MToon10AlphaMode.Cutout : mode == 2 ? MToon10AlphaMode.Transparent : MToon10AlphaMode.Opaque;
        }

        private static Color Color(Material material, string property, Color fallback) => material.HasProperty(property) ? material.GetColor(property) : fallback;
        private static Texture Texture(Material material, string property) => material.HasProperty(property) ? material.GetTexture(property) : null;
        private static Texture ShadeTexture(Material material)
        {
            var texture = Texture(material, "_ShadowColorTex");
            return texture == Texture2D.whiteTexture ? null : texture;
        }
        private static bool EnabledOrTexture(Material material, string enableProperty, string textureProperty) =>
            material.HasProperty(enableProperty) ? Enabled(material, enableProperty) : Texture(material, textureProperty) != null;

        // MToon adds its MatCap. lilToon's multiply mode (3) darkens instead,
        // so adding it would brighten the surface; such a MatCap is omitted.
        private static bool MatcapAdditive(Material material) =>
            Enabled(material, "_UseMatCap") &&
            Mathf.RoundToInt(Float(material, "_MatCapBlendMode", 1f)) != 3;
    }
}
