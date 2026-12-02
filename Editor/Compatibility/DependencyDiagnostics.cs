using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using static VRVlog.LilToonExporter.ExporterLocalization;

namespace VRVlog.LilToonExporter.Compatibility
{
    public static class DependencyDiagnostics
    {
        const string BackendAssembly = "VRVlog.LilToonExporter.Editor";
        const string BackendType = "VRVlog.LilToonExporter.ExperimentalExpressionCaptureWindow";
        const string BackendDefinition = "Packages/com.vrvlog.liltoon-vrm-exporter/Editor/VRVlog.LilToonExporter.Editor.asmdef";
        static bool backendReady;
        static string backendError;

        // Whether the backend Unity loaded has the board's entry point, the detailed transfer's
        // OpenForTransfer. Nothing is opened. Resolved at the point of use: it must not depend
        // on an InitializeOnLoadMethod callback having registered anything earlier.
        // Do not load DLLs from disk: only use the backend Unity actually loaded.
        public static bool BackendReady
        {
            get
            {
                if (backendReady) return true;
                backendError = null;
                try
                {
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (assembly.GetName().Name != BackendAssembly) continue;
                        var type = assembly.GetType(BackendType, false);
                        var method = type?.GetMethod("OpenForTransfer", BindingFlags.Public | BindingFlags.Static,
                            null, new[] { typeof(GameObject) }, null);
                        if (method == null || method.ReturnType != typeof(bool))
                        {
                            backendError = "書き出し画面の入口が見つかりません";
                            break;
                        }
                        backendReady = true;
                        break;
                    }
                }
                catch (Exception exception) when (exception is TypeLoadException || exception is FileNotFoundException ||
                    exception is FileLoadException || exception is BadImageFormatException || exception is ArgumentException)
                {
                    backendError = exception.GetType().Name;
                }
                // A miss is not cached; a later assembly load can recover immediately.
                return backendReady;
            }
        }

        public static void RefreshBackend()
        {
            backendReady = false;
            backendError = null;
        }

        public static Dictionary<string, string> Installed()
        {
            var versions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var package in PackageInfo.GetAllRegisteredPackages()) versions[package.name] = package.version;
            // lilToon imported from its unitypackage registers no package.
            if (!versions.ContainsKey(LilToonInstallation.PackageName))
            {
                var assets = LilToonInstallation.FindUnderAssets();
                if (assets != null) versions[LilToonInstallation.PackageName] = assets.Version;
            }
            return versions;
        }

        public static string Version(Dictionary<string, string> packages, string name) =>
            packages.TryGetValue(name, out var version) ? version : null;

        // The exporter carries its own UniVRM, so the project's UniVRM (any
        // version, or none) is not a requirement.
        public static string Error(Dictionary<string, string> packages) => LilToonError(packages);

        static string LilToonError(Dictionary<string, string> packages) =>
            DependencyPolicy.LilToonError(Version(packages, LilToonInstallation.PackageName), T);

        public static bool IsBusy => EditorApplication.isCompiling || EditorApplication.isUpdating;

        // What the export and transfer windows show: the state, then what to do, one sentence a line
        // (no 。 or ください, the windows' wording rules).
        public const string BusyText = "Unityがパッケージを読み込み中です\n終わると自動で再確認します";
        public const string CompileErrorText = "Unityでコンパイルエラーが発生しています\nConsoleの赤いエラーを確認する\n黄色い更新通知だけでは書き出しを止めません";
        public const string NotReadyText = "書き出し処理の準備が終わっていません\n「再読み込み」を押す";

        public static string StartupError(Dictionary<string, string> packages)
        {
            if (IsBusy) return BusyText;
            // The lilToon message already names its own fix.
            var lilToonError = LilToonError(packages);
            if (lilToonError != null) return lilToonError;
            if (BackendReady) return null;
            if (EditorUtility.scriptCompilationFailed)
                return CompileErrorText;
            // The reason goes after it already translated: ExporterLocalization.T translates NotReadyText as a prefix.
            return NotReadyText + (backendError == null ? "" : "\n" + T(backendError));
        }

        public static void ReloadBackend()
        {
            if (IsBusy) return;
            RefreshBackend();
            if (Error(Installed()) != null || BackendReady) return;
            // An explicit retry repairs stale import/compilation state without
            // editing package versions, project settings, or avatar assets.
            AssetDatabase.ImportAsset(BackendDefinition, ImportAssetOptions.ForceUpdate);
            CompilationPipeline.RequestScriptCompilation(RequestScriptCompilationOptions.CleanBuildCache);
        }

        public static string CreateReport()
        {
            var packages = Installed();
            var lilToon = LilToonInstallation.Find();
            var text = new StringBuilder();
            text.AppendLine("Unity: " + Application.unityVersion);
            foreach (var name in new[] { "com.vrvlog.liltoon-vrm-exporter", "jp.lilxyzw.liltoon",
                "com.vrchat.base", "com.vrchat.avatars", "nadena.dev.modular-avatar", "nadena.dev.ndmf" })
                text.AppendLine(name + ": " + (name == LilToonInstallation.PackageName && lilToon != null ? lilToon.Report() : DependencyPolicy.Display(Version(packages, name))));
            // Information only: the exporter compiles against its bundled UniVRM.
            foreach (var name in new[] { "com.vrmc.vrm", "com.vrmc.gltf" })
                text.AppendLine(name + " (not used by the exporter): " + DependencyPolicy.Display(Version(packages, name)));
            text.AppendLine("Status: " + (StartupError(packages) ?? "Ready"));
            text.AppendLine("Compiling: " + EditorApplication.isCompiling + "; Updating: " + EditorApplication.isUpdating +
                "; Compilation failed: " + EditorUtility.scriptCompilationFailed);
            text.AppendLine("Backend entry point: " + BackendReady);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetName().Name == BackendAssembly) text.AppendLine("Loaded: " + assembly.FullName);
            foreach (var assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
                if (assembly.name == BackendAssembly)
                {
                    text.AppendLine("Compilation includes: " + assembly.name);
                    foreach (var define in assembly.defines)
                        if (define.StartsWith("VRVLOG_", StringComparison.Ordinal)) text.AppendLine("Define: " + define);
                }
            return text.ToString();
        }

        public static void OpenDiagnostics() => EditorWindow.GetWindow<DependencyDiagnosticsWindow>(true, T("VR Vlog 動作環境"));
    }

    public sealed class DependencyDiagnosticsWindow : EditorWindow
    {
        Dictionary<string, string> packages;
        LilToonInstallation lilToon;
        void OnEnable() => Refresh();
        void OnInspectorUpdate()
        {
            Refresh();
            Repaint();
        }
        void Refresh()
        {
            packages = DependencyDiagnostics.Installed();
            lilToon = LilToonInstallation.Find();
        }
        void OnGUI()
        {
            if (packages == null) OnEnable();
            ExporterWindowHeader.Layout(T("動作環境"), true);
            EditorGUILayout.LabelField("Unity", Application.unityVersion);
            foreach (var name in new[] { "com.vrvlog.liltoon-vrm-exporter", "jp.lilxyzw.liltoon", "nadena.dev.modular-avatar", "nadena.dev.ndmf" })
                EditorGUILayout.LabelField(name, name == LilToonInstallation.PackageName && lilToon != null ? lilToon.Describe(T) :
                    DependencyPolicy.Display(DependencyDiagnostics.Version(packages, name)));
            var error = DependencyDiagnostics.StartupError(packages);
            EditorGUILayout.HelpBox(error == null ? T("書き出しに必要なパッケージが揃っています。アバター固有の連携は書き出し時にも確認します。") : T(error),
                error == null || DependencyDiagnostics.IsBusy ? MessageType.Info : MessageType.Warning);
            using (new EditorGUI.DisabledScope(DependencyDiagnostics.IsBusy))
                if (GUILayout.Button(T("再読み込み")))
                {
                    DependencyDiagnostics.ReloadBackend();
                    Refresh();
                }
            if (GUILayout.Button(T("診断情報をコピー"))) EditorGUIUtility.systemCopyBuffer = DependencyDiagnostics.CreateReport();
        }
    }
}
