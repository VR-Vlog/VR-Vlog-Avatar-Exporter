using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter
{
    // Converting avatars from the command line, without any window:
    //
    //   Unity -batchmode -projectPath <project> -executeMethod
    //       VRVlog.LilToonExporter.BatchExport.Run -vrvlogBatchExport <request.json>
    //
    // Each job writes the VRM that "アプリに転送（かんたん）" writes for that
    // avatar with nothing touched on the board, except that nothing is made
    // lighter: textures and meshes keep what the avatar has. Do not pass
    // -nographics, which changes what the texture passes can read back.
    //
    // The request is UTF-8 JSON:
    //   { "version": 1, "author": "...", "output": "<folder>",
    //     "jobs": [ { "key": "...", "asset": "Assets/...prefab or .unity",
    //                 "fileId": "<local file id of the object in a scene>",
    //                 "name": "<VRM title; the object's name when empty>",
    //                 "author": "<VRM author; the request's when empty>" } ] }
    // Results are appended to <output>/results.jsonl, one line per event, so a
    // caller can follow the run: {"key","state":"started"}, then
    // {"key","state":"done","file",...} or {"key","state":"failed","code","error"}.
    // {"state":"finished"} is the last line of a run that reached its end.
    // Version 2 can inspect the saved metadata without exporting. An export
    // then takes the reviewed name, author, license and consent revision per job.
    public static class BatchExport
    {
        internal const string RequestArgument = "-vrvlogBatchExport";
        internal const string ResultsName = "results.jsonl";
        internal const string NotFound = "not_found";
        internal const string NoAuthor = "no_author";
        internal const string ExportFailed = "export_failed";
        internal const string InvalidMetadata = "invalid_metadata";
        internal const int LocalConsentVersion = 1;
        internal const string LocalConsentText = "元の利用規約に従って、このPCに取り込みます";

        [Serializable]
        internal sealed class Request
        {
            public int version;
            public string author;
            public string output;
            public Job[] jobs;
            public bool inspectMetadata;
        }

        [Serializable]
        internal sealed class Job
        {
            public string key;
            public string asset;
            // A string: JSON numbers lose the low digits of a 64-bit file id.
            public string fileId;
            public string name;
            public string author;
            public AvatarLicenseOptions license;
            public int consentVersion;
            public bool acceptedLocalTerms;
        }

        [Serializable]
        internal class Line
        {
            public string key;
            public string state;
            public string file;
            public string name;
            public string code;
            public string error;
            public int missingShaders;
            public int omittedStages;
            public string[] notes;
            public double seconds;
        }

        [Serializable]
        internal sealed class MetadataLine : Line
        {
            public string author;
            public AvatarLicenseOptions license;
            public int consentVersion;
            public string consentText;
        }

        public static void Run()
        {
            var exit = 1;
            try
            {
                var args = Environment.GetCommandLineArgs();
                var at = Array.IndexOf(args, RequestArgument);
                if (at < 0 || at + 1 >= args.Length || !File.Exists(args[at + 1]))
                    throw new ArgumentException(RequestArgument + " <request.json> is required");
                var request = JsonUtility.FromJson<Request>(File.ReadAllText(args[at + 1], Encoding.UTF8));
                Run(request);
                exit = 0;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            EditorApplication.Exit(exit);
        }

        internal static void Run(Request request)
        {
            if (request == null || (request.version != 1 && request.version != 2) ||
                (request.version == 1 && request.inspectMetadata) || request.jobs == null || string.IsNullOrEmpty(request.output))
                throw new ArgumentException("unsupported request");
            Directory.CreateDirectory(request.output);
            var results = Path.Combine(request.output, ResultsName);
            void Write(Line line)
            {
                Append(results, JsonUtility.ToJson(line) + "\n");
                Debug.Log("VR Vlog batch export: " + line.state + " " + line.key + " " + line.error);
            }

            for (var index = 0; index < request.jobs.Length; index++)
            {
                var job = request.jobs[index];
                Write(new Line { key = job.key, state = "started" });
                var watch = Stopwatch.StartNew();
                Line line;
                try { line = Export(job, request, Path.Combine(request.output, index.ToString("D4") + ".vrm")); }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    line = new Line { state = "failed", code = ExportFailed, error = e.Message };
                }
                line.key = job.key;
                line.seconds = Math.Round(watch.Elapsed.TotalSeconds, 2);
                Write(line);
                EditorUtility.UnloadUnusedAssetsImmediate();
            }
            Write(new Line { state = "finished" });
        }

        // The caller reads the results while the run writes them, and virus
        // scanners open new files: a shared violation must not end the run.
        static void Append(string path, string text)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.AppendAllText(path, text, new UTF8Encoding(false));
                    return;
                }
                catch (IOException) when (attempt < 50) { Thread.Sleep(100); }
            }
        }

        static Line Export(Job job, Request request, string destination)
        {
            var avatar = Open(job);
            if (avatar == null) return new Line { state = "failed", code = NotFound, error = job.asset };

            if (request.inspectMetadata)
            {
                // A temporary prefab instance has no saved scene identity.
                var asset = job.asset.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                    ? null : PrefabUtility.GetCorrespondingObjectFromSourceAtPath(avatar, job.asset);
                var source = asset != null ? asset : avatar;
                return new MetadataLine
                {
                    state = "metadata",
                    name = ExportSettingsStore.LoadTransferName(source) ?? source.name,
                    author = ExportAuthor.Remembered(source),
                    license = ExportSettingsStore.Load(source).License.Copy(),
                    consentVersion = LocalConsentVersion,
                    consentText = LocalConsentText,
                };
            }

            if (request.version == 2)
            {
                if (!ExportAuthor.IsValid(job.author))
                    return new Line { state = "failed", code = NoAuthor, error = ExportAuthor.Required };
                if (string.IsNullOrWhiteSpace(job.name) || !job.acceptedLocalTerms
                    || job.consentVersion != LocalConsentVersion || job.license?.IsValid() != true)
                    return new Line { state = "failed", code = InvalidMetadata };
            }
            if (!avatar.activeSelf) avatar.SetActive(true);
            for (var parent = avatar.transform.parent; parent != null; parent = parent.parent)
                if (!parent.gameObject.activeSelf) parent.gameObject.SetActive(true);

            var given = string.IsNullOrWhiteSpace(job.author) ? request.author : job.author;
            var author = ExportAuthor.IsValid(given) ? given.Trim() : ExportAuthor.Remembered(avatar);
            if (!ExportAuthor.IsValid(author)) return new Line { state = "failed", code = NoAuthor, error = ExportAuthor.Required };

            var name = string.IsNullOrWhiteSpace(job.name) ? avatar.name : job.name.Trim();
            var written = false;
            // Nothing is made lighter, whatever level the avatar saved.
            var license = request.version == 2 ? job.license.Copy() : ExportSettingsStore.Load(avatar).License.Copy();
            ExperimentalExpressionCaptureWindow board = null;
            try
            {
                board = ExperimentalExpressionCaptureWindow.PrepareHidden(avatar, LightweightLevel.None);
                // The remembered author is shared with the avatar's own project
                // on this PC: leave it as the user set it.
                var error = board.TransferExport(name, author, license, destination, () => written = true, false, false);
                if (!written || !File.Exists(destination))
                    return new Line { state = "failed", code = ExportFailed, error = string.IsNullOrEmpty(error) ? "no file was written" : error };
                return new Line
                {
                    state = "done",
                    file = destination,
                    name = name,
                    missingShaders = board.LastMissingShaderCount,
                    omittedStages = board.LastOmittedStageCount,
                    notes = board.LastNotes,
                };
            }
            finally
            {
                if (board != null) Object.DestroyImmediate(board);
            }
        }

        // The avatar of the job: a prefab is placed in an empty scene, as a user
        // does before exporting it; a scene is opened and the avatar found by
        // the local file id of the object (or of the prefab instance) in it.
        static GameObject Open(Job job)
        {
            if (string.IsNullOrEmpty(job.asset)) return null;
            if (job.asset.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(job.asset) || !long.TryParse(job.fileId, out var fileId)) return null;
                var scene = EditorSceneManager.OpenScene(job.asset, OpenSceneMode.Single);
                return Descriptors(scene).FirstOrDefault(avatar => Matches(avatar, unchecked((ulong)fileId)));
            }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(job.asset);
            if (prefab == null) return null;
            var empty = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, empty);
            return Descriptors(empty).FirstOrDefault() ?? instance;
        }

        internal const string DescriptorType = "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor";

        static IEnumerable<GameObject> Descriptors(Scene scene) =>
            scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Component>(true))
                .Where(component => component != null && component.GetType().FullName == DescriptorType)
                .Select(component => component.gameObject);

        static bool Matches(GameObject avatar, ulong fileId)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(avatar);
            if (id.targetObjectId == fileId || id.targetPrefabId == fileId) return true;
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(avatar);
            if (root == null) return false;
            var handle = PrefabUtility.GetPrefabInstanceHandle(root);
            return handle != null && GlobalObjectId.GetGlobalObjectIdSlow(handle).targetObjectId == fileId;
        }
    }
}
