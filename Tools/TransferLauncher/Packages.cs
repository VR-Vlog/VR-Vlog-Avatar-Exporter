using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace VRVlog.Transfer
{
    // A bounded package set, not a general dependency resolver. Never take a download
    // location, package name or shell command from the project or the chat.
    internal sealed class Package
    {
        public const string ExporterId = "com.vrvlog.liltoon-vrm-exporter";
        public const string ToonId = "jp.lilxyzw.liltoon";
        public const string OptimizerId = "com.anatawa12.avatar-optimizer";
        public const string NdmfId = "nadena.dev.ndmf";
        public static readonly Package Exporter = new Package(ExporterId, Bundle.Version, Bundle.Hash, null);
        static readonly Package Toon = new Package(ToonId, "2.4.1",
            "90f8bed7cdd7435f4904bca3d885a81a1811bd25036d712f21942c531d940247",
            "https://github.com/lilxyzw/lilToon/releases/download/2.4.1/jp.lilxyzw.liltoon-2.4.1.zip");
        static readonly Package Optimizer = new Package(OptimizerId, "1.9.25",
            "6d7cd7052e885c97b86755f8246d3d19451eb509eda3cac8cae3b7346e0bc255",
            "https://github.com/anatawa12/AvatarOptimizer/releases/download/v1.9.25/com.anatawa12.avatar-optimizer-1.9.25.zip");
        static readonly Package Ndmf = new Package(NdmfId, "1.15.3",
            "522ca26f8bf10bf17e5603f583c27e7202df19be6bb0c25e5dcd41e5f3e2dd28",
            "https://packages.vpm.nadena.dev/repositories/nadena.dev/packages/nadena.dev.ndmf/1.15.3/522ca26f8bf10bf17e5603f583c27e7202df19be6bb0c25e5dcd41e5f3e2dd28.zip");

        public readonly string Id, Version, Hash, Url;
        private Package(string id, string version, string hash, string url)
        { Id = id; Version = version; Hash = hash; Url = url; }

        static Stop Unsupported(string id) => new Stop("unsupported", id + " の版に対応していません。版を下げずに停止しました。");
        static Version Stable(string id, string version)
        {
            if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$") || !System.Version.TryParse(version, out var v))
                throw Unsupported(id);
            return v;
        }
        static bool NeedsExporter(string current)
        {
            if (current == null) return true;
            if (current == Exporter.Version) return false;
            var target = Exporter.Version.Split('-');
            var installed = current.Split('-');
            var a = Stable(ExporterId, installed[0]);
            var b = Stable(ExporterId, target[0]);
            if (installed.Length == 1 && a < b) return true;
            if (a == b && installed.Length == 2 && Regex.IsMatch(installed[1], @"^muse\.\d+$")
                && (target.Length == 1 || (target[1].StartsWith("muse.") &&
                    int.Parse(installed[1].Substring(5)) < int.Parse(target[1].Substring(5))))) return true;
            throw Unsupported(ExporterId);
        }

        public static List<Package> Plan(Project project)
        {
            var plan = new List<Package>();
            string sdk = "com.vrchat.avatars";
            string av = project.Installed(sdk);
            if (av == null || Stable(sdk, av) < new Version(3, 5, 0) || Stable(sdk, av) >= new Version(3, 11, 0))
                throw Unsupported(sdk);
            var toon = project.Installed(ToonId);
            var aao = project.Installed(OptimizerId);
            var ndmf = project.Installed(NdmfId);
            var exporter = project.Installed(ExporterId);
            if (toon == null)
            {
                if (Installer.Files(Path.Combine(project.Root, "Assets")).Any(path =>
                    string.Equals(Path.GetFileName(path), "lilToon.shader", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(path), "lilToon.Editor.asmdef", StringComparison.OrdinalIgnoreCase)))
                    throw new Stop("legacy", "Assets 内の lilToon を検出しました。重複導入は行いません。");
                plan.Add(Toon);
            }
            else if (Stable(ToonId, toon) < new Version(2, 0, 0) || Stable(ToonId, toon) > new Version(2, 4, 1))
                throw Unsupported(ToonId);
            bool needOptimizer = aao == null || Stable(OptimizerId, aao) < new Version(1, 7, 0);
            if (ndmf == null) plan.Add(Ndmf);
            else if (Stable(NdmfId, ndmf) < (needOptimizer ? new Version(1, 8, 0) : new Version(1, 6, 0))
                  || Stable(NdmfId, ndmf).Major != 1) throw Unsupported(NdmfId);
            if (needOptimizer)
            {
                if (Stable(sdk, av) < new Version(3, 7, 0)) throw Unsupported(sdk);
                plan.Add(Optimizer);
            }
            else if (Stable(OptimizerId, aao).Major != 1) throw Unsupported(OptimizerId);
            if (NeedsExporter(exporter)) plan.Add(Exporter);
            return plan;
        }

        static bool Correct(byte[] bytes, string hash)
        {
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase);
        }

        byte[] Fetch()
        {
            byte[] bytes;
            if (Id == ExporterId)
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Exporter.zip"))
                using (var copy = new MemoryStream()) { stream.CopyTo(copy); bytes = copy.ToArray(); }
            }
            else
            {
                var cache = Path.Combine(Project.Vcc, "Repos", Id, "vrc-get-" + Id + "-" + Version + ".zip");
                Data.Local(cache);
                if (File.Exists(cache) && new FileInfo(cache).Length <= 16777216)
                {
                    bytes = File.ReadAllBytes(cache);
                    if (Correct(bytes, Hash)) return bytes;
                }
                try
                {
                    using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(75), MaxResponseContentBufferSize = 16777216 })
                        bytes = client.GetByteArrayAsync(Url).GetAwaiter().GetResult();
                }
                catch (Exception) { throw new Stop("download", Id + " を取得できません。通信環境を確認してください。"); }
            }
            if (!Correct(bytes, Hash)) throw new Stop("integrity", Id + " のファイルが配布時の内容と一致しません。");
            return bytes;
        }

        public Map Extract(string destination)
        {
            Data.Local(destination);
            if (Directory.Exists(destination)) throw Data.Invalid();
            Directory.CreateDirectory(destination);
            string prefix = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            using (var stream = new MemoryStream(Fetch(), false))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    var name = entry.FullName;
                    if (name.Contains(":") || name.Contains("\\") || name.StartsWith("/") ||
                        name.Split('/').Any(s => s == ".." || s == ".") || (total += entry.Length) > 268435456)
                        throw Data.Invalid();
                    if (name.EndsWith("/")) continue;
                    string file = Path.GetFullPath(Path.Combine(destination, name));
                    if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw Data.Invalid();
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var reader = entry.Open())
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        reader.CopyTo(output);
                }
            }
            var metadata = Data.FileData(Path.Combine(destination, "package.json"));
            if (metadata.Str("name") != Id || metadata.Str("version") != Version) throw Data.Invalid();
            return metadata.ContainsKey("vpmDependencies") ? metadata.Group("vpmDependencies") : new Map();
        }

        // A matching version string alone is insufficient for a known build.
        public void VerifyInstalled(Project project)
        {
            if (project.Installed(Id) != Version) throw Data.Invalid();
            string directory = Path.Combine(project.Packages, Id);
            using (var input = new MemoryStream(Fetch(), false))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith("/")))
                {
                    string path = Path.Combine(directory, entry.FullName);
                    if (!File.Exists(path) || new FileInfo(path).Length != entry.Length) throw Conflict();
                    using (var source = entry.Open())
                    using (var sha = SHA256.Create())
                    using (var actual = File.OpenRead(path))
                        if (!sha.ComputeHash(source).SequenceEqual(sha.ComputeHash(actual))) throw Conflict();
                }
            }
        }
        static Stop Conflict() => new Stop("modified", "同じ版のExporterに変更があります。上書きせずに停止しました。");
    }
}
