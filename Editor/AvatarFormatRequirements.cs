using System;
using System.Collections.Generic;
using System.Linq;
using VRVlog.AvatarFormats;

namespace VRVlog.LilToonExporter
{
    // Every export path calls this on its final bytes. It rebuilds
    // asset.extras[VRVLOG_requiredAppVersions] from the VRVLOG_ extensions in
    // extensionsUsed, reading each version from the written extension, and
    // keeps the other asset.extras keys. Without such extensions it writes no
    // VRVLOG_requiredAppVersions key. It also writes the exporter's package version to
    // asset.extras[ExporterVersionKey] on every file, with or without lilToon.
    internal static class AvatarFormatRequirements
    {
        // Which exporter version wrote the file; no reader depends on it.
        // See Documentation~/decisions/2026-12-02-exporter-version-in-asset-extras.md.
        internal const string ExporterVersionKey = "VRVLOG_exporterVersion";

        internal static byte[] Write(byte[] bytes)
        {
            var glb = GlbDocument.Read(bytes);
            var json = glb.Json;
            var required = new Dictionary<string, object>();
            if (JsonAccess.List(json, "extensionsUsed") is List<object> used)
                foreach (var name in used.OfType<string>().Where(name => name.StartsWith("VRVLOG_", StringComparison.Ordinal)).Distinct())
                    required[name] = AvatarFormatVersions.RequiredAppVersion(name, Version(json, name));
            var asset = JsonAccess.Object(json, "asset") ?? throw new InvalidOperationException("glTF asset is missing.");
            var extras = asset.TryGetValue("extras", out var rawExtras) ? rawExtras as Dictionary<string, object> : null;
            if (rawExtras != null && extras == null) throw new InvalidOperationException("glTF asset.extras is not an object.");
            var existing = JsonAccess.Object(extras, AvatarFormatVersions.RequiredAppVersionsKey);
            var exporterVersion = ExportEntry.PackageVersion();
            // Unchanged requirements and exporter version keep the bytes as they are.
            if (extras != null && extras.TryGetValue(ExporterVersionKey, out var written) && Equals(written, exporterVersion) &&
                (required.Count == 0 ? !extras.ContainsKey(AvatarFormatVersions.RequiredAppVersionsKey) :
                existing != null && existing.Count == required.Count && required.All(pair => existing.TryGetValue(pair.Key, out var version) && Equals(version, pair.Value))))
                return bytes;
            if (extras == null) asset["extras"] = extras = new Dictionary<string, object>();
            if (required.Count == 0) extras.Remove(AvatarFormatVersions.RequiredAppVersionsKey);
            else extras[AvatarFormatVersions.RequiredAppVersionsKey] = required;
            extras[ExporterVersionKey] = exporterVersion;
            return glb.Write();
        }

        // VRVLOG_materials_liltoon and VRVLOG_materials_liltoon_quality carry schemaMajor; the others schemaVersion.
        static int Version(Dictionary<string, object> json, string name)
        {
            var extension = JsonAccess.Object(JsonAccess.Object(json, "extensions"), name)
                ?? throw new InvalidOperationException("Declared extension is missing: " + name);
            var key = name == LilToon.LilToonFullContract.ExtensionName || name == LilToon.LilToonQualityContract.ExtensionName ? "schemaMajor" : "schemaVersion";
            if (!extension.TryGetValue(key, out var number) || !(number is long || number is int || number is double))
                throw new InvalidOperationException("Extension " + name + " has no " + key + ".");
            var version = Convert.ToDouble(number);
            if (version != Math.Floor(version) || version < 0 || version > int.MaxValue)
                throw new InvalidOperationException("Extension " + name + " has an invalid " + key + ".");
            return (int)version;
        }
    }
}
