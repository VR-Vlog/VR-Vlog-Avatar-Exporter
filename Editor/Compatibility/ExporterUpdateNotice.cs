using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Networking;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace VRVlog.LilToonExporter
{
    // The notice of a new version under the header of the exporter's windows: a 32px band
    // with what happened, a link, a button and ×. The latest release is read from the VPM
    // listing once per editor session. Where the package is managed by VPM (VCC, ALCOM or the
    // installer) and the optional VpmUpdate module can fetch that version, the button updates
    // through vpm-resolver; elsewhere it opens the update steps in the README.
    // Everything here is in the Compatibility assembly, which compiles even when the rest of
    // the exporter does not, so the 動作環境 window can still offer the update.
    [InitializeOnLoad]
    public static class ExporterUpdateNotice
    {
        public const string PackageId = "com.vrvlog.liltoon-vrm-exporter";
        public const string ListingUrl = "https://vrvlog.fun/exporter/index.json";
        const string RepositoryUrl = "https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter";

        // The band and the 1px line below it.
        public const float BandHeight = 32f, Height = BandHeight + 1f;
        // Every part has a fixed size, so no text or font moves the others.
        const float Padding = 16f, ButtonWidth = 110f, ButtonHeight = 22f, CloseSize = 22f, LinkWidth = 130f, Gap = 8f;
        // The × of the close button: half its width and the width of its lines, in points. The width goes to Handles in
        // points like the positions (Unity's own callers don't multiply it by pixelsPerPoint either); multiplying it
        // here applied the UI scale twice.
        const float CloseMarkHalf = 3.5f, CloseLineWidth = 2f;

        public enum Kind { None, Available, Updated, Failed }

        // What the band shows. Button is null when there is none. Short is the message for a
        // band too narrow for it, which keeps the version in sight; null when there is none.
        public readonly struct Content
        {
            public readonly Kind Kind;
            public readonly string Message, Short, Link, Button;
            public readonly bool Primary;
            public Content(Kind kind, string message, string link, string button, bool primary, string shortMessage = null)
            {
                Kind = kind; Message = message; Short = shortMessage; Link = link; Button = button; Primary = primary;
            }
        }

        // Session keys. They survive the domain reload of the update, so the version that is
        // loaded after it reads what the version before it wrote: keep their names and values.
        const string CheckedKey = "VRVlog.Exporter.Update.Checked";
        const string LatestKey = "VRVlog.Exporter.Update.Latest";
        const string VpmKey = "VRVlog.Exporter.Update.VpmVersion";
        const string PendingKey = "VRVlog.Exporter.Update.Pending";
        const string ResultKey = "VRVlog.Exporter.Update.Result";
        const string DismissedKey = "VRVlog.Exporter.Update.Dismissed.";

        static Func<string, Task<bool>> vpmFind;
        static Action<string> vpmUpdate;
        static Action vpmRefresh;
        static bool finding, updating;
        static string current;

        // Raised on the main thread whenever what the band or the header shows changes.
        public static event Action Changed;

        static ExporterUpdateNotice()
        {
            if (Application.isBatchMode) return;
            EditorApplication.delayCall += Start;
        }

        // Called by the VpmUpdate module, which compiles only with vpm-resolver. find answers
        // whether VPM can install that version (off the main thread); update installs it;
        // refresh makes Unity load the new files.
        public static void RegisterVpm(Func<string, Task<bool>> find, Action<string> update, Action refresh)
        {
            vpmFind = find ?? throw new ArgumentNullException(nameof(find));
            vpmUpdate = update ?? throw new ArgumentNullException(nameof(update));
            vpmRefresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
            if (!Application.isBatchMode) EditorApplication.delayCall += FindInVpm;
        }

        // The version of this package, without "v". Empty when it is not installed as a package.
        public static string Current => current ??= PackageInfo.FindForAssembly(typeof(ExporterUpdateNotice).Assembly)?.version ?? "";

        static string Latest => SessionState.GetString(LatestKey, "");

        static bool NewerAvailable => Newer(Latest, Current);

        static string DismissedPref => DismissedKey + Hash(ProjectDirectory);

        static bool Dismissed => NewerAvailable && EditorPrefs.GetString(DismissedPref, "") == Latest;

        // Whether the band is drawn: a new version not dismissed, or the result of an update.
        // Hidden in play mode, where an update would wait for the editor to stop.
        public static bool Shown => !EditorApplication.isPlayingOrWillChangePlaymode && Build().Kind != Kind.None;

        // The header's version at the right end: "v2.0.1 → v2.0.2" as a link once the band
        // of that version is dismissed, otherwise the version alone.
        public static bool HeaderIsLink => Dismissed && !EditorApplication.isPlayingOrWillChangePlaymode;

        public static string HeaderText(string version) => HeaderIsLink ? version + " → v" + Latest : version;

        // Brings the dismissed band back.
        public static void ShowAgain()
        {
            EditorPrefs.DeleteKey(DismissedPref);
            Notify();
        }

        public static Content Build()
        {
            var result = SessionState.GetString(ResultKey, "");
            if (result.StartsWith("done:", StringComparison.Ordinal) && result.Substring(5) == Current)
                return new Content(Kind.Updated, ExporterLocalization.Format("v{0} に更新しました", Current), T("更新内容"), null, false);
            if (result.StartsWith("failed:", StringComparison.Ordinal))
                return new Content(Kind.Failed, T("更新できませんでした"), T("ほかの更新方法"), T("もう一度"), false);
            if (!NewerAvailable || Dismissed || SessionState.GetString(PendingKey, "").Length > 0) return default;
            var way = Way();
            if (way == UpdateWay.Unknown) return default;
            var message = ExporterLocalization.Format("新しいバージョン v{0} があります", Latest);
            var shortMessage = ExporterLocalization.Format("v{0} があります", Latest);
            return way == UpdateWay.Button
                ? new Content(Kind.Available, message, T("更新内容"), T("更新する"), true, shortMessage)
                : new Content(Kind.Available, message, T("更新内容"), T("更新方法を見る"), false, shortMessage);
        }

        enum UpdateWay { Unknown, Button, Guide }

        // The button updates only where VPM manages the package and can fetch the version.
        // Unknown while VPM is still being asked, so the button does not change under the cursor.
        static UpdateWay Way()
        {
            if (!ManagedByVpm()) return UpdateWay.Guide;
            if (vpmFind == null) return UpdateWay.Guide;
            var found = SessionState.GetString(VpmKey, "");
            if (found == Latest) return UpdateWay.Button;
            return finding || found.Length == 0 ? UpdateWay.Unknown : UpdateWay.Guide;
        }

        // In Packages/vpm-manifest.json's locked list and in the project's Packages folder,
        // where VCC, ALCOM and the installer put it. A ZIP unpacked into Packages is not locked.
        // Read once per domain: the band asks on every repaint, and an update reloads the domain.
        static bool ManagedByVpm() => managedByVpm ??= ReadManagedByVpm();

        static bool? managedByVpm;

        static bool ReadManagedByVpm()
        {
            try
            {
                var manifest = Path.Combine(ProjectDirectory, "Packages", "vpm-manifest.json");
                if (!File.Exists(manifest) || !LockedInVpmManifest(File.ReadAllText(manifest))) return false;
                return File.Exists(Path.Combine(ProjectDirectory, "Packages", PackageId, "package.json"));
            }
            catch (Exception) { return false; }
        }

        public static bool LockedInVpmManifest(string json) =>
            Json.Parse(json) is Dictionary<string, object> root && root.TryGetValue("locked", out var locked) &&
            locked is Dictionary<string, object> packages && packages.ContainsKey(PackageId);

        // The highest release of this package in the listing; pre-releases are not offered.
        public static string LatestRelease(string listingJson)
        {
            if (!(Json.Parse(listingJson) is Dictionary<string, object> root) ||
                !(Get(root, "packages") is Dictionary<string, object> packages) ||
                !(Get(packages, PackageId) is Dictionary<string, object> package) ||
                !(Get(package, "versions") is Dictionary<string, object> versions)) return "";
            var best = "";
            foreach (var version in versions.Keys)
                if (Parse(version, out _, out var pre) && pre.Length == 0 && (best.Length == 0 || Newer(version, best))) best = version;
            return best;
        }

        static object Get(Dictionary<string, object> owner, string key) => owner.TryGetValue(key, out var value) ? value : null;

        // Whether candidate is a later version than installed. A release is later than the
        // pre-releases of the same number; pre-releases are compared as text.
        public static bool Newer(string candidate, string installed)
        {
            if (!Parse(candidate, out var a, out var aPre) || !Parse(installed, out var b, out var bPre)) return false;
            for (var i = 0; i < 3; i++) if (a[i] != b[i]) return a[i] > b[i];
            if (aPre.Length == 0 || bPre.Length == 0) return aPre.Length == 0 && bPre.Length > 0;
            return string.CompareOrdinal(aPre, bPre) > 0;
        }

        static bool Parse(string version, out int[] numbers, out string pre)
        {
            numbers = new int[3]; pre = "";
            if (string.IsNullOrEmpty(version)) return false;
            // Build metadata ("+build.1") does not order versions, with or without a pre-release.
            var plus = version.IndexOf('+');
            if (plus >= 0) version = version.Substring(0, plus);
            var core = version;
            var dash = version.IndexOf('-');
            if (dash >= 0) { core = version.Substring(0, dash); pre = version.Substring(dash + 1); }
            var parts = core.Split('.');
            if (parts.Length != 3) return false;
            for (var i = 0; i < 3; i++)
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
            return true;
        }

        static void Start()
        {
            ReadPending();
            if (SessionState.GetBool(CheckedKey, false)) { FindInVpm(); return; }
            if (Current.Length == 0) return;
            var request = UnityWebRequest.Get(ListingUrl);
            request.timeout = 15;
            request.SendWebRequest().completed += _ =>
            {
                // Marked only when the request ends: a reload while it is out asks again.
                SessionState.SetBool(CheckedKey, true);
                try
                {
                    // Nothing is shown when the listing cannot be read.
                    if (request.result == UnityWebRequest.Result.Success)
                        SessionState.SetString(LatestKey, LatestRelease(request.downloadHandler.text));
                }
                catch (Exception) { }
                finally { request.Dispose(); }
                FindInVpm();
                Notify();
            };
        }

        // After the reload that the update starts, the version loaded is the one updated to.
        static void ReadPending()
        {
            var pending = SessionState.GetString(PendingKey, "");
            if (pending.Length == 0) return;
            if (Current == pending) SessionState.SetString(ResultKey, "done:" + pending);
            // Unity may reload before it has compiled the new files: wait while they are on disk.
            else if (DiskVersion() == pending) return;
            else SessionState.SetString(ResultKey, "failed:" + pending);
            SessionState.EraseString(PendingKey);
        }

        static void FindInVpm()
        {
            if (vpmFind == null || finding || !NewerAvailable || !ManagedByVpm()) return;
            var latest = Latest;
            if (SessionState.GetString(VpmKey, "") == latest) return;
            // Continued on the main thread (Unity's synchronization context), where SessionState and the views are.
            var mainThread = TaskScheduler.FromCurrentSynchronizationContext();
            finding = true;
            Task<bool> task;
            try { task = vpmFind(latest); }
            catch (Exception) { task = Task.FromResult(false); }
            task.ContinueWith(done =>
            {
                finding = false;
                // "-" for a version VPM cannot fetch, such as when the listing is not added to VCC.
                SessionState.SetString(VpmKey, done.Status == TaskStatus.RanToCompletion && done.Result ? latest : "-");
                Notify();
            }, mainThread);
        }

        // Draws the band in area (Height tall) and handles its clicks. A click only queues its
        // action, so the layout of the window does not change within the event.
        public static void Draw(Rect area)
        {
            var content = Build();
            if (content.Kind == Kind.None) return;
            EnsureStyles();
            var band = new Rect(area.x, area.y, area.width, BandHeight);
            var failed = content.Kind == Kind.Failed;
            var tone = failed ? ErrorColor : AccentColor;
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(band, new Color(tone.r, tone.g, tone.b, EditorGUIUtility.isProSkin ? .16f : .12f));
                EditorGUI.DrawRect(new Rect(area.x, band.yMax, area.width, 1f),
                    EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, .14f) : new Color(0f, 0f, 0f, .18f));
            }
            var middle = band.y + (BandHeight - ButtonHeight) / 2f;
            var close = new Rect(band.xMax - Padding - CloseSize + 4f, middle, CloseSize, CloseSize);
            var right = close.x - Gap;
            if (content.Button != null)
            {
                var button = new Rect(right - ButtonWidth, middle, ButtonWidth, ButtonHeight);
                right = button.x - Gap * 1.5f;
                var style = content.Primary ? primaryButton : plainButton;
                if (GUI.Button(button, new GUIContent(Fit(content.Button, style, ButtonWidth - 8f), content.Button), style))
                    Later(failed || content.Primary ? (Action)Update : OpenSteps);
            }
            var link = new Rect(right - LinkWidth, band.y, LinkWidth, BandHeight);
            if (DrawLink(link, content.Link, tone))
                Later(failed ? (Action)OpenSteps : OpenReleaseNotes);
            messageStyle.normal.textColor = tone;
            // Up to where the link's text starts, not its slot: "更新できませんでした" fits next to a short link at 420.
            var textRight = link.xMax - LinkTextWidth(link.width, content.Link) - Gap * 2f;
            var text = new Rect(band.x + Padding, band.y, Mathf.Max(0f, textRight - band.x - Padding), BandHeight);
            var message = content.Short != null && messageStyle.CalcSize(new GUIContent(content.Message)).x > text.width ? content.Short : content.Message;
            GUI.Label(text, new GUIContent(Fit(message, messageStyle, text.width), content.Message), messageStyle);
            // Two lines in the text's colour, crossing at the middle of the band: the "×" of a font sits below the middle of
            // its line, and an icon tinted with GUI.color comes out darker than the text (near black on the light skin).
            // The band's colour is drawn on whole device pixels, so the middle is taken from the band put on them too.
            if (Event.current.type == EventType.Repaint)
            {
                var previous = Handles.color;
                Handles.color = tone;
                var mark = CloseMark(GUIUtility.AlignRectToDevice(new Rect(close.x, band.y, close.width, BandHeight)));
                Handles.DrawAAPolyLine(CloseLineWidth, mark[0], mark[1]);
                Handles.DrawAAPolyLine(CloseLineWidth, mark[2], mark[3]);
                Handles.color = previous;
            }
            if (GUI.Button(close, new GUIContent(string.Empty, T(content.Kind == Kind.Available ? "このバージョンの案内を閉じる" : "閉じる")), GUIStyle.none))
                Later(Close);
            EditorGUIUtility.AddCursorRect(close, MouseCursor.Link);
        }

        // The ends of the ×'s two lines around the centre of rect, the first pair from top left and the second from bottom left.
        public static Vector3[] CloseMark(Rect rect)
        {
            var c = rect.center;
            return new[]
            {
                new Vector3(c.x - CloseMarkHalf, c.y - CloseMarkHalf), new Vector3(c.x + CloseMarkHalf, c.y + CloseMarkHalf),
                new Vector3(c.x - CloseMarkHalf, c.y + CloseMarkHalf), new Vector3(c.x + CloseMarkHalf, c.y - CloseMarkHalf),
            };
        }

        // A right-aligned underlined link in a slot of fixed width. True when clicked.
        public static bool DrawLink(Rect slot, string text, Color color)
        {
            EnsureStyles();
            linkStyle.normal.textColor = linkStyle.hover.textColor = color;
            var shown = Fit(text, linkStyle, slot.width);
            var width = LinkTextWidth(slot.width, text);
            var hit = new Rect(slot.xMax - width, slot.y, width, slot.height);
            if (Event.current.type == EventType.Repaint)
            {
                linkStyle.Draw(hit, new GUIContent(shown), false, false, false, false);
                var size = linkStyle.CalcHeight(new GUIContent(shown), width);
                EditorGUI.DrawRect(new Rect(hit.x, Mathf.Round(hit.center.y + size / 2f) - 1f, width, 1f), color);
            }
            EditorGUIUtility.AddCursorRect(hit, MouseCursor.Link);
            return GUI.Button(hit, new GUIContent("", text), GUIStyle.none);
        }

        static float LinkTextWidth(float slot, string text)
        {
            EnsureStyles();
            return Mathf.Min(slot, linkStyle.CalcSize(new GUIContent(Fit(text, linkStyle, slot))).x);
        }

        static void Later(Action action)
        {
            Event.current.Use();
            EditorApplication.delayCall += () => action();
        }

        static void Close()
        {
            var kind = Build().Kind;
            if (kind == Kind.Updated || kind == Kind.Failed) SessionState.EraseString(ResultKey);
            if (kind == Kind.Available || kind == Kind.Failed) EditorPrefs.SetString(DismissedPref, Latest);
            Notify();
        }

        static void OpenReleaseNotes()
        {
            var version = Build().Kind == Kind.Updated ? Current : Latest;
            Application.OpenURL(RepositoryUrl + "/releases/tag/v" + version);
        }

        // The README section for this project's way of installing: VCC/ALCOM where VPM manages
        // the package (the listing may only be missing from VCC), the ZIP steps otherwise.
        static void OpenSteps() => Application.OpenURL(StepsUrl(ExporterLocalization.Locale, ManagedByVpm()));

        public static string StepsUrl(string locale, bool vpm)
        {
            var japanese = locale == "ja";
            var anchor = japanese ? (vpm ? "vccかalcomで入れた場合" : "zipで入れた場合") : (vpm ? "installed-with-vcc-or-alcom" : "installed-from-a-zip");
            return RepositoryUrl + "/blob/main/" + (japanese ? "README.md" : "README.en.md") + "#" + Uri.EscapeDataString(anchor);
        }

        static void Update()
        {
            // Pending: an update has finished and waits for the reload, which reads it.
            if (updating || vpmUpdate == null || EditorApplication.isPlayingOrWillChangePlaymode ||
                SessionState.GetString(PendingKey, "").Length > 0) return;
            var target = Latest;
            if (!NewerAvailable) return;
            if (!EditorUtility.DisplayDialog(ExporterLocalization.Format("v{0} に更新します", target),
                    T("更新中は Unity の操作が止まります。終わるとスクリプトの再読み込みが入ります。"), T("更新する"), T("キャンセル")))
                return;
            updating = true;
            SessionState.EraseString(ResultKey);
            Exception error = null;
            var backedUp = false;
            try
            {
                // vpm-resolver cannot report how far it is, so the bar stays where it does in its own window.
                EditorUtility.DisplayProgressBar("VR Vlog lilToon VRM Exporter", ExporterLocalization.Format("v{0} に更新しています", target), .5f);
                try
                {
                    Backup();
                    backedUp = true;
                    vpmUpdate(target);
                }
                catch (Exception e) { error = e; }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                updating = false;
            }
            // The files decide, not the exception: vpm-resolver can throw after it has replaced
            // them, for example when it sets up Packages/.gitignore without VCC on the PC.
            // Both the folder and vpm-manifest.json must have the new version, or VCC would put
            // back the one in the manifest.
            if (DiskVersion() == target && LockedVersion(ProjectDirectory) == target)
            {
                if (error != null) Debug.LogWarning("[VR Vlog Exporter] The update to v" + target + " finished with: " + error);
                DeleteBackup();
                SessionState.SetString(PendingKey, target);
                Notify();
                // The reload reads Pending: without it the band would stay hidden until the next one.
                try { vpmRefresh(); }
                catch (Exception e)
                {
                    Debug.LogWarning("[VR Vlog Exporter] vpm-resolver could not refresh: " + e.Message);
                    AssetDatabase.Refresh();
                }
                return;
            }
            Debug.LogError("[VR Vlog Exporter] Could not update to v" + target + ": " + (error?.ToString() ?? "the package has \"" + DiskVersion() + "\" and vpm-manifest.json \"" + LockedVersion(ProjectDirectory) + "\", see the errors above"));
            if (backedUp) Restore();
            else DeleteBackup();
            SessionState.SetString(ResultKey, "failed:" + target);
            Notify();
        }

        // vpm-resolver removes the installed version, and its entries in vpm-manifest.json,
        // before it downloads the new one: when the download fails the project is left without
        // the exporter. A copy in the project's Library folder, which Unity neither imports nor
        // clears on exit, is put back then. The copy is only read while it is put back, and is
        // deleted once that has worked, so a restore that fails can be done again.
        static void Backup() => Backup(ProjectDirectory, Current);

        static void Restore() => Restore(ProjectDirectory);

        static void DeleteBackup() => DeleteBackup(ProjectDirectory);

        static string PackageDirectory(string project) => Path.Combine(project, "Packages", PackageId);

        static string VpmManifestPath(string project) => Path.Combine(project, "Packages", "vpm-manifest.json");

        static string BackupDirectory(string project) => Path.Combine(project, "Library", "VRVlogExporterUpdate");

        // version is the one loaded now. A copy of it left by a restore that failed is kept
        // as it is: the folder it came from may be the damaged one now.
        public static void Backup(string project, string version)
        {
            var backup = BackupDirectory(project);
            var savedManifest = Path.Combine(backup, "vpm-manifest.json");
            var savedPackage = Path.Combine(backup, "package");
            if (version.Length > 0 && File.Exists(savedManifest) && VersionIn(savedPackage) == version)
            {
                // Other packages may have been added or updated since: the manifest is taken
                // again while it still has this version, and kept from the copy only when not.
                // A copy that fails keeps the one already there, rather than losing the folder's copy.
                try { if (LockedVersion(project) == version) File.Copy(VpmManifestPath(project), savedManifest, true); }
                catch (Exception e) { Debug.LogWarning("[VR Vlog Exporter] Kept the earlier copy of vpm-manifest.json: " + e.Message); }
                return;
            }
            DeleteBackup(project);
            CopyDirectory(PackageDirectory(project), savedPackage);
            File.Copy(VpmManifestPath(project), savedManifest);
        }

        // Writes the copy over the manifest and the folder, file by file, and deletes what the
        // failed update added. A file that cannot be written, such as one held open, does not
        // stop the others. False when anything could not be put back: the copy is then left in
        // Library and the steps to put it back by hand are logged.
        public static bool Restore(string project)
        {
            var backup = BackupDirectory(project);
            var errors = new List<string>();
            try { File.Copy(Path.Combine(backup, "vpm-manifest.json"), VpmManifestPath(project), true); }
            catch (Exception e) { errors.Add(e.Message); }
            Mirror(Path.Combine(backup, "package"), PackageDirectory(project), errors);
            if (errors.Count == 0)
            {
                DeleteBackup(project);
                return true;
            }
            Debug.LogError("[VR Vlog Exporter] Could not put back the version before the update:\n" + string.Join("\n", errors) +
                           "\nTo put it back by hand, close Unity, replace " + PackageDirectory(project) + " with the \"package\" folder in " +
                           backup + " and " + VpmManifestPath(project) + " with the vpm-manifest.json in it, then open the project again.");
            return false;
        }

        static void Mirror(string source, string destination, List<string> errors)
        {
            try
            {
                Directory.CreateDirectory(destination);
                // Windows and macOS ignore case in names by default: a file renamed only in case is the same file.
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.GetFiles(source))
                {
                    names.Add(Path.GetFileName(file));
                    var target = Path.Combine(destination, Path.GetFileName(file));
                    try
                    {
                        if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
                        File.Copy(file, target, true);
                    }
                    catch (Exception e) { errors.Add(e.Message); }
                }
                foreach (var directory in Directory.GetDirectories(source))
                {
                    names.Add(Path.GetFileName(directory));
                    Mirror(directory, Path.Combine(destination, Path.GetFileName(directory)), errors);
                }
                foreach (var file in Directory.GetFiles(destination))
                    if (!names.Contains(Path.GetFileName(file)))
                        try { File.Delete(file); }
                        catch (Exception e) { errors.Add(e.Message); }
                foreach (var directory in Directory.GetDirectories(destination))
                    if (!names.Contains(Path.GetFileName(directory)))
                        try { Directory.Delete(directory, true); }
                        catch (Exception e) { errors.Add(e.Message); }
            }
            catch (Exception e) { errors.Add(e.Message); }
        }

        // The version of this package in vpm-manifest.json's locked list, or "".
        public static string LockedVersion(string project)
        {
            try
            {
                return Json.Parse(File.ReadAllText(VpmManifestPath(project))) is Dictionary<string, object> root &&
                       Get(root, "locked") is Dictionary<string, object> locked &&
                       Get(locked, PackageId) is Dictionary<string, object> entry &&
                       Get(entry, "version") is string version ? version : "";
            }
            catch (Exception) { return ""; }
        }

        public static void DeleteBackup(string project)
        {
            var backup = BackupDirectory(project);
            try { if (Directory.Exists(backup)) Directory.Delete(backup, true); }
            catch (Exception e) { Debug.LogWarning("[VR Vlog Exporter] Could not delete " + backup + ": " + e.Message); }
        }

        static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            foreach (var directory in Directory.GetDirectories(source)) CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }

        // The version in a package folder's package.json, or "".
        static string VersionIn(string package)
        {
            try
            {
                var path = Path.Combine(package, "package.json");
                return File.Exists(path) && Json.Parse(File.ReadAllText(path)) is Dictionary<string, object> json &&
                       Get(json, "version") is string version ? version : "";
            }
            catch (Exception) { return ""; }
        }

        static string DiskVersion() => VersionIn(PackageDirectory(ProjectDirectory));

        static string ProjectDirectory => Path.GetDirectoryName(Application.dataPath);

        static string Hash(string text)
        {
            unchecked
            {
                var hash = 2166136261u;
                foreach (var c in text.Replace('\\', '/').ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
                return hash.ToString("x8", CultureInfo.InvariantCulture);
            }
        }

        static void Notify()
        {
            Changed?.Invoke();
            InternalEditorUtility.RepaintAllViews();
        }

        static string T(string source) => ExporterLocalization.T(source);

        // The accent and the red of the expressions board (ExporterColors in the Editor assembly).
        static Color AccentColor => EditorGUIUtility.isProSkin ? new Color32(0x7f, 0xa6, 0xc9, 255) : new Color32(0x3a, 0x72, 0xb0, 255);
        static Color ErrorColor => EditorGUIUtility.isProSkin ? new Color32(0xe0, 0x67, 0x5f, 255) : new Color32(0xb3, 0x26, 0x1e, 255);

        static GUIStyle messageStyle, linkStyle, primaryButton, plainButton;
        static Texture2D primaryNormal, primaryHover, primaryActive;
        static bool stylesForProSkin;
        static readonly Dictionary<(string, GUIStyle, int), string> fitted = new Dictionary<(string, GUIStyle, int), string>();

        static void EnsureStyles()
        {
            if (messageStyle != null && primaryNormal != null && stylesForProSkin == EditorGUIUtility.isProSkin) return;
            stylesForProSkin = EditorGUIUtility.isProSkin;
            fitted.Clear();
            messageStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset() };
            linkStyle = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset() };
            plainButton = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, fixedHeight = 0f, margin = new RectOffset() };
            // The blue of the board's "次へ" (ExperimentalExpressionCaptureWindow.accentButton).
            Texture2D Solid(Color32 color)
            {
                var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                texture.SetPixel(0, 0, color); texture.Apply();
                return texture;
            }
            foreach (var texture in new[] { primaryNormal, primaryHover, primaryActive }) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            primaryNormal = Solid(new Color32(0x2c, 0x5d, 0x87, 255));
            primaryHover = Solid(new Color32(0x35, 0x69, 0xa0, 255));
            primaryActive = Solid(new Color32(0x24, 0x50, 0x7a, 255));
            // The skin's overflow (1 in at the top, 2 out at the bottom) fits its own image with a shadow below. With the
            // plain colour it would draw the box lower than the rect the text is centred in, so the text looked high.
            // No padding above or below either, so the text is centred in the box whatever the skin's padding is.
            var skinPadding = GUI.skin.button.padding;
            primaryButton = new GUIStyle(GUI.skin.button) { border = new RectOffset(), overflow = new RectOffset(), padding = new RectOffset(skinPadding.left, skinPadding.right, 0, 0), alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, fixedHeight = 0f, margin = new RectOffset(), fontStyle = FontStyle.Bold };
            void State(GUIStyleState state, Texture2D background)
            {
                state.background = background; state.scaledBackgrounds = Array.Empty<Texture2D>(); state.textColor = Color.white;
            }
            State(primaryButton.normal, primaryNormal); State(primaryButton.hover, primaryHover); State(primaryButton.active, primaryActive); State(primaryButton.focused, primaryNormal);
        }

        // The text cut with "…" to fit the width; the full text is the tooltip.
        static string Fit(string text, GUIStyle style, float width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0) return "";
            var key = (text, style, Mathf.FloorToInt(width));
            if (fitted.TryGetValue(key, out var value)) return value;
            if (style.CalcSize(new GUIContent(text)).x <= width) value = text;
            else
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (style.CalcSize(new GUIContent(text.Substring(0, middle) + "…")).x <= width) low = middle; else high = middle - 1;
                }
                value = text.Substring(0, low).TrimEnd() + "…";
            }
            if (fitted.Count > 256) fitted.Clear();
            return fitted[key] = value;
        }

        // A small JSON reader for the listing, vpm-manifest.json and package.json. The
        // Editor assembly's JsonDom is not reachable from here. Objects are dictionaries,
        // arrays lists, numbers doubles; null on any error.
        public static class Json
        {
            public static object Parse(string text)
            {
                if (string.IsNullOrEmpty(text)) return null;
                try
                {
                    var i = 0;
                    var value = Value(text, ref i);
                    Space(text, ref i);
                    return i == text.Length ? value : null;
                }
                catch (FormatException) { return null; }
                catch (ArgumentOutOfRangeException) { return null; }
                catch (IndexOutOfRangeException) { return null; }
            }

            static object Value(string s, ref int i)
            {
                Space(s, ref i);
                switch (s[i])
                {
                    case '{':
                        var map = new Dictionary<string, object>(StringComparer.Ordinal);
                        i++; Space(s, ref i);
                        if (s[i] == '}') { i++; return map; }
                        while (true)
                        {
                            Space(s, ref i);
                            var key = Text(s, ref i);
                            Space(s, ref i); Need(s, ref i, ':');
                            map[key] = Value(s, ref i);
                            Space(s, ref i);
                            if (s[i] == '}') { i++; return map; }
                            Need(s, ref i, ',');
                        }
                    case '[':
                        var list = new List<object>();
                        i++; Space(s, ref i);
                        if (s[i] == ']') { i++; return list; }
                        while (true)
                        {
                            list.Add(Value(s, ref i));
                            Space(s, ref i);
                            if (s[i] == ']') { i++; return list; }
                            Need(s, ref i, ',');
                        }
                    case '"': return Text(s, ref i);
                    case 't': Word(s, ref i, "true"); return true;
                    case 'f': Word(s, ref i, "false"); return false;
                    case 'n': Word(s, ref i, "null"); return null;
                    default:
                        var start = i;
                        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
                        return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
                }
            }

            static string Text(string s, ref int i)
            {
                Need(s, ref i, '"');
                var b = new StringBuilder();
                while (s[i] != '"')
                {
                    var c = s[i++];
                    if (c != '\\') { b.Append(c); continue; }
                    c = s[i++];
                    switch (c)
                    {
                        case 'n': b.Append('\n'); break;
                        case 't': b.Append('\t'); break;
                        case 'r': b.Append('\r'); break;
                        case 'b': b.Append('\b'); break;
                        case 'f': b.Append('\f'); break;
                        case 'u': b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break;
                        default: b.Append(c); break;
                    }
                }
                i++;
                return b.ToString();
            }

            static void Word(string s, ref int i, string word)
            {
                if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException();
                i += word.Length;
            }

            static void Need(string s, ref int i, char c)
            {
                if (s[i] != c) throw new FormatException();
                i++;
            }

            static void Space(string s, ref int i)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            }
        }
    }
}
