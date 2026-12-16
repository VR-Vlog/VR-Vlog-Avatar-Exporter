using System;
using System.Collections.Generic;
using VRVlog.AvatarFormats;

// Shared by the exporter and player through VRVlog.AvatarFormats. No Unity/Editor dependency.
namespace VRVlog.AvatarAnimator
{
    // VRVLOG_avatar_animator_semantics: marks saying how the file's
    // VRVLOG_avatar_animator was written to be played. It is a root extension
    // of its own, in extensionsUsed and never in extensionsRequired, because
    // the readers of VRVLOG_avatar_animator reject keys they do not know. A
    // file has it only with VRVLOG_avatar_animator. Reference means the FX was
    // written to play as the reference implementation plays it; a player
    // reads the FX that way only when it knows the mark (and has it turned
    // on), and without the mark reads the FX as before. Read keeps names it
    // does not know, so a later exporter can add marks.
    // See Documentation~/decisions/2026-12-17-avatar-animator-semantics-mark.md.
    public static class AvatarAnimatorSemantics
    {
        public const string Extension = "VRVLOG_avatar_animator_semantics";
        public const int SchemaVersion = 1;
        public const string Reference = "reference";
        public const int MaximumNames = 64;
        public const int MaximumNameLength = 64;

        public static Dictionary<string, object> Write(IEnumerable<string> semantics)
        {
            if (semantics == null) throw Json.Bad();
            var names = new List<object>();
            foreach (var name in semantics) names.Add(name);
            var result = new Dictionary<string, object>
            {
                ["schemaVersion"] = (long)SchemaVersion,
                ["semantics"] = names
            };
            Read(result); // The exporter and runtime enforce the same contract.
            return result;
        }

        // The names in the order written, unknown ones included.
        public static List<string> Read(object value)
        {
            var root = Json.Obj(value, "schemaVersion", "semantics");
            if (Json.Integer(root["schemaVersion"]) != SchemaVersion) throw Json.Bad();
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in Json.Arr(root["semantics"], 1, MaximumNames))
            {
                if (!(raw is string name) || name.Length == 0 || name.Length > MaximumNameLength || !seen.Add(name)) throw Json.Bad();
                names.Add(name);
            }
            return names;
        }

        static readonly ContractJson Json = new ContractJson("Avatar animator semantics data is invalid or exceeds the supported limits.");
    }
}
