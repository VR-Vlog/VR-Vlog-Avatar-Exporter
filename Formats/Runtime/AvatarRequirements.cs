using System;
using System.Collections.Generic;

// Shared by the exporter and player through VRVlog.AvatarFormats. No Unity/Editor dependency.
namespace VRVlog.AvatarFormats
{
    // VRVLOG_requirements: the features a reader must understand to show the
    // file as it was written. A reader that does not know a listed feature
    // still loads the file, and tells the user to update the app. It is a
    // root extension in extensionsUsed and never in extensionsRequired, so
    // readers that do not know the extension ignore it and open the file as
    // before.
    //
    // It is separate from marks such as VRVLOG_avatar_animator_semantics: a
    // mark says how to read one extension, a requirement says which features
    // a reader needs. Requirements name features, not app or exporter
    // versions: the version numbers of development and staging builds of the
    // app do not order features, and the exporter version must not choose
    // how a file is read. Read keeps names it does not know, as a later
    // exporter adds features.
    // See Documentation~/decisions/2026-12-21-reader-requirements.md.
    public static class AvatarRequirements
    {
        public const string Extension = "VRVLOG_requirements";
        public const int SchemaVersion = 1;
        // The FX of VRVLOG_avatar_animator is written to play as the reference
        // implementation plays it (written with the mark
        // AvatarAnimator.AvatarAnimatorSemantics.Reference).
        public const string FxReference = "avatar_fx_reference";
        public const int MaximumFeatures = 64;
        public const int MaximumFeatureLength = 64;

        public static Dictionary<string, object> Write(IEnumerable<string> features)
        {
            if (features == null) throw Json.Bad();
            var names = new List<object>();
            foreach (var name in features) names.Add(name);
            var result = new Dictionary<string, object>
            {
                ["schemaVersion"] = (long)SchemaVersion,
                ["features"] = names
            };
            Read(result); // The exporter and runtime enforce the same contract.
            return result;
        }

        // The feature names in the order written, unknown ones included.
        public static List<string> Read(object value)
        {
            var root = Json.Obj(value, "schemaVersion", "features");
            if (Json.Integer(root["schemaVersion"]) != SchemaVersion) throw Json.Bad();
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in Json.Arr(root["features"], 1, MaximumFeatures))
            {
                if (!(raw is string name) || !IsFeatureName(name) || !seen.Add(name)) throw Json.Bad();
                names.Add(name);
            }
            return names;
        }

        // 1 to 64 characters of a-z, 0-9, '_' and '.'.
        public static bool IsFeatureName(string name)
        {
            if (name == null || name.Length == 0 || name.Length > MaximumFeatureLength) return false;
            foreach (var c in name)
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '.')) return false;
            return true;
        }

        static readonly ContractJson Json = new ContractJson("Avatar requirements data is invalid or exceeds the supported limits.");
    }
}
