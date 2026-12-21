using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using VRVlog.LilToonExporter.Vendor.VRM10.MToon10;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VRVlog.LilToon;
using ShaderPropertyType = UnityEngine.Rendering.ShaderPropertyType;
using static VRVlog.LilToonExporter.NumericChecks;

namespace VRVlog.LilToonExporter
{
    // Materials on shaders outside the official lilToon 2.3.4 set (derived
    // lilToon builds, other toon shaders, built-in or missing shaders) are
    // replaced on the export copy by an official lilToon material that keeps
    // what can be read in common: main image and color, cutout/transparency,
    // normal map, emission and shadow color. The rest of the export then
    // treats them as ordinary lilToon materials.
    internal static partial class UnsupportedShaderSubstitution
    {
        internal const string Warning = "非対応のシェーダーを公式lilToonで近似しました（主画像・色・明るさ・透過・法線・発光・影色のみ）: ";
        internal const string KeptForExpressions = "表情で色や画像の位置を動かすマテリアルは元のシェーダーのまま書き出しました: ";
        internal const string Failed = "公式lilToonで近似できなかったマテリアルは元のまま書き出しました: ";
        internal const string ColorAdjustmentSkipped = "元のシェーダーの色調補正のうち公式lilToonで再現できないもの（色相・彩度・ガンマ・グラデーション・マスク付きの補正）は反映していません: ";
        internal const string ToonMapped = "他のトゥーンシェーダーの設定を公式lilToonの同じ役割の項目へ写しました（影・マットキャップ・リム・アウトライン・発光・ステンシルを含む）: ";
        internal const string VRChatMapped = "VRChatの公式シェーダーの設定を公式lilToonの同じ役割の項目へ写しました: ";
        internal const string ApproximationMapped = "対応表のあるシェーダーの設定を公式lilToonの同じ役割の項目へ写しました: ";
        internal const string DroppedEffects = "元のシェーダーの効果のうち公式lilToonに無いものは書き出していません: ";

        const string Opaque = "lilToon";
        const string Cutout = "Hidden/lilToonCutout";
        const string Transparent = "Hidden/lilToonTransparent";
        internal const string MissingShader = "Hidden/InternalErrorShader";

        internal enum Mode { Opaque, Cutout, Transparent }

        // Which mapping built the substitute: the generic one, the section by
        // section one of a toon shader, the row of a VRChat SDK shader, or the
        // approximation of one shader (ShaderApprox).
        internal enum Route { Generic, Toon, VRChat, Approximated }

        internal static bool NeedsSubstitute(Material material) =>
            material != null && (material.shader == null || !LilToon234Catalogue.Shaders.ContainsKey(material.shader.name) &&
                material.shader.name != MToon10Meta.UnityShaderName);

        // Images baked for the substitutes are added to textures, which the
        // caller destroys with the export copy.
        internal static void Apply(GameObject copy, ICollection<Material> created, ICollection<string> warnings,
            ExportFallbackReport fallbacks, Action<Material, Material> track, List<Texture2D> textures = null)
        {
            if (copy == null || EditorUtility.IsPersistent(copy))
                throw new ArgumentException("An independent export copy is required.", nameof(copy));
            if (created == null) throw new ArgumentNullException(nameof(created));
            var animated = ExpressionMaterialNames(copy);
            var replacements = new Dictionary<Material, Material>();
            var substituted = new List<string>();
            var kept = new List<string>();
            var failed = new List<string>();
            var colorSkipped = new List<string>();
            var mapped = new List<string>();
            var vrchat = new List<string>();
            var approximated = new List<string>();
            var dropped = new List<string>();
            // Particle and trail materials are not exported and are not listed.
            foreach (var renderer in ExportRendererSelection.ExportedMeshRenderers(copy))
            {
                var slots = renderer.sharedMaterials;
                var changed = false;
                for (var i = 0; i < slots.Length; i++)
                {
                    var source = slots[i];
                    if (!NeedsSubstitute(source)) continue;
                    if (!replacements.TryGetValue(source, out var substitute))
                    {
                        // Expression evidence was captured from these materials'
                        // own properties; a derived lilToon cannot export as-is.
                        if (animated.Contains(source.name) && !LooksLikeLilToon(source))
                        {
                            if (!kept.Contains(source.name)) kept.Add(source.name);
                            substitute = null;
                        }
                        else
                        {
                            var skipped = false;
                            var route = Route.Generic;
                            IReadOnlyList<string> effects = Array.Empty<string>();
                            try { substitute = Create(source, source.shader == null ? null : source.shader.name, out skipped, out route, out effects, textures); }
                            catch (Exception) { substitute = null; }
                            if (substitute == null) { if (!failed.Contains(source.name)) failed.Add(source.name); }
                            else
                            {
                                created.Add(substitute);
                                track?.Invoke(substitute, source);
                                var list = route == Route.Toon ? mapped : route == Route.VRChat ? vrchat : route == Route.Approximated ? approximated : substituted;
                                if (!list.Contains(source.name)) list.Add(source.name);
                                var line = source.name + " (" + string.Join(", ", effects) + ")";
                                if (effects.Count > 0 && !dropped.Contains(line)) dropped.Add(line);
                                if (skipped && !colorSkipped.Contains(source.name)) colorSkipped.Add(source.name);
                            }
                        }
                        replacements.Add(source, substitute);
                    }
                    if (substitute == null) continue;
                    fallbacks?.Add(ExportFallbackKind.ShaderSubstituted, source.name, copy.transform, renderer.transform);
                    slots[i] = substitute;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = slots;
            }
            if (warnings == null) return;
            if (substituted.Count > 0) warnings.Add(ExporterLocalization.T(Warning) + string.Join(", ", substituted));
            if (mapped.Count > 0) warnings.Add(ExporterLocalization.T(ToonMapped) + string.Join(", ", mapped));
            if (vrchat.Count > 0) warnings.Add(ExporterLocalization.T(VRChatMapped) + string.Join(", ", vrchat));
            if (approximated.Count > 0) warnings.Add(ExporterLocalization.T(ApproximationMapped) + string.Join(", ", approximated));
            if (dropped.Count > 0) warnings.Add(ExporterLocalization.T(DroppedEffects) + string.Join(", ", dropped));
            if (colorSkipped.Count > 0) warnings.Add(ExporterLocalization.T(ColorAdjustmentSkipped) + string.Join(", ", colorSkipped));
            if (kept.Count > 0) warnings.Add(ExporterLocalization.T(KeptForExpressions) + string.Join(", ", kept));
            if (failed.Count > 0) warnings.Add(ExporterLocalization.T(Failed) + string.Join(", ", failed));
        }

        static HashSet<string> ExpressionMaterialNames(GameObject copy)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!copy.TryGetComponent<Vrm10Instance>(out var instance) || instance.Vrm == null || instance.Vrm.Expression == null) return names;
            var expression = instance.Vrm.Expression;
            foreach (var entry in expression.Clips)
            {
                if (entry.Clip == null) continue;
                foreach (var binding in entry.Clip.MaterialColorBindings ?? Array.Empty<MaterialColorBinding>()) names.Add(binding.MaterialName ?? "");
                foreach (var binding in entry.Clip.MaterialUVBindings ?? Array.Empty<MaterialUVBinding>()) names.Add(binding.MaterialName ?? "");
            }
            return names;
        }

        // Returns null when no official lilToon shader is available.
        internal static Material Create(Material source) => Create(source, out _);

        // colorSkipped tells that the source adjusted its main color in a way
        // the substitute does not reproduce.
        internal static Material Create(Material source, out bool colorSkipped) => Create(source, out colorSkipped, out _, out _);

        // toon tells that the source was a toon shader whose sections were
        // mapped one by one; dropped names its sections that official lilToon
        // does not have. Masks baked for it are added to textures; without
        // textures, an effect whose mask needs baking is turned off.
        internal static Material Create(Material source, out bool colorSkipped, out bool toon, out IReadOnlyList<string> dropped,
            List<Texture2D> textures = null)
        {
            var material = Create(source, source.shader == null ? null : source.shader.name, out colorSkipped, out var route, out dropped, textures);
            toon = route != Route.Generic;
            return material;
        }

        // shaderName picks the row of a VRChat SDK shader (tests name the row
        // for a stand-in shader with the same properties).
        internal static Material Create(Material source, string shaderName, out bool colorSkipped, out Route route,
            out IReadOnlyList<string> dropped, List<Texture2D> textures = null)
        {
            var values = new SourceValues(source, shaderName);
            colorSkipped = false; route = Route.Generic; dropped = Array.Empty<string>();
            if (LooksLikeLilToon(source) || values.SavedLilToon(source)) return FromDerived(source, values);
            var approximation = ShaderApproximations.Find(shaderName == MissingShader ? null : shaderName, values);
            if (approximation != null)
            {
                route = Route.Approximated;
                return FromApproximation(source, values, approximation, textures, out colorSkipped, out dropped);
            }
            if (shaderName != null && VRChatShaders.TryGetValue(shaderName, out var row))
            {
                route = Route.VRChat;
                return FromVRChat(source, values, row, textures, out colorSkipped, out dropped);
            }
            if (!IsSectionedToon(source, values)) return FromGeneric(source, values, false, textures, out colorSkipped);
            route = Route.Toon;
            return FromSectionedToon(source, values, textures, out colorSkipped, out dropped);
        }

        // The generic mapping with the render mode and outline the
        // approximation reads, then the values it maps under the shader's own
        // names.
        static Material FromApproximation(Material source, SourceValues values, IShaderApproximation approximation, List<Texture2D> textures,
            out bool colorSkipped, out IReadOnlyList<string> dropped)
        {
            dropped = Array.Empty<string>();
            var material = FromGeneric(source, values, approximation.Outline(values), textures, out colorSkipped, approximation.RenderMode(values));
            if (material == null) return null;
            var effects = new List<string>();
            approximation.Apply(values, material, textures, effects);
            dropped = effects;
            return material;
        }

        internal static bool LooksLikeLilToon(Material material) =>
            LilToonMaterialReader.IsLilToon(material) || material != null && material.shader != null && material.shader.name != MissingShader &&
            material.HasProperty("_lilToonVersion") && material.HasProperty("_TransparentMode");

        static Material New(Material source, Mode mode, bool outline)
        {
            var name = mode == Mode.Opaque ? Opaque : mode == Mode.Cutout ? Cutout : Transparent;
            var shader = outline ? Shader.Find(name == Opaque ? "Hidden/lilToonOutline" : name + "Outline") : null;
            if (shader == null) shader = Shader.Find(name);
            if (shader == null || !LilToon234Catalogue.Shaders.ContainsKey(shader.name)) return null;
            var material = new Material(shader) { name = source.name };
            Set(material, "_TransparentMode", (int)mode);
            return material;
        }

        // A derived build shares lilToon's property names. Copy every value the
        // official shader also declares with the same kind.
        static Material FromDerived(Material source, SourceValues values)
        {
            // lilToon 2.3.4 RenderingMode: 0 Opaque, 1 Cutout, 2 Transparent,
            // 3 Refraction, 4 RefractionBlur, 5 Fur, 6 FurCutout, 7 FurTwoPass, 8 Gem.
            var declared = values.Float("_TransparentMode", 0);
            var mode = LilToonMode(declared);
            var coerced = declared != 0 && declared != 1 && declared != 2;
            var outline = source.shader != null && source.shader.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
            var material = New(source, mode, outline);
            if (material == null) return null;
            var shader = material.shader;
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                var name = shader.GetPropertyName(i);
                if (name == "_TransparentMode") continue;
                // Render state of a coerced mode (refraction, fur, gem) does not
                // match the plain transparent shader; keep its defaults.
                if (coerced && RenderState(name)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Texture:
                        if (values.Texture(name, out var texture, out var scale, out var offset) &&
                            (texture == null || texture.dimension == shader.GetPropertyTextureDimension(i)))
                        {
                            material.SetTexture(name, texture);
                            material.SetTextureScale(name, scale); material.SetTextureOffset(name, offset);
                        }
                        break;
                    case ShaderPropertyType.Float: case ShaderPropertyType.Range: case ShaderPropertyType.Int:
                        if (values.TryFloat(name, out var number)) Set(material, name, number);
                        break;
                    case ShaderPropertyType.Color: case ShaderPropertyType.Vector:
                        if (values.TryVector(name, out var vector) && Finite(vector)) material.SetVector(name, vector);
                        break;
                }
            }
            if (!coerced && values.Queue > 0) material.renderQueue = values.Queue;
            return material;
        }

        static bool RenderState(string name) => name.IndexOf("Blend", StringComparison.Ordinal) >= 0 ||
            name.IndexOf("ZWrite", StringComparison.Ordinal) >= 0 || name.IndexOf("ZTest", StringComparison.Ordinal) >= 0 ||
            name.IndexOf("AlphaToMask", StringComparison.Ordinal) >= 0;

        internal static readonly string[] MainTextures = { "_MainTex", "_BaseMap", "_BaseColorMap", "_MainTexture", "_Albedo", "_AlbedoMap", "_Diffuse", "_DiffuseMap", "_BaseTex", "_BaseTexture" };
        internal static readonly string[] MainColors = { "_BaseColor", "_Color", "_MainColor", "_TintColor" };
        // _Clipping_Level is not a cutoff: UTS adds it to the mask (see UtsAlpha).
        static readonly string[] Cutoffs = { "_Cutoff", "_AlphaCutoff", "_AlphaClipThreshold", "_Cutout", "_CutoutCutoutAdjust", "_CutoutThreshold", "_MaskClipValue" };
        static readonly string[] NormalTextures = { "_BumpMap", "_NormalMap", "_NormalTex" };
        static readonly string[] NormalScales = { "_BumpScale", "_NormalScale", "_NormalMapScale" };
        static readonly string[] EmissionTextures = { "_EmissionMap", "_EmissiveMap", "_Emissive_Tex", "_EmissionTex", "_EmissiveTex", "_Emission" };
        static readonly string[] EmissionColors = { "_EmissionColor", "_Emissive_Color", "_EmissiveColor" };
        static readonly string[] EmissionToggles = { "_EnableEmission", "_UseEmission", "_EmissionEnabled", "_ES_Enable" };
        static readonly string[] EmissionKeywords = { "_EMISSION", "_ES_ENABLE" };
        static readonly string[] EmissionStrengths = { "_EmissionStrength", "_EmissionIntensity" };
        static readonly string[] ShadeColors = { "_ShadeColor", "_1st_ShadeColor", "_ShadowColor" };
        static readonly string[] ShadeTextures = { "_ShadeTexture", "_1st_ShadeMap", "_ShadowColorTex" };

        static Material FromGeneric(Material source, SourceValues values, bool outline, List<Texture2D> textures, out bool colorSkipped,
            Mode? forced = null)
        {
            colorSkipped = false;
            var mode = forced ?? GenericMode(source, values);
            var material = New(source, mode, outline);
            if (material == null) return null;

            Texture main = null; var mainScale = Vector2.one; var mainOffset = Vector2.zero;
            // The property the shader marks as its main texture or color
            // ([MainTexture]/[MainColor]) comes first; the common names are for
            // shaders that mark none and for missing shaders.
            foreach (var name in SourceValues.Main(MainTextures, values.MainTextureName))
                if (values.Texture(name, out var texture, out var scale, out var offset) && Flat(texture))
                { main = texture; mainScale = scale; mainOffset = offset; break; }
            if (main != null)
            {
                material.SetTexture("_MainTex", main);
                material.SetTextureScale("_MainTex", mainScale); material.SetTextureOffset("_MainTex", mainOffset);
            }
            var color = Color.white;
            foreach (var name in SourceValues.Main(MainColors, values.MainColorName))
                if (values.TryVector(name, out var vector) && Finite(vector)) { color = vector; break; }
            material.SetColor("_Color", color);
            colorSkipped = ApplyColorAdjustment(values, material);
            if (mode == Mode.Cutout)
                foreach (var name in Cutoffs)
                    if (values.TryFloat(name, out var cutoff)) { Set(material, "_Cutoff", Mathf.Clamp01(cutoff)); break; }
            // lilToon clips by _Cutoff in every mode; blended sources do not clip.
            if (mode == Mode.Transparent) Set(material, "_Cutoff", 0);
            // lilToon's transparent shader writes depth by default; follow the source.
            if (mode == Mode.Transparent) Set(material, "_ZWrite", WritesDepth(source, values) ? 1 : 0);
            // A stencil (or depth) writer draws no color; lilToon keeps that
            // with its own ColorMask, and an opaque copy must not write depth
            // the source did not write.
            if (DrawsNoColor(source, values))
            {
                Set(material, "_ColorMask", 0);
                Set(material, "_ZWrite", WritesDepth(source, values) ? 1 : 0);
            }

            foreach (var name in NormalTextures)
                if (values.Texture(name, out var normal, out var scale, out var offset) && Flat(normal))
                {
                    material.SetTexture("_BumpMap", normal);
                    material.SetTextureScale("_BumpMap", scale); material.SetTextureOffset("_BumpMap", offset);
                    Set(material, "_UseBumpMap", 1);
                    foreach (var scaleName in NormalScales)
                        if (values.TryFloat(scaleName, out var strength)) { Set(material, "_BumpScale", strength); break; }
                    break;
                }

            ApplyEmission(source, values, material);
            ApplyShade(source, values, material, main, color);

            foreach (var name in new[] { "_Cull", "_CullMode", "_Culling" })
                if (values.TryFloat(name, out var cull) && (cull == 0 || cull == 1 || cull == 2)) { Set(material, "_Cull", cull); break; }
            ApplyFamilyAlpha(source, values, material, mode, main, mainScale, mainOffset, textures);
            if (source.shader != null && source.shader.name.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0) Set(material, "_AsUnlit", 1);
            if (Multiplies(source, values)) ApplyMultiply(material);
            return material;
        }

        static Mode LilToonMode(float declared) => declared == 1 || declared == 6 ? Mode.Cutout : declared == 0 ? Mode.Opaque : Mode.Transparent;

        // How a material treats its alpha, read along the same routes as
        // Create: lilToon and its derived builds by their rendering mode, an
        // approximated shader by what its approximation reads, a VRChat SDK
        // shader by its row, the others (sectioned toons too) by GenericMode.
        // A missing shader is read from its saved values.
        internal static Mode RenderMode(Material source, SourceValues values)
        {
            if (LooksLikeLilToon(source) || values.SavedLilToon(source)) return LilToonMode(values.Float("_TransparentMode", 0));
            var shaderName = source.shader == null ? null : source.shader.name;
            var approximation = ShaderApproximations.Find(shaderName == MissingShader ? null : shaderName, values);
            if (approximation != null) return approximation.RenderMode(values) ?? GenericMode(source, values);
            if (shaderName != null && VRChatShaders.TryGetValue(shaderName, out var row)) return VRChatMode(row);
            return GenericMode(source, values);
        }

        static Mode GenericMode(Material source, SourceValues values)
        {
            var family = FamilyMode(source, values);
            if (family.HasValue) return family.Value;
            if (Multiplies(source, values)) return Mode.Transparent;
            if (values.Keyword("_ALPHABLEND_ON") || values.Keyword("_ALPHAPREMULTIPLY_ON") || values.Keyword("_SURFACE_TYPE_TRANSPARENT") ||
                values.Float("_Surface", 0) == 1 || values.Float("_Mode", 0) >= 2 || values.Float("_ClippingMode", 0) == 2) return Mode.Transparent;
            if (values.Keyword("_ALPHATEST_ON") || values.Float("_AlphaClip", 0) > .5f || values.Float("_Mode", 0) == 1 ||
                values.Float("_ClippingMode", 0) == 1) return Mode.Cutout;
            var name = source.shader == null ? "" : source.shader.name;
            if (Contains(name, "Cutout")) return Mode.Cutout;
            if (Contains(name, "TransClipping") || Contains(name, "Transparent") || Contains(name, "Fade")) return Mode.Transparent;
            if (Contains(name, "Clipping") || Contains(name, "AlphaTest")) return Mode.Cutout;
            var queue = values.Queue;
            if (queue > 2500 && (!values.TryFloat("_DstBlend", out var destination) || destination != 0)) return Mode.Transparent;
            // A shader may keep its blended materials below queue 2500, where the
            // built-in pipeline still casts shadows on them. Blending with what
            // is behind is what makes a material transparent.
            if (queue >= 2450 && values.TryFloat("_SrcBlend", out var blend) && blend == (float)BlendMode.SrcAlpha &&
                values.TryFloat("_DstBlend", out destination) && destination == (float)BlendMode.OneMinusSrcAlpha) return Mode.Transparent;
            if (FallbackClips(source.shader == null ? "" : source.GetTag("VRCFallback", false, ""), ShaderText(source))) return Mode.Cutout;
            if (queue >= 2450 && queue <= 2500 && Cutoffs.Any(cutoff => values.TryFloat(cutoff, out _))) return Mode.Cutout;
            return Mode.Opaque;
        }

        // Whether a shader that says nothing else about its alpha clips like
        // the Cutout VRChat draws it as when it is blocked: its VRCFallback tag
        // asks for a Cutout and a color pass of its first SubShader clips or
        // discards. The tag alone does not show that the shader cuts anything,
        // and a clip only in a shadow or depth pass leaves the color whole.
        // Transparent or Fade in the tag is not taken: a blended copy of an
        // opaque material would show what is behind it.
        internal static bool FallbackClips(string fallback, string shaderText)
        {
            if (shaderText == null || !FallbackCutout.IsMatch(fallback ?? "")) return false;
            if (!ColorPasses(shaderText, out var shared, out var passes, out var surface, out _)) return false;
            if (passes == null || surface) return Discards.IsMatch(shared);
            return passes.Any(pass => Discards.IsMatch(pass));
        }

        // VRChat's fallback value: an optional shader type, Cutout, and an
        // optional DoubleSided.
        static readonly Regex FallbackCutout = new Regex(@"^(Unlit|VertexLit|Toon|Particle|Sprite|Matcap|MobileToon)?Cutout(DoubleSided)?$", RegexOptions.IgnoreCase);

        // Whether a blended source writes depth. A declared _ZWrite holds the
        // authored value; otherwise the ZWrite command in the shader file
        // decides. Built-in shaders have no file to read, and Unity's built-in
        // blended shaders do not write depth. A missing shader has only its
        // saved values, read by the names toon shaders use.
        static bool WritesDepth(Material source, SourceValues values)
        {
            // UTS3 declares a _ZWrite its color pass does not use.
            if (Family(values) == AlphaFamily.Uts3 && values.TryFloat("_ZWriteMode", out var uts)) return uts > .5f;
            if (values.TryFloat("_ZWrite", out var declared)) return declared > .5f;
            var text = ShaderText(source);
            if (text != null) return ShaderWritesDepth(text, name => values.Float(name, 0));
            if (source.shader != null && source.shader.name != MissingShader) return false;
            foreach (var name in new[] { "_ZWriteMode", "_EnableZWrite", "_AL_ZWrite" })
                if (values.TryFloat(name, out var saved)) return saved > .5f;
            return false;
        }

        // Whether no pass draws color on its own: each has ColorMask 0 or a
        // stencil test that fails where no other material marked the stencil.
        // Such a material only writes stencil (or depth) for another material,
        // or draws an effect over pixels another material marked; MToon has no
        // stencil, so drawing it would cover the mesh behind it.
        static bool DrawsNoColor(Material source, SourceValues values)
        {
            var text = ShaderText(source);
            return text != null && ShaderDrawsNoColor(text, values.Float);
        }

        // Whether the source multiplies what is behind it (Blend Zero SrcColor
        // or DstColor Zero), like particle shaders that darken a cheek or a
        // shadow. The shader file decides; a built-in shader has no file, so
        // its name does; a missing shader has only its saved blend values.
        static bool Multiplies(Material source, SourceValues values)
        {
            var text = ShaderText(source);
            if (text != null) return ShaderMultiplies(text, values.Float);
            if (source.shader != null && source.shader.name != MissingShader)
                return source.shader.name.EndsWith("Particles/Multiply", StringComparison.OrdinalIgnoreCase);
            return values.TryFloat("_SrcBlend", out var src) && values.TryFloat("_DstBlend", out var dst) && MultiplyFactors((int)src, (int)dst);
        }

        // lilToon's transparent shader outputs color premultiplied by alpha,
        // so DstColor/OneMinusSrcAlpha gives dst * lerp(1, color, alpha): the
        // same result as a multiply shader whose texture fades to white by
        // alpha. The multiply ignores light, and the per-light pass adds
        // nothing (Zero/One under its Max blend op).
        static void ApplyMultiply(Material material)
        {
            Set(material, "_SrcBlend", (int)BlendMode.DstColor);
            Set(material, "_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            Set(material, "_SrcBlendFA", (int)BlendMode.Zero);
            Set(material, "_DstBlendFA", (int)BlendMode.One);
            Set(material, "_AsUnlit", 1);
        }

        static bool MultiplyFactors(int source, int destination) =>
            source == (int)BlendMode.Zero && destination == (int)BlendMode.SrcColor ||
            source == (int)BlendMode.DstColor && destination == (int)BlendMode.Zero;

        static readonly Regex BlendCommand = new Regex(@"\bBlend\s+(\[\s*(\w+)\s*\]|\w+)(?:\s+(\[\s*(\w+)\s*\]|\w+))?", RegexOptions.IgnoreCase);
        static readonly string[] BlendFactors = { "Zero", "One", "DstColor", "SrcColor", "OneMinusDstColor", "SrcAlpha", "OneMinusSrcColor", "DstAlpha", "OneMinusDstAlpha", "SrcAlphaSaturate", "OneMinusSrcAlpha" };

        // The first SubShader has one color pass, and it blends by multiplying,
        // by its own Blend command, else the SubShader's or the Category's.
        // Several multiply passes darken more than lilToon's one pass can.
        // property(name, fallback) reads a material value.
        internal static bool ShaderMultiplies(string text, Func<string, float, float> property)
        {
            if (!ColorPasses(text, out var shared, out var passes, out var surface, out _) || surface) return false;
            int Factor(Group named, Group bracket)
            {
                if (bracket.Success) return (int)property(bracket.Value, -1);
                return Array.FindIndex(BlendFactors, name => name.Equals(named.Value, StringComparison.OrdinalIgnoreCase));
            }
            bool? Multiply(string scope)
            {
                var match = BlendCommand.Match(scope);
                if (!match.Success) return null;
                return match.Groups[3].Success && MultiplyFactors(Factor(match.Groups[1], match.Groups[2]), Factor(match.Groups[3], match.Groups[4]));
            }
            if (passes == null) return Multiply(shared) ?? false;
            return passes.Count == 1 && (Multiply(passes[0]) ?? Multiply(shared) ?? false);
        }

        // The source of a shader file, or null for built-in and missing shaders.
        static string ShaderText(Material source)
        {
            var path = source.shader == null || source.shader.name == MissingShader ? null : AssetDatabase.GetAssetPath(source.shader);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return null;
            // GetFullPath resolves a package path to the folder it is installed in.
            path = Path.GetFullPath(path);
            // A file that cannot be read counts as a missing one.
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        static readonly Regex Comments = new Regex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline);
        static readonly Regex ZWriteCommand = new Regex(@"\bZWrite\s+(On|Off|True|False|1|0|\[\s*(\w+)\s*\])(?!\w)", RegexOptions.IgnoreCase);
        static readonly Regex ColorMaskCommand = new Regex(@"\bColorMask\s+(\[\s*(\w+)\s*\]|\w+)", RegexOptions.IgnoreCase);
        static readonly Regex StencilBlock = new Regex(@"\bStencil\s*\{", RegexOptions.IgnoreCase);
        static readonly Regex DepthOnlyPass = new Regex(@"""LightMode""\s*=\s*""(ShadowCaster|Meta|DepthOnly|DepthNormals|MotionVectors)""", RegexOptions.IgnoreCase);
        static readonly Regex SurfacePragma = new Regex(@"#pragma\s+surface\b[^\n]*", RegexOptions.IgnoreCase);
        // Options with which the surface shader compiler blends the color
        // passes it generates and turns their ZWrite off. keepalpha and
        // alphatest do not blend.
        static readonly Regex SurfaceBlend = new Regex(@"(?<![\w:])(alpha(:(auto|fade|premul|blend))?|decal:(add|blend))(?![\w:])", RegexOptions.IgnoreCase);
        static readonly string[] StencilComparisons = { "Disabled", "Never", "Less", "Equal", "LEqual", "Greater", "NotEqual", "GEqual", "Always" };

        // ShaderLab of the first SubShader (the one Unity uses on desktop
        // hardware): a pass that draws color writes depth when its own ZWrite,
        // else the SubShader's, says On; Unity's default without a command is
        // On. Shadow and depth-only passes do not draw color. The color passes a
        // surface shader generates take the SubShader command, even when the
        // shader also writes its own shadow pass, unless the surface options
        // blend; then only its own color passes can write depth. ShaderLab
        // keywords are case-insensitive.
        internal static bool ShaderWritesDepth(string text, Func<string, float> property)
        {
            if (!ColorPasses(text, out var shared, out var passes, out var surface, out _)) return false;
            bool? On(string scope)
            {
                var match = ZWriteCommand.Match(scope);
                if (!match.Success) return null;
                if (match.Groups[2].Success) return property(match.Groups[2].Value) > .5f;
                var value = match.Groups[1].Value;
                return value.Equals("On", StringComparison.OrdinalIgnoreCase) || value.Equals("True", StringComparison.OrdinalIgnoreCase) || value == "1";
            }
            if (surface && !SurfaceBlend.IsMatch(SurfacePragma.Match(shared).Value) && (On(shared) ?? false)) return true;
            if (passes == null) return !surface && (On(shared) ?? false);
            return passes.Any(pass => On(pass) ?? On(shared) ?? true);
        }

        // Same SubShader rules for ColorMask (default RGBA), the Stencil block
        // (default: no test), ZTest (default LEqual) and Cull (default Back).
        // The passes run in order on a stencil no other material has written
        // (0), and a pass that writes the stencil changes the values the next
        // passes compare against. A pass draws nothing when its mask is 0 or
        // its comparison fails, for both faces, on every value the stencil
        // can hold by then: a shader that marks the stencil and then draws
        // where it marked still draws, while a color pass that waits for a
        // mark another material leaves does not. A shader without color
        // passes (only shadow or depth passes) draws no color either. UsePass
        // borrows a pass this file does not show, so it counts as drawing.
        // property(name, fallback) reads a material value.
        internal static bool ShaderDrawsNoColor(string text, Func<string, float, float> property)
        {
            if (!ColorPasses(text, out var shared, out var passes, out var surface, out var borrows) || borrows) return false;
            bool? Masked(string scope)
            {
                var match = ColorMaskCommand.Match(scope);
                if (!match.Success) return null;
                return match.Groups[2].Success ? property(match.Groups[2].Value, 15) < .5f : match.Groups[1].Value == "0";
            }
            int? Command(Regex command, string[] names, string scope)
            {
                var match = command.Match(scope);
                if (!match.Success) return null;
                if (match.Groups[2].Success)
                {
                    var value = (int)property(match.Groups[2].Value, -1);
                    return value >= 0 ? value : (int?)null;
                }
                var named = Array.FindIndex(names, name => name.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                return named >= 0 ? named : (int?)null;
            }
            var common = StencilState.Read(shared, property);
            var values = new HashSet<int> { 0 };
            string firstClips = null;
            var sameClips = true;
            bool Hidden(string pass)
            {
                var stencil = StencilState.Read(pass, property) ?? common;
                var drawn = !(Masked(pass) ?? Masked(shared) ?? false) && (stencil == null || stencil.Passes(values));
                if (stencil != null)
                {
                    // ZTest Off and Always (and Disabled from a property) test no depth.
                    var zTest = Command(ZTestCommand, DepthComparisons, pass) ?? Command(ZTestCommand, DepthComparisons, shared) ?? 4;
                    var cull = Command(CullCommand, CullModes, pass) ?? Command(CullCommand, CullModes, shared) ?? 2;
                    var depthTested = zTest != 0 && zTest != 8 && zTest != 9;
                    // A fragment that clips, discards or uses alpha to coverage leaves
                    // pixels unwritten. When every stencil pass so far clips with the
                    // same statements, the earlier passes skipped those pixels too, so
                    // they still hold the untouched 0.
                    var clips = string.Join("\n", ClipStatements.Matches(pass).Cast<Match>().Select(match => Whitespace.Replace(match.Value, "")));
                    sameClips &= firstClips == null || clips == firstClips;
                    firstClips ??= clips;
                    var discards = Discards.IsMatch(pass);
                    var everyPixel = !depthTested && cull == 0 && (!discards || sameClips && !AlphaToMask.IsMatch(pass));
                    values = stencil.After(values, depthTested, cull != 1, cull != 2, everyPixel);
                    if (everyPixel && discards) values.Add(0);
                }
                return !drawn;
            }
            if (passes == null) return Hidden(shared);
            if (surface && !Hidden(shared)) return false;
            return passes.All(Hidden);
        }

        static readonly Regex ZTestCommand = new Regex(@"\bZTest\s+(\[\s*(\w+)\s*\]|\w+)", RegexOptions.IgnoreCase);
        static readonly Regex CullCommand = new Regex(@"\bCull\s+(\[\s*(\w+)\s*\]|\w+)", RegexOptions.IgnoreCase);
        static readonly Regex Discards = new Regex(@"\bclip\s*\(|\bdiscard\b|\bAlphaToMask\s+(On|\[)", RegexOptions.IgnoreCase);
        static readonly Regex AlphaToMask = new Regex(@"\bAlphaToMask\s+(On|\[)", RegexOptions.IgnoreCase);
        static readonly Regex ClipStatements = new Regex(@"\bclip\s*\([^;]*;|\bdiscard\s*;", RegexOptions.IgnoreCase);
        static readonly Regex Whitespace = new Regex(@"\s+");
        // Indices are UnityEngine.Rendering.CompareFunction and CullMode; Off is
        // the ZTest keyword for no depth test.
        static readonly string[] DepthComparisons = StencilComparisons.Append("Off").ToArray();
        static readonly string[] CullModes = { "Off", "Front", "Back" };
        static readonly string[] StencilOperations = { "Keep", "Zero", "Replace", "IncrSat", "DecrSat", "Invert", "IncrWrap", "DecrWrap" };

        // One Stencil block: the comparison and operations of each face.
        sealed class StencilState
        {
            struct Face { public int Comparison, Pass, Fail, ZFail; }
            int reference, readMask, writeMask;
            Face front, back;

            // null when the scope has no Stencil block.
            internal static StencilState Read(string scope, Func<string, float, float> property)
            {
                var start = StencilBlock.Match(scope);
                if (!start.Success) return null;
                var block = Block(scope, start.Index + start.Length - 1);
                int Value(string key, int fallback, string[] names = null)
                {
                    var match = Regex.Match(block, @"\b" + key + @"\s+(\[\s*(\w+)\s*\]|\w+)", RegexOptions.IgnoreCase);
                    if (!match.Success) return fallback;
                    if (match.Groups[2].Success) return (int)property(match.Groups[2].Value, fallback);
                    var named = names == null ? -1 : Array.FindIndex(names, name => name.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                    if (named >= 0) return named;
                    return float.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? (int)number : fallback;
                }
                Face Side(string suffix, Face both) => new Face
                {
                    Comparison = Value("Comp" + suffix, both.Comparison, StencilComparisons),
                    Pass = Value("Pass" + suffix, both.Pass, StencilOperations),
                    Fail = Value("Fail" + suffix, both.Fail, StencilOperations),
                    ZFail = Value("ZFail" + suffix, both.ZFail, StencilOperations),
                };
                var shared = Side("", new Face { Comparison = 8 });
                return new StencilState
                {
                    reference = Value("Ref", 0) & 255,
                    readMask = Value("ReadMask", 255) & 255,
                    writeMask = Value("WriteMask", 255) & 255,
                    front = Side("Front", shared),
                    back = Side("Back", shared),
                };
            }

            bool Compares(int comparison, int value)
            {
                int r = reference & readMask, b = value & readMask;
                switch (comparison)
                {
                    case 1: return false;      // Never
                    case 2: return r < b;      // Less
                    case 3: return r == b;     // Equal
                    case 4: return r <= b;     // LEqual
                    case 5: return r > b;      // Greater
                    case 6: return r != b;     // NotEqual
                    case 7: return r >= b;     // GEqual
                    default: return true;      // Disabled, Always
                }
            }

            // Whether either face passes on one of the values.
            internal bool Passes(IEnumerable<int> values) => values.Any(value => Compares(front.Comparison, value) || Compares(back.Comparison, value));

            IEnumerable<int> Write(int operation, int value)
            {
                int next;
                switch (operation)
                {
                    case 0: next = value; break;
                    case 1: next = 0; break;
                    case 2: next = reference; break;
                    case 3: next = Math.Min(value + 1, 255); break;
                    case 4: next = Math.Max(value - 1, 0); break;
                    case 5: next = ~value; break;
                    case 6: next = value + 1; break;
                    case 7: next = value - 1; break;
                    default: return Enumerable.Range(0, 256);
                }
                return new[] { ((value & ~writeMask) | (next & writeMask)) & 255 };
            }

            IEnumerable<int> Outcomes(Face face, int value, bool depthTested)
            {
                if (!Compares(face.Comparison, value)) return Write(face.Fail, value);
                return depthTested ? Write(face.Pass, value).Concat(Write(face.ZFail, value)) : Write(face.Pass, value);
            }

            // The values the stencil can hold after the pass. A pixel can be
            // drawn several times (overlapping triangles, both faces), so the
            // operations repeat until nothing new appears. A pass that tests no
            // depth, draws both faces and keeps every fragment reaches every
            // pixel of the mesh, so the values before it only remain where it
            // writes them back.
            internal HashSet<int> After(HashSet<int> values, bool depthTested, bool frontDrawn, bool backDrawn, bool everyPixel)
            {
                var faces = new List<Face>();
                if (frontDrawn) faces.Add(front);
                if (backDrawn) faces.Add(back);
                IEnumerable<int> Step(IEnumerable<int> from) => from.SelectMany(value => faces.SelectMany(face => Outcomes(face, value, depthTested)));
                var reached = new HashSet<int>(Step(values));
                for (var frontier = reached.ToList(); frontier.Count > 0;) frontier = Step(frontier).Where(reached.Add).ToList();
                if (!everyPixel) reached.UnionWith(values);
                return reached;
            }
        }

        // Splits the first SubShader into its own scope (outside the passes,
        // followed by the commands of a Category around it) and the color
        // passes. passes is null when there are no Pass blocks;
        // surface tells that the shader also generates color passes, which
        // take the SubShader commands; borrows tells that a UsePass adds
        // passes from another shader.
        static bool ColorPasses(string text, out string shared, out List<string> passes, out bool surface, out bool borrows)
        {
            shared = null; passes = null; surface = false; borrows = false;
            text = Comments.Replace(text, "");
            var start = Regex.Match(text, @"\bSubShader\s*\{", RegexOptions.IgnoreCase);
            if (!start.Success) return false;
            var subShader = Block(text, start.Index + start.Length - 1);
            borrows = Regex.IsMatch(subShader, @"\bUsePass\b", RegexOptions.IgnoreCase);
            var outside = new System.Text.StringBuilder();
            var bodies = new List<string>();
            var at = 0;
            foreach (Match pass in Regex.Matches(subShader, @"\bPass\s*\{", RegexOptions.IgnoreCase))
            {
                if (pass.Index < at) continue;
                var body = Block(subShader, pass.Index + pass.Length - 1);
                outside.Append(subShader, at, pass.Index - at);
                bodies.Add(body);
                at = pass.Index + pass.Length - 1 + body.Length;
            }
            outside.Append(subShader, at, subShader.Length - at);
            // Commands of an enclosing Category apply to its SubShaders; the
            // SubShader's own commands come first, then the innermost Category's,
            // so the nearest command wins.
            foreach (var category in Regex.Matches(text.Substring(0, start.Index), @"\bCategory\s*\{", RegexOptions.IgnoreCase).Cast<Match>().Reverse())
            {
                var open = category.Index + category.Length - 1;
                if (open + Block(text, open).Length > start.Index) outside.Append('\n').Append(text, open, start.Index - open);
            }
            shared = outside.ToString();
            surface = SurfacePragma.IsMatch(shared);
            if (bodies.Count > 0) passes = bodies.Where(pass => !DepthOnlyPass.IsMatch(pass)).ToList();
            return true;
        }

        // The text from an opening brace to its closing brace, both included.
        static string Block(string text, int open)
        {
            var depth = 0;
            for (var i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) return text.Substring(open, i - open + 1);
            }
            return text.Substring(open);
        }

        // Main-color adjustments of other toon shaders. lilToon's tone
        // correction (_MainTexHSVG: hue add, saturation and value multipliers,
        // gamma) works in HSV, so only a uniform brightness factor has a
        // faithful counterpart: scaling the HSV value multiplies every channel
        // alike. LilToonMainTextureBaker bakes it into the exported image.
        // Hue rotations around the grey axis, luma-based saturation, output
        // gamma or brightness fixes, gradation maps and masked adjustments use
        // other formulas; they are left out and reported (returns true).
        // Neutral values leave _MainTexHSVG at its default, so nothing is baked.
        static bool ApplyColorAdjustment(SourceValues values, Material material)
        {
            var value = 1f;
            var skipped = false;
            // Brightness factor 0-1 multiplied into the main color, in shaders
            // that also carry output-stage gamma and brightness fixes.
            if (values.TryFloat("_Bright", out var bright) &&
                (values.TryFloat("_EnableGammaFix", out _) || values.TryFloat("_EnableBlightFix", out _)))
            {
                value *= Mathf.Clamp01(bright);
                if (values.Float("_EnableGammaFix", 0) > .5f &&
                    (values.Float("_GammaR", 1) != 1 || values.Float("_GammaG", 1) != 1 || values.Float("_GammaB", 1) != 1)) skipped = true;
                if (values.Float("_EnableBlightFix", 0) > .5f &&
                    (values.Float("_BlightOutput", 1) != 1 || values.Float("_BlightOffset", 0) != 0)) skipped = true;
            }
            // Color-adjust section applied after the main color:
            // saturate(color * (1 + brightness)), with a luma-lerp saturation,
            // a hue shift, a gradation map and optional masks.
            if (values.Float("_MainColorAdjustToggle", 0) > .5f)
            {
                var masked = values.Texture("_MainColorAdjustTexture", out var mask, out _, out _) && mask != null ||
                    values.Float("_MainBrightnessGlobalMask", 0) > 0;
                if (values.TryFloat("_MainBrightness", out var brightness) && brightness != 0)
                {
                    if (masked) skipped = true;
                    else value *= Mathf.Max(0, 1 + brightness);
                }
                if (values.Float("_Saturation", 0) != 0) skipped = true;
                if (values.Float("_MainHueShiftToggle", 0) > .5f &&
                    (values.Float("_MainHueShift", 0) != 0 || values.Float("_MainHueShiftSpeed", 0) != 0)) skipped = true;
                if (values.Float("_MainGradationStrength", 0) > 0 && values.Float("_ColorGradingToggle", 1) > .5f) skipped = true;
            }
            // Hue rotation in radians around the grey axis. A whole turn (the
            // slider maximum is 6.283185, just under 2π) changes nothing.
            var turn = Mathf.Repeat(values.Float("_HueShift", 0), 2 * Mathf.PI);
            if (values.Keyword("USE_HUE_SHIFT") && turn > 1e-4f && turn < 2 * Mathf.PI - 1e-4f) skipped = true;
            if (value != 1) material.SetVector("_MainTexHSVG", new Vector4(0, 1, value, 1));
            return skipped;
        }

        static void ApplyEmission(Material source, SourceValues values, Material material)
        {
            Texture texture = null; var scale = Vector2.one; var offset = Vector2.zero;
            foreach (var name in EmissionTextures)
                if (values.Texture(name, out var value, out var valueScale, out var valueOffset) && Flat(value))
                { texture = value; scale = valueScale; offset = valueOffset; break; }
            var hasColor = false; var color = Color.black; string colorName = null;
            foreach (var name in EmissionColors)
                if (values.TryVector(name, out var vector) && Finite(vector)) { color = vector; hasColor = true; colorName = name; break; }
            // Colors are saved in sRGB and the source shader scales the linear
            // value, as the MToon fallback reads it (_EmissionColor.linear).
            foreach (var name in EmissionStrengths)
                if (values.TryFloat(name, out var strength) && strength >= 0)
                {
                    var scaled = (color.linear * strength).gamma;
                    color = new Color(scaled.r, scaled.g, scaled.b, color.a);
                    break;
                }
            bool enabled;
            var toggle = EmissionToggles.FirstOrDefault(name => values.TryFloat(name, out _));
            var keywords = EmissionKeywords.Where(name => values.DeclaresKeyword(source, name)).ToArray();
            if (toggle != null) enabled = values.Float(toggle, 0) > .5f;
            else if (keywords.Length > 0) enabled = keywords.Any(values.Keyword);
            // Without a switch, an image or an authored color tells that the
            // surface glows; the shader's own default color does not.
            else enabled = texture != null || hasColor && !values.IsDefault(source, colorName);
            if (hasColor && color.maxColorComponent <= 0) enabled = false;
            if (!enabled) return;
            // Emission tinted by the base color instead of an image; lilToon
            // multiplies by the albedo the same way with _EmissionMainStrength.
            if (values.Float("_EmissionBaseColorAsMap", 0) > .5f) Set(material, "_EmissionMainStrength", 1);
            if (texture != null)
            {
                material.SetTexture("_EmissionMap", texture);
                material.SetTextureScale("_EmissionMap", scale); material.SetTextureOffset("_EmissionMap", offset);
            }
            material.SetColor("_EmissionColor", hasColor ? color : Color.white);
            Set(material, "_UseEmission", 1);
        }

        // lilToon multiplies its shadow color by the lit color unless a shadow
        // texture is given. A shade texture equal to the main image therefore
        // becomes a ratio to the main color.
        static void ApplyShade(Material source, SourceValues values, Material material, Texture main, Color mainColor)
        {
            var hasColor = false; var shade = Color.white;
            foreach (var name in ShadeColors)
                if (values.TryVector(name, out var vector) && Finite(vector)) { shade = vector; hasColor = true; break; }
            Texture texture = null;
            foreach (var name in ShadeTextures)
                if (values.Texture(name, out var value, out _, out _) && Flat(value)) { texture = value; break; }
            if (!hasColor && texture == null) return;
            Set(material, "_UseShadow", 1);
            if (texture != null && texture != main)
            {
                material.SetTexture("_ShadowColorTex", texture);
                material.SetColor("_ShadowColor", new Color(shade.r, shade.g, shade.b, 1));
            }
            else
            {
                float Ratio(float value, float basis) => Mathf.Clamp01(basis > .0001f ? value / basis : value);
                material.SetColor("_ShadowColor", new Color(Ratio(shade.r, mainColor.r), Ratio(shade.g, mainColor.g), Ratio(shade.b, mainColor.b), 1));
            }
            var hasShift = values.TryFloat("_ShadeShift", out var shift);
            var hasToony = values.TryFloat("_ShadeToony", out var toony);
            // MToon 0.x cuts N.L between _ShadeShift and lerp(1, shift, toony);
            // lilToon cuts the half-Lambert term around a center by a width.
            // Other shaders give these names their own meaning, so only MToon
            // with both values uses this range.
            var mtoonRange = hasShift && hasToony && source.shader != null && Contains(source.shader.name, "MToon");
            var litFrom = Mathf.Lerp(1, shift, toony);
            if (values.TryFloat("_BaseColor_Step", out var step)) Set(material, "_ShadowBorder", Mathf.Clamp01(step));
            else if (mtoonRange) Set(material, "_ShadowBorder", Mathf.Clamp01((shift + litFrom) * .25f + .5f));
            else if (hasShift) Set(material, "_ShadowBorder", Mathf.Clamp01(.5f - shift * .5f));
            if (values.TryFloat("_BaseShade_Feather", out var feather)) Set(material, "_ShadowBlur", Mathf.Clamp01(feather));
            else if (mtoonRange) Set(material, "_ShadowBlur", Mathf.Clamp01((litFrom - shift) * .5f));
            else if (hasToony) Set(material, "_ShadowBlur", Mathf.Clamp01(1 - toony));
        }

        // Every slot the generic mapping fills is a 2D slot.
        internal static bool Flat(Texture texture) => texture != null && texture.dimension == TextureDimension.Tex2D;
        static bool Contains(string value, string part) => value.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static void Set(Material material, string name, float value)
        {
            if (!Finite(value) || !material.HasProperty(name)) return;
            var shader = material.shader;
            var index = shader.FindPropertyIndex(name);
            if (index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Int) material.SetInteger(name, Mathf.RoundToInt(value));
            else material.SetFloat(name, value);
        }

        // The middle row of an image in linear values, read through the GPU so
        // that images without CPU access are read too.
        static Color[] ReadRow(Texture texture) => Sampled(texture, 64, 1, new Vector2(1, 0), new Vector2(0, .5f));

        // The pixels as a shader samples them in a Linear project, at the given
        // size. Null when they cannot be read (no graphics device).
        internal static Color[] Sampled(Texture texture, int width, int height) => Sampled(texture, width, height, Vector2.one, Vector2.zero);

        // The same through the image's tiling and offset: the pixels are laid
        // out in the mesh's UV space.
        internal static Color[] Sampled(Texture texture, int width, int height, Vector2 scale, Vector2 offset)
        {
            if (!GpuReadback.Available) return null;
            Color[] pixels;
            try
            {
                pixels = GpuReadback.LinearPixels(width, height, RenderTextureFormat.ARGBFloat, TextureFormat.RGBAFloat,
                    target => Graphics.Blit(texture, target, scale, offset));
            }
            catch (Exception) { return null; }
            // A Gamma project does not decode sRGB images when sampling.
            if (QualitySettings.activeColorSpace == ColorSpace.Gamma && texture.isDataSRGB)
                for (var i = 0; i < pixels.Length; i++) pixels[i] = pixels[i].linear;
            return pixels;
        }

        // An image owned by textures, with the wrap and filter of origin. linear
        // keeps the pixels as stored values instead of sRGB colors.
        internal static Texture2D NewImage(Texture origin, string suffix, int width, int height, Color[] pixels, List<Texture2D> textures, bool linear)
        {
            if (textures == null) return null;
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false, linear)
            {
                name = DeterministicNames.Unique((origin != null ? origin.name : "Color") + suffix,
                    candidate => textures.Exists(texture => texture != null && texture.name == candidate)),
                wrapModeU = origin != null ? origin.wrapModeU : TextureWrapMode.Repeat,
                wrapModeV = origin != null ? origin.wrapModeV : TextureWrapMode.Repeat,
                filterMode = origin != null ? origin.filterMode : FilterMode.Bilinear,
            };
            image.SetPixels(pixels);
            image.Apply(false, false);
            textures.Add(image);
            return image;
        }

        // Values of the source material. A missing shader no longer declares
        // its properties, so they are read from the saved material data.
        internal sealed class SourceValues
        {
            readonly Dictionary<string, (Texture Texture, Vector2 Scale, Vector2 Offset)> textures = new Dictionary<string, (Texture, Vector2, Vector2)>(StringComparer.Ordinal);
            readonly Dictionary<string, float> floats = new Dictionary<string, float>(StringComparer.Ordinal);
            readonly Dictionary<string, Vector4> vectors = new Dictionary<string, Vector4>(StringComparer.Ordinal);
            readonly HashSet<string> keywords = new HashSet<string>(StringComparer.Ordinal);
            internal readonly int Queue;
            // Properties the live shader marks with [MainTexture] and [MainColor].
            internal readonly string MainTextureName, MainColorName;
            // The name Create was given; null for a missing shader.
            internal readonly string ShaderName;

            internal SourceValues(Material material, string shaderName = null)
            {
                ShaderName = shaderName == MissingShader ? null : shaderName;
                var shader = material.shader;
                if (shader != null && shader.name != MissingShader)
                {
                    for (var i = 0; i < shader.GetPropertyCount(); i++)
                    {
                        var name = shader.GetPropertyName(i);
                        var flags = shader.GetPropertyFlags(i);
                        if ((flags & ShaderPropertyFlags.MainTexture) != 0 && MainTextureName == null) MainTextureName = name;
                        if ((flags & ShaderPropertyFlags.MainColor) != 0 && MainColorName == null) MainColorName = name;
                        switch (shader.GetPropertyType(i))
                        {
                            case ShaderPropertyType.Texture:
                                textures[name] = (material.GetTexture(name), material.GetTextureScale(name), material.GetTextureOffset(name)); break;
                            case ShaderPropertyType.Float: case ShaderPropertyType.Range: floats[name] = material.GetFloat(name); break;
                            case ShaderPropertyType.Int: floats[name] = material.GetInteger(name); break;
                            case ShaderPropertyType.Color: case ShaderPropertyType.Vector: vectors[name] = material.GetVector(name); break;
                        }
                    }
                    // A keyword the shader's own passes do not use was left by
                    // an earlier shader and changes nothing.
                    foreach (var keyword in material.shaderKeywords)
                        if (OwnKeyword(shader, keyword)) keywords.Add(keyword);
                    Queue = material.renderQueue;
                    return;
                }
                using (var serialized = new SerializedObject(material))
                {
                    var saved = serialized.FindProperty("m_SavedProperties");
                    var entries = saved?.FindPropertyRelative("m_TexEnvs");
                    for (var i = 0; entries != null && i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        var value = entry.FindPropertyRelative("second");
                        textures[entry.FindPropertyRelative("first").stringValue] = (value.FindPropertyRelative("m_Texture").objectReferenceValue as Texture,
                            value.FindPropertyRelative("m_Scale").vector2Value, value.FindPropertyRelative("m_Offset").vector2Value);
                    }
                    entries = saved?.FindPropertyRelative("m_Floats");
                    for (var i = 0; entries != null && i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        floats[entry.FindPropertyRelative("first").stringValue] = entry.FindPropertyRelative("second").floatValue;
                    }
                    entries = saved?.FindPropertyRelative("m_Ints");
                    for (var i = 0; entries != null && i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        floats[entry.FindPropertyRelative("first").stringValue] = entry.FindPropertyRelative("second").intValue;
                    }
                    entries = saved?.FindPropertyRelative("m_Colors");
                    for (var i = 0; entries != null && i < entries.arraySize; i++)
                    {
                        var entry = entries.GetArrayElementAtIndex(i);
                        vectors[entry.FindPropertyRelative("first").stringValue] = entry.FindPropertyRelative("second").colorValue;
                    }
                    foreach (var list in new[] { "m_ValidKeywords", "m_InvalidKeywords" })
                    {
                        var names = serialized.FindProperty(list);
                        for (var i = 0; names != null && i < names.arraySize; i++) keywords.Add(names.GetArrayElementAtIndex(i).stringValue);
                    }
                    Queue = serialized.FindProperty("m_CustomRenderQueue")?.intValue ?? -1;
                }
            }

            internal bool Texture(string name, out Texture texture, out Vector2 scale, out Vector2 offset)
            {
                // Render textures and other dynamic images cannot be saved in the
                // file; such a slot is treated as empty.
                if (textures.TryGetValue(name, out var value) && (value.Texture == null || value.Texture is Texture2D || value.Texture is Cubemap))
                {
                    texture = value.Texture; scale = value.Scale; offset = value.Offset;
                    return Finite(scale.x) && Finite(scale.y) && Finite(offset.x) && Finite(offset.y);
                }
                texture = null; scale = Vector2.one; offset = Vector2.zero;
                return false;
            }

            internal static IEnumerable<string> Main(string[] names, string marked) =>
                marked == null ? names : new[] { marked }.Concat(names.Where(name => name != marked));

            internal bool TryFloat(string name, out float value) => floats.TryGetValue(name, out value) && Finite(value);
            internal float Float(string name, float fallback) => TryFloat(name, out var value) ? value : fallback;
            internal bool TryVector(string name, out Vector4 value) => vectors.TryGetValue(name, out value);
            internal bool Keyword(string name) => keywords.Contains(name);

            // A derived lilToon whose shader is missing still has lilToon's
            // values in the saved data; its rendering mode is read from them.
            internal bool SavedLilToon(Material material) =>
                (material.shader == null || material.shader.name == MissingShader) &&
                TryFloat("_lilToonVersion", out _) && TryFloat("_TransparentMode", out _);

            // Whether a color still has the value the live shader declares. A
            // missing shader has no declaration, so nothing counts as default.
            internal bool IsDefault(Material material, string name)
            {
                if (name == null || material.shader == null || material.shader.name == MissingShader || !vectors.TryGetValue(name, out var value)) return false;
                var index = material.shader.FindPropertyIndex(name);
                return index >= 0 && material.shader.GetPropertyDefaultVectorValue(index) == value;
            }

            // A live shader tells whether the keyword exists; saved data only
            // lists keywords that were on, which is still the authored state.
            internal bool DeclaresKeyword(Material material, string name)
            {
                if (material.shader == null || material.shader.name == MissingShader) return keywords.Contains(name);
                return OwnKeyword(material.shader, name);
            }

            // The keyword space also holds the fallback's keywords, so a toon
            // shader that falls back to Standard lists _ALPHABLEND_ON; only a
            // keyword a pass of the subshader that draws uses counts. The
            // fallback's subshaders are not valid pass identifiers. A GrabPass
            // has no program, and asking it logs an error.
            static bool OwnKeyword(Shader shader, string name)
            {
                var keyword = shader.keywordSpace.FindKeyword(name);
                if (!keyword.isValid) return false;
                var data = ShaderUtil.GetShaderData(shader);
                var active = data?.ActiveSubshaderIndex ?? -1;
                if (active < 0 || data.ActiveSubshader == null) return true;
                for (var pass = 0; pass < data.ActiveSubshader.PassCount; pass++)
                    if (!data.ActiveSubshader.GetPass(pass).IsGrabPass && ShaderUtil.PassHasKeyword(shader, new PassIdentifier((uint)active, (uint)pass), keyword)) return true;
                return false;
            }
        }
    }
}
