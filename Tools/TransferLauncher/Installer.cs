using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace VRVlog.Transfer
{
    internal static class Installer
    {
        internal static IEnumerable<string> Files(string directory)
        {
            foreach (string file in Directory.EnumerateFileSystemEntries(directory))
            {
                var attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new Stop("link", "プロジェクト内にリンクがあります。リンクをたどらず停止しました。");
                if ((attrs & FileAttributes.Directory) == 0) yield return file;
                else foreach (var nested in Files(file)) yield return nested;
            }
        }

        static string Backup(Project project, string home, string run)
        {
            var file = Path.Combine(home, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + run + ".zip");
            Data.Local(file);
            int count = 0;
            using (var fs = new FileStream(file + ".partial", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var sub in new[] { "Assets", "Packages", "ProjectSettings", "UserSettings" })
                {
                    var dir = Path.Combine(project.Root, sub);
                    if (!Directory.Exists(dir) && sub == "UserSettings") continue;
                    Data.Local(dir);
                    foreach (var path in Files(dir))
                    {
                        var relative = path.Substring(project.Root.Length + 1).Replace('\\', '/');
                        var entry = zip.CreateEntry(relative, CompressionLevel.Fastest);
                        entry.LastWriteTime = File.GetLastWriteTime(path);
                        using (var source = File.OpenRead(path))
                        using (var target = entry.Open()) source.CopyTo(target);
                        count++;
                    }
                }
            }
            using (var zip = ZipFile.OpenRead(file + ".partial"))
            {
                if (count < 3 || zip.Entries.Count != count || zip.GetEntry("Packages/vpm-manifest.json") == null)
                    throw Data.Invalid();
                foreach (var item in zip.Entries)
                    using (var entry = item.Open()) entry.CopyTo(Stream.Null);
            }
            File.Move(file + ".partial", file);
            return file;
        }

        internal static void InstallAndStart(Project project, string run, Action<string> phase,
                                            Action start, Action<string> saved)
        {
            if (!Guid.TryParseExact(run, "N", out var id) || id == Guid.Empty) throw Data.Invalid();
            project.CheckUnchanged();
            var plan = Package.Plan(project);
            if (plan.Count == 0)
            {
                Package.Exporter.VerifyInstalled(project);
                project.CheckUnchanged();
                start();
                return;
            }
            var parent = Directory.GetParent(project.Root).FullName;
            string home = Path.Combine(parent, "VR Vlog Backups", Path.GetFileName(project.Root));
            string stage = Path.Combine(parent, ".vrvlog-" + run);
            Data.Local(home);
            Data.Local(stage);
            if (Directory.Exists(stage) || home.StartsWith(project.Root + "\\", StringComparison.OrdinalIgnoreCase))
                throw Data.Invalid();
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(stage);
            var rollback = new Stack<Action>();
            bool retain = false;
            try
            {
                phase("backup");
                string backup = Backup(project, home, run);
                saved(backup);
                phase("installing");
                foreach (var p in plan)
                {
                    string folder = Path.Combine(stage, p.Id);
                    var deps = p.Extract(folder);
                    if (p.Id == Package.ExporterId || p.Id == Package.ToonId || project.Dependencies.ContainsKey(p.Id))
                        project.Dependencies[p.Id] = new Map { ["version"] = p.Version };
                    project.Locked[p.Id] = new Map { ["version"] = p.Version, ["dependencies"] = deps };
                }
                var stagedManifest = Path.Combine(stage, "new.json");
                var original = Path.Combine(stage, "previous.json");
                Data.WriteNew(stagedManifest, Data.Json(project.Vpm) + Environment.NewLine);
                project.CheckUnchanged();
                foreach (var p in plan)
                {
                    var current = Path.Combine(project.Packages, p.Id);
                    var old = Path.Combine(stage, "old-" + p.Id);
                    var next = Path.Combine(stage, p.Id);
                    Data.Local(current);
                    Data.Local(next);
                    if (Directory.Exists(current))
                    {
                        Directory.Move(current, old);
                        rollback.Push(() => Directory.Move(old, current));
                    }
                    Directory.Move(next, current);
                    rollback.Push(() => Directory.Move(current, next));
                }
                project.CheckUnchanged();
                File.Replace(stagedManifest, project.Manifest, original);
                rollback.Push(() => File.Replace(original, project.Manifest, null));
                var installed = new Project(project.Root);
                if (Package.Plan(installed).Count != 0) throw Data.Invalid();
                Package.Exporter.VerifyInstalled(installed);
                installed.CheckUnchanged();
                start();
                rollback.Clear();
            }
            catch
            {
                try
                {
                    if (rollback.Count > 0) project.CheckClosed();
                    while (rollback.Count != 0) rollback.Pop()();
                }
                catch
                {
                    retain = true;
                    throw new Stop("restore", "復元の確認が必要です。バックアップと作業フォルダーを保持しました。");
                }
                throw;
            }
            finally
            {
                if (!retain)
                {
                    // Only our newly created staging tree. Reject links before recursive cleanup.
                    try
                    {
                        Data.Local(stage);
                        if (Path.GetDirectoryName(Path.GetFullPath(stage)) == parent &&
                            Path.GetFileName(stage) == ".vrvlog-" + run)
                        {
                            Files(stage).Count();
                            Directory.Delete(stage, true);
                        }
                    }
                    catch (IOException) {}
                    catch (UnauthorizedAccessException) {}
                    catch (Stop) {}
                }
            }
        }
    }
}
