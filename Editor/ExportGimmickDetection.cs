using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    public sealed class ExportGimmickOptions
    {
        public bool AutoExclude = true;
        public IEnumerable<GameObject> IncludedObjects = Array.Empty<GameObject>();
        // Components of Component findings to keep. Including their object
        // instead would keep everything below it (for the root, every gimmick).
        public IEnumerable<Component> IncludedComponents = Array.Empty<Component>();
    }

    // Component removes only the listed components from the export copy.
    internal enum GimmickExclusionUnit { Review, Renderer, Hierarchy, Component }

    internal sealed class ExportGimmickFinding
    {
        internal GameObject Target;
        internal Renderer Renderer;
        internal GimmickExclusionUnit Unit;
        internal string Reason;
        // Set for findings of a table rule (ExportGimmickRules).
        internal string RuleId;
        // "prefab" when the object comes from a listed prefab, else "structure".
        internal string Evidence;
        // Findings of one rule match share it. Keeping one member keeps all.
        internal GameObject Group;
        internal Component[] Components = Array.Empty<Component>();
    }

    // Author-declared fallback behavior and the rules in ExportGimmickRules
    // (component types, configured values, render texture loops) are evidence;
    // names, colors, primitive shapes and arbitrary scripts are not.
    internal static class ExportGimmickDetection
    {
        const string NadeControllerGuid = "e285f7b13023d4744948a36807877425";
        static readonly HashSet<string> PortableShaders = new HashSet<string>(StringComparer.Ordinal)
        {
            "Standard", "Standard (Specular setup)", "VRM/MToon", "VRM10/MToon10",
            "UniGLTF/UniUnlit", "Unlit/Color", "Unlit/Texture", "Unlit/Transparent",
            "Unlit/Transparent Cutout", "VRM/UnlitTexture", "VRM/UnlitCutout",
            "VRM/UnlitTransparent", "VRM/UnlitTransparentZWrite",
            // The exporter's own UniVRM copy (ForeignUniVrm) under its renamed shaders.
            "Hidden/VRVlog/LilToonExporter/Vendor/MToon10", "Hidden/VRVlog/LilToonExporter/Vendor/MToon10 URP", "Hidden/VRVlog/LilToonExporter/Vendor/UniUnlit"
        };

        internal static bool Portable(Material material) => material != null && material.shader != null &&
            (LilToonMaterialReader.IsLilToon(material) || PortableShaders.Contains(material.shader.name));

        internal static bool HiddenFallback(Material material) => material != null && material.shader != null &&
            !Portable(material) && string.Equals(material.GetTag("VRCFallback", true, "").Trim(), "Hidden", StringComparison.OrdinalIgnoreCase);

        // avatarRoot: activity is judged inside the avatar (see ExportRendererSelection.ActiveUnder).
        internal static ExportGimmickFinding Inspect(Renderer renderer, Transform avatarRoot = null)
        {
            if (renderer == null || !renderer.enabled || !ExportRendererSelection.ActiveUnder(renderer.gameObject, avatarRoot)) return null;
            // Other renderer types have their own export semantics.
            var skin = renderer as SkinnedMeshRenderer;
            if (skin == null && !(renderer is MeshRenderer)) return null;
            var mesh = skin != null ? skin.sharedMesh : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            // Without its mesh asset it draws nothing to judge. A build pass may still make its mesh,
            // so the export reports the part only if it is still missing on the final copy
            // (UniVrmOneClickExporter.DisableEmptyMeshRenderers).
            if (mesh == null) return null;
            var materials = renderer.sharedMaterials;
            var finding = new ExportGimmickFinding { Target = renderer.gameObject, Renderer = renderer };
            if (mesh.subMeshCount == 0 || materials.Length < mesh.subMeshCount ||
                materials.Length == 0 || materials.Any(m => m == null || m.shader == null))
                finding.Reason = "メッシュまたはマテリアルが不足しているため自動判定できません。";
            else if (materials.All(Portable)) return null;
            else if (materials.All(HiddenFallback))
            {
                finding.Unit = GimmickExclusionUnit.Renderer;
                finding.Reason = "未対応シェーダーに、代替表示では隠す指定があります（VRCFallback=Hidden）。";
            }
            else finding.Reason = materials.Any(HiddenFallback)
                ? "通常のマテリアルと補助演出が混在しているため、そのまま含めます。"
                : "未対応シェーダーですが、非表示の指定がないため、そのまま含めます。";
            return finding;
        }

        internal static List<ExportGimmickFinding> Analyze(GameObject source, Func<Transform, bool> manuallyExcluded = null) =>
            Analyze(source, ExportGimmickRules.All, manuallyExcluded);

        internal static List<ExportGimmickFinding> Analyze(GameObject source, IEnumerable<ExportGimmickRule> rules, Func<Transform, bool> manuallyExcluded)
        {
            var result = new List<ExportGimmickFinding>();
            if (source == null) return result;
            bool Excluded(Transform t) => manuallyExcluded?.Invoke(t) == true;
            foreach (var renderer in source.GetComponentsInChildren<Renderer>(true))
            {
                if (Excluded(renderer.transform)) continue;
                var finding = Inspect(renderer, source.transform);
                if (finding != null) result.Add(finding);
            }
            var matched = new List<ExportGimmickFinding>();
            var claimed = new List<Transform>();
            bool Claimed(Transform t) => claimed.Any(root => t == root || t.IsChildOf(root));
            foreach (var rule in rules)
                foreach (var candidate in Candidates(source, rule, Excluded))
                {
                    // A structure around a claimed gimmick is that gimmick's
                    // container (an outfit or prop group), not a second gimmick.
                    if (Claimed(candidate) || !rule.Anchored && claimed.Any(root => root.IsChildOf(candidate))) continue;
                    var findings = Findings(source, rule, candidate, Excluded, Claimed);
                    claimed.AddRange(findings.Where(f => f.Unit != GimmickExclusionUnit.Component).Select(f => f.Target.transform));
                    matched.AddRange(findings);
                }
            StructuralFindings(source, matched, Excluded);
            result.InsertRange(0, matched);
            return result;
        }

        internal const string PlatformFilterReason = "Modular AvatarのPlatform Filterで、VRM向けの書き出しから外す指定があります。";
        internal const string PlatformFilterMixedReason = "Platform Filterで含める指定と外す指定が混在しているため残します。";
        internal const string PlatformFilterUnreadableReason = "Platform Filterの設定を読めないため残します。";
        internal const string VrChatOnlyReason = "VRChatの中でだけ動く仕組み（カメラ・音・パーティクル等）を持つギミックです。";
        internal const string VrChatOnlyUncertainReason = "メッシュまたはマテリアルが不足しているため、VRChat専用のギミックか判定できず残します。";
        internal const string VrChatOnlyNoEvidenceReason = "VRChatの中でだけ動く仕組みが見つからないため、自動では外さずに残します。";
        // MA's platform for builds that target no particular platform.
        const string GenericPlatform = "nadena.dev.ndmf.generic";
        static readonly string[] StructuralEntryTypes = { ExportGimmickRules.MergeAnimator, ExportGimmickRules.MenuInstaller };
        static readonly string[] BoundTypes = { ExportGimmickRules.MergeArmature, ExportGimmickRules.MeshSettings };
        static readonly string[] ContactTypes = { ExportGimmickRules.ContactReceiver, ExportGimmickRules.ContactSender };
        static readonly HashSet<string> ToonShaders = new HashSet<string>(StringComparer.Ordinal) { "VRM/MToon", "VRM10/MToon10", "Hidden/VRVlog/LilToonExporter/Vendor/MToon10", "Hidden/VRVlog/LilToonExporter/Vendor/MToon10 URP" };

        // Gimmicks of any author, found without a table entry. They may hold
        // what a table rule claimed; a removed one replaces the findings inside
        // it. The author's Platform Filter comes first, then the structure.
        static void StructuralFindings(GameObject source, List<ExportGimmickFinding> matched, Func<Transform, bool> excluded)
        {
            var reviewed = new List<Transform>();
            bool Within(Transform t, Transform root) => t == root || t.IsChildOf(root);
            bool Skipped(Transform t) => reviewed.Any(root => Within(t, root)) ||
                matched.Any(f => f.Unit == GimmickExclusionUnit.Hierarchy && Within(t, f.Target.transform));
            void Add(Transform root, string ruleId, string reason, string review)
            {
                review ??= SharedUnsafeReason(source, root, excluded, _ => false);
                if (review == null) matched.RemoveAll(f => f.Unit != GimmickExclusionUnit.Component && Within(f.Target.transform, root));
                else reviewed.Add(root);
                matched.Add(new ExportGimmickFinding
                {
                    Target = root.gameObject,
                    Unit = review == null ? GimmickExclusionUnit.Hierarchy : GimmickExclusionUnit.Review,
                    Reason = review ?? reason,
                    RuleId = ruleId,
                    Evidence = "structure",
                    Group = root.gameObject
                });
            }
            // MA removes these objects for the platform it builds for. The
            // export's build runs for VRChat, so the VRM's own platform
            // (generic) is applied here, per object as MA groups them.
            foreach (var filters in source.GetComponentsInChildren<Component>(true)
                         .Where(c => c != null && c.GetType().FullName == ExportGimmickRules.PlatformFilterType)
                         .GroupBy(c => c.transform).OrderBy(group => Depth(group.Key)).ToArray())
            {
                var target = filters.Key;
                if (target == source.transform || excluded(target) || Skipped(target)) continue;
                var included = new List<string>();
                var excludedPlatforms = new List<string>();
                var readable = true;
                foreach (var filter in filters)
                {
                    using var serialized = new SerializedObject(filter);
                    var platform = serialized.FindProperty("m_platform");
                    var exclude = serialized.FindProperty("m_excludePlatform");
                    if (platform == null || exclude == null || platform.propertyType != SerializedPropertyType.String ||
                        exclude.propertyType != SerializedPropertyType.Boolean) { readable = false; break; }
                    (exclude.boolValue ? excludedPlatforms : included).Add(platform.stringValue);
                }
                if (!readable) Add(target, ExportGimmickRules.PlatformFilter, null, PlatformFilterUnreadableReason);
                else if (included.Count > 0 && excludedPlatforms.Count > 0) Add(target, ExportGimmickRules.PlatformFilter, null, PlatformFilterMixedReason);
                else if (included.Count > 0 ? !included.Contains(GenericPlatform) : excludedPlatforms.Contains(GenericPlatform))
                    Add(target, ExportGimmickRules.PlatformFilter, PlatformFilterReason, null);
            }
            foreach (var (tool, ruleId, reason) in PoseTools(source, excluded))
                if (!Skipped(tool)) Add(tool, ruleId, reason, null);
            foreach (var candidate in source.GetComponentsInChildren<Transform>(true)
                         .Where(t => t != source.transform && !excluded(t) && t.GetComponents<Component>().Any(c => IsType(c, StructuralEntryTypes)))
                         .OrderBy(Depth).ToArray())
            {
                if (Skipped(candidate)) continue;
                var none = new Dictionary<UnityEngine.Object, bool>();
                if (Shown(candidate.gameObject, source.transform, none) && VrChatOnly(source, candidate, excluded, none, out var review))
                {
                    Add(candidate, ExportGimmickRules.VrChatOnlyStructure, VrChatOnlyReason, review);
                    continue;
                }
                // Hidden until an animator merged from the object itself shows
                // it in one clip. A prop with its own toggle stays and exports
                // as a toggle; one with a camera leaves, as it does when shown.
                if (!candidate.GetComponentsInChildren<Camera>(true).Any(c => !excluded(c.transform))) continue;
                foreach (var clipState in ClipStates(source.transform, candidate))
                    if (Shown(candidate.gameObject, source.transform, clipState) &&
                        VrChatOnly(source, candidate, excluded, clipState, out review) && review == null)
                    {
                        Add(candidate, ExportGimmickRules.VrChatOnlyStructure, VrChatOnlyReason, null);
                        break;
                    }
            }
        }

        // Every object up to the avatar is on, now or in the clip's state.
        static bool Shown(GameObject target, Transform avatarRoot, Dictionary<UnityEngine.Object, bool> clipState)
        {
            for (var t = target.transform; t != null && t != avatarRoot; t = t.parent)
                if (!On(t.gameObject, t.gameObject.activeSelf, clipState)) return false;
            return true;
        }

        static bool On(UnityEngine.Object target, bool now, Dictionary<UnityEngine.Object, bool> clipState) =>
            clipState.TryGetValue(target, out var on) ? on : now;

        // For each clip of the animators merged from the candidate itself that
        // turns something on, the on or off it holds the objects and renderers
        // inside the candidate at, and the parents it hides, with paths
        // resolved the way MA reads them.
        // A clip whose value changes over time is skipped: what shows together
        // is unknown. An animator further down may belong to another gimmick
        // in the same folder.
        static IEnumerable<Dictionary<UnityEngine.Object, bool>> ClipStates(Transform avatarRoot, Transform candidate)
        {
            foreach (var merge in candidate.GetComponents<Component>()
                         .Where(c => c != null && IsType(c, new[] { ExportGimmickRules.MergeAnimator })))
            {
                using var serialized = new SerializedObject(merge);
                var controller = serialized.FindProperty("animator")?.objectReferenceValue;
                var relative = (serialized.FindProperty("pathMode")?.intValue ?? 0) == 0;
                var reference = serialized.FindProperty("relativePathRoot.targetObject")?.objectReferenceValue as GameObject;
                var referencePath = serialized.FindProperty("relativePathRoot.referencePath")?.stringValue;
                // AvatarObjectReference.Get, falling back to the component.
                var root = !relative ? avatarRoot : string.IsNullOrEmpty(referencePath) ? null :
                    reference != null && reference.transform.IsChildOf(avatarRoot) ? reference.transform :
                    referencePath == "$$$AVATAR_ROOT$$$" ? avatarRoot : avatarRoot.Find(referencePath);
                if (root == null) root = merge.transform;
                foreach (var clip in Clips(controller).Distinct())
                {
                    var found = new Dictionary<UnityEngine.Object, bool>();
                    var steady = true;
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        var active = binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive";
                        if (!active && !(typeof(Renderer).IsAssignableFrom(binding.type) && binding.propertyName == "m_Enabled")) continue;
                        var target = string.IsNullOrEmpty(binding.path) ? root : root.Find(binding.path);
                        if (target == null || target == avatarRoot) continue;
                        var inside = target.IsChildOf(candidate);
                        if (!inside && !candidate.IsChildOf(target)) continue;
                        var keys = AnimationUtility.GetEditorCurve(clip, binding)?.keys;
                        if (keys == null || keys.Length == 0) continue;
                        var on = keys[0].value > 0.5f;
                        if (keys.Any(key => key.value > 0.5f != on)) { steady = false; break; }
                        // A parent the clip hides hides the candidate; one it shows is not counted.
                        if (!inside && on) continue;
                        if (active) found[target.gameObject] = on;
                        else if (target.TryGetComponent(binding.type, out var renderer)) found[renderer] = on;
                    }
                    if (steady && found.ContainsValue(true)) yield return found;
                }
            }
        }

        static IEnumerable<AnimationClip> Clips(UnityEngine.Object value) => value switch
        {
            AnimationClip clip => new[] { clip },
            // Each original clip plays unless it is overridden.
            AnimatorOverrideController overrides => PlayedClips(overrides),
            UnityEditor.Animations.AnimatorController controller => controller.layers.SelectMany(layer =>
                States(layer.stateMachine).Select(state => state.motion).Concat(
                    layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < controller.layers.Length
                        ? States(controller.layers[layer.syncedLayerIndex].stateMachine).Select(layer.GetOverrideMotion)
                        : Enumerable.Empty<Motion>())).SelectMany(Clips),
            UnityEditor.Animations.BlendTree tree => tree.children.SelectMany(child => Clips(child.motion)),
            _ => Enumerable.Empty<AnimationClip>()
        };

        internal const string PoseMotionReason = "体の姿勢を動かすポーズ用のアニメーションを持つ仕組みです。ポーズはアプリで付けます。";
        internal const string SkeletonTakeoverReason = "書き出しの前の処理で体の骨を別の場所へ付け替える仕組みです。VRMで体の骨の親子が崩れ、ポーズが付かなくなります。";
        // The trunk and legs. Hands, fingers, the head and the face also move
        // in gestures, expressions, held items and head tracking.
        static readonly HumanBodyBones[] TrunkAndLegs =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes
        };
        static HashSet<string> bodyMuscles;

        // Pose tools replace the pose the app gives the avatar. Two kinds are
        // found by what they do, without names: one plays motions of the trunk
        // or legs (a sitting pose), the other fixes an object in the world and
        // hangs the hips from it, so the build moves the skeleton out of its
        // humanoid order. Each is removed as the tool's whole hierarchy.
        static List<(Transform Root, string RuleId, string Reason)> PoseTools(GameObject source, Func<Transform, bool> excluded)
        {
            var found = new List<(Transform Root, string RuleId, string Reason)>();
            bool Known(Transform root) => found.Any(f => root == f.Root || root.IsChildOf(f.Root) || f.Root.IsChildOf(root));
            var components = source.GetComponentsInChildren<Component>(true)
                .Where(c => c != null && c.transform != source.transform && !excluded(c.transform)).ToArray();
            var animator = source.GetComponent<Animator>();
            var hips = animator != null && animator.isHuman ? HumanoidBones.Resolve(animator, HumanBodyBones.Hips) : null;
            // An outfit worn on the body: a skinned mesh using a bone outside the
            // part, or an outfit's Merge Armature.
            bool Outfit(Transform part) =>
                part.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(skin => !excluded(skin.transform) && skin.bones.Any(bone => bone != null && !bone.IsChildOf(part))) ||
                part.GetComponentsInChildren<Component>(true).Any(c => c != null && !excluded(c.transform) && IsType(c, new[] { ExportGimmickRules.MergeArmature }));
            var proxies = components.Where(c => IsType(c, new[] { ExportGimmickRules.BoneProxy }) && FollowsHips(c, hips)).ToArray();
            // The part holding a fixed object and its nearest hips proxy, as the
            // prefab it belongs to.
            Transform Part(Transform root, Component fixedObject)
            {
                var part = proxies.Where(c => c.transform.IsChildOf(root)).Select(c =>
                {
                    var t = fixedObject.transform;
                    while (t != root && !c.transform.IsChildOf(t)) t = t.parent;
                    return t;
                }).OrderByDescending(Depth).First();
                for (var t = part; t != root; t = t.parent)
                    if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)) return t;
                return part;
            }
            foreach (var group in components.Where(c => IsType(c, new[] { ExportGimmickRules.WorldFixedObject }))
                         .Select(c => (Root: ToolRoot(source.transform, c.transform), FixedObject: c))
                         .Where(t => t.Root != null && proxies.Any(c => c.transform.IsChildOf(t.Root)))
                         .GroupBy(t => t.Root).OrderBy(g => Depth(g.Key)))
            {
                var root = group.Key;
                if (Known(root)) continue;
                // A root that also holds an outfit keeps it when every tool in it
                // comes apart from the outfit; otherwise the root goes as before.
                var parts = Outfit(root) ? group.Select(t => Part(root, t.FixedObject)).Distinct().ToList() : null;
                if (parts == null || parts.Any(part => part == root || Outfit(part) || SharedUnsafeReason(source, part, excluded, _ => false) != null))
                    parts = new List<Transform> { root };
                foreach (var part in parts.OrderBy(Depth))
                    if (!Known(part)) found.Add((part, ExportGimmickRules.SkeletonTakeover, SkeletonTakeoverReason));
            }
            var motions = new Dictionary<UnityEngine.Object, bool>();
            var bound = new Dictionary<Transform, bool>();
            // Bound to the body: an outfit, whatever its animator does. Asked once
            // per root and before the motions, so an outfit's components are not read.
            bool Bound(Transform root)
            {
                if (!bound.TryGetValue(root, out var value))
                    bound[root] = value = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(skin => !excluded(skin.transform) && skin.bones.Length > 0) ||
                        root.GetComponentsInChildren<Component>(true).Any(c => IsType(c, BoundTypes));
                return value;
            }
            foreach (var component in components.OfType<MonoBehaviour>())
            {
                var root = ToolRoot(source.transform, component.transform);
                // A component on a bone gives the skeleton as its root, which is never a tool.
                if (root == null || Known(root) || hips != null && hips.IsChildOf(root) || Bound(root) || !PlaysBodyPose(component, motions)) continue;
                found.Add((root, ExportGimmickRules.PoseMotion, PoseMotionReason));
            }
            return found;
        }

        // The outermost prefab instance below the avatar root holds the whole
        // tool; without one, the child of the avatar root that holds it.
        static Transform ToolRoot(Transform source, Transform at)
        {
            Transform instance = null, child = null;
            for (var t = at; t != null; t = t.parent)
            {
                if (t == source) return instance ?? child;
                child = t;
                if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject)) instance = t;
            }
            return null;
        }

        static bool FollowsHips(Component proxy, Transform hips)
        {
            using (var serialized = new SerializedObject(proxy))
            {
                var bone = serialized.FindProperty("boneReference");
                var path = serialized.FindProperty("subPath");
                if (bone != null && (bone.propertyType == SerializedPropertyType.Enum || bone.propertyType == SerializedPropertyType.Integer) &&
                    bone.intValue == (int)HumanBodyBones.Hips && string.IsNullOrEmpty(path?.stringValue)) return true;
            }
            if (hips == null) return false;
            try { return NdmfExportPreparation.FollowingTarget(proxy) == hips; }
            catch (Exception) { return false; }
        }

        // The pose library's settings are read by pose import and removed from
        // the copy before the build (PoseExportSession). VRChat's own components
        // (the descriptor, stations) hold the avatar's sitting and locomotion.
        static bool PlaysBodyPose(Component component, Dictionary<UnityEngine.Object, bool> motions)
        {
            var type = component.GetType();
            if (type.FullName == PoseExportSession.AplType ||
                type.Namespace != null && (type.Namespace == "VRC" || type.Namespace.StartsWith("VRC.", StringComparison.Ordinal))) return false;
            using var serialized = new SerializedObject(component);
            var property = serialized.GetIterator();
            while (property.Next(true))
                if (property.propertyType == SerializedPropertyType.ObjectReference && MovesBody(property.objectReferenceValue, motions)) return true;
            return false;
        }

        static bool MovesBody(UnityEngine.Object value, Dictionary<UnityEngine.Object, bool> motions)
        {
            if (value == null) return false;
            if (motions.TryGetValue(value, out var known)) return known;
            motions[value] = false;
            bodyMuscles ??= new HashSet<string>(Enumerable.Range(0, HumanTrait.MuscleCount)
                .Where(i => TrunkAndLegs.Contains((HumanBodyBones)HumanTrait.BoneFromMuscle(i))).Select(i => HumanTrait.MuscleName[i]), StringComparer.Ordinal);
            var moves = value switch
            {
                AnimationClip clip => AnimationUtility.GetCurveBindings(clip).Any(b => b.type == typeof(Animator) && bodyMuscles.Contains(b.propertyName)),
                // Walk the states instead of reading animationClips, which logs
                // an error for every blend tree parameter the controller lacks.
                AnimatorOverrideController overrides => MovesBody(overrides.runtimeAnimatorController, motions) || OverrideClips(overrides).Any(clip => MovesBody(clip, motions)),
                UnityEditor.Animations.AnimatorController controller => LayersMoveBody(controller.layers, motions),
                UnityEditor.Animations.AnimatorStateMachine machine => machine.states.Any(child => MovesBody(child.state != null ? child.state.motion : null, motions)) ||
                    machine.stateMachines.Any(child => MovesBody(child.stateMachine, motions)),
                UnityEditor.Animations.BlendTree tree => tree.children.Any(child => MovesBody(child.motion, motions)),
                _ => false
            };
            return motions[value] = moves;
        }

        // A synced layer reuses another layer's states with its own motions.
        static bool LayersMoveBody(UnityEditor.Animations.AnimatorControllerLayer[] layers, Dictionary<UnityEngine.Object, bool> motions) =>
            layers.Any(layer => MovesBody(layer.stateMachine, motions) ||
                layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < layers.Length &&
                States(layers[layer.syncedLayerIndex].stateMachine).Any(state => MovesBody(layer.GetOverrideMotion(state), motions)));

        static IEnumerable<AnimationClip> PlayedClips(AnimatorOverrideController overrides)
        {
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            overrides.GetOverrides(pairs);
            return pairs.Select(pair => pair.Value != null ? pair.Value : pair.Key).Where(clip => clip != null);
        }

        static IEnumerable<AnimationClip> OverrideClips(AnimatorOverrideController overrides)
        {
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            overrides.GetOverrides(pairs);
            return pairs.Select(pair => pair.Value).Where(clip => clip != null);
        }

        static IEnumerable<UnityEditor.Animations.AnimatorState> States(UnityEditor.Animations.AnimatorStateMachine machine) => machine == null
            ? Enumerable.Empty<UnityEditor.Animations.AnimatorState>()
            : machine.states.Select(child => child.state).Where(state => state != null).Concat(machine.stateMachines.SelectMany(child => States(child.stateMachine)));

        static int Depth(Transform t)
        {
            var depth = 0;
            for (var at = t; at != null; at = at.parent) depth++;
            return depth;
        }

        // A menu or animator entry with its own shown mesh that is neither
        // bound to the body nor drawn like it. review is null when VRChat-only
        // parts (camera, sound, particles, contacts, constraints) prove it.
        static bool VrChatOnly(GameObject source, Transform candidate, Func<Transform, bool> excluded, Dictionary<UnityEngine.Object, bool> clipState, out string review)
        {
            review = null;
            bool Inside(Transform t) => t == candidate || t.IsChildOf(candidate);
            Mesh MeshOf(Renderer r) => r is SkinnedMeshRenderer skin ? skin.sharedMesh :
                r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            var renderers = candidate.GetComponentsInChildren<Renderer>(true).Where(r => !excluded(r.transform)).ToArray();
            var meshes = renderers.Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).ToArray();
            // Without a mesh it is settings: expression and pose import read them.
            if (!meshes.Any(r => On(r, r.enabled, clipState) && MeshOf(r) != null && Shown(r.gameObject, source.transform, clipState))) return false;
            // Bound to the body: an outfit, whatever its menu does.
            var components = candidate.GetComponentsInChildren<Component>(true).Where(c => c != null && !excluded(c.transform)).ToArray();
            if (meshes.OfType<SkinnedMeshRenderer>().Any(skin => skin.bones.Length > 0) || components.Any(c => IsType(c, BoundTypes))) return false;
            // Drawn like the body: a prop of the avatar (a plush, a hand item).
            var bodyShaders = new HashSet<Shader>(source.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(skin => skin.bones.Length > 0 && !Inside(skin.transform)).SelectMany(skin => skin.sharedMaterials)
                .Where(m => m != null && m.shader != null).Select(m => m.shader));
            bool Toon(Material m) => m != null && m.shader != null &&
                (UnsupportedShaderSubstitution.LooksLikeLilToon(m) || ToonShaders.Contains(m.shader.name) || bodyShaders.Contains(m.shader));
            if (renderers.Any(r => r.sharedMaterials.Any(Toon))) return false;
            if (meshes.Any(r => MeshOf(r) == null || r.sharedMaterials.Length == 0 || r.sharedMaterials.Any(m => m == null || m.shader == null)))
                review = VrChatOnlyUncertainReason;
            else if (!components.Any(RuntimeOnly)) review = VrChatOnlyNoEvidenceReason;
            return true;
        }

        static bool RuntimeOnly(Component c)
        {
            if (c is Camera || c is AudioSource || c is ParticleSystem || c is Light || c is UnityEngine.Animations.IConstraint || IsType(c, ContactTypes)) return true;
            var type = c.GetType();
            return type.Namespace != null && (type.Namespace == "VRC" || type.Namespace.StartsWith("VRC.", StringComparison.Ordinal)) &&
                type.Name.EndsWith("Constraint", StringComparison.Ordinal);
        }

        internal static bool Kept(Transform target, IEnumerable<GameObject> included) => target != null &&
            (included ?? Array.Empty<GameObject>()).Any(go => go != null && (target == go.transform || target.IsChildOf(go.transform)));

        internal static IEnumerable<GameObject> AutomaticRoots(IEnumerable<ExportGimmickFinding> findings, ExportGimmickOptions options) =>
            Automatic(findings, options).Where(f => f.Unit == GimmickExclusionUnit.Hierarchy).Select(f => f.Target).ToArray();

        // Components removed from the export copy before the build tools run.
        internal static IEnumerable<ExportGimmickFinding> AutomaticComponents(IEnumerable<ExportGimmickFinding> findings, ExportGimmickOptions options) =>
            Automatic(findings, options).Where(f => f.Unit == GimmickExclusionUnit.Component).ToArray();

        static IEnumerable<ExportGimmickFinding> Automatic(IEnumerable<ExportGimmickFinding> findings, ExportGimmickOptions options)
        {
            if (options?.AutoExclude == false) return Array.Empty<ExportGimmickFinding>();
            var all = findings.Where(f => f.Target != null).ToArray();
            var kept = (options?.IncludedObjects ?? Array.Empty<GameObject>()).Where(go => go != null).ToArray();
            // A kept child also keeps the hierarchy around it. Components stay
            // only for their own object or a kept parent of it.
            var keptComponents = new HashSet<Component>((options?.IncludedComponents ?? Array.Empty<Component>()).Where(c => c != null));
            bool KeptFinding(ExportGimmickFinding f) => Kept(f.Target.transform, kept) ||
                (f.Unit == GimmickExclusionUnit.Component
                    ? f.Components.Any(keptComponents.Contains)
                    : kept.Any(go => go.transform.IsChildOf(f.Target.transform)));
            var keptGroups = new HashSet<GameObject>(all.Where(f => f.Group != null && KeptFinding(f)).Select(f => f.Group));
            return all.Where(f => (f.Unit == GimmickExclusionUnit.Hierarchy || f.Unit == GimmickExclusionUnit.Component) &&
                !KeptFinding(f) && (f.Group == null || !keptGroups.Contains(f.Group))).ToArray();
        }

        internal static bool IsType(Component component, IEnumerable<string> names)
        {
            if (component == null) return false;
            var type = component.GetType();
            return names.Any(name => name.IndexOf('.') >= 0 ? type.FullName == name : type.Name == name);
        }

        static IEnumerable<Transform> Candidates(GameObject source, ExportGimmickRule rule, Func<Transform, bool> excluded)
        {
            // Build tools read anchored settings wherever they are, so they are
            // found on the avatar root and on inactive objects too. Activity of
            // the rest is judged inside the avatar, whose root may be inactive.
            var candidates = source.GetComponentsInChildren<Transform>(true).Where(t => !excluded(t) &&
                (rule.Anchored || t != source.transform && ExportRendererSelection.ActiveUnder(t.gameObject, source.transform)) && Matches(rule, t)).ToList();
            // A structure found again inside a match belongs to the inner gimmick:
            // an outfit that holds one is not the gimmick itself.
            if (!rule.Anchored) candidates.RemoveAll(c => candidates.Any(other => other != c && other.IsChildOf(c)));
            return candidates;
        }

        internal static bool Matches(ExportGimmickRule rule, Transform target)
        {
            if (rule == null || target == null || !rule.HasEvidence) return false;
            var components = target.GetComponents<Component>();
            if (rule.Anchored && !components.Any(c => IsType(c, rule.AnchorTypes))) return false;
            if (rule.EntryTypes.Length > 0 && !components.Any(c => IsType(c, rule.EntryTypes))) return false;
            if (rule.RequiredChildren.Any(path => target.Find(path) == null)) return false;
            if (!rule.RequiredValues.All(value => HasValue(target.Find(value.Path), value))) return false;
            if (rule.ShaderNames.Length > 0 && !target.GetComponentsInChildren<Renderer>(true).Any(renderer =>
                renderer.sharedMaterials.Any(m => m != null && m.shader != null && rule.ShaderNames.Contains(m.shader.name)))) return false;
            if (!rule.RenderTextureLoop) return true;
            // The camera and its display belong to the nearest entry above them,
            // so a group holding an entried gimmick is not that gimmick.
            if (rule.EntryTypes.Length == 0) return HasRenderTextureLoop(target);
            bool Owned(Transform t)
            {
                for (var at = t; at != null; at = at.parent)
                {
                    if (at.GetComponents<Component>().Any(c => IsType(c, rule.EntryTypes))) return at == target;
                    if (at == target) return false;
                }
                return false;
            }
            return HasRenderTextureLoop(target, Owned);
        }

        static bool HasValue(Transform target, ExportGimmickValue value)
        {
            if (target == null) return false;
            foreach (var component in target.GetComponents<Component>())
            {
                if (component == null || component.GetType().FullName != value.Type) continue;
                using var serialized = new SerializedObject(component);
                var property = serialized.FindProperty(value.Property);
                if (property != null && property.propertyType == SerializedPropertyType.String && property.stringValue == value.Value) return true;
            }
            return false;
        }

        internal static bool HasRenderTextureLoop(Transform root, Func<Transform, bool> owned = null)
        {
            var rendered = new HashSet<Texture>(root.GetComponentsInChildren<Camera>(true)
                .Where(camera => camera.targetTexture != null && owned?.Invoke(camera.transform) != false).Select(camera => (Texture)camera.targetTexture));
            if (rendered.Count == 0) return false;
            return root.GetComponentsInChildren<Renderer>(true).Where(renderer => owned?.Invoke(renderer.transform) != false).Any(renderer => renderer.sharedMaterials.Any(material =>
                material != null && material.GetTexturePropertyNameIDs().Any(id => rendered.Contains(material.GetTexture(id)))));
        }

        static bool FromPrefab(Transform target, string[] guids)
        {
            if (guids.Length == 0) return false;
            var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(target.gameObject);
            return original != null && guids.Contains(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(original)));
        }

        static List<ExportGimmickFinding> Findings(GameObject source, ExportGimmickRule rule, Transform candidate,
            Func<Transform, bool> excluded, Func<Transform, bool> claimed)
        {
            var roots = new List<Transform>();
            var removed = new List<Component>();
            if (rule.Anchored)
            {
                var components = candidate.GetComponents<Component>();
                var anchors = components.Where(c => IsType(c, rule.AnchorTypes)).ToArray();
                if (candidate != source.transform && candidate.childCount == 0 &&
                    components.All(c => c is Transform || IsType(c, rule.AnchorTypes) || IsType(c, rule.DedicatedTypes)))
                    roots.Add(candidate);
                else removed.AddRange(anchors);
                foreach (var anchor in anchors) roots.AddRange(LinkedObjects(source, anchor, rule.LinkedObjectProperties));
                foreach (var path in rule.GeneratedRootChildren)
                    for (var i = 0; i < source.transform.childCount; i++)
                        if (source.transform.GetChild(i).name == path) roots.Add(source.transform.GetChild(i));
            }
            else roots.Add(candidate);
            roots = roots.Where(t => t != null && t != source.transform && t.IsChildOf(source.transform) && !excluded(t) && !claimed(t))
                .Distinct().ToList();
            roots.RemoveAll(t => roots.Any(other => other != t && t.IsChildOf(other)));
            // References from anywhere in the same match are the gimmick's own.
            bool Own(Component component) => removed.Contains(component) ||
                roots.Any(root => component.transform == root || component.transform.IsChildOf(root));
            var evidence = FromPrefab(candidate, rule.PrefabGuids) ? "prefab" : "structure";
            var findings = new List<ExportGimmickFinding>();
            foreach (var root in roots)
            {
                var reason = rule.UnsafeReason?.Invoke(source, root, excluded) ?? SharedUnsafeReason(source, root, excluded, Own);
                findings.Add(new ExportGimmickFinding
                {
                    Target = root.gameObject,
                    Unit = reason == null ? GimmickExclusionUnit.Hierarchy : GimmickExclusionUnit.Review,
                    Reason = reason ?? rule.Reason,
                    RuleId = rule.Id,
                    Evidence = evidence,
                    Group = candidate.gameObject
                });
                // A settings object kept for review still loses its settings:
                // removing only the component keeps what refers to the object.
                if (reason != null && root == candidate && rule.Anchored)
                    removed.AddRange(candidate.GetComponents<Component>().Where(c => IsType(c, rule.AnchorTypes)));
            }
            if (removed.Count > 0)
                findings.Add(new ExportGimmickFinding
                {
                    Target = candidate.gameObject,
                    Unit = GimmickExclusionUnit.Component,
                    Reason = rule.Reason,
                    RuleId = rule.Id,
                    Evidence = evidence,
                    Group = candidate.gameObject,
                    Components = removed.ToArray()
                });
            return findings;
        }

        static IEnumerable<Transform> LinkedObjects(GameObject source, Component anchor, string[] properties)
        {
            if (properties.Length == 0) return Array.Empty<Transform>();
            var found = new List<Transform>();
            void Add(SerializedProperty property)
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference) return;
                var value = property.objectReferenceValue;
                var target = value is GameObject go ? go.transform : (value as Component)?.transform;
                // Prefab assets and objects of other avatars are not part of this copy.
                if (target != null && target.IsChildOf(source.transform)) found.Add(target);
            }
            using var serialized = new SerializedObject(anchor);
            foreach (var name in properties)
            {
                var property = serialized.FindProperty(name);
                if (property == null) continue;
                if (property.isArray && property.propertyType == SerializedPropertyType.Generic)
                    for (var i = 0; i < property.arraySize; i++) Add(property.GetArrayElementAtIndex(i));
                else Add(property);
            }
            return found;
        }

        internal static string UnsafeRootReason(GameObject source, Transform root, Func<Transform, bool> manuallyExcluded) =>
            PettingSystemUnsafeReason(source, root, manuallyExcluded) ?? SharedUnsafeReason(source, root, manuallyExcluded, _ => false);

        // Rules for the petting system only: it is removed as a whole only when
        // every part is one of its known, invisible pieces.
        internal static string PettingSystemUnsafeReason(GameObject source, Transform root, Func<Transform, bool> manuallyExcluded)
        {
            bool Within(Transform t) => t != null && (t == root || t.IsChildOf(root));
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (manuallyExcluded(renderer.transform)) continue;
                // Inactive ordinary wardrobe parts are also evidence against
                // deleting the entire system, even though they aren't exported.
                var materials = renderer.sharedMaterials;
                var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null || mesh.subMeshCount == 0 || materials.Length < mesh.subMeshCount || materials.Any(m => m == null || m.shader == null))
                    return "メッシュまたはマテリアルが不足しているため、システム全体は残します。";
                if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || materials.Length == 0 || !materials.All(HiddenFallback))
                    return "通常の表示物を含むため、システム全体は残して補助Rendererだけを判定します。";
            }
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null) return "不明なコンポーネントを含むため、システム全体は残します。";
                if (manuallyExcluded(component.transform)) continue;
                var name = component.GetType().Name;
                if (AppearanceChangers.Contains(name)) return "見た目を変更する設定を含むため、システム全体は残します。";
                if (!KnownNadeComponent(component)) return "未確認の設定が追加されているため、システム全体は残します。";
                if (name == "ModularAvatarMergeAnimator")
                {
                    using var serialized = new SerializedObject(component);
                    var mode = serialized.FindProperty("pathMode");
                    var reference = serialized.FindProperty("relativePathRoot.targetObject")?.objectReferenceValue as GameObject;
                    var path = serialized.FindProperty("relativePathRoot.referencePath")?.stringValue;
                    var controller = serialized.FindProperty("animator")?.objectReferenceValue as RuntimeAnimatorController;
                    if (mode == null || mode.intValue != 0 || reference != null && !Within(reference.transform) || !string.IsNullOrEmpty(path) || !KnownNadeController(controller))
                        return "システム外の見た目を変更する可能性があるため、システム全体は残します。";
                }
            }
            return null;
        }

        static readonly HashSet<string> AppearanceChangers = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModularAvatarShapeChanger", "ModularAvatarObjectToggle", "ModularAvatarMaterialSetter",
            "ModularAvatarMaterialSwap", "ModularAvatarMeshCutter"
        };

        // Checks for every rule. ownReference tells which outside components
        // belong to the same gimmick and may point into the root.
        static string SharedUnsafeReason(GameObject source, Transform root, Func<Transform, bool> manuallyExcluded, Func<Component, bool> ownReference)
        {
            bool Within(Transform t) => t != null && (t == root || t.IsChildOf(root));
            foreach (var animator in source.GetComponentsInChildren<Animator>(true))
                if (animator.isHuman)
                    for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                        if (Within(HumanoidBones.Resolve(animator, (HumanBodyBones)i)))
                            return "Humanoidの骨を含むため、システム全体は残します。";
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null || manuallyExcluded(component.transform)) continue;
                // An outfit merged into the armature is never part of a gimmick.
                if (component.GetType().Name == "ModularAvatarMergeArmature") return "衣装の統合設定を含むため、システム全体は残します。";
                if (!AppearanceChangers.Contains(component.GetType().Name)) continue;
                using var serialized = new SerializedObject(component);
                var property = serialized.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = property.objectReferenceValue;
                    var target = value is GameObject go ? go.transform : (value as Component)?.transform;
                    if (target != null && !Within(target)) return "システム外の見た目を変更する設定を含むため、システム全体は残します。";
                }
            }
            // Transform parent/children references express hierarchy ownership;
            // all other incoming component references must survive the export.
            foreach (var component in source.GetComponentsInChildren<Component>(true))
            {
                if (component == null || component is Transform || Within(component.transform) || manuallyExcluded(component.transform) || ownReference(component)) continue;
                // MA also stores connections as avatar-relative paths or
                // humanoid bone/subpath pairs, without an ObjectReference.
                try
                {
                    if (Within(NdmfExportPreparation.FollowingTarget(component)))
                        return "残す衣装のMA接続先を含むため、システム全体は残します。";
                }
                catch (Exception)
                {
                    return "MAの接続先を確認できないため、システム全体は残します。";
                }
                using var serialized = new SerializedObject(component);
                var property = serialized.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = property.objectReferenceValue;
                    var target = value is GameObject go ? go.transform : (value as Component)?.transform;
                    if (Within(target)) return "残すオブジェクトから参照されているため、システム全体は残します。";
                }
            }
            return null;
        }

        static bool KnownNadeComponent(Component component)
        {
            var type = component.GetType();
            if (component is Animator animator) return animator.avatar == null && KnownNadeController(animator.runtimeAnimatorController);
            if (component is Transform || component is MeshFilter || component is MeshRenderer || component is SkinnedMeshRenderer ||
                component is AudioSource || component is Light || component is UnityEngine.Animations.IConstraint) return true;
            var fullName = type.FullName;
            if (fullName == "VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver" ||
                fullName == "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone" ||
                fullName == "VRC.SDK3.Avatars.Components.VRCSpatialAudioSource") return true;
            return type.Namespace == "nadena.dev.modular_avatar.core" &&
                (type.Name == "ModularAvatarMergeAnimator" || type.Name == "ModularAvatarMenuInstaller" ||
                 type.Name == "ModularAvatarParameters" || type.Name == "ModularAvatarBoneProxy" || type.Name == "ModularAvatarMenuItem" ||
                 type.Name == "ModularAvatarConvertConstraints");
        }

        static bool KnownNadeController(RuntimeAnimatorController controller) => controller == null ||
            AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(controller)) == NadeControllerGuid;
    }
}
