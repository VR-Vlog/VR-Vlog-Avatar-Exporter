using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRVlog.LilToonExporter.Compatibility;

namespace VRVlog.LilToonExporter.LanTransfer
{
    public sealed partial class AppTransferPanel
    {
        internal bool ReviewFormVisible => AtForm && !Detailed && built && !embedded &&
            consentToggle?.panel != null && createButton?.panel != null &&
            consentToggle.visible && createButton.visible && form.visible &&
            form.resolvedStyle.display != UnityEngine.UIElements.DisplayStyle.None;
        internal bool ReviewConsent => consented || (consentToggle?.value ?? false);

        internal bool CanReview(GameObject requested, bool allowRestore)
        {
            if (requested == null || !AtForm || Detailed || embedded || ReviewConsent) return false;
            if (avatar != null) return avatar == requested;
            if (!allowRestore || !unboundOnEnable || Window == null) return false;
            // Author and terms are drawn by IMGUI. Check the live values as well as the
            // UI Toolkit name callback so edits to an empty form are not discarded.
            return !exporterResolved || (exporter != null && initialTerms != null && exporter.TermsKey() == initialTerms);
        }

        internal void CheckFields(TransferReview.Report report)
        {
            if (!(Exporter is AppTransferExport api) || !AppTransferExport.TransferSettingsReadable)
            {
                report.status = "settings_unavailable";
                return;
            }
            report.nameOK = AppTransferFlow.HasListedName(avatarName) && AppTransferFlow.NameFits(avatarName);
            report.authorOK = api.HasAuthor();
            report.fields = api.CountTransferTerms(out report.defaults);
            report.status = !report.nameOK || !report.authorOK ? "missing_input" :
                report.fields != 12 ? "unknown_terms" : !report.defaults ? "review_terms" : "ready_for_review";
        }
    }

    // User-initiated, one-way snapshot. No requests, file watcher, network or automatic export.
    internal static class TransferReview
    {
        internal const string Menu = ExporterMenu.MenuBar + "転送準備をチェック（Muse用）";
        internal const string Shortcut = " %#&j";
        [Serializable]
        internal sealed class Report
        {
            public int schema = 1;
            public string run = Guid.NewGuid().ToString("N");
            public string source;
            public string version;
            public string status;
            public string checkedUtc;
            public bool formOpen, nameOK, authorOK, defaults;
            public int fields;
        }

        private static GameObject target;
        private static Report pending;
        private static double deadline;
        private const string RequestFlag = "-vrvlogTransferReview=";
        private const string Consumed = "VRVlog.TransferReview.Consumed";
        private static string startupRun;
        private static double startupDeadline, stableSince;
        private static int stableScene;

        // Explicit CLI path. The only input is an opaque run ID.
        internal static string RequestedRun(string[] args)
        {
            var flags = args.Where(s => s.StartsWith(RequestFlag, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (flags.Length != 1) return null;
            var value = flags[0].Substring(RequestFlag.Length);
            return value.Length == 32 && Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty
                ? id.ToString("N") : null;
        }

        [InitializeOnLoadMethod]
        private static void OnEditorStart()
        {
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            startupRun = RequestedRun(Environment.GetCommandLineArgs());
            if (startupRun == null) return;
            if (SessionState.GetString(Consumed, "") == startupRun) { startupRun = null; return; }
            startupDeadline = EditorApplication.timeSinceStartup + 180;
            stableSince = -1;
            EditorApplication.update -= WaitForScene;
            EditorApplication.update += WaitForScene;
        }

        private static void WaitForScene()
        {
            var now = EditorApplication.timeSinceStartup;
            var scene = SceneManager.GetActiveScene();
            var ready = !Busy() && scene.IsValid() && scene.isLoaded && !scene.isSubScene && !string.IsNullOrEmpty(scene.path);
            if (!ready || stableScene != scene.handle || stableSince < 0)
            {
                stableSince = ready ? now : -1;
                stableScene = scene.handle;
            }
            if (now < startupDeadline && (!ready || now - stableSince < 2)) return;
            var run = ConsumeStartup();
            if (run != null) StartReview("startup", run, !ready || now - stableSince < 2);
        }

        private static string ConsumeStartup()
        {
            EditorApplication.update -= WaitForScene;
            var run = startupRun;
            startupRun = null;
            if (run != null) SessionState.SetString(Consumed, run);
            return run;
        }

        // Only the manual menu uses the current selection.
        [MenuItem(Menu + Shortcut, false, ExporterMenu.MenuBarPriority + 2)]
        private static void Begin()
        {
            ConsumeStartup();
            StartReview("manual");
        }

        internal static GameObject ReviewTarget(string source, GameObject[] candidates, GameObject[] selected)
            => source == "manual" ? Choose(candidates, selected) :
               candidates.Length == 1 ? candidates[0] : null;

        private static void StartReview(string source, string run = null, bool timedOut = false)
        {
            if (pending != null) return;
            pending = new Report { source = source };
            if (run != null) pending.run = run;
            try
            {
                pending.version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TransferReview).Assembly)?.version;
                if (timedOut) { Finish("startup_timeout"); return; }
                if (Busy()) { Finish("busy"); return; }
                if (!CloudTransferAvailability.Enabled || DependencyDiagnostics.Error(DependencyDiagnostics.Installed()) != null)
                { Finish("dependencies"); return; }
                var scene = SceneManager.GetActiveScene();
                if (!scene.IsValid() || !scene.isLoaded ||
                    (source != "manual" && !SingleUserScene(scene)) ||
                    UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
                { Finish("scene_required"); return; }
                var all = Candidates(scene);
                target = ReviewTarget(source, all, Selection.gameObjects);
                if (target == null) { Finish(all.Length == 0 ? "no_avatar" : "select_root"); return; }
                if (!ValidAvatar(target)) { Finish("invalid_avatar"); return; }
                if (Conflict(true)) { Finish("other_form"); return; }
                var restored = AppTransferPanel.Live.SingleOrDefault();
                var reusingEmpty = restored != null && restored.Avatar == null;
                AppTransferWindow.Open(target);
                if (reusingEmpty)
                {
                    if (restored.Avatar != target || Conflict(false)) { Finish("interrupted"); return; }
                    Debug.Log("VR Vlog: 転送準備で復元された空の画面を再利用しました。");
                }
                deadline = EditorApplication.timeSinceStartup + 90;
                EditorApplication.update += Check;
            }
            catch (Exception) { Finish("check_failed"); }
        }

        // Avatar tools may keep an auxiliary preview subscene open alongside the user scene.
        internal static bool SingleUserScene(Scene active)
        {
            if (active.isSubScene || string.IsNullOrEmpty(active.path)) return false;
            for (var i = 0; i < SceneManager.sceneCount; ++i)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene != active && scene.isLoaded && !scene.isSubScene) return false;
            }
            return true;
        }

        private static GameObject[] Candidates(Scene scene) =>
            scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Animator>())
                .Where(a => a.gameObject.activeInHierarchy && ExporterMenu.IsAvatarRoot(a.gameObject))
                .Select(a => a.gameObject).ToArray();

        internal static GameObject Choose(GameObject[] candidates, GameObject[] selected)
        {
            if (selected.Length > 1) return null;
            if (selected.Length == 1)
            {
                var chosen = selected[0];
                foreach (var candidate in candidates)
                    if (chosen == candidate || chosen.transform.IsChildOf(candidate.transform)) return candidate;
                // Never silently substitute a different avatar for an inactive or out-of-scene one.
                if (chosen.GetComponentInParent<Animator>(true) != null) return null;
            }
            return candidates.Length == 1 ? candidates[0] : null;
        }

        private static bool ValidAvatar(GameObject root)
        {
            var animator = root.GetComponent<Animator>();
            return root.activeInHierarchy && animator != null && animator.avatar != null &&
                animator.avatar.isValid && animator.avatar.isHuman &&
                animator.GetBoneTransform(HumanBodyBones.Head) != null && animator.GetBoneTransform(HumanBodyBones.Hips) != null &&
                root.GetComponentsInChildren<SkinnedMeshRenderer>().Any(m => m.enabled && m.sharedMesh != null && m.bones.Any(b => b != null));
        }

        private static bool Busy() => EditorApplication.isPlayingOrWillChangePlaymode ||
            EditorApplication.isCompiling || EditorApplication.isUpdating;

        private static bool Conflict(bool allowRestore) => AppTransferPanel.Live.Count > 1 ||
            AppTransferPanel.Live.Any(p => !p.CanReview(target, allowRestore));

        private static void Check()
        {
            try
            {
                if (Busy() || !target || target.scene != SceneManager.GetActiveScene() || Conflict(false))
                { Finish("interrupted"); return; }
                var panel = AppTransferPanel.Live.SingleOrDefault();
                if (panel == null || !panel.ReviewFormVisible)
                {
                    if (EditorApplication.timeSinceStartup >= deadline) Finish("form_timeout");
                    return;
                }
                if (!ValidAvatar(target)) { Finish("invalid_avatar"); return; }
                if (pending.source != "manual" && (!SingleUserScene(target.scene) ||
                    ReviewTarget(pending.source, Candidates(target.scene), Array.Empty<GameObject>()) != target))
                { Finish("interrupted"); return; }
                pending.formOpen = true;
                panel.CheckFields(pending);
                Finish(pending.status);
            }
            catch (Exception) { Finish("check_failed"); }
        }

        private static void Finish(string status)
        {
            EditorApplication.update -= Check;
            var report = pending;
            pending = null;
            target = null;
            if (report == null) return;
            report.status = status;
            report.checkedUtc = DateTime.UtcNow.ToString("o");
            try
            {
                var library = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Library");
                Save(library, report);
            }
            catch (Exception)
            {
                Debug.LogError("VR Vlog: Library/VRVlogTransfer.json を保存できませんでした。前回の結果は使わないでください。");
                return;
            }
            if (status != "ready_for_review")
                Debug.LogWarning("VR Vlog: 転送準備の確認が必要です (" + status + ")。Library/VRVlogTransfer.json");
            else Debug.Log("VR Vlog: 転送準備を確認しました。Library/VRVlogTransfer.json");
        }

        internal static void Save(string library, Report report)
        {
            var file = Path.Combine(library, "VRVlogTransfer.json");
            if ((File.GetAttributes(library) & FileAttributes.ReparsePoint) != 0 ||
                (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Linked file");
            var temp = file + "." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.WriteLine(JsonUtility.ToJson(report, true));
            try
            {
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
