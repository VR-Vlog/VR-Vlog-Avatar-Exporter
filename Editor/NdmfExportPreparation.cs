using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using VRVlog.LilToonExporter.Compatibility;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
#if UNITY_5_3_OR_NEWER
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#endif

namespace VRVlog.LilToonExporter
{
    // Optional bridge: no NDMF/MA assembly dependency. Use NDMF's ordered passes
    // on an owned export copy, preserving authored merge/proxy semantics.
    internal sealed class NdmfExportPreparation : IDisposable
    {
        private readonly HashSet<Object> generated = new HashSet<Object>();
        // Unsaved objects loaded before the build tools ran. They belong to someone
        // else (a tool's cache, an open window), so clean-up must leave them alive
        // even when a tool assigned them to the copy.
        private HashSet<Object> unsavedBeforeBuild;
        // Provenance only for copies made by our own isolation pass. Assets
        // created or replaced by NDMF plugins never enter this identity map.
        private readonly Dictionary<Object, Object> isolatedAssets = new Dictionary<Object, Object>();
        private readonly Dictionary<Renderer, Renderer> rendererReplacements =
            new Dictionary<Renderer, Renderer>();
        private readonly HashSet<Renderer> ambiguousRendererReplacements = new HashSet<Renderer>();
        // Shape names each renderer of the copy held before the build passes.
        // A lost shape is followed only to a renderer that newly holds it.
        private readonly Dictionary<SkinnedMeshRenderer, HashSet<string>> shapesBeforeProcessing =
            new Dictionary<SkinnedMeshRenderer, HashSet<string>>();
        private GameObject preparedRoot;
        // Generated shapes of an earlier export that a build pass removed.
        // Filled only when the caller tolerates lost shapes.
        internal readonly List<string> LostMorphs = new List<string>();
        internal const string LostGeneratedMorphs = "Modular Avatar / NDMF の処理で、以前の書き出しで作られた表情用のBlendShapeが失われたため省略しました: ";
        internal const string UnresolvedFollowingTargetWarning = "{0}: 取り付け先のボーンが見つからないため体の動きについてきません\nModular Avatar の {1} で取り付け先を設定して書き出し直す";
        internal const string FailedPassesWarning = "次のビルド処理が失敗したため、その処理だけを除いて書き出しました\n{0}\nNDMFコンソールで該当ツールを開いて原因を確認";
        internal const string ExternalReferenceWarning = "{0} の {1}: アバターの外にある {2} を指していたため、この参照を外して書き出しました";
        internal const string ExternalReferencesWarning = "{0} の {1}: アバターの外にある {2} など {3} 件を指していたため、これらの参照を外して書き出しました";
        private string temporaryAssetPath, temporaryAssetGuid;
        // NDMF's asset saver writes with AssetDatabase, so the folder must be
        // under Assets. A domain starts with no live folder: leases do not
        // outlive a reload, an editor quit or a crash, which skip Dispose.
        internal const string TemporaryAssetFolderPrefix = "VRVlogExportTemp-";
        private static readonly HashSet<string> liveTemporaryAssetPaths = new HashSet<string>(StringComparer.Ordinal);
        // NDMF tracks asset replacements made by authoring/optimization passes.
        // Keep the optional public registry available to the preparation callback.
        internal object ObjectRegistry { get; private set; }
        private const string MaNamespace = ExportTypeNames.MaNamespace;
        // Weak keys keep reference-context markers scoped to owned copies.
        // Authored NDMF markers retain their existing processing semantics.
        private static readonly ConditionalWeakTable<GameObject, CopyAvatarRoot> copyAvatarRoots =
            new ConditionalWeakTable<GameObject, CopyAvatarRoot>();
        private sealed class CopyAvatarRoot { internal Component Marker; }
        internal const string UnknownRendererRelocation = "Modular Avatar / NDMF の処理で表情の対象Rendererが変わりましたが、元の変形との対応を一意に確定できません。統合・分割ツールの設定を確認してください。";
        private const string CompatibilityMessage =
            "アバターの準備に必要な NDMF API を利用できません。NDMF " + DependencyPolicy.NdmfMinimum + " 以降の 1.x（プレリリースは " + DependencyPolicy.NdmfPrereleases + "）が必要です。確認済み構成: MA " + DependencyPolicy.ModularAvatarReference + " / NDMF " + DependencyPolicy.NdmfReference + "。" + DependencyPolicy.Recovery;

#if UNITY_5_3_OR_NEWER
        private static readonly Dictionary<Scene, List<WeakReference>> copyScenes =
            new Dictionary<Scene, List<WeakReference>>();

        static NdmfExportPreparation()
        {
            EditorApplication.update += ReleaseUnusedCopyScene;
            AssemblyReloadEvents.beforeAssemblyReload += CloseCopyScenes;
            EditorApplication.quitting += CloseCopyScenes;
        }

        private static Scene CopyScene()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            copyScenes.Add(scene, new List<WeakReference>());
            return scene;
        }

        private static void RetainCopySceneForReport(GameObject clone, object context)
        {
            if (!copyScenes.TryGetValue(clone.scene, out var reports)) return;
            var report = ReadDiagnosticMember(context, "ErrorReport") ?? ReadDiagnosticMember(context, "_report");
            // NDMF's console retains the scene even after its avatar copy is
            // destroyed. Keep that empty scene valid while the report lives;
            // weak references neither erase other reports nor retain them.
            if (report != null) reports.Add(new WeakReference(report));
        }

        internal static void ReleaseUnusedCopyScene()
        {
            foreach (var entry in copyScenes.ToArray())
            {
                entry.Value.RemoveAll(reference => !reference.IsAlive);
                if (!entry.Key.IsValid() || (entry.Key.rootCount == 0 && entry.Value.Count == 0))
                {
                    if (entry.Key.IsValid()) EditorSceneManager.ClosePreviewScene(entry.Key);
                    copyScenes.Remove(entry.Key);
                }
            }
        }

        private static void CloseCopyScenes()
        {
            foreach (var scene in copyScenes.Keys)
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            copyScenes.Clear();
        }

        internal static void ShowOwnedCopyInPreview(GameObject copy, PreviewRenderUtility preview)
        {
            if (copy == null || !copyScenes.ContainsKey(copy.scene))
                throw new InvalidOperationException("Preview requires an owned copy scene.");
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            // AddSingleGO moves the avatar away from the scene captured by NDMF
            // and lets utility cleanup destroy that scene. Render our scene and
            // the utility's lights together, without moving or owning the avatar.
            preview.camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(copy.scene) |
                EditorSceneManager.GetSceneCullingMask(preview.camera.scene);
        }

        // The host protocol shim cannot clone Unity hierarchies; native tests
        // exercise staging, callback suppression and authored enabled states.
        // VRChat constraints run in edit mode but are read by ConstraintExport
        // on the copy; they only pose the copy as the source already is.
        internal static bool PreservesExportBehaviour(Behaviour behaviour) => behaviour != null && (
            behaviour.GetType().GetInterfaces().Any(contract => contract.FullName == "UniVRM10.IVrm10Constraint" || contract.FullName == "VRVlog.LilToonExporter.Vendor.UniVRM10.IVrm10Constraint") ||
            behaviour.GetType().FullName?.StartsWith("VRC.SDK3.Dynamics.Constraint.Components.", StringComparison.Ordinal) == true ||
            behaviour.GetType().FullName == PhysBoneSpringExport.PhysBoneType ||
            behaviour.GetType().FullName == "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider");

        internal static GameObject InstantiateOwnedCopy(GameObject source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            try
            {
                // HideAndDontSave removes GameObjects from their native scene.
                // A preview scene provides isolation without invalidating the
                // scene captured by NDMF diagnostics.
                return InstantiateInactive(source, "VRVlog inactive copy staging", HideFlags.None, CopyScene(), true, copy =>
                {
                    copy.hideFlags = HideFlags.None;
                    // A Missing Script has no type and appears as a null component.
                    // Remove it from the owned copy only; the source keeps it.
                    foreach (var transform in copy.GetComponentsInChildren<Transform>(true))
                        UnityEditor.GameObjectUtility.RemoveMonoBehavioursWithMissingScript(transform.gameObject);
                    // The project's own UniVRM components and MToon materials become
                    // the exporter's vendored ones before any script runs on the copy.
                    ForeignUniVrm.Adopt(copy);
                    foreach (var behaviour in copy.GetComponentsInChildren<Behaviour>(true))
                    {
                        if (behaviour == null) continue;
                        var type = behaviour.GetType();
                        var authoring = IsAuthoringTag(type) || type.GetInterfaces().Any(contract => contract.FullName == "VRC.SDKBase.IEditorOnly");
                        if (authoring || PreservesExportBehaviour(behaviour)) continue;
                        var editorCallbacks = ExportTypeNames.SelfAndBaseTypes(type).Any(current => current.GetCustomAttributesData().Any(attribute =>
                            attribute.AttributeType.FullName == "UnityEngine.ExecuteAlways" || attribute.AttributeType.FullName == "UnityEngine.ExecuteInEditMode"));
                        // Disabled editor scripts can still receive Awake on activation.
                        // Remove editor scripts outside export/authoring contracts
                        // before activation. Preserve inert runtime/metadata enabled
                        // states: PhysBones and constraints use them during export.
                        if (behaviour is MonoBehaviour && editorCallbacks) Object.DestroyImmediate(behaviour);
                        else if (behaviour is Animator) behaviour.enabled = false;
                    }
                });
            }
            finally { ReleaseUnusedCopyScene(); }
        }

        // Clones source under an inactive host, moved to scene when it is valid,
        // so that no copied script runs before prepare has dealt with the
        // scripts. A hidden avatar (or one under a hidden parent) exports too:
        // only the copy's own root is shown, still under the host, before it is
        // taken out of the host. The source is untouched; the host is destroyed
        // either way, and the copy too when this fails.
        internal static GameObject InstantiateInactive(GameObject source, string hostName, HideFlags hostFlags, Scene scene,
            bool worldPositionStays, Action<GameObject> prepare)
        {
            var host = new GameObject(hostName) { hideFlags = hostFlags };
            host.SetActive(false);
            GameObject copy = null;
            try
            {
                if (scene.IsValid()) SceneManager.MoveGameObjectToScene(host, scene);
                copy = Object.Instantiate(source, host.transform, worldPositionStays);
                copy.name = source.name;
                prepare(copy);
                if (!copy.activeSelf) copy.SetActive(true);
                copy.transform.SetParent(null, worldPositionStays);
                return copy;
            }
            catch { if (copy != null) Object.DestroyImmediate(copy); throw; }
            finally { Object.DestroyImmediate(host); }
        }
#endif

        internal static bool NeedsProcessing(GameObject avatar) => avatar != null &&
            (RelevantAuthoring(avatar).Count != 0 || HasPluginToolComponent(avatar));

        // Tools that build through NDMF without MA's or AAO's tag classes
        // (TexTransTool, lilycalInventory, texture compressors) still have
        // their plugins run by a VRChat build. A component from a package that
        // exports an NDMF plugin starts the export build too. With the VRChat
        // SDK installed, such tools mark their settings IEditorOnly so the
        // upload strips them; requiring it keeps a package's runtime
        // components from starting the build.
        private static HashSet<string> pluginPackages;
        private static readonly Dictionary<Assembly, string> packageOfAssembly = new Dictionary<Assembly, string>();

        internal static bool HasPluginToolComponent(GameObject avatar)
        {
            var packages = ExportTestHooks.PluginPackagesOverride ?? PluginPackages();
            if (packages.Count == 0) return false;
            var editorOnly = FindType("VRC.SDKBase.IEditorOnly");
            return avatar.GetComponentsInChildren<Component>(true).Any(component => component != null &&
                !IsCopyAvatarRoot(avatar, component) && (editorOnly == null || editorOnly.IsInstanceOfType(component)) &&
                PackageOf(component.GetType().Assembly) is string package && packages.Contains(package));
        }

        private static string PackageOf(Assembly assembly)
        {
            if (!packageOfAssembly.TryGetValue(assembly, out var package))
                packageOfAssembly[assembly] = package = PackageInfo.FindForAssembly(assembly)?.name;
            return package;
        }

        // Script changes and package installs reload the domain, which clears
        // this cache together with the assemblies it was read from.
        private static HashSet<string> PluginPackages() => pluginPackages ?? (pluginPackages =
            PluginPackages(AppDomain.CurrentDomain.GetAssemblies(), PackageOf(typeof(NdmfExportPreparation).Assembly)));

        // excluded: the exporter's own package, whose test plugins must not
        // turn its vendored VRM components into build triggers.
        internal static HashSet<string> PluginPackages(IEnumerable<Assembly> assemblies, string excluded)
        {
            var packages = new HashSet<string>();
            foreach (var assembly in assemblies)
            {
                IList<CustomAttributeData> attributes;
                try { attributes = assembly.GetCustomAttributesData(); }
                catch (Exception) { continue; }
                if (attributes.Any(attribute => attribute.AttributeType.FullName == "nadena.dev.ndmf.ExportsPlugin") &&
                    PackageOf(assembly) is string package && package != excluded)
                    packages.Add(package);
            }
            return packages;
        }

        // VRCFury builds from the VRChat SDK's preprocess callbacks instead of
        // NDMF. An upload runs it after NDMF's Transforming phase and before
        // Optimizing (callback order -10000), so the export runs the same hook
        // on its copy at that point, or alone when nothing needs NDMF.
        internal const string VrcFuryCompatibilityMessage =
            "このバージョンのVRCFuryは書き出しに対応していません\nALCOMでVRCFuryを更新";
        internal const string VrcFuryFailureMessage =
            "VRCFuryの処理に失敗しました\nVRCFuryのエラー表示で原因を確認";
        internal const string VrcFuryNoDescriptorWarning =
            "VRC Avatar Descriptorが無いためVRCFuryの設定を適用せずに書き出しました";
        internal const string VrcFuryApplied = "VRCFuryの設定を一時コピーに適用しました";
        internal const string BuildApplied = "Modular Avatar / NDMF の衣装・追従・メッシュ編集を一時コピーに適用しました。";

        // The lines a preview shows: what the build left out or could not do,
        // not the two that only say it ran.
        internal static List<string> PreviewNotices(IEnumerable<string> warnings) =>
            warnings.Where(warning => warning != BuildApplied && warning != VrcFuryApplied).Distinct().ToList();
        internal static Func<GameObject, bool> VrcFuryOverride;

        // The hook is called directly, so VRCFury's own refusal to build its
        // test copy again (a patch on the VRChat SDK callbacks) does not run.
        internal static bool HasVrcFuryComponent(GameObject avatar) => avatar != null &&
            !avatar.GetComponents<Component>().Any(component => component != null && component.GetType().FullName == "VF.Model.VRCFuryTest") &&
            avatar.GetComponentsInChildren<Component>(true).Any(component => component != null && IsVrcFuryComponent(component.GetType()));

        private static bool IsVrcFuryComponent(Type type)
        {
            // VRCFury itself skips avatars whose only component is its debug info,
            // and its test copy is an avatar it has already built.
            if (type.FullName == "VF.Model.VRCFuryDebugInfo" || type.FullName == "VF.Model.VRCFuryTest") return false;
            return ExportTypeNames.InheritsFrom(type, "VF.Component.VRCFuryComponent");
        }

        // Whether every build step an upload runs has run on the copy: only an
        // export that reaches Optimizing gets there. Previews stop before it.
        internal bool Completed { get; private set; }

        // The FX, Gesture and Action controllers, the menu and the parameters of
        // the copy as the last build step left them: what an upload sends.
        // Null for an avatar without a VRChat Avatar Descriptor.
        internal AvatarPlayables Playables()
        {
            if (!Completed) throw new InvalidOperationException("The build steps after Optimizing have not run on this copy.");
            return AvatarPlayables.Read(preparedRoot);
        }

        private void RunCallbacks(AvatarBuildCallbacks callbacks, long below, GameObject clone, ICollection<string> warnings, bool tolerate)
        {
            if (!callbacks.AnyBefore(below)) return;
            RememberUnsavedObjects();
            try { callbacks.RunBefore(below, clone, warnings, tolerate); }
            finally { CaptureGenerated(clone); }
        }

        // An upload saves NDMF's build output before VRCFury runs; serialize
        // does the same here. VRCFury reads each controller's state behaviours
        // from the saved asset, so a controller NDMF wrote back would reach it
        // without them (an outfit's parameter drivers, for example).
        private void ApplyVrcFury(GameObject clone, ICollection<string> warnings, Action serialize = null)
        {
            if (!HasVrcFuryComponent(clone)) return;
            if (!clone.GetComponents<Component>().Any(component => component != null &&
                component.GetType().FullName == "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor"))
            {
                warnings?.Add(VrcFuryNoDescriptorWarning);
                return;
            }
            SkipVrcFuryWriteDefaultsQuestion(clone, FindType("VF.Model.VRCFury"), FindType("VF.Model.Feature.FixWriteDefaults"));
            serialize?.Invoke();
            RememberUnsavedObjects();
            try
            {
                bool succeeded;
                if (VrcFuryOverride != null) succeeded = VrcFuryOverride(clone);
                else
                {
                    var hook = FindType("VF.Hooks.VrcPreuploadHook");
                    var run = hook?.GetMethod("OnPreprocessAvatar", BindingFlags.Public | BindingFlags.Instance, null,
                        new[] { typeof(GameObject) }, null);
                    if (run == null || run.ReturnType != typeof(bool) || hook.GetConstructor(
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null) == null)
                        throw new InvalidOperationException(VrcFuryCompatibilityMessage);
                    var instance = Activator.CreateInstance(hook, true);
                    succeeded = (bool)Invoke(() => run.Invoke(instance, new object[] { clone }));
                }
                if (!succeeded) throw new InvalidOperationException(VrcFuryFailureMessage);
            }
            finally { CaptureGenerated(clone); }
            warnings?.Add(VrcFuryApplied);
        }

        // VRCFury asks on every build whether to fix a mixed Write Defaults
        // setup, and the answer changes the FX the expressions come from. It
        // saves the answer on the avatar it finds by a "(Clone)" name, which the
        // export's copy does not have, so the copy would ask on every export.
        // Unless the avatar already has a Fix Write Defaults setting, the copy
        // gets the one "Skip and stop asking" saves, and the FX stays as it is.
        internal static void SkipVrcFuryWriteDefaultsQuestion(GameObject clone, Type component, Type feature)
        {
            var content = component?.GetField("content", BindingFlags.Public | BindingFlags.Instance);
            var features = component?.GetMethod("GetAllFeatures", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            var mode = feature?.GetField("mode", BindingFlags.Public | BindingFlags.Instance);
            if (content == null || features == null || mode == null || !content.FieldType.IsAssignableFrom(feature) ||
                !mode.FieldType.IsEnum || !Enum.IsDefined(mode.FieldType, "Disabled")) return;
            foreach (var existing in clone.GetComponentsInChildren<Component>(true).Where(component.IsInstanceOfType))
                if (features.Invoke(existing, null) is System.Collections.IEnumerable list && list.Cast<object>().Any(feature.IsInstanceOfType))
                    return;
            var setting = Activator.CreateInstance(feature, true);
            mode.SetValue(setting, Enum.Parse(mode.FieldType, "Disabled"));
            content.SetValue(clone.AddComponent(component), setting);
        }

        internal Object IsolatedCopyOf(Object original) => original != null && isolatedAssets.TryGetValue(original, out var copy)
            ? copy : original;

        internal SkinnedMeshRenderer PreparedRendererFor(SkinnedMeshRenderer original) => PreparedRendererFor((Renderer)original) as SkinnedMeshRenderer;

        internal Renderer PreparedRendererFor(Renderer original)
        {
            if (ReferenceEquals(original, null)) return null;
            if (ambiguousRendererReplacements.Contains(original)) return null;
            if (rendererReplacements.TryGetValue(original, out var current)) return current;
            return original != null ? original : null;
        }

        // Find the prepared renderer that carries these shapes of a renderer
        // captured before the build passes. The shapes are looked up again by
        // name: first on the renderer itself (or its registered replacement),
        // then on the one renderer that gained all of them, such as the mesh a
        // pass merged it into. Renderers that already had a shape of that name
        // never count, and the one that gained them must also carry every other
        // authored shape of the original, so a lost shape cannot land on an
        // unrelated mesh that happens to use the same name.
        internal SkinnedMeshRenderer FollowShapes(SkinnedMeshRenderer original, IEnumerable<string> shapes)
        {
            if (ReferenceEquals(original, null)) return null;
            var names = (shapes ?? Enumerable.Empty<string>()).Where(name => name != null).Distinct(StringComparer.Ordinal).ToArray();
            var direct = PreparedRendererFor(original);
            if (names.Length == 0) return direct;
            bool Holds(SkinnedMeshRenderer skin) => skin != null && skin.sharedMesh != null && preparedRoot != null &&
                (skin.transform == preparedRoot.transform || skin.transform.IsChildOf(preparedRoot.transform)) &&
                names.All(name => Enumerable.Range(0, skin.sharedMesh.blendShapeCount)
                    .Count(index => string.Equals(skin.sharedMesh.GetBlendShapeName(index), name, StringComparison.Ordinal)) == 1);
            bool Shown(SkinnedMeshRenderer skin) => skin.enabled && skin.gameObject.activeInHierarchy;
            // A renderer that kept its shapes is still the authored one, even hidden.
            if (Holds(direct)) return direct;
            if (preparedRoot == null) return null;
            var authored = shapesBeforeProcessing.TryGetValue(original, out var originalShapes)
                ? originalShapes.Where(name => !name.StartsWith("__VRVlog_", StringComparison.Ordinal)).ToArray() : new string[0];
            bool CarriesAuthored(SkinnedMeshRenderer skin)
            {
                var present = new HashSet<string>(Enumerable.Range(0, skin.sharedMesh.blendShapeCount).Select(skin.sharedMesh.GetBlendShapeName), StringComparer.Ordinal);
                return authored.All(present.Contains);
            }
            var gained = preparedRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(skin => skin != direct && Holds(skin) && Shown(skin) &&
                !(shapesBeforeProcessing.TryGetValue(skin, out var before) && names.Any(before.Contains)) && CarriesAuthored(skin)).ToArray();
            return gained.Length == 1 ? gained[0] : null;
        }

        internal SkinnedMeshRenderer FollowShape(SkinnedMeshRenderer original, string shape) => FollowShapes(original, new[] { shape });

        // Whether the renderer held the shape before the build passes. Still
        // answers after a pass destroyed or merged that renderer.
        internal bool HadShape(SkinnedMeshRenderer original, string shape) => !ReferenceEquals(original, null) && shape != null &&
            shapesBeforeProcessing.TryGetValue(original, out var before) && before.Contains(shape);

        private void CaptureShapes(GameObject root)
        {
            preparedRoot = root;
            shapesBeforeProcessing.Clear();
            if (root == null) return;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                shapesBeforeProcessing[skin] = new HashSet<string>(skin.sharedMesh == null ? Enumerable.Empty<string>() :
                    Enumerable.Range(0, skin.sharedMesh.blendShapeCount).Select(skin.sharedMesh.GetBlendShapeName), StringComparer.Ordinal);
        }

        // Strict callers stop on a lost generated shape. Lenient callers keep
        // exporting and the bindings that used the shape are left out later.
        private void RequireMorphs(HashSet<string> required, GameObject clone, bool tolerate, ICollection<string> warnings)
        {
            var lost = required.Except(ExportMorphs(clone)).Except(LostMorphs).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (lost.Length == 0) return;
            if (!tolerate)
                throw new InvalidOperationException("Modular Avatar / NDMF の処理で書き出し用の表情が失われました。メッシュや BlendShape を変更する追加ツールの設定を確認してください。");
            LostMorphs.AddRange(lost);
            warnings?.Add(ExporterLocalization.T(LostGeneratedMorphs) + string.Join(", ", lost));
        }

        // IObjectRegistry.GetReference(Object, bool create) of an NDMF build's
        // registry, or null when the registry is null or does not expose it.
        internal static MethodInfo RegistryGetReference(object registry) =>
            registry?.GetType().GetInterfaces().FirstOrDefault(type => type.FullName == ExportTypeNames.NdmfObjectRegistry)
                ?.GetMethod("GetReference", new[] { typeof(Object), typeof(bool) });

        // The original object the registry records for value, read without
        // creating a reference. null when the registry cannot be read or records
        // nothing for value; exceptions from the registry reach the caller.
        internal static Object RegisteredOriginal(object registry, Object value)
        {
            var reference = RegistryGetReference(registry)?.Invoke(registry, new object[] { value, false });
            return reference?.GetType().GetProperty("Object", BindingFlags.Public | BindingFlags.Instance)?.GetValue(reference) as Object;
        }

        // NDMF's registry records provenance for diagnostic references. Read its
        // existing references without creating entries or guessing by shape/name.
        // Only one-to-one registered component replacement can carry a channel.
        private void CaptureRendererReplacements(GameObject clone, object context)
        {
            var registry = context?.GetType().GetProperty("ObjectRegistry", BindingFlags.Public | BindingFlags.Instance)?.GetValue(context);
            foreach (var current in clone.GetComponentsInChildren<Renderer>(true))
            {
                var original = RegisteredOriginal(registry, current) as Renderer;
                if (ReferenceEquals(original, null)) continue;
                // A build can retain the original disabled component. Its own
                // diagnostic reference is not a competing replacement.
                if (ReferenceEquals(original, current)) continue;
                if (rendererReplacements.TryGetValue(original, out var previous) && !ReferenceEquals(previous, current))
                {
                    ambiguousRendererReplacements.Add(original);
                    rendererReplacements.Remove(original);
                }
                else if (!ambiguousRendererReplacements.Contains(original)) rendererReplacements[original] = current;
            }
        }

        private static bool IsAuthoringTag(Type type)
        {
            if (ExportTypeNames.InheritsFrom(type, ExportTypeNames.MaAvatarTag) || ExportTypeNames.InheritsFrom(type, ExportTypeNames.AaoAvatarTag)) return true;
            return type.GetInterfaces().Any(i => i.FullName == "nadena.dev.ndmf.INDMFEditorOnly" ||
                i.FullName == "nadena.dev.ndmf.runtime.INDMFEditorOnly");
        }

        private static HashSet<Component> RelevantAuthoring(GameObject avatar, Func<Transform, bool> excluded = null)
        {
            // Activation controls the avatar's initial appearance, not whether
            // authoring participates in a build. MA intentionally traverses
            // inactive components: an inactive Merge Animator can supply FX,
            // menu installers and reactive controls can activate clothing, and
            // another NDMF pass can generate their eventual dependencies. Only
            // the user's explicit export exclusions may omit authoring.
            return new HashSet<Component>(avatar.GetComponentsInChildren<Component>(true)
                .Where(component => component != null && excluded?.Invoke(component.transform) != true &&
                    IsAuthoringTag(component.GetType()) && !IsCopyAvatarRoot(avatar, component)));
        }

        private static bool IsCopyAvatarRoot(GameObject clone, Component component) =>
            copyAvatarRoots.TryGetValue(clone, out var root) && ReferenceEquals(root.Marker, component);

        private static string FollowingProperty(Component component)
        {
            foreach (var type in ExportTypeNames.SelfAndBaseTypes(component.GetType()))
            {
                if (type.FullName == MaNamespace + "ModularAvatarMergeArmature") return "mergeTargetObject";
                if (type.FullName == MaNamespace + "ModularAvatarBoneProxy") return "target";
            }
            return null;
        }

        internal static Transform FollowingTarget(Component component)
        {
            var property = FollowingProperty(component);
            return property == null ? null : ReadFollowingTarget(component, property);
        }

        private static Transform ReadFollowingTarget(Component component, string property)
        {
            var getter = component.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public);
            if (getter == null) throw new InvalidOperationException(CompatibilityMessage);
            var value = Invoke(() => getter.GetValue(component));
            // MA's runtime reference getter rejects an empty path before
            // checking the serialized direct target. Its inspector can still
            // resolve that exact authored target. Read it without editing the
            // source; the owned copy will restore MA's path before processing.
            if (value == null && property == "mergeTargetObject")
                value = ReadMaDirectTargetWithoutPath(component);
            return value is GameObject gameObject ? gameObject.transform : value as Transform;
        }

        private static GameObject ReadMaDirectTargetWithoutPath(Component component)
        {
            var type = FindType(MaNamespace + "AvatarObjectReference");
            var resolve = type?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(SerializedProperty) }, null);
            if (resolve?.ReturnType != typeof(GameObject)) return null;
            using (var serialized = new SerializedObject(component))
            {
                var reference = serialized.FindProperty("mergeTarget");
                if (reference == null) return null;
                var path = reference.FindPropertyRelative("referencePath");
                var direct = reference.FindPropertyRelative("targetObject");
                if (path?.propertyType != SerializedPropertyType.String || !string.IsNullOrEmpty(path.stringValue) ||
                    direct?.propertyType != SerializedPropertyType.ObjectReference || !(direct.objectReferenceValue is GameObject target)) return null;
                var resolved = Invoke(() => resolve.Invoke(null, new object[] { reference })) as GameObject;
                return resolved == target ? resolved : null;
            }
        }

        // unresolvedTargets: after the canonical resolvers ran, a target that is
        // still missing becomes a warning there, as MA leaves that object where
        // it is instead of failing the build.
        internal static void ValidateSource(GameObject source, Func<Transform, bool> excluded = null, bool deferUnresolvedTargets = false,
            ICollection<string> unresolvedTargets = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            foreach (var component in RelevantAuthoring(source, excluded))
            {
                var property = FollowingProperty(component);
                if (property == null) continue;
                var target = ReadFollowingTarget(component, property);
                if (target == null)
                {
                    if (deferUnresolvedTargets) continue; // Validate against the explicit root on the owned copy.
                    if (unresolvedTargets == null)
                        throw new InvalidOperationException(ScenePath(component.transform) + " (" + component.GetType().Name + ")" +
                            ": Modular Avatar の追従先を取得できません。Merge Armature / Bone Proxy の対象を設定してから書き出してください。");
                    unresolvedTargets.Add(string.Format(ExporterLocalization.T(UnresolvedFollowingTargetWarning),
                        PathFromRoot(component.transform, source.transform),
                        property == "mergeTargetObject" ? "Merge Armature" : "Bone Proxy"));
                    continue;
                }
                if (target != source.transform && !target.IsChildOf(source.transform))
                    throw new InvalidOperationException(component.name + ": Modular Avatar の追従先が選択したアバターの外にあります。アバター全体を選ぶか、追従先を同じアバター内に設定してください。");
                if (excluded?.Invoke(target) == true)
                    throw new InvalidOperationException(component.name + ": Modular Avatar の追従先が書き出しの除外対象です。追従するオブジェクトも除外するか、除外設定を見直してください。");
            }
        }

        internal static void ValidateCopy(GameObject source, GameObject clone, Func<Transform, bool> excluded = null)
        {
            RequireOwnedCopy(source, clone);
            EnsureCopyAvatarRoot(clone);
            ResolveMaSceneReferences(clone);
            // Plugins resolve references, apply platform filters and generate
            // authoring during Resolving/Generating. Validate null targets only
            // after those canonical phases have supplied their final inputs.
            ValidateSource(clone, excluded, deferUnresolvedTargets: true);
        }

        // An upload removes EditorOnly objects in NDMF's Resolving, or, when
        // NDMF is not installed, in the VRChat SDK's callback at -1024. The
        // export reads the copy before -1024, so a VRChat avatar that needs no
        // NDMF build has them removed here, where NDMF removes them: the export
        // never reads a renderer the upload does not have.
        internal static void RemoveEditorOnlyObjects(GameObject clone)
        {
            foreach (var transform in clone.GetComponentsInChildren<Transform>(true))
                if (transform != null && transform != clone.transform && transform.gameObject.CompareTag("EditorOnly"))
                    Object.DestroyImmediate(transform.gameObject);
        }

        private static void EnsureCopyAvatarRoot(GameObject clone)
        {
            // BuildContext adds this marker too, but MA's getters need the
            // explicit export root before our preflight and pruning run.
            if (!clone.GetComponentsInChildren<Component>(true).Any(component => component != null && IsMaTag(component.GetType()))) return;
            var marker = FindType("nadena.dev.ndmf.runtime.components.NDMFAvatarRoot");
            if (marker == null) return; // The bridge reports a missing NDMF installation.
            if (!typeof(Component).IsAssignableFrom(marker)) throw new InvalidOperationException(CompatibilityMessage);
            if (clone.GetComponent(marker) == null)
                copyAvatarRoots.GetValue(clone, _ => new CopyAvatarRoot()).Marker = clone.AddComponent(marker);
        }

        // stopBeforeOptimizing: a preview that reads the avatar as the export
        // reads it in afterTransforming. Optimizing would rename, merge or
        // remove the shapes the avatar's own clips name.
        // tolerateFailedPasses: a pass that NDMF reports as failed before
        // Optimizing leaves out only that pass, as NDMF's play mode and manual
        // bake do; the other passes, Merge Armature among them, still apply.
        internal static NdmfExportPreparation Prepare(GameObject source, GameObject clone, ICollection<string> warnings = null,
            Action<Material, Material> materialCopyObserver = null, Action<NdmfExportPreparation> afterTransforming = null,
            bool skipProcessing = false, bool tolerateLostMorphs = false, bool stopBeforeOptimizing = false, bool tolerateFailedPasses = false,
            bool processAnyway = false)
        {
            RequireOwnedCopy(source, clone);
            // The build tools failed on an earlier attempt: export the copy as
            // authored, with their components left unprocessed.
            if (skipProcessing)
            {
                var unprocessed = new NdmfExportPreparation(); unprocessed.CaptureShapes(clone);
                try { afterTransforming?.Invoke(unprocessed); return unprocessed; }
                catch { unprocessed.Dispose(); throw; }
            }
            EnsureCopyAvatarRoot(clone);
            // Canonical resolution runs with the selected avatar root. Normalize
            // supported stale direct references only on this owned hierarchy.
            ResolveMaSceneReferences(clone);
            // processAnyway: the caller adds build components itself in
            // afterTransforming (the automatic mesh merge).
            if (!processAnyway && !NeedsProcessing(clone))
            {
                var lease = new NdmfExportPreparation(); lease.CaptureShapes(clone);
                var callbacks = AvatarBuildCallbacks.For(clone);
                try
                {
                    lease.RunCallbacks(callbacks, AvatarBuildCallbacks.NdmfTransformingOrder, clone, warnings, tolerateFailedPasses);
                    if (AvatarBuildCallbacks.IsVrcAvatar(clone)) RemoveEditorOnlyObjects(clone);
                    lease.RunCallbacks(callbacks, AvatarBuildCallbacks.VrcFuryOrder, clone, warnings, tolerateFailedPasses);
                    lease.ApplyVrcFury(clone, warnings);
                    lease.RunCallbacks(callbacks, AvatarBuildCallbacks.NdmfOptimizingOrder, clone, warnings, tolerateFailedPasses);
                    afterTransforming?.Invoke(lease);
                    if (afterTransforming != null && !stopBeforeOptimizing)
                    {
                        try { lease.RunCallbacks(callbacks, AvatarBuildCallbacks.Rest, clone, warnings, tolerateFailedPasses); }
                        catch (Exception error) when (!(error is OperationCanceledException)) { throw MarkOptimizing(error, true); }
                        lease.Completed = true;
                    }
                    return lease;
                }
                catch { lease.Dispose(); throw; }
            }
            ValidateSource(clone, deferUnresolvedTargets: true);
            var processor = FindType("nadena.dev.ndmf.AvatarProcessor");
            var package = processor != null ? PackageInfo.FindForAssembly(processor.Assembly) : null;
            var bridge = Bridge.Resolve(FindType, package?.version);
            return ProcessClone(source, clone, bridge, warnings, materialCopyObserver, afterTransforming, tolerateLostMorphs, stopBeforeOptimizing,
                tolerateFailedPasses);
        }

        // The pose and blink previews read the avatar the way the board does:
        // a pass NDMF reports as failed is left out, and the others still apply.
        internal static NdmfExportPreparation PrepareForPreview(GameObject source, GameObject clone, ICollection<string> warnings) =>
            Prepare(source, clone, warnings, tolerateFailedPasses: ExportStageGuard.ContinueByDefault);

        internal static NdmfExportPreparation ProcessClone(GameObject source, GameObject clone, Bridge bridge,
            ICollection<string> warnings = null, Action<Material, Material> materialCopyObserver = null,
            Action<NdmfExportPreparation> afterTransforming = null, bool tolerateLostMorphs = false, bool stopBeforeOptimizing = false,
            bool tolerateFailedPasses = false)
        {
            RequireOwnedCopy(source, clone);
            EnsureCopyAvatarRoot(clone);
            // Preserve all included authoring, including disabled GameObjects;
            // NDMF/MA owns the build semantics and pass ordering for those tags.
            ResolveMaSceneReferences(clone);
            var lease = new NdmfExportPreparation();
            var sourceAssets = Dependencies(source);
            var cloneAssets = Dependencies(clone);
            lease.RememberUnsavedObjects();
            var requiredMorphs = ExportMorphs(clone);
            lease.CaptureShapes(clone);
            var callbacks = AvatarBuildCallbacks.For(clone);
            object context = null;
            IDisposable directoryScope = null;
            Exception processError = null;
            // Set once Optimizing starts, with the failed passes reported before it.
            var optimizing = false;
            var failedBeforeOptimizing = 0;
            bool Continues() => tolerateFailedPasses || IsSuccessful(bridge, context);
            try
            {
                try
                {
                    DetachExternalSceneReferences(clone, cloneAssets, warnings);
                    lease.IsolateSharedAssets(clone, sourceAssets, cloneAssets, materialCopyObserver);
                    // Legacy NDMF plugins (including LightLimitChanger) add
                    // subassets directly to context.AssetContainer. A null
                    // root selects NullAssetSaver and breaks every such pass.
                    // Use an exclusively owned folder for this export lease.
                    lease.CreateTemporaryAssetDirectory();
                    directoryScope = (IDisposable)Invoke(() => bridge.DirectoryScope.Invoke(new object[] { lease.temporaryAssetPath }));
                    // The VRChat SDK's callbacks before NDMF's, which makes its context.
                    lease.RunCallbacks(callbacks, AvatarBuildCallbacks.NdmfTransformingOrder, clone, warnings, tolerateFailedPasses);
                    if (bridge.PrimaryPlatform == null)
                        context = Invoke(() => bridge.Context.Invoke(new object[] { clone, lease.temporaryAssetPath, true }));
                    else
                    {
                        var platform = Invoke(() => bridge.PrimaryPlatform.Invoke(null, new object[] { clone })) ??
                            Invoke(() => bridge.GenericPlatform.GetValue(null));
                        if (platform == null) throw new InvalidOperationException(CompatibilityMessage);
                        context = Invoke(() => bridge.Context.Invoke(new object[] { clone, lease.temporaryAssetPath, platform, true }));
                    }
#if UNITY_5_3_OR_NEWER
                    RetainCopySceneForReport(clone, context);
#endif
                    lease.ObjectRegistry = context.GetType().GetProperty("ObjectRegistry", BindingFlags.Public | BindingFlags.Instance)?.GetValue(context);
                    try
                    {
                        Invoke(() => bridge.Process.Invoke(null, new[] { context, bridge.First, bridge.Generating }));
                        if (Continues())
                        {
                            // MA treats missing attachment targets as NonFatal,
                            // which NDMF.Successful does not reject, and leaves
                            // that object unattached. After the official
                            // resolvers and generators have run, ensure included
                            // attachments are safe, and warn about each one MA
                            // will leave unattached instead of failing the export.
                            ResolveMaSceneReferences(clone);
                            ValidateSource(clone, unresolvedTargets: warnings ?? new List<string>());
                            DetachExternalSceneReferences(clone, Dependencies(clone), warnings);
                            Invoke(() => bridge.Process.Invoke(null, new[] { context, bridge.Transforming, bridge.Transforming }));
                        }
                        if (Continues())
                        {
                            lease.RunCallbacks(callbacks, AvatarBuildCallbacks.VrcFuryOrder, clone, warnings, tolerateFailedPasses);
                            lease.ApplyVrcFury(clone, warnings, () => Invoke(() => bridge.Serialize.Invoke(context, null)));
                            lease.RunCallbacks(callbacks, AvatarBuildCallbacks.NdmfOptimizingOrder, clone, warnings, tolerateFailedPasses);
                            // Prepared identities must be available while export
                            // evaluates the committed controller, before AAO.
                            lease.CaptureRendererReplacements(clone, context);
                            lease.RequireMorphs(requiredMorphs, clone, tolerateLostMorphs, warnings);
                            // Phase-end cleanup commits MA's virtual controller.
                            // The callback reads the avatar after Transforming.
                            // Only export callers continue into Optimizing, where
                            // the callback has declared/remapped morph dependencies.
                            // Previews (no callback, or stopBeforeOptimizing) stop
                            // here and retain their captured renderer IDs.
                            if (afterTransforming != null) afterTransforming(lease);
                            if (afterTransforming != null && !stopBeforeOptimizing)
                            {
                                // Every Optimizing pass sees the root as a normal NDMF build
                                // does. The one exception stands in for the com.vrmc.vrm
                                // Vrm10Instance, for which AAO skips the root controller: it
                                // does not know the bundled one, and without a platform
                                // component it parses the root controller and throws on null.
                                var animator = clone.GetComponent<Animator>();
                                UnityEditor.Animations.AnimatorStateMachine placeholderLayer = null;
                                var placeholder = animator != null && animator.runtimeAnimatorController == null
                                    && clone.GetComponent<VRVlog.LilToonExporter.Vendor.UniVRM10.Vrm10Instance>() != null
                                    && AvatarOptimizerParsesRootController(clone)
                                    ? PlaceholderController(out placeholderLayer) : null;
                                if (placeholder != null) animator.runtimeAnimatorController = placeholder;
                                failedBeforeOptimizing = FailedPasses(context)?.Count ?? -1;
                                optimizing = true;
                                try { Invoke(() => bridge.Process.Invoke(null, new[] { context, bridge.Optimizing, bridge.Optimizing })); }
                                finally
                                {
                                    if (placeholder != null)
                                    {
                                        if (animator != null && animator.runtimeAnimatorController == placeholder) animator.runtimeAnimatorController = null;
                                        Object.DestroyImmediate(placeholderLayer);
                                        Object.DestroyImmediate(placeholder);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception error) { processError = error; }
                    try { Invoke(() => bridge.Finish.Invoke(context, null)); }
                    catch (Exception error)
                    {
                        processError = processError == null ? error : new AggregateException(processError, error);
                    }
                    if (processError != null)
                    {
                        // A user cancellation in expression sampling remains a
                        // cancellation after Finish and owned-asset cleanup.
                        if (processError is OperationCanceledException) throw processError;
                        throw MarkOptimizing(BuildFailure(context, processError), optimizing);
                    }
                    // NDMF records plugin exceptions instead of always rethrowing.
                    if (!IsSuccessful(bridge, context))
                    {
                        // A tolerant caller keeps the passes that succeeded when
                        // the report names every failure. A pass that failed in
                        // Optimizing is still retried without Optimizing.
                        var failed = tolerateFailedPasses ? FailedPasses(context) : null;
                        if (failed == null || failed.Count == 0 || (optimizing && failed.Count != failedBeforeOptimizing))
                            throw MarkOptimizing(BuildFailure(context, null), optimizing);
                        warnings?.Add(string.Format(ExporterLocalization.T(FailedPassesWarning),
                            string.Join("\n", failed.Select(entry => entry.Detail).Distinct().Take(8))));
                    }
                    // An upload runs the rest of the SDK's callbacks after NDMF's
                    // Optimizing and Finish. They belong with Optimizing: an export
                    // that leaves Optimizing out leaves them out too.
                    if (optimizing)
                    {
                        try { lease.RunCallbacks(callbacks, AvatarBuildCallbacks.Rest, clone, warnings, tolerateFailedPasses); }
                        catch (Exception error) when (!(error is OperationCanceledException)) { throw MarkOptimizing(error, true); }
                        lease.Completed = true;
                    }
                    lease.CaptureRendererReplacements(clone, context);
                    // The exporter callback validates scoped AAO mappings;
                    // legacy callers still require exact generated names.
                    if (afterTransforming == null) lease.RequireMorphs(requiredMorphs, clone, tolerateLostMorphs, warnings);
                    warnings?.Add(BuildApplied);
                    return lease;
                }
                finally
                {
                    try
                    {
                        if (context != null && Invoke(() => bridge.AssetSaver.GetValue(context)) is IDisposable saver) saver.Dispose();
                    }
                    finally
                    {
                        try { directoryScope?.Dispose(); }
                        finally { lease.CaptureGenerated(clone); }
                    }
                }
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        // The platform components for which AAO reads the platform's animators
        // instead of the root controller (AnimatorParser, avatar root animator).
        private static readonly string[] AvatarOptimizerPlatformTypes =
        {
            "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", "VRM.VRMBlendShapeProxy", "UniVRM10.Vrm10Instance",
        };

        // AAO's own conditions for parsing the root controller: it parses the
        // animators only when the avatar has an AAO component, and the root
        // controller only without a platform component. On a VRChat avatar a lent
        // controller would serve no one and only be exposed to other plugins.
        private static bool AvatarOptimizerParsesRootController(GameObject clone) =>
            !clone.GetComponents<Component>().Any(c => c != null && AvatarOptimizerPlatformTypes.Contains(c.GetType().FullName)) &&
            clone.GetComponentsInChildren<Component>(true).Any(IsAvatarOptimizerComponent);

        private static bool IsAvatarOptimizerComponent(Component component) =>
            component != null && ExportTypeNames.InheritsFrom(component.GetType(), ExportTypeNames.AaoAvatarTag);

        // The lent controller keeps one empty layer: Animator::Sample, which
        // AnimationMode.SampleAnimationClip calls (as plugins that photograph menu
        // icons do in Optimizing), crashes Unity on a controller with no layers.
        // The state machine is returned so that cleanup does not depend on a
        // plugin leaving the controller's layers in place.
        private static UnityEditor.Animations.AnimatorController PlaceholderController(out UnityEditor.Animations.AnimatorStateMachine stateMachine)
        {
            var controller = new UnityEditor.Animations.AnimatorController { hideFlags = HideFlags.HideAndDontSave };
            stateMachine = new UnityEditor.Animations.AnimatorStateMachine { name = "Base Layer", hideFlags = HideFlags.HideAndDontSave };
            controller.AddLayer(new UnityEditor.Animations.AnimatorControllerLayer { name = "Base Layer", defaultWeight = 1, stateMachine = stateMachine });
            return controller;
        }

        // A failure after Generating and Transforming succeeded: an export can
        // be prepared again without Optimizing and keep the outfit and mesh edits.
        private const string OptimizingFailureKey = "VRVlog.LilToonExporter.NdmfOptimizingFailure";

        private static Exception MarkOptimizing(Exception failure, bool optimizing)
        {
            if (optimizing) failure.Data[OptimizingFailureKey] = true;
            return failure;
        }

        internal static bool FailedInOptimizing(Exception error) => ExceptionChain.Any(error, value => value.Data.Contains(OptimizingFailureKey));

        private static bool IsSuccessful(Bridge bridge, object context) =>
            Invoke(() => bridge.Successful.GetValue(context)) is bool success && success;

        private static void RequireOwnedCopy(GameObject source, GameObject clone)
        {
            if (source == null || clone == null) throw new ArgumentNullException(source == null ? nameof(source) : nameof(clone));
            if (source == clone || clone.transform.IsChildOf(source.transform) || source.transform.IsChildOf(clone.transform) || EditorUtility.IsPersistent(clone))
                throw new InvalidOperationException("NDMF の準備には元のアバターから独立した書き出し用コピーが必要です。");
        }

        private static HashSet<Object> Dependencies(GameObject root) => Dependencies(root == null
            ? Array.Empty<Object>()
            : root.GetComponentsInChildren<Component>(true).Cast<Object>().Concat(new Object[] { root }));

        private static HashSet<Object> Dependencies(IEnumerable<Object> roots)
        {
            // CollectDependencies omits unsaved references in the native Editor.
            // Traverse the live serialized graph so copy ownership also covers
            // generated meshes and nested, unsaved authoring settings.
            var result = new HashSet<Object>();
            var pending = new Queue<Object>(roots);
            while (pending.Count > 0)
            {
                var value = pending.Dequeue();
                if (value == null || !result.Add(value) || value is Shader || value is ComputeShader || value is MonoScript) continue;
                foreach (var reference in References(value))
                {
                    // Every component of our hierarchy is already a root. An
                    // external scene edge must be diagnosed on its holder,
                    // not pull another avatar's assets into this ownership set.
                    if (!(reference is GameObject) && !(reference is Component)) pending.Enqueue(reference);
                }
            }
            return result;
        }

        private static bool IsMutableAsset(Object value) => value != null &&
            !(value is GameObject) && !(value is Component) && !(value is Shader) &&
            !(value is ComputeShader) && !(value is MonoScript);

        private static List<Object> References(Object value)
        {
            var result = new List<Object>();
            // Mesh/texture payloads can contain millions of scalar elements,
            // but do not contain asset references that need remapping here.
            if (value is Mesh || value is Texture) return result;
            SerializedReferences.Visit(value, property =>
            {
                if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue != null)
                    result.Add(property.objectReferenceValue);
                return false;
            });
            return result;
        }

        private static void DetachExternalSceneReferences(GameObject clone, HashSet<Object> cloneAssets, ICollection<string> warnings = null)
        {
            // Instantiate remaps scene references on cloned components, but a
            // component can still point at another object in the scene, and a
            // shared ScriptableObject into the original rig. Build passes must
            // not reach either, and no matching transform is guessed after
            // exclusions or mesh edits. A component of the copy loses the
            // reference, as the avatar a VRChat upload builds does. A shared
            // asset stops the build: clearing it would edit the original.
            var holders = clone.GetComponentsInChildren<Component>(true).Where(value => value != null).Cast<Object>()
                .Concat(cloneAssets.Where(IsMutableAsset)).Distinct();
            var detached = new List<(Component Holder, string Field, string Target)>();
            try
            {
                foreach (var holder in holders)
                {
                    if (holder is Mesh || holder is Texture) continue;
                    SerializedReferences.Visit(holder, property =>
                    {
                        if (property.propertyType != SerializedPropertyType.ObjectReference) return false;
                        var reference = property.objectReferenceValue;
                        var target = reference is GameObject gameObject ? gameObject.transform :
                            (reference as Component)?.transform;
                        if (target == null || EditorUtility.IsPersistent(reference) || IsWithinCopy(target, clone)) return false;
                        if (!(holder is Component component))
                            throw new InvalidOperationException(holder.name + " (" + holder.GetType().Name + ") / " + property.propertyPath +
                                ": 設定に書き出し用コピーの外部を指すシーン参照が残っています。参照先: " + ScenePath(target) +
                                "。元のアバターやシーンを保護するため NDMF の処理を中止しました。" +
                                "対象コンポーネントの参照先を同じアバター内に設定し、衣装だけでなくアバター全体を選んで書き出してください。");
                        detached.Add((component,
                            ArrayElementSuffix.Replace(property.propertyPath, ""), ScenePath(target)));
                        property.objectReferenceValue = null;
                        return true;
                    });
                }
            }
            finally
            {
                // One line for each field: a PhysBone with many colliders is one
                // setting to fix, not one line for each collider. A shared asset
                // stopping the build leaves the lines for what was already removed.
                foreach (var field in detached.GroupBy(item => (item.Holder, item.Field)))
                {
                    var count = field.Count();
                    var format = ExporterLocalization.T(count == 1 ? ExternalReferenceWarning : ExternalReferencesWarning);
                    warnings?.Add(string.Format(format, PathFromRoot(field.Key.Holder.transform, clone.transform) + " (" + field.Key.Holder.GetType().Name + ")",
                        field.Key.Field, field.First().Target, count));
                }
            }
        }

        private static readonly System.Text.RegularExpressions.Regex ArrayElementSuffix =
            new System.Text.RegularExpressions.Regex(@"\.Array\.data\[\d+\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static bool IsWithinCopy(Transform target, GameObject clone) =>
            target == clone.transform || target.IsChildOf(clone.transform);

        private static string ScenePath(Transform target)
        {
            var names = new Stack<string>();
            for (var node = target; node != null; node = node.parent) names.Push(node.name);
            return string.Join("/", names);
        }

        // The owned copy keeps the avatar's name but sits under a staging host,
        // so name the object from the avatar the user selected.
        private static string PathFromRoot(Transform target, Transform root)
        {
            var names = new Stack<string>();
            for (var node = target; node != null && node != root; node = node.parent) names.Push(node.gameObject.name);
            names.Push(root.gameObject.name);
            return string.Join("/", names);
        }

        private static void ResolveMaSceneReferences(GameObject clone)
        {
            // MA deliberately falls back to the avatar-relative path when a
            // serialized targetObject belongs to a previous avatar. Resolve
            // that supported reference on our copy before inspecting raw edges.
            // Shared assets and ordinary component references remain untouched.
            var type = FindType(MaNamespace + "AvatarObjectReference");
            var resolve = type?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(SerializedProperty) }, null);
            if (resolve?.ReturnType != typeof(GameObject)) return;
            foreach (var component in clone.GetComponentsInChildren<Component>(true))
            {
                if (component == null || !IsMaTag(component.GetType())) continue;
                if (FollowingProperty(component) == "mergeTargetObject")
                {
                    var target = ReadMaDirectTargetWithoutPath(component);
                    if (target != null && IsWithinCopy(target.transform, clone))
                    {
                        // Use the same public authoring API as MA's inspector,
                        // including its avatar-root sentinel and cache update.
                        var reference = component.GetType().GetField("mergeTarget", BindingFlags.Instance | BindingFlags.Public)?.GetValue(component);
                        var set = reference?.GetType().GetMethod("Set", new[] { typeof(GameObject) });
                        if (set == null) throw new InvalidOperationException(CompatibilityMessage);
                        Invoke(() => { set.Invoke(reference, new object[] { target }); return null; });
                    }
                }
                SerializedReferences.Visit(component, property =>
                {
                    if (property.propertyType != SerializedPropertyType.Generic || property.type != type.Name) return false;
                    var direct = property.FindPropertyRelative("targetObject");
                    var path = property.FindPropertyRelative("referencePath");
                    if (direct?.propertyType != SerializedPropertyType.ObjectReference ||
                        path?.propertyType != SerializedPropertyType.String || string.IsNullOrEmpty(path.stringValue)) return false;
                    var stale = direct.objectReferenceValue as GameObject;
                    if (stale == null || EditorUtility.IsPersistent(stale) || IsWithinCopy(stale.transform, clone)) return false;
                    var resolved = Invoke(() => resolve.Invoke(null, new object[] { property })) as GameObject;
                    // Merge Armature's runtime getter includes MA's own
                    // special handling for duplicated Armature transforms.
                    // Preserve that effective target instead of choosing one.
                    if (property.propertyPath == "mergeTarget" && FollowingProperty(component) == "mergeTargetObject")
                        resolved = ReadFollowingTarget(component, "mergeTargetObject")?.gameObject;
                    if (resolved == null || !IsWithinCopy(resolved.transform, clone)) return false;
                    direct.objectReferenceValue = resolved;
                    return true;
                });
            }
        }

        private static bool IsMaTag(Type type) => ExportTypeNames.InheritsFrom(type, ExportTypeNames.MaAvatarTag);

        private void IsolateSharedAssets(GameObject clone, HashSet<Object> sourceAssets, HashSet<Object> cloneAssets,
            Action<Material, Material> materialCopyObserver)
        {
            // NullAssetSaver treats every nonpersistent asset as mutable. A
            // scene avatar can legitimately own unsaved meshes, clips, menus,
            // materials or textures; Instantiate(GameObject) shares these.
            var candidates = cloneAssets.Where(IsMutableAsset).ToArray();
            var toCopy = new HashSet<Object>(candidates.Where(value => sourceAssets.Contains(value) && !EditorUtility.IsPersistent(value)));
            if (toCopy.Count == 0) return;
            var references = candidates.ToDictionary(value => value, value => References(value).ToArray());
            // A persistent container may currently reference an unsaved child.
            // Copy that container too, so redirecting the child never edits it.
            bool added;
            do
            {
                added = false;
                foreach (var value in candidates)
                    if (EditorUtility.IsPersistent(value) && !toCopy.Contains(value) && references[value].Any(toCopy.Contains))
                        added |= toCopy.Add(value);
            } while (added);
            var replacements = new Dictionary<Object, Object>();
            foreach (var value in toCopy)
            {
                Object copy;
                try
                {
                    // Unity's native Instantiate remapper asserts on an
                    // Animator graph's strong state/behaviour pointers.
                    // Copy serialized fields, then redirect every reference in
                    // the same owned replacement map used below.
                    if (value is UnityEditor.Animations.AnimatorStateMachine)
                    {
                        copy = new UnityEditor.Animations.AnimatorStateMachine();
                        EditorUtility.CopySerialized(value, copy);
                    }
                    else if (value is UnityEditor.Animations.AnimatorState)
                    {
                        copy = new UnityEditor.Animations.AnimatorState();
                        EditorUtility.CopySerialized(value, copy);
                    }
                    else copy = Object.Instantiate(value);
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException(value.name + ": 未保存のアバター素材を一時コピーに分離できません。素材をプロジェクト内のアセットとして保存してから書き出してください。", error);
                }
                if (copy == null || copy == value) throw new InvalidOperationException("アバター素材の一時コピーを作成できませんでした。");
                generated.Add(copy);
                copy.name = value.name;
                replacements.Add(value, copy);
                isolatedAssets.Add(value, copy);
                if (copy is Material material && value is Material original) materialCopyObserver?.Invoke(material, original);
            }
            var copiedDependencies = Dependencies(replacements.Values)
                .Where(value => IsMutableAsset(value) && !EditorUtility.IsPersistent(value) &&
                    !sourceAssets.Contains(value) && !cloneAssets.Contains(value)).ToArray();
            generated.UnionWith(copiedDependencies);
            var targets = clone.GetComponentsInChildren<Component>(true).Where(value => value != null).Cast<Object>()
                .Concat(replacements.Values).Concat(copiedDependencies)
                .Concat(cloneAssets.Where(value => IsMutableAsset(value) && !sourceAssets.Contains(value) && !EditorUtility.IsPersistent(value)))
                .Distinct();
            foreach (var target in targets)
            {
                if (target is Mesh || target is Texture) continue;
                SerializedReferences.Replace(target, replacements);
            }
        }

        private void RememberUnsavedObjects()
        {
            if (unsavedBeforeBuild != null) return;
            unsavedBeforeBuild = new HashSet<Object>(Resources.FindObjectsOfTypeAll<Object>().Where(value =>
                !(value is GameObject) && !(value is Component) && !EditorUtility.IsPersistent(value)));
        }

        private void CaptureGenerated(GameObject clone)
        {
            foreach (var value in Dependencies(clone))
                if (value != null && !(value is GameObject) && !(value is Component) &&
                    !EditorUtility.IsPersistent(value) && !unsavedBeforeBuild.Contains(value)) generated.Add(value);
        }

        // NDMF saves every unsaved object the copy references into the temporary
        // folder, so deleting the folder would destroy these with it.
        private void TakeOwnObjectsOutOfTemporaryFolder(string folder)
        {
            if (unsavedBeforeBuild == null) return;
            foreach (var value in unsavedBeforeBuild)
                if (value != null && EditorUtility.IsPersistent(value) &&
                    AssetDatabase.GetAssetPath(value).StartsWith(folder + "/", StringComparison.Ordinal))
                {
                    // The folder must still be deleted, and a failure here must not hide why the export failed.
                    try { AssetDatabase.RemoveObjectFromAsset(value); }
                    catch (Exception exception) { Debug.LogWarning("VR Vlog: 一時データから取り出せませんでした: " + value.name + "\n" + exception.Message); }
                }
        }

        private static HashSet<string> ExportMorphs(GameObject root)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (root == null) return result;
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = renderer.sharedMesh;
                if (mesh == null) continue;
                for (var index = 0; index < mesh.blendShapeCount; index++)
                {
                    var name = mesh.GetBlendShapeName(index);
                    if (name.StartsWith("__VRVlog_Menu_", StringComparison.Ordinal) ||
                        name.StartsWith("__VRVlog_Anim_", StringComparison.Ordinal) ||
                        name.StartsWith("__VRVlog_Blink_", StringComparison.Ordinal) ||
                        name.StartsWith("__VRVlog_BlinkNone_", StringComparison.Ordinal)) result.Add(name);
                }
            }
            return result;
        }

        public void Dispose()
        {
            try
            {
                foreach (var value in generated)
                    if (value != null && !EditorUtility.IsPersistent(value)) Object.DestroyImmediate(value);
                generated.Clear();
                isolatedAssets.Clear();
                rendererReplacements.Clear();
                ambiguousRendererReplacements.Clear();
                shapesBeforeProcessing.Clear();
                preparedRoot = null;
            }
            finally
            {
                if (temporaryAssetPath != null)
                {
                    var path = temporaryAssetPath;
                    var guid = temporaryAssetGuid;
                    temporaryAssetPath = temporaryAssetGuid = null;
                    // A folder left here is removed by the next cleanup.
                    liveTemporaryAssetPaths.Remove(path);
                    // Do not remove a replacement folder or a moved/user asset.
                    if (AssetDatabase.IsValidFolder(path) && AssetDatabase.AssetPathToGUID(path) == guid)
                    {
                        TakeOwnObjectsOutOfTemporaryFolder(path);
                        if (!AssetDatabase.DeleteAsset(path))
                            Debug.LogWarning("VR Vlog: 書き出しの一時データを削除できませんでした: " + path);
                    }
                }
            }
        }

        private void CreateTemporaryAssetDirectory()
        {
            DeleteStaleTemporaryAssetDirectories();
            var name = TemporaryAssetFolderPrefix + Guid.NewGuid().ToString("N");
            var guid = AssetDatabase.CreateFolder("Assets", name);
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(guid) || path != "Assets/" + name || !AssetDatabase.IsValidFolder(path))
            {
                if (AssetDatabase.IsValidFolder("Assets/" + name)) AssetDatabase.DeleteAsset("Assets/" + name);
                throw new InvalidOperationException("書き出し用の一時保存先を作成できませんでした。UnityプロジェクトのAssetsフォルダーへの書き込み権限と空き容量を確認してください。");
            }
            temporaryAssetPath = path;
            temporaryAssetGuid = guid;
            liveTemporaryAssetPaths.Add(path);
        }

#if UNITY_5_3_OR_NEWER
        [InitializeOnLoadMethod]
        private static void DeleteStaleTemporaryAssetDirectoriesOnLoad() =>
            EditorApplication.delayCall += DeleteStaleTemporaryAssetDirectories;
#endif

        // Removes the folders of earlier exports that ended without Dispose,
        // at editor start, after each reload and before each new folder.
        internal static void DeleteStaleTemporaryAssetDirectories()
        {
            foreach (var path in AssetDatabase.GetSubFolders("Assets"))
            {
                if (!IsTemporaryAssetFolderName(path.Substring("Assets/".Length)) || liveTemporaryAssetPaths.Contains(path)) continue;
                if (!AssetDatabase.DeleteAsset(path))
                    Debug.LogWarning("VR Vlog: 以前の書き出しの一時データを削除できませんでした: " + path);
            }
        }

        internal static bool IsTemporaryAssetFolderName(string name) =>
            name.Length == TemporaryAssetFolderPrefix.Length + 32 &&
            name.StartsWith(TemporaryAssetFolderPrefix, StringComparison.Ordinal) &&
            name.Skip(TemporaryAssetFolderPrefix.Length).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        private struct FailedPass
        {
            internal string Detail;
            internal Exception Exception;
        }

        // The Error and InternalError entries of NDMF's report, or null when
        // the report cannot be read.
        private static List<FailedPass> FailedPasses(object context)
        {
            try
            {
                var report = ReadDiagnosticMember(context, "ErrorReport") ?? ReadDiagnosticMember(context, "_report");
                if (!(ReadDiagnosticMember(report, "Errors") is System.Collections.IEnumerable errors)) return null;
                var failed = new List<FailedPass>();
                foreach (var entry in errors)
                {
                    var error = ReadDiagnosticMember(entry, "TheError");
                    var severity = ReadDiagnosticMember(error, "Severity")?.ToString();
                    if (severity != "Error" && severity != "InternalError") continue;
                    var plugin = ReadDiagnosticMember(entry, "Plugin");
                    var pluginName = ReadDiagnosticMember(plugin, "DisplayName") as string ?? "NDMF";
                    var pass = ReadDiagnosticMember(entry, "PassName") as string;
                    var exception = ReadDiagnosticMember(error, "Exception") as Exception;
                    var message = exception?.Message ?? error?.GetType().GetMethod("ToMessage", Type.EmptyTypes)?.Invoke(error, null) as string;
                    if (string.IsNullOrWhiteSpace(message)) message = "処理中にエラーが発生しました";
                    var detail = pluginName + (string.IsNullOrWhiteSpace(pass) ? "" : " / " + pass) + ": " + message.Trim();
                    if (detail.Length > 900) detail = detail.Substring(0, 900) + "…";
                    failed.Add(new FailedPass { Detail = detail, Exception = exception });
                }
                return failed;
            }
            catch { return null; }
        }

        private static InvalidOperationException BuildFailure(object context, Exception cause)
        {
            var failed = FailedPasses(context) ?? new List<FailedPass>();
            var details = failed.Select(entry => entry.Detail).Distinct().Take(8).ToList();
            var exceptions = new List<Exception>();
            if (cause != null) exceptions.Add(cause);
            exceptions.AddRange(failed.Select(entry => entry.Exception).Where(exception => exception != null));
            var summary = "書き出し用コピーの処理を完了できませんでした\n元のアバターは変更していません";
            if (details.Count > 0) summary += "\n\n" + string.Join("\n", details);
            else if (cause != null) summary += "\n\n" + cause.Message;
            summary += "\n\nNDMFコンソールで該当ツールを開いて対象のオブジェクトを確認\n「詳細をコピー」で原因の情報をコピー";
            var inner = exceptions.Count == 1 ? exceptions[0] : exceptions.Count > 1 ? new AggregateException(exceptions) : null;
            return new InvalidOperationException(summary, inner);
        }

        private static object ReadDiagnosticMember(object owner, string name)
        {
            if (owner == null) return null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var type = owner.GetType();
            return type.GetProperty(name, flags)?.GetValue(owner) ?? type.GetField(name, flags)?.GetValue(owner);
        }

        private static Type FindType(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            return null;
        }

        private static object Invoke(Func<object> operation)
        {
            try { return operation(); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }

        // The phase-limited entry point and Finish are internal in the official
        // 1.6.0, 1.7.10, 1.8.3, 1.13.0, 1.14.8, 1.15.1, 1.15.3 and 1.15.4 sources. Validate the whole
        // bridge before any processing. The same context must span every range
        // so plugins run once and the final extension cleanup can publish their
        // mappings. Before 1.8.0 NDMF has no platforms: the context takes no
        // platform, and Resolving is the first phase (1.8.0 adds FirstChance and
        // PlatformInit before it, reached through the internal First).
        internal sealed class Bridge
        {
            internal ConstructorInfo Context, DirectoryScope;
            internal MethodInfo Process, Finish, Serialize, PrimaryPlatform;
            internal PropertyInfo Successful, AssetSaver, GenericPlatform;
            internal object First, Generating, Transforming, Optimizing;

            internal static Bridge Resolve(Func<string, Type> find, string version)
            {
                const BindingFlags publicInstance = BindingFlags.Public | BindingFlags.Instance;
                const BindingFlags staticMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                if (!DependencyPolicy.SupportsNdmf(version)) throw new InvalidOperationException(CompatibilityMessage);
                var processor = find("nadena.dev.ndmf.AvatarProcessor");
                var context = find("nadena.dev.ndmf.BuildContext");
                var phase = find("nadena.dev.ndmf.BuildPhase");
                var provider = find("nadena.dev.ndmf.platform.INDMFPlatformProvider");
                var registry = find("nadena.dev.ndmf.platform.PlatformRegistry");
                var generic = find("nadena.dev.ndmf.platform.GenericPlatform");
                var directory = find("nadena.dev.ndmf.OverrideTemporaryDirectoryScope");
                if (new[] { processor, context, phase, directory }.Any(t => t == null))
                    throw new InvalidOperationException(CompatibilityMessage);
                var platforms = provider != null;
                if (platforms && (registry == null || generic == null)) throw new InvalidOperationException(CompatibilityMessage);
                var result = new Bridge
                {
                    Context = context.GetConstructor(platforms
                        ? new[] { typeof(GameObject), typeof(string), provider, typeof(bool) }
                        : new[] { typeof(GameObject), typeof(string), typeof(bool) }),
                    DirectoryScope = directory.GetConstructor(new[] { typeof(string) }),
                    Process = processor.GetMethod("ProcessAvatar", staticMembers, null, new[] { context, phase, phase }, null),
                    Finish = context.GetMethod("Finish", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                    Serialize = context.GetMethod("Serialize", publicInstance, null, Type.EmptyTypes, null),
                    Successful = context.GetProperty("Successful", publicInstance),
                    AssetSaver = context.GetProperty("AssetSaver", publicInstance),
                    PrimaryPlatform = registry?.GetMethod("GetPrimaryPlatformForAvatar", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameObject) }, null),
                    GenericPlatform = generic?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static),
                    First = platforms ? phase.GetProperty("First", staticMembers)?.GetValue(null) : phase.GetField("Resolving", staticMembers)?.GetValue(null),
                    Generating = phase.GetField("Generating", staticMembers)?.GetValue(null),
                    Transforming = phase.GetField("Transforming", staticMembers)?.GetValue(null),
                    Optimizing = phase.GetField("Optimizing", staticMembers)?.GetValue(null)
                };
                if (result.Context == null || result.DirectoryScope == null || !typeof(IDisposable).IsAssignableFrom(directory) ||
                    result.Process?.ReturnType != typeof(void) || result.Finish?.ReturnType != typeof(void) || result.Serialize?.ReturnType != typeof(void) ||
                    result.Successful?.PropertyType != typeof(bool) || result.Successful.GetMethod == null || result.AssetSaver?.GetMethod == null ||
                    (platforms && (result.PrimaryPlatform?.ReturnType != provider || result.GenericPlatform?.PropertyType != provider)) ||
                    !phase.IsInstanceOfType(result.First) || !phase.IsInstanceOfType(result.Generating) || !phase.IsInstanceOfType(result.Transforming) ||
                    !phase.IsInstanceOfType(result.Optimizing))
                    throw new InvalidOperationException(CompatibilityMessage);
                return result;
            }
        }
    }
}
