using System.Threading.Tasks;
using UnityEditor;
using VRC.PackageManagement.Core;
using VRC.PackageManagement.Core.Types;
using VRC.PackageManagement.Resolver;

namespace VRVlog.LilToonExporter
{
    // Updates the exporter the way vpm-resolver's own window does (ResolverWindow:
    // UnityProject.UpdateVPMPackage, then Resolver.ForceRefresh), with the package from the
    // listings that VCC and ALCOM have added. Compiles only where vpm-resolver is installed.
    [InitializeOnLoad]
    internal static class VpmExporterUpdate
    {
        static VpmExporterUpdate() => ExporterUpdateNotice.RegisterVpm(Find, Update, Resolver.ForceRefresh);

        // Reading the listings downloads them, so it runs off the main thread like the resolver's own.
        static Task<bool> Find(string version) =>
            Task.Run(() => Repos.GetPackageWithVersionMatch(ExporterUpdateNotice.PackageId, version)?.Version == version);

        static void Update(string version)
        {
            var package = Repos.GetPackageWithVersionMatch(ExporterUpdateNotice.PackageId, version);
            if (package == null || package.Version != version) throw new System.InvalidOperationException("VPM has no v" + version);
            new UnityProject(Resolver.ProjectDir).UpdateVPMPackage(package);
        }
    }
}
