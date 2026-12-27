using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace VRVlog.Transfer
{
    internal sealed class Stop : Exception
    {
        public readonly string Code;
        public Stop(string code, string message) : base(message) { Code = code; }
    }

    internal static class Data
    {
        public static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        public static string Json(object source) => new JavaScriptSerializer().Serialize(source);
        public static Map Parse(string text)
        {
            var value = new JavaScriptSerializer().DeserializeObject(text) as Map;
            if (value == null) throw Invalid();
            return value;
        }
        public static Stop Invalid() => new Stop("invalid", "設定ファイルを読めません。プロジェクトの状態を確認してください。");
        public static string Str(this Map data, string key) =>
            data.TryGetValue(key, out var obj) ? obj as string : null;
        public static Map Group(this Map data, string key) =>
            data.TryGetValue(key, out var obj) && obj is Map m ? m : throw Invalid();
        public static void Local(string path)
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(full)).DriveType != DriveType.Fixed)
                throw new Stop("path", "ローカルドライブ上のプロジェクトを指定してください。");
            for (var item = full; item != null; item = Path.GetDirectoryName(item))
            {
                try
                {
                    if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                        throw new Stop("link", "リンク先のファイルは変更しません。実体のあるフォルダーを使ってください。");
                }
                catch (FileNotFoundException) {}
                catch (DirectoryNotFoundException) {}
            }
        }
        public static string Read(string path, int limit = 2097152)
        {
            Local(path);
            if (new FileInfo(path).Length > limit) throw Invalid();
            return File.ReadAllText(path, Utf8);
        }
        public static Map FileData(string path) => Parse(Read(path));
        public static void WriteNew(string path, string value)
        {
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(f, Utf8)) w.Write(value);
        }
        public static void Publish(string path, string value)
        {
            Local(path);
            var temp = path + "." + Guid.NewGuid().ToString("N");
            WriteNew(temp, value);
            try
            {
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class Project
    {
        internal static readonly string Vcc = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VRChatCreatorCompanion");
        public static string[] Registered()
        {
            var settings = Path.Combine(Vcc, "settings.json");
            if (!File.Exists(settings) || !Data.FileData(settings).TryGetValue("userProjects", out var user)
                || !(user is object[] paths)) return new string[0];
            return paths.OfType<string>().Where(p => Regex.IsMatch(p, @"^[a-zA-Z]:[\\/]"))
                .Select(p => Path.GetFullPath(p).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static string Match(string text, IEnumerable<string> projects)
        {
            text = text.Trim();
            var matches = projects.Where(p => string.Equals(Path.GetFileName(p), text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, text, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1) throw new Stop("duplicate", "同名のプロジェクトがあります。登録済みのフルパスで指定してください。");
            if (matches.Length == 0 || text.Length == 0)
                throw new Stop("not_found", "ALCOMかVCCに登録済みのプロジェクト名を入力してください。");
            return matches[0];
        }
        public readonly string Root, Packages, Manifest, Snapshot, Editor;
        public readonly Map Vpm, Locked, Dependencies;
        public string Library => Path.Combine(Root, "Library");
        public string Result => Path.Combine(Library, "VRVlogTransfer.json");

        public Project(string root)
        {
            Data.Local(root);
            Root = root;
            Packages = Path.Combine(root, "Packages");
            Manifest = Path.Combine(Packages, "vpm-manifest.json");
            foreach (var folder in new[] { "Assets", "Packages", "ProjectSettings" })
            {
                string dir = Path.Combine(root, folder);
                Data.Local(dir);
                if (!Directory.Exists(dir)) throw Data.Invalid();
            }
            Data.Local(Result);
            CheckClosed();
            var version = Data.Read(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), 4096);
            var m = Regex.Match(version, @"(?m)^m_EditorVersion: (2022\.3\.\d+f\d+)\s*$");
            if (!m.Success) throw new Stop("editor", "この試験版は Unity 2022.3 のプロジェクトに対応しています。");
            Editor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Unity", "Hub", "Editor", m.Groups[1].Value, "Editor", "Unity.exe");
            Data.Local(Editor);
            if (!File.Exists(Editor)) throw new Stop("editor", "Unity Hub の標準フォルダーに " + m.Groups[1].Value + " が見つかりません。");
            Snapshot = Data.Read(Manifest);
            Vpm = Data.Parse(Snapshot);
            Locked = Vpm.Group("locked");
            Dependencies = Vpm.Group("dependencies");
        }
        public void CheckClosed()
        {
            string marker = Path.Combine(Root, "Temp", "UnityLockfile");
            Data.Local(marker);
            if (File.Exists(marker))
                throw new Stop("open", "このプロジェクトは開いています。保存してUnityを閉じてから、もう一度お試しください。");
        }
        public void CheckUnchanged()
        {
            CheckClosed();
            if (Data.Read(Manifest) != Snapshot)
                throw new Stop("changed", "パッケージの情報が変わりました。ほかの更新が終わってからお試しください。");
        }

        public string Installed(string name)
        {
            string dir = Path.Combine(Packages, name);
            string file = Path.Combine(dir, "package.json");
            Data.Local(file);
            if (Data.FileData(Path.Combine(Packages, "manifest.json")).Group("dependencies").ContainsKey(name))
                throw Conflict(name);
            if (!Locked.ContainsKey(name))
            {
                if (Directory.Exists(dir) || File.Exists(dir) || Dependencies.ContainsKey(name)) throw Conflict(name);
                return null;
            }
            if (!File.Exists(file)) throw Conflict(name);
            var actual = Data.FileData(file);
            var version = actual.Str("version");
            if (actual.Str("name") != name || version == null || version != Locked.Group(name).Str("version"))
                throw Conflict(name);
            return version;
        }
        private static Stop Conflict(string name) => new Stop("conflict",
            "管理情報と実体が一致しません。ALCOMまたはVCCで " + name + " の状態を確認してください。");
    }
}
