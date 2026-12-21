using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using VRVlog.LilToon;
using static VRVlog.LilToonExporter.MobileMaterialMath;
using static VRVlog.LilToonExporter.NumericChecks;

namespace VRVlog.LilToonExporter
{
    // The AudioLink settings of a lilToon material. The export draws every
    // record of VRVLOG_materials_liltoon with AudioLink off and writes these
    // settings to VRVLOG_materials_liltoon_audiolink.
    internal static class LilToonAudioLink
    {
        // What the extension carries, in its order. _AudioLinkAsLocal and
        // _AudioLinkLocalMap* are left out: such a material moves by its own
        // image and time, not by sound, and stays off.
        internal static readonly string[] Properties =
        {
            "_UseAudioLink", "_AudioLinkDefaultValue", "_AudioLinkUVMode", "_AudioLinkUVParams", "_AudioLinkStart",
            "_AudioLinkMask_ScrollRotate", "_AudioLinkMask_UVMode", "_AudioLink2Main2nd", "_AudioLink2Main3rd",
            "_AudioLink2Emission", "_AudioLink2EmissionGrad", "_AudioLink2Emission2nd", "_AudioLink2Emission2ndGrad",
            "_AudioLink2Vertex", "_AudioLinkVertexUVMode", "_AudioLinkVertexUVParams", "_AudioLinkVertexStart", "_AudioLinkVertexStrength",
        };
        internal const string Mask = "_AudioLinkMask";

        static readonly string[] Controls = { "_UseAudioLink", "_AudioLinkAsLocal", "_AudioLink2Main2nd", "_AudioLink2Main3rd",
            "_AudioLink2Emission", "_AudioLink2EmissionGrad", "_AudioLink2Emission2nd", "_AudioLink2Emission2ndGrad", "_AudioLink2Vertex" };
        // Official lilToon Multi uses these keywords exclusively for AudioLink:
        // the first turns it on, the second is _AudioLinkAsLocal.
        const string MultiKeyword = "_MAPPING_6_FRAMES_LAYOUT";
        static readonly string[] Keywords = { MultiKeyword, "_SUNDISK_HIGH_QUALITY" };

        internal static bool IsOn(Material material) => Controls.Any(property => NonZero(material, property)) ||
            ExportRecoveryReport.Official(material) && material.HasProperty("_UseAudioLink") && Keywords.Any(material.IsKeywordEnabled);

        internal static Material SilentCopy(Material original)
        {
            var material = new Material(original) { name = original.name };
            foreach (var property in Controls)
                if (material.HasProperty(property)) material.SetFloat(property, 0);
            if (ExportRecoveryReport.Official(original)) foreach (var keyword in Keywords) material.DisableKeyword(keyword);
            return material;
        }

        // Whether the app can play this material's AudioLink: an official
        // shader that reacts to sound as the material is set. lilToon Lite has
        // the properties and never reads them.
        internal static bool Carries(Material material)
        {
            if (material == null || material.shader == null || !LilToon234Catalogue.Shaders.TryGetValue(material.shader.name, out var family) ||
                family.StartsWith("ltsl", StringComparison.Ordinal) ||
                !Properties.All(name => Type(name) == "float" ? material.HasFloat(name) : material.HasVector(name))) return false;
            return NonZero(material, "_UseAudioLink") && !NonZero(material, "_AudioLinkAsLocal") &&
                (!family.StartsWith("ltsmulti", StringComparison.Ordinal) || material.IsKeywordEnabled(MultiKeyword));
        }

        // Only the mask and spectrum modes, and the vertex mask mode, sample it.
        internal static bool UsesMask(Material material) =>
            material.HasTexture(Mask) && (material.GetFloat("_AudioLinkUVMode") == 3 || material.GetFloat("_AudioLinkUVMode") == 4 ||
            material.GetFloat("_AudioLinkVertexUVMode") == 3);

        // In the shape of the values of VRVLOG_materials_liltoon.
        internal static List<object> Values(Material material) => Properties.Select(name =>
        {
            var type = Type(name);
            var value = type == "float" ? new Vector4(material.GetFloat(name), 0, 0, 0) : material.GetVector(name);
            if (!Finite(value)) throw new InvalidDataException(material.name + ": 非有限の値: " + name);
            return (object)new Dictionary<string, object> { {"name", name}, {"type", type}, {"value", new List<object> {value.x, value.y, value.z, value.w}} };
        }).ToList();

        static string Type(string name) => LilToon234Catalogue.Properties[name].Split(':')[0];
    }
}
