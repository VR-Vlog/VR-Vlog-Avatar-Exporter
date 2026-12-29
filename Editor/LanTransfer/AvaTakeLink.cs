using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter.LanTransfer
{
    // Whether AvaTake on this computer can take a VRM from another app, and where its program is.
    internal enum AvaTakeState { NotInstalled, NeedsUpdate, Ready }

    internal readonly struct AvaTakeInstall
    {
        internal readonly AvaTakeState State;
        // AvaTake.exe or AvaTake.app; null when not installed.
        internal readonly string App;
        internal AvaTakeInstall(AvaTakeState state, string app) { State = state; App = app; }
    }

    // How handing one saved VRM to AvaTake ended.
    internal enum AvaTakeResult { Sending, Sent, NoResponse, NotStarted, NoHandoffFile, FolderNotWritable, UnreadableVrm, Failed }

    // Hands a saved VRM to AvaTake on this computer. Only the user can read the handoff folder,
    // under their application data. One request is one folder there:
    //   <GUID>/<file>.vrm    a byte-for-byte copy of the saved file, with its terms inside
    //   <GUID>/request.json  {"version":1,"file":"<file>.vrm","name":"<name>","created":"<UTC>"}
    // AvaTake renames request.json to claimed.json when it takes the request and writes
    // result.json {"ok":true} or {"ok":false,"error":"folder"|"not_vrm"|"failed"}. The folder
    // is deleted here once the result is read. An installed AvaTake that does this has
    // StreamingAssets/AvatarHandoff.json.
    internal static class AvaTakeLink
    {
        internal const string MarkerName = "AvatarHandoff.json";
        internal const string RequestName = "request.json", ClaimedName = "claimed.json", ResultName = "result.json";
        // AvaTake may first have to start. Once it has taken the request, a large copy gets longer.
        internal const double AnswerSeconds = 90, ClaimedSeconds = 600;
        // Left by an Editor that closed or reloaded while sending.
        private static readonly TimeSpan Stale = TimeSpan.FromHours(1);

        // Tests replace these.
        internal static Func<AvaTakeInstall> Locate = LocateInstalled;
        internal static Func<string> Root = DefaultRoot;
        internal static Func<bool> IsRunning = DefaultIsRunning;
        internal static Action<string> Launch = DefaultLaunch;

        internal static AvaTakeInstall LocateInstalled()
        {
            try
            {
                var found = new AvaTakeInstall(AvaTakeState.NotInstalled, null);
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    // Where the installer puts it, for this user only. An update of a copy first
                    // installed as "AvaTake Studio" stays in that folder.
                    var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
                    foreach (var folder in new[] { Path.Combine(programs, "AvaTake"), Path.Combine(programs, "AvaTake Studio") })
                        found = Better(found, Look(Path.Combine(folder, "AvaTake.exe"), Path.Combine(folder, "AvaTake_Data")));
                }
                else if (Application.platform == RuntimePlatform.OSXEditor)
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                    foreach (var apps in new[] { "/Applications", Path.Combine(home, "Applications") })
                    {
                        var app = Path.Combine(apps, "AvaTake.app");
                        found = Better(found, Look(app, Path.Combine(app, "Contents", "Resources", "Data")));
                    }
                }
                return found;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException) { }
            return new AvaTakeInstall(AvaTakeState.NotInstalled, null);
        }

        internal static AvaTakeInstall Better(AvaTakeInstall first, AvaTakeInstall second) => second.State > first.State ? second : first;

        // app: the program (a file on Windows, a bundle folder on macOS). data: its Data folder.
        internal static AvaTakeInstall Look(string app, string data)
        {
            if (!File.Exists(app) && !Directory.Exists(app)) return new AvaTakeInstall(AvaTakeState.NotInstalled, null);
            var ready = File.Exists(Path.Combine(data, "StreamingAssets", MarkerName));
            return new AvaTakeInstall(ready ? AvaTakeState.Ready : AvaTakeState.NeedsUpdate, app);
        }

        private static string DefaultRoot()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            var data = Application.platform == RuntimePlatform.OSXEditor
                ? Path.Combine(home, "Library", "Application Support")
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(data, "VR Vlog", "AvaTake", "handoff");
        }

        // Windows: whether this user's session runs it; another user's AvaTake does not read this folder.
        private static bool DefaultIsRunning()
        {
            // "open" starts a second copy of a running app on macOS no more than a click in the Dock does.
            if (Application.platform == RuntimePlatform.OSXEditor) return false;
            var running = false;
            var mine = Session(System.Diagnostics.Process.GetCurrentProcess());
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("AvaTake")) running |= Session(process) == mine;
            return running;
        }

        // Unity's Mono gives Process.SessionId as 0 for every process.
        private static uint? Session(System.Diagnostics.Process process)
        {
            using (process) return ProcessIdToSessionId((uint)process.Id, out var session) ? session : (uint?)null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool ProcessIdToSessionId(uint process, out uint session);

        private static void DefaultLaunch(string app)
        {
            var start = Application.platform == RuntimePlatform.OSXEditor
                // -g: a running AvaTake stays behind the Editor.
                ? new System.Diagnostics.ProcessStartInfo("/usr/bin/open", "-g \"" + app + "\"") { UseShellExecute = false }
                : new System.Diagnostics.ProcessStartInfo(app) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app) };
            using (System.Diagnostics.Process.Start(start)) { }
        }

        // Clears what an Editor that closed or reloaded while sending left. Never fails the caller.
        internal static void ClearLeftovers()
        {
            try { DeleteStale(Root(), DateTime.UtcNow); }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
        }

        // Folders of requests nobody waits for any more. Only the ones this code makes (a GUID).
        internal static void DeleteStale(string root, DateTime now)
        {
            if (!Directory.Exists(root)) return;
            foreach (var folder in Directory.GetDirectories(root))
                if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _) && now - Directory.GetLastWriteTimeUtc(folder) > Stale)
                    Delete(folder);
        }

        internal static bool Delete(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { return false; }
        }
    }

    // One VRM on its way to AvaTake. It goes on when the window that started it closes.
    internal sealed class AvaTakeSend
    {
        [Serializable]
        private sealed class Request
        {
            public int version = 1;
            public string file, name, created;
        }

        [Serializable]
        private sealed class Answer
        {
            public bool ok;
            public string error;
        }

        internal AvaTakeResult Result { get; private set; }
        // The request's folder; null when none could be written.
        internal string Folder { get; private set; }

        private double started, nextLook;

        private AvaTakeSend() { }

        // Writes the request and starts AvaTake when it is not running. Never throws: the save it
        // follows has succeeded whatever happens here, and Result says why the send did not.
        internal static AvaTakeSend Start(string vrm, string name, AvaTakeInstall install, double now)
        {
            var send = new AvaTakeSend { started = now };
            if (install.State != AvaTakeState.Ready) { send.Result = AvaTakeResult.NotStarted; return send; }
            try
            {
                var root = AvaTakeLink.Root();
                Directory.CreateDirectory(root);
                AvaTakeLink.DeleteStale(root, DateTime.UtcNow);
                send.Folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(send.Folder);
                // macOS allows these in a file name; AvaTake refuses them, as they can point elsewhere.
                var file = Path.GetFileName(vrm).Replace(':', '_').Replace('\\', '_');
                if (!file.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase)) file += ".vrm";
                File.Copy(vrm, Path.Combine(send.Folder, file));
                var request = new Request { file = file, name = name, created = DateTime.UtcNow.ToString("o") };
                // Renamed into place, so AvaTake never reads half of it.
                var part = Path.Combine(send.Folder, AvaTakeLink.RequestName + ".part");
                File.WriteAllText(part, JsonUtility.ToJson(request));
                File.Move(part, Path.Combine(send.Folder, AvaTakeLink.RequestName));
            }
            catch (Exception exception)
            {
                Debug.LogWarning("VR Vlog: the VRM could not be handed to AvaTake: " + exception.Message);
                send.End(AvaTakeResult.NoHandoffFile);
                return send;
            }
            try
            {
                if (!AvaTakeLink.IsRunning()) AvaTakeLink.Launch(install.App);
            }
            catch (Exception exception)
            {
                // Starting a program fails in ways of its own on each system (Win32Exception among them).
                Debug.LogWarning("VR Vlog: AvaTake could not be started: " + exception.Message);
                send.End(AvaTakeResult.NotStarted);
                return send;
            }
            EditorApplication.update += send.Poll;
            return send;
        }

        private void Poll() => Tick(EditorApplication.timeSinceStartup);

        internal void Tick(double now)
        {
            if (Result != AvaTakeResult.Sending || now < nextLook) return;
            nextLook = now + 0.25;
            var answer = Read(Path.Combine(Folder, AvaTakeLink.ResultName));
            if (answer != null)
            {
                End(answer.ok ? AvaTakeResult.Sent
                    : answer.error == "folder" ? AvaTakeResult.FolderNotWritable
                    : answer.error == "not_vrm" ? AvaTakeResult.UnreadableVrm
                    : AvaTakeResult.Failed);
                return;
            }
            var limit = File.Exists(Path.Combine(Folder, AvaTakeLink.ClaimedName)) ? AvaTakeLink.ClaimedSeconds : AvaTakeLink.AnswerSeconds;
            if (now - started > limit) End(AvaTakeResult.NoResponse);
        }

        // Null while there is no answer yet, or it cannot be read at this moment.
        private static Answer Read(string path)
        {
            try { return File.Exists(path) ? JsonUtility.FromJson<Answer>(File.ReadAllText(path)) : null; }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException) { return null; }
        }

        private void End(AvaTakeResult result)
        {
            Result = result;
            EditorApplication.update -= Poll;
            // Not removable now (AvaTake still has a file open): a later send removes it (DeleteStale).
            if (Folder != null) AvaTakeLink.Delete(Folder);
        }
    }
}
