using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace VRVlog.Transfer
{
    internal sealed class Preparation
    {
        public static readonly string StatusFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VR Vlog", "Transfer", "result.json");
        public readonly string RunId = Guid.NewGuid().ToString("N");
        public string Backup { get; private set; }
        public string State { get; private set; }
        public string Message { get; private set; }
        readonly Action<string, string> render;
        public Preparation(Action<string, string> update) { render = update; }

        void Set(string state, string message)
        {
            // No input channel, no avatar, author, scene, path, terms text or link.
            State = state;
            Message = message;
            Data.Publish(StatusFile, Data.Json(new
            {
                schema = 1, run = RunId, state, version = Bundle.Version,
                updatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            }) + Environment.NewLine);
            render(state, message);
        }

        public static string CheckReport(Map report, string run, DateTime startedUtc, DateTime now)
        {
            if (report.Str("run") != run) return null;
            if (report.Str("source") != "startup" || report.Str("version") != Bundle.Version ||
                !report.TryGetValue("schema", out var schema) || !object.Equals(schema, 1) ||
                !DateTime.TryParseExact(report.Str("checkedUtc"), "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var when) || when.Kind != DateTimeKind.Utc ||
                when < startedUtc || when > now) return "invalid";
            var status = report.Str("status");
            if (status != "ready_for_review")
            {
                switch (status)
                {
                    case "review_terms": case "missing_input": case "no_avatar": case "select_root":
                    case "scene_required": case "invalid_avatar": case "other_form": case "busy":
                    case "dependencies": case "interrupted": case "startup_timeout": case "form_timeout":
                    case "unknown_terms": case "settings_unavailable": return status;
                    default: return "check_failed";
                }
            }
            if (!report.TryGetValue("fields", out var fields) || !object.Equals(fields, 12) ||
                new[] { "formOpen", "nameOK", "authorOK", "defaults" }.Any(k =>
                    !report.TryGetValue(k, out var value) || !object.Equals(value, true))) return "invalid";
            return "ready_for_review";
        }

        static string Reason(string status)
        {
            switch (status)
            {
                case "review_terms": case "unknown_terms": return "利用条件を確認してください。設定は変更していません。";
                case "missing_input": return "Unity でアバター名と作者名を確認してください。";
                case "scene_required": case "no_avatar": case "select_root":
                    return "保存済みのシーンを1つ開き、有効なアバターを1体にしてください。";
                case "other_form": return "別の転送画面が開いています。入力内容をご確認ください。";
                case "invalid_avatar": return "アバターの Humanoid 設定とメッシュをご確認ください。";
                case "dependencies": return "Unity で必要なパッケージの状態を確認してください。";
                default: return "準備を確認できません。Unity の画面を確認してください。";
            }
        }

        public void Run(string requested, string expected)
        {
            try
            {
                Data.Local(StatusFile);
                Directory.CreateDirectory(Path.GetDirectoryName(StatusFile));
                Set("checking", "プロジェクトを確認しています");
                var path = Project.Match(requested, Project.Registered());
                if (!string.Equals(expected, path, StringComparison.OrdinalIgnoreCase))
                    throw new Stop("changed", "登録先が変わりました。開き直して保存場所をご確認ください。");
                var project = new Project(path);
                Process editor = null;
                DateTime start = default;
                Installer.InstallAndStart(project, RunId, state => Set(state, state == "backup"
                    ? "変更前のバックアップを作成しています" : "必要なパッケージを準備しています"),
                    () =>
                    {
                        Set("starting", "Unity を開いています");
                        project.CheckClosed();
                        start = DateTime.UtcNow;
                        editor = Process.Start(new ProcessStartInfo
                        {
                            FileName = project.Editor,
                            WorkingDirectory = Path.GetDirectoryName(project.Editor),
                            Arguments = "-projectPath \"" + project.Root + "\" -vrvlogTransferReview=" + RunId,
                            UseShellExecute = false
                        });
                        if (editor == null) throw new Stop("start_failed", "Unity を起動できませんでした。");
                    }, backup => Backup = backup);
                using (editor)
                {
                    Set("waiting", "Unity でアバターと利用条件を確認しています");
                    var watch = Stopwatch.StartNew();
                    while (watch.Elapsed < TimeSpan.FromMinutes(8))
                    {
                        if (editor.HasExited) throw new Stop("exited", "準備が終わる前にUnityが終了しました。");
                        string result = null;
                        if (File.Exists(project.Result))
                        {
                            try { result = CheckReport(Data.Parse(Data.Read(project.Result, 8192)), RunId, start, DateTime.UtcNow); }
                            catch (IOException) { /* Unity is replacing the snapshot. */ }
                            catch (ArgumentException) { /* A malformed older file cannot establish success. */ }
                        }
                        if (result != null)
                        {
                            if (result != "ready_for_review") throw new Stop(result, Reason(result));
                            if (editor.HasExited || !File.Exists(Path.Combine(project.Root, "Temp", "UnityLockfile")))
                                throw new Stop("exited", "Unity の起動状態を確認できません。");
                            Set(result, "転送の準備ができました。Unity で利用規約をご確認ください。");
                            return;
                        }
                        Thread.Sleep(1500);
                    }
                }
                throw new Stop("timeout", "8分以内に確認できませんでした。Unity の状態を確認してください。");
            }
            catch (Stop ex) { Fail(ex.Code, ex.Message); }
            catch (Exception ex)
            {
                var reason = ex is UnauthorizedAccessException ? "フォルダーの読み書きができません。" :
                    ex is IOException ? "ファイルの使用状況と空き容量を確認してください。" :
                    "プロジェクトとパッケージの設定を確認してください。";
                Fail("failed", reason);
            }
        }
        void Fail(string code, string reason)
        {
            try { Set(code, reason); }
            catch (Exception)
            {
                State = "report_failed";
                Message = "確認結果を保存できませんでした。以前の結果は使用できません。";
                render(State, Message);
            }
        }
    }
}
