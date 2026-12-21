using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VRVlog.LilToon;
using static VRVlog.LilToonExporter.NumericChecks;

namespace VRVlog.LilToonExporter
{
    // Snapshot before fallback baking. Values and texture references belong to
    // the prepared authoring result, never to its MToon approximation.
    internal sealed class LilToonFullSnapshot
    {
        // asset.extras key for the lilToon version installed in the authoring
        // project. sourceLilToonVersion stays the catalogue version (2.3.4).
        internal const string InstalledLilToonVersionKey = "VRVLOG_lilToonInstalledVersion";
        readonly Dictionary<Renderer, Material[]> sources = new Dictionary<Renderer, Material[]>();
        readonly Dictionary<Material, Dictionary<string, object>> records = new Dictionary<Material, Dictionary<string, object>>();
        internal bool IsEmpty => records.Count == 0;
        // Whether the extension carries this slot, so the app draws it with
        // lilToon rather than with its standard VRM material.
        internal bool Carries(Renderer renderer, int slot) =>
            renderer != null && sources.TryGetValue(renderer, out var materials) && slot >= 0 && slot < materials.Length &&
            materials[slot] != null && records.ContainsKey(materials[slot]);
        // Official lilToon materials whose installed shader lacks a 2.3.4
        // runtime property, or declares one with another type or texture
        // dimension. They cannot satisfy the catalogue, so the app shows their
        // MToon approximation (LilToonStructureCheck lists the properties).
        readonly List<Material> approximated = new List<Material>();
        internal IReadOnlyList<Material> Approximated => approximated;
        readonly List<object> textures = new List<object>();
        readonly Dictionary<(Texture, bool), int> textureIds = new Dictionary<(Texture, bool), int>();
        // Strongest effective scale among the references to each 8-bit normal
        // texture, by texture index. Infinity marks a reference without one.
        readonly Dictionary<int, float> normalScales = new Dictionary<int, float>();
        readonly List<DeflatePayload> payloads = new List<DeflatePayload>();
        readonly List<object> bindings = new List<object>();
        readonly Dictionary<int, Dictionary<string, object>> indexedRecords = new Dictionary<int, Dictionary<string, object>>();
        // Materials no mesh draws with, which a slot curve sets (AddUnbound):
        // the record of each, and the output copy the export adds for it.
        // VRVLOG_materials_liltoon_unbound carries them by glTF index, since
        // the app's reader of VRVLOG_materials_liltoon rejects a record no
        // primitive binds.
        readonly List<(Material Source, Dictionary<string, object> Record)> unbound = new List<(Material, Dictionary<string, object>)>();
        readonly Dictionary<int, Dictionary<string, object>> unboundRecords = new Dictionary<int, Dictionary<string, object>>();
        internal const string UnboundExtensionName = LilToonFullContract.UnboundExtensionName;
        internal const int UnboundSchemaVersion = LilToonFullContract.UnboundSchemaVersion;
        // The AudioLink settings of the materials above (AddAudioLink), which
        // their records hold switched off.
        readonly Dictionary<Material, Dictionary<string, object>> audioLink = new Dictionary<Material, Dictionary<string, object>>();
        readonly Dictionary<int, Dictionary<string, object>> audioLinkRecords = new Dictionary<int, Dictionary<string, object>>();
        // The linear copies of sRGB images that AudioLink masks read.
        readonly Dictionary<Texture, int> linearIds = new Dictionary<Texture, int>();
        readonly HashSet<Texture> resizedWarnings = new HashSet<Texture>();
        // Outline width masks of Delete Mesh materials (DeleteMeshMasks).
        HashSet<Texture> deleteMeshMasks = new HashSet<Texture>();
        ICollection<string> warnings;
        bool suppressSharedTextureEmission, suppressHdrTextureEmission;
        LilToonInactiveTextureProof inactiveTextures;
        // 自動で軽量化する: smaller maximums for textures with detail to spare. Null when off.
        TexelDensity.Plan lightweight;
        // モデルの品質: with 自動で軽量化する, the larger copy of each texture
        // the light tier made smaller, by texture index, for
        // VRVLOG_materials_liltoon_quality. False writes the light tier alone.
        bool highTier;
        readonly Dictionary<int, (int Width, int Height, int Mips, List<DeflatePayload> Chunks)> highTextures =
            new Dictionary<int, (int, int, int, List<DeflatePayload>)>();
        // 自動で軽量化する: textures a non-opaque material reads. Their alpha
        // draws an edge, so their mips stay as the Editor made them.
        HashSet<Texture> keepMips = new HashSet<Texture>();
        // 自動で軽量化する: write a slot whose feature is switched off as
        // unassigned. The references left out, by texture key; false when off.
        bool omitInactiveSlots;
        ICollection<string> movedFloats;
        readonly HashSet<(Texture, bool)> inactiveReferences = new HashSet<(Texture, bool)>();
        readonly string sourceColorSpace = QualitySettings.activeColorSpace == ColorSpace.Linear ? "linear" : "gamma";

        internal static LilToonFullSnapshot Capture(GameObject avatar, bool suppressSharedTextureEmission=false, bool suppressHdrTextureEmission=false, ICollection<string> warnings=null, GameObject animationSource=null,
            TexelDensity.Plan lightweight=null, bool omitInactiveSlots=false, ICollection<string> movedFloats=null, bool highTier=false)
        {
            var result = new LilToonFullSnapshot {suppressSharedTextureEmission=suppressSharedTextureEmission, suppressHdrTextureEmission=suppressHdrTextureEmission, warnings=warnings,
                inactiveTextures=new LilToonInactiveTextureProof(avatar, animationSource), lightweight=lightweight, omitInactiveSlots=omitInactiveSlots, movedFloats=movedFloats,
                highTier=highTier && lightweight != null};
            var selected = new List<(Renderer renderer, Material[] materials)>();
            // Materials of renderers UniVRM does not write as meshes must not
            // create bindings to absent glTF meshes. Their transforms and bones
            // stay intact.
            foreach (var renderer in ExportRendererSelection.ExportedMeshRenderers(avatar))
            {
                // No slot is empty here: UniVrmOneClickExporter.ResolveEmptyMaterialSlots
                // ran, so every primitive has a material a binding can name.
                selected.Add((renderer, renderer.sharedMaterials));
            }
            // Before any material registers a shared texture, so its size does
            // not depend on which material reads it first.
            result.deleteMeshMasks = DeleteMeshMasks(selected.SelectMany(s => s.materials).Select(OutlineMaskReference));
            if (lightweight != null) result.keepMips = KeepMips(selected.SelectMany(s => s.materials));
            foreach (var (renderer, materials) in selected)
            {
                result.sources.Add(renderer, materials);
                foreach (var material in materials)
                    if (material != null && LilToon234Catalogue.Shaders.ContainsKey(material.shader.name) &&
                        !result.records.ContainsKey(material) && !result.approximated.Contains(material))
                    {
                        var record = result.ReadMaterial(material);
                        if (record != null) result.records.Add(material, record);
                        else result.approximated.Add(material);
                    }
            }
            // An avatar without lilToon still exports: its materials become MToon
            // defaults and the extension carries no lilToon records.
            return result;
        }

        // lilToon 2.3.4 Delete Mesh drops outline vertices whose width, read
        // per vertex from mip 0 of _OutlineWidthMask, is exactly 0. Area
        // resampling moves that zero set, so the app would keep or delete other
        // outline triangles than the Editor. These masks keep their Editor size
        // up to the mobile maximum, and one that fits is copied unresampled.
        internal static HashSet<T> DeleteMeshMasks<T>(IEnumerable<(T mask, float deleteMesh)> references) where T : class
            => new HashSet<T>(references.Where(r => r.mask != null && r.deleteMesh != 0).Select(r => r.mask));

        internal static int MaximumSize(bool deleteMeshMask)
            => deleteMeshMask ? LilToonMobileProfile.MaximumTextureSize : LilToonMobileProfile.DefaultMaximumTextureSize;

        // Only shaders whose 2.3.4 record carries the mask export it.
        internal static (Texture mask, float deleteMesh) OutlineMaskReference(Material material)
            => material != null && LilToon234Catalogue.RequiredProperties.TryGetValue(material.shader.name, out var required) &&
               Array.IndexOf(required, "_OutlineWidthMask") >= 0 && material.HasProperty("_OutlineWidthMask") && material.HasProperty("_OutlineDeleteMesh")
                ? (material.GetTexture("_OutlineWidthMask"), material.GetFloat("_OutlineDeleteMesh")) : (null, 0f);

        // 自動で軽量化する writes mip 0 alone and the app builds the rest when
        // it loads (Documentation~/decisions/2026-11-09-lightweight-mips.md). Normal maps, cube maps,
        // textures of non-opaque materials and chains the importer filters in
        // its own way keep the Editor's mips.
        internal static HashSet<Texture> KeepMips(IEnumerable<Material> materials)
        {
            var keep = new HashSet<Texture>();
            foreach (var material in materials)
                if (material != null && material.shader != null && LilToon234Catalogue.Shaders.ContainsKey(material.shader.name) &&
                    !LilToonMainTextureBaker.IsOpaque(material))
                    foreach (var name in material.GetTexturePropertyNames())
                        if (material.GetTexture(name) is Texture texture) keep.Add(texture);
            return keep;
        }

        internal static bool OwnMipFilter(Texture source)
        {
            // Only an importer's plain box chain is what the app rebuilds. A chain
            // without an importer (levels written by hand in a .asset, a texture
            // made in memory) may hold anything, so it stays.
            var path = AssetDatabase.GetAssetPath(source);
            return string.IsNullOrEmpty(path) || !(AssetImporter.GetAtPath(path) is TextureImporter importer) ||
                importer.fadeout || importer.mipMapsPreserveCoverage || importer.borderMipmap || importer.mipmapFilter != TextureImporterMipFilter.BoxFilter;
        }

        // Point filtering marks dither patterns and pixel art. The app does not
        // build mips for a point-filtered image, so its stored chain stays.
        internal static bool KeepsStoredMips(Texture source) => source.filterMode == FilterMode.Point || OwnMipFilter(source);

        bool Mip0Only(Texture source, bool normal) =>
            lightweight != null && !normal && source is Texture2D && !keepMips.Contains(source) && !KeepsStoredMips(source);

        int MaximumSize(Texture source, bool normal) => Lightened(source, ExistingMaximumSize(source, normal));
        int ExistingMaximumSize(Texture source, bool normal) => MaximumSize(!normal && deleteMeshMasks.Contains(source));
        // A texture whose halving shows (LightTierCheck) keeps the size 最大 gives it.
        int Lightened(Texture source, int maximum) => lightweight == null || deleteMeshMasks.Contains(source) ? maximum :
            lightweight.Lightened(source, maximum, lightweight.KeepsFromHalving(source) ? maximum : LightMaximum(source, lightweight));

        // モデルの品質 (Documentation~/decisions/2026-12-21-liltoon-quality-tier.md).
        // The high tier writes a texture at most this long, then as small as
        // the texel density allows; the light tier starts from the same size.
        internal const int HighMaximumTextureSize = LilToonMobileProfile.MaximumTextureSize;
        // A 2D texture with a shorter side below this is never halved.
        internal const int HalvingMinimumSize = 64;

        // The long side the light tier starts from before the texel density:
        // the high tier's size (the texture at HighMaximumTextureSize, made as
        // small as plan's texel density allows), halved when it is a 2D one
        // whose shorter side is at least HalvingMinimumSize and whose long side
        // is over the default maximum, or at most that, written with 8 bits a
        // component (rgba32: not an HDR or a >8-bit source; a block-compressed
        // source is written as rgba32 too) and not point-filtered (pixel art,
        // dither patterns). Never over the default maximum, so no texture is
        // larger than without the tiers. This is the light tier evaluated in
        // VR-Vlog/VR-Vlog#5785: half the high tier, then the texel density.
        internal static int LightMaximum(Texture source, TexelDensity.Plan plan = null)
        {
            var size = TextureResizePolicy.Size(source.width, source.height, plan?.Reduced(source, HighMaximumTextureSize) ?? HighMaximumTextureSize);
            var longSide = Math.Max(size.Item1, size.Item2);
            var halves = source is Texture2D && Math.Min(size.Item1, size.Item2) >= HalvingMinimumSize &&
                (longSide > LilToonMobileProfile.DefaultMaximumTextureSize ||
                 StorageFormat(source.graphicsFormat, false) == "rgba32" && source.filterMode != FilterMode.Point);
            return Math.Min(LilToonMobileProfile.DefaultMaximumTextureSize, halves ? longSide / 2 : longSide);
        }

        // The line of the result list: the size of the file without the high
        // tier's textures and with them; null without them.
        internal static string QualityResultLine(byte[] glb)
        {
            var document = GlbDocument.Read(glb);
            var quality = LilToonQualityContract.Root(document.Json);
            if (quality == null) return null;
            var views = LilToonFullContract.List(document.Json, "bufferViews");
            long high = 0;
            foreach (var entry in LilToonFullContract.List(quality, "high"))
                foreach (var chunk in LilToonFullContract.List(LilToonFullContract.Object(entry), "chunks"))
                    high += LilToonFullContract.Int(LilToonFullContract.Object(LilToonFullContract.At(views, LilToonFullContract.Int(LilToonFullContract.Object(chunk), "bufferView"))), "byteLength");
            return high <= 0 ? null : string.Format(CultureInfo.InvariantCulture, ExporterLocalization.T(ExportNoteText.QualityTierSizes),
                TexelDensity.Plan.Megabytes(glb.Length - high), TexelDensity.Plan.Megabytes(glb.Length));
        }

        // The maximum of the high tier's copy of source; 0 when it has none.
        int HighMaximum(Texture source) =>
            highTier && source is Texture2D && !deleteMeshMasks.Contains(source) ? lightweight.Reduced(source, HighMaximumTextureSize) : 0;

        // Keeps the high tier's copy of the texture at index when it is larger
        // than the light one, in the format its record holds now; drops it
        // otherwise. half pixels of an 8-bit normal whose record holds rgba32
        // are quantized as the light ones were.
        void AddHigh(int index, Texture source, bool normal, bool srgb, bool hdr, bool half, bool mip0Only)
        {
            highTextures.Remove(index);
            var maximum = HighMaximum(source);
            if (maximum <= 0) return;
            var record = (Dictionary<string, object>)textures[index];
            var (width, height, mips, faces) = Layout(source, maximum, mip0Only);
            int lightWidth = (int)record["width"], lightHeight = (int)record["height"];
            if (faces != 1 || width < lightWidth || height < lightHeight || width == lightWidth && height == lightHeight) return;
            var quantize = half && (string)record["format"] == "rgba32";
            var chunks = new List<DeflatePayload>();
            foreach (var bytes in Pixels(source, maximum, normal, srgb, hdr, half, mip0Only))
                chunks.Add(new DeflatePayload(quantize ? NormalToRgba32(bytes) : bytes));
            highTextures.Add(index, (width, height, mips, chunks));
        }

        // Null when the installed shader cannot give every 2.3.4 runtime
        // property of this shader.
        Dictionary<string, object> ReadMaterial(Material source)
        {
            bool Suppress(bool second) => LilToonEmissionPolicy.IsSuppressed(source,suppressSharedTextureEmission,second) ||
                suppressHdrTextureEmission && LilToonEmissionPolicy.HasHdrTextureEmission(source,second);
            var suppressEmission=Suppress(false);var suppressEmission2nd=Suppress(true);
            var values = new List<object>();
            var textureProperties = new List<object>();
            var shader = source.shader;
            var required = new HashSet<string>(LilToon234Catalogue.RequiredProperties[shader.name], StringComparer.Ordinal);
            var written = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                var name = shader.GetPropertyName(i);
                if (name == "_DummyProperty") continue;
                // Another lilToon version may add properties. The 2.3.4 shader in
                // the app has no use for them; the structure check lists them.
                if (!LilToon234Catalogue.Properties.TryGetValue(name, out var declaration)) continue;
                if (declaration.EndsWith(":editor", StringComparison.Ordinal)) continue;
                if (declaration.EndsWith(":external", StringComparison.Ordinal))
                {
                    if (name == "_UseAudioLink" && source.GetFloat(name) != 0)
                        throw ExportRecoveryFailure.At(new NotSupportedException(source.name + ": AudioLinkは外部連携のため今回の再現対象外です。"), "audio-link", source);
                    continue;
                }
                var type = shader.GetPropertyType(i);
                // Only this shader's 2.3.4 runtime properties, with their 2.3.4
                // type and texture dimension, fit the catalogue record.
                if (!required.Contains(name) || LilToonStructureCheck.TypeName(type) != declaration.Split(':')[0] ||
                    type == ShaderPropertyType.Texture && LilToon234Catalogue.TextureFaces.TryGetValue(name, out var faces) &&
                    LilToonStructureCheck.DimensionName(shader.GetPropertyTextureDimension(i)) != (faces == 6 ? "Cube" : "2D") ||
                    !written.Add(name)) continue;
                if (type == ShaderPropertyType.Texture)
                {
                    var texture = source.GetTexture(name);
                    var normal = (shader.GetPropertyFlags(i) & ShaderPropertyFlags.Normal) != 0;
                    // Keep ordinary authored textures, including disabled
                    // ones. Only an unsupported reference proven unreachable
                    // by the current official shader can become unassigned.
                    if (texture != null && !(texture is Texture2D) && !(texture is Cubemap) &&
                        inactiveTextures?.CanOmit(source, name) == true)
                    {
                        texture = null;
                        warnings?.Add(source.name + ": 無効なlilToonレイヤーで使われない動的画像の参照を省略しました: " + name);
                    }
                    // 自動で軽量化する: the shader never samples this slot. A
                    // texture another slot samples is still written once. A
                    // switch an FX curve moves keeps its slots.
                    if (texture != null && omitInactiveSlots && !LilToonInactiveSlots.Sampled(source, name, movedFloats))
                    {
                        inactiveReferences.Add((texture, normal));
                        texture = null;
                    }
                    // Unassigned normal slots use Unity's encoded bump default.
                    // Export that default too, so the canonical decoder never
                    // interprets an app-platform-specific bump texture as RG.
                    if(texture==null && normal)texture=Texture2D.normalTexture;
                    int id;
                    try { id = texture == null ? -1 : Texture(texture, normal, normal ? NormalScale(source, name) : float.PositiveInfinity); }
                    catch (NotSupportedException error) when (texture != null && !(texture is Texture2D) && !(texture is Cubemap) &&
                        (name.StartsWith("_Main2nd", StringComparison.Ordinal) || name.StartsWith("_Main3rd", StringComparison.Ordinal)))
                    {
                        // Keep the original error type and attribute only an
                        // actual failure in a known optional main-color layer.
                        ExportRecoveryFailure.At(error, "material-layer", source);
                        error.Data[ExportRecoveryFailure.LayerKey] = name.StartsWith("_Main2nd", StringComparison.Ordinal) ? "2nd" : "3rd";
                        throw;
                    }
                    var scale = source.GetTextureScale(name); var offset = source.GetTextureOffset(name);
                    textureProperties.Add(new Dictionary<string, object> { {"name", name}, {"texture", id}, {"st", new List<object> {scale.x, scale.y, offset.x, offset.y}} });
                }
                else
                {
                    var value = type == ShaderPropertyType.Color ? (Vector4)source.GetColor(name) :
                        type == ShaderPropertyType.Vector ? source.GetVector(name) : new Vector4(source.GetFloat(name), 0, 0, 0);
                    if(suppressEmission && (name=="_UseEmission" || name=="_EmissionBlend") ||
                        suppressEmission2nd && (name=="_UseEmission2nd" || name=="_Emission2ndBlend")) value=Vector4.zero;
                    if(suppressEmission && name=="_EmissionColor" || suppressEmission2nd && name=="_Emission2ndColor") value=(Vector4)Color.black;
                    if (!Finite(value)) throw new InvalidDataException(source.name + ": 非有限の値: " + name);
                    values.Add(new Dictionary<string, object> { {"name", name}, {"type", declaration.Split(':')[0]}, {"value", new List<object> {value.x, value.y, value.z, value.w}} });
                }
            }
            if (!written.SetEquals(required)) return null;
            // The app draws the 2.3.4 passes. Passes another lilToon version
            // adds are left out, a changed LightMode takes the 2.3.4 one, and a
            // missing pass is written with the 2.3.4 LightMode and this
            // material's choice for it. With the catalogue version this is the
            // installed pass list unchanged.
            var modes = LilToon234Catalogue.PassLightModes[shader.name];
            var passes = new List<object>();
            void AddPass(string name, string lightMode) =>
                passes.Add(new Dictionary<string, object> { {"name", name}, {"lightMode",lightMode}, {"enabled", source.GetShaderPassEnabled(lightMode)} });
            bool HasPass(string name) => passes.Cast<Dictionary<string, object>>().Any(p => (string)p["name"] == name);
            for (var i = 0; i < source.passCount; i++)
            {
                var name = source.GetPassName(i);
                var lightMode=shader.FindPassTagValue(i,new ShaderTagId("LightMode")).name;
                if(lightMode=="Never")continue;
                if (string.IsNullOrEmpty(name) || HasPass(name) || !modes.TryGetValue(name, out var mode)) continue;
                // Unity may expose interned ShaderTagId names in uppercase.
                AddPass(name, string.Equals(lightMode, mode, StringComparison.OrdinalIgnoreCase) ? lightMode : mode);
            }
            foreach (var name in LilToon234Catalogue.Passes[shader.name])
                if (!HasPass(name)) AddPass(name, modes[name]);
            var settingPath=Path.GetFullPath(Path.Combine(Application.dataPath,"../ProjectSettings/lilToonSetting.json"));
            var clipping=false;
            if(File.Exists(settingPath))
            {
                var settings=JsonDom.Parse(File.ReadAllText(settingPath)) as Dictionary<string,object>;
                clipping=settings!=null && settings.TryGetValue("LIL_FEATURE_CLIPPING_CANCELLER",out var enabled) && enabled is bool on && on;
            }
            if(LilToon234Catalogue.Shaders[shader.name].StartsWith("ltsmulti",StringComparison.Ordinal))clipping=source.GetFloat("_UseClippingCanceller")!=0;
            var keywords=source.shaderKeywords.Where(k=>!(suppressEmission && k=="_EMISSION") && !(suppressEmission2nd && k=="GEOM_TYPE_BRANCH")).Cast<object>().ToList();
            return new Dictionary<string, object> { {"sourceShader", shader.name}, {"name", source.name}, {"renderQueue", source.renderQueue}, {"values", values}, {"textures", textureProperties}, {"passes", passes}, {"keywords", keywords}, {"clippingCanceller",clipping} };
        }

        // The line of the result list for the textures only switched-off slots
        // referenced, with the memory they would have used; null when none.
        internal string InactiveSlotsLine()
        {
            var omitted = inactiveReferences.Where(key => !textureIds.ContainsKey(key)).ToList();
            return omitted.Count == 0 ? null : string.Format(CultureInfo.InvariantCulture, ExporterLocalization.T(ExportNoteText.InactiveTexturesOmitted),
                omitted.Count, TexelDensity.Plan.Megabytes(omitted.Sum(key => UnwrittenBytes(key.Item1, key.Item2))));
        }

        long UnwrittenBytes(Texture source, bool normal)
        {
            var size = TextureResizePolicy.Size(source.width, source.height, ExistingMaximumSize(source, normal));
            return TexelDensity.Bytes(size.Item1, size.Item2) * (source is Cubemap ? 6 : 1);
        }

        int Texture(Texture source, bool normal, float normalScale)
        {
            if (textureIds.TryGetValue((source, normal), out var existing))
            {
                // The strongest reference decides an 8-bit normal. Read it
                // again only when a later material raises that scale.
                if (normalScales.TryGetValue(existing, out var strongest) && normalScale > strongest)
                {
                    normalScales[existing] = normalScale;
                    var record = (Dictionary<string, object>)textures[existing];
                    // Half holds the canonical values for any scale, so only an
                    // image stored as rgba32 needs another decision.
                    if ((string)record["format"] == "rgba32")
                    {
                        var stored = (List<object>)record["chunks"];
                        record["format"] = StoreNormal(Pixels(source, MaximumSize(source, true), true, false, true, true).ToList(), normalScale,
                            (chunk, bytes) => payloads[(int)stored[chunk]] = new DeflatePayload(bytes));
                        if (highTextures.ContainsKey(existing)) AddHigh(existing, source, true, false, true, true, false);
                    }
                }
                return existing;
            }
            if (!(source is Texture2D) && !(source is Cubemap)) throw new NotSupportedException("動的テクスチャは保存できません: " + source.name);
            var chunks = new List<object>();
            var maximum = MaximumSize(source, normal);
            var mip0Only = Mip0Only(source, normal);
            var (width, height, count, faces) = Layout(source, maximum, mip0Only);
            // 自動で軽量化する lists its textures in one line, not one note each;
            // a note for the default's resizing states the size after it alone.
            var unlightened = Layout(source, ExistingMaximumSize(source, normal));
            var resized = unlightened.width != source.width || unlightened.height != source.height;
            // Gamma rendering can expose an UNorm GPU view of sRGB pixels.
            // Preserve the stored pixel encoding, independent of this Editor's
            // sampling mode, so a Linear-space consumer decodes it correctly.
            var srgb = !normal && source.isDataSRGB;
            var storage = StorageFormat(source.graphicsFormat, normal);
            var hdr = storage != "rgba32";
            var half = storage == "rgbaHalf";
            // 自動で軽量化する stores an HDR cubemap (lilToon's reflection
            // cube) as half when every value of every face and mip, read as
            // float, is one half holds; otherwise as float. Its size and mips
            // stay: lilToon picks the reflection mip by roughness, so fewer
            // mips would blur rough reflections. The app already draws a
            // filtered float texture as half, so this saves file size only.
            if (lightweight != null && source is Cubemap && storage == "rgbaFloat" &&
                FitsHalf(Pixels(source, maximum, normal, srgb, true, false)))
                half = true;
            var format = half ? "rgbaHalf" : hdr ? "rgbaFloat" : "rgba32";
            void Add(byte[] bytes) => AddChunk(chunks, bytes);
            // StorageFormat chose Half for an 8-bit or block-compressed normal
            // only because of its decode; the source itself is not Half.
            var quantizable = normal && half && StorageFormat(source.graphicsFormat, false) != "rgbaHalf";
            if (quantizable) format = StoreNormal(Pixels(source, maximum, normal, srgb, hdr, half).ToList(), normalScale, (_, bytes) => Add(bytes));
            else foreach (var bytes in Pixels(source, maximum, normal, srgb, hdr, half, mip0Only)) Add(bytes);
            if (resized && resizedWarnings.Add(source))
                warnings?.Add(ExporterLocalization.Format(ExportNoteText.LilToonTextureResized, source.name, source.width, source.height, unlightened.width, unlightened.height));
            var index = AddTexture(source, width, height, count, faces, format, srgb, normal, chunks);
            textureIds.Add((source, normal), index);
            if (quantizable) normalScales.Add(index, normalScale);
            AddHigh(index, source, normal, srgb, hdr, half, mip0Only);
            return index;
        }

        void AddChunk(List<object> chunks, byte[] bytes) { chunks.Add(payloads.Count); payloads.Add(new DeflatePayload(bytes)); }

        int AddTexture(Texture source, int width, int height, int mips, int faces, string format, bool srgb, bool normal, List<object> chunks)
        {
            textures.Add(new Dictionary<string, object> {
                {"name", source.name}, {"width", width}, {"height", height}, {"mips", mips}, {"faces", faces},
                {"format", format}, {"srgb", srgb}, {"normal", normal},
                {"filter", (int)source.filterMode}, {"wrapU", (int)source.wrapModeU}, {"wrapV", (int)source.wrapModeV}, {"wrapW", (int)source.wrapModeW},
                {"aniso", source.anisoLevel}, {"mipBias", source.mipMapBias}, {"chunks", chunks}
            });
            return textures.Count - 1;
        }

        // An AudioLink mask is written as linear data, since its channels are
        // a delay, a band and a strength. An image imported as sRGB holds the
        // values the shader reads in this project, next to any colour entry.
        int LinearTexture(Texture source)
        {
            if (!(source is Texture2D) || !source.isDataSRGB) return Texture(source, false, float.PositiveInfinity);
            if (linearIds.TryGetValue(source, out var existing)) return existing;
            var maximum = MaximumSize(source, false);
            var mip0Only = Mip0Only(source, false);
            var (width, height, count, faces) = Layout(source, maximum, mip0Only);
            var chunks = new List<object>();
            foreach (var bytes in Pixels(source, maximum, false, false, false, false, mip0Only)) AddChunk(chunks, bytes);
            var index = AddTexture(source, width, height, count, faces, "rgba32", false, false, chunks);
            linearIds.Add(source, index);
            AddHigh(index, source, false, false, false, false, mip0Only);
            return index;
        }

        internal static (int width, int height, int mips, int faces) Layout(Texture source, int maximum, bool mip0Only = false)
        {
            var size = TextureResizePolicy.Size(source.width, source.height, maximum);
            var resized = size.Item1 != source.width || size.Item2 != source.height;
            var sourceMipCount = source is Texture2D two ? two.mipmapCount : ((Cubemap)source).mipmapCount;
            // Keep intentionally mipless inputs mipless. A resized mipmapped
            // texture needs the chain for its new dimensions, not the old chain.
            var count = resized && sourceMipCount > 1 ? LilToonFullTexture.MipCount(size.Item1, size.Item2) : sourceMipCount;
            if (mip0Only) count = 1;
            return (size.Item1, size.Item2, count, source is Cubemap ? 6 : 1);
        }

        // Whether every float of every chunk is finite and within half's
        // largest value (65504), so storing it as half only rounds it.
        internal static bool FitsHalf(IEnumerable<byte[]> floatPixels)
        {
            foreach (var bytes in floatPixels)
            {
                for (var i = 0; i + 4 <= bytes.Length; i += 4)
                {
                    var value = BitConverter.ToSingle(bytes, i);
                    if (float.IsNaN(value) || Math.Abs(value) > HalfMaximum) return false;
                }
            }
            return true;
        }

        internal const float HalfMaximum = 65504f;

        // Every face and mip in chunk order, read one at a time.
        static IEnumerable<byte[]> Pixels(Texture source, int maximum, bool normal, bool srgb, bool hdr, bool half, bool mip0Only = false)
        {
            var (width, height, count, faces) = Layout(source, maximum, mip0Only);
            var resized = width != source.width || height != source.height;
            for (var face = 0; face < faces; face++)
                for (var mip = 0; mip < count; mip++)
                    yield return resized
                        ? LilToonFullTexture.ReadResized(source, Math.Max(1, width >> mip), Math.Max(1, height >> mip), face, normal, srgb, hdr, half)
                        : LilToonFullTexture.Read(source, mip, face, normal, srgb, hdr, half);
        }

        // Holds one texture's Half chain until the whole chain is measured,
        // then stores each chunk and drops it.
        static string StoreNormal(List<byte[]> halfPixels, float scale, Action<int, byte[]> store)
        {
            var quantize = NormalFitsRgba32(halfPixels, scale);
            var format = quantize ? "rgba32" : "rgbaHalf";
            for (var i = 0; i < halfPixels.Count; i++)
            {
                var bytes = quantize ? NormalToRgba32(halfPixels[i]) : halfPixels[i];
                halfPixels[i] = null;
                LilToonFullContract.ValidatePixels(bytes, format);
                store(i, bytes);
            }
            return format;
        }

        // The scale lilToon 2.3.4 applies to each normal property's decoded RG.
        // Other Normal properties (outline and fur vectors, anisotropy tangents)
        // are not decoded this way, so their textures stay Half.
        static readonly Dictionary<string, string> NormalScaleProperties = new Dictionary<string, string> {
            {"_BumpMap", "_BumpScale"}, {"_Bump2ndMap", "_Bump2ndScale"}, {"_MatCapBumpMap", "_MatCapBumpScale"}, {"_MatCap2ndBumpMap", "_MatCap2ndBumpScale"}
        };

        // Effective scale of one reference, also when its feature toggle is off.
        // Infinity means unknown and keeps the texture Half.
        static float NormalScale(Material source, string property)
        {
            if (!NormalScaleProperties.TryGetValue(property, out var scale) || !source.HasProperty(scale)) return float.PositiveInfinity;
            var value = Math.Abs(source.GetFloat(scale));
            return float.IsNaN(value) || float.IsInfinity(value) ? float.PositiveInfinity : Math.Max(1f, value);
        }

        // Fixed before measuring exported avatars (Documentation~/NormalTextureFiltering.md).
        // An 8-bit normal is stored as rgba32 only when, over every face and
        // mip, the app's RG decode at the strongest material scale turns the
        // quantized direction from the Half one by at most these angles:
        // the nearest-rank 99th percentile and the maximum, in degrees.
        internal const double NormalRgba32Percentile99Degrees = 0.5;
        internal const double NormalRgba32MaximumDegrees = 2.0;

        internal static bool NormalFitsRgba32(IReadOnlyList<byte[]> halfPixels, float scale)
        {
            if (float.IsNaN(scale) || float.IsInfinity(scale)) return false;
            var effective = Math.Max(1.0, Math.Abs((double)scale));
            long total = 0, over = 0;
            foreach (var bytes in halfPixels)
                for (var i = 0; i + 7 < bytes.Length; i += 8)
                {
                    var r = Half(bytes, i); var g = Half(bytes, i + 2);
                    var error = NormalAngle(r, g, Quantize(r) / 255.0, Quantize(g) / 255.0, effective);
                    if (error > NormalRgba32MaximumDegrees) return false;
                    if (error > NormalRgba32Percentile99Degrees) over++;
                    total++;
                }
            // The percentile is the ceil(0.99 N)-th smallest error.
            return over <= total - (total * 99 + 99) / 100;
        }

        // The bytes an RGBA32 readback of the same canonical normal holds.
        internal static byte[] NormalToRgba32(byte[] halfPixels)
        {
            var bytes = new byte[halfPixels.Length / 2];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)Quantize(Half(halfPixels, i * 2));
            return bytes;
        }

        static int Quantize(float value) => (int)Math.Round(Math.Min(1f, Math.Max(0f, value)) * 255.0, MidpointRounding.AwayFromZero);

        static float[] halfValues;
        static float Half(byte[] bytes, int offset)
            => (halfValues ??= Enumerable.Range(0, 65536).Select(bits => Mathf.HalfToFloat((ushort)bits)).ToArray())[bytes[offset] | bytes[offset + 1] << 8];

        // Same as the app: xy = (rg * 2 - 1) * scale, z = sqrt(1 - saturate(dot(xy, xy))).
        // atan2(|a x b|, a . b) does not need the normalized vectors.
        static double NormalAngle(double r0, double g0, double r1, double g1, double scale)
        {
            double x0 = (r0 * 2 - 1) * scale, y0 = (g0 * 2 - 1) * scale, z0 = Math.Sqrt(1 - Math.Min(1, x0 * x0 + y0 * y0));
            double x1 = (r1 * 2 - 1) * scale, y1 = (g1 * 2 - 1) * scale, z1 = Math.Sqrt(1 - Math.Min(1, x1 * x1 + y1 * y1));
            double cx = y0 * z1 - z0 * y1, cy = z0 * x1 - x0 * z1, cz = x0 * y1 - y0 * x1;
            return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), x0 * x1 + y0 * y1 + z0 * z1) * 180 / Math.PI;
        }

        internal static string StorageFormat(UnityEngine.Experimental.Rendering.GraphicsFormat format, bool normal)
        {
            // Canonical normals can need more precision than an RGBA8 copy, but
            // ordinary imported maps do not require full 32-bit components.
            // Half retains finer precision than their 8-bit source samples and
            // supports linear filtering on mobile GPUs without Float32 filtering.
            // Texture() then stores an 8-bit or block-compressed normal as
            // rgba32 when its measured RG-decode error stays within
            // NormalRgba32Percentile99Degrees / NormalRgba32MaximumDegrees.
            // Keep authored HDR and >8-bit normalized source precision intact.
            var name = format.ToString();
            if (name.StartsWith("R16", StringComparison.Ordinal) && name.EndsWith("_SFloat", StringComparison.Ordinal)) return "rgbaHalf";
            if (UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsHDRFormat(format)) return "rgbaFloat";
            foreach (System.Text.RegularExpressions.Match component in System.Text.RegularExpressions.Regex.Matches(name, "[RGBA]([0-9]+)"))
                if (int.Parse(component.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 8) return "rgbaFloat";
            // EAC decodes 11-bit components although Unity's names omit that width.
            if (normal && (format == UnityEngine.Experimental.Rendering.GraphicsFormat.R_EAC_UNorm
                || format == UnityEngine.Experimental.Rendering.GraphicsFormat.RG_EAC_UNorm
                || format == UnityEngine.Experimental.Rendering.GraphicsFormat.R_EAC_SNorm
                || format == UnityEngine.Experimental.Rendering.GraphicsFormat.RG_EAC_SNorm)) return "rgbaFloat";
            if (normal) return "rgbaHalf";
            if (name.EndsWith("_SNorm", StringComparison.Ordinal)) return "rgbaFloat";
            return "rgba32";
        }

        // Reads the records of official lilToon materials no mesh draws with,
        // in the order given, before fallback baking as Capture does. One
        // already read for a slot, approximated, or of another shader is not
        // added; the app then shows its MToon copy.
        // Gives back the materials the export may add: one whose record could
        // not be read (AudioLink, a value the app cannot take) is left out
        // alone, and its curves are counted as material.
        // With disableAudioLink a record is read with AudioLink off, as the
        // materials Capture read already have it.
        internal IReadOnlyList<Material> AddUnbound(IEnumerable<Material> materials, bool disableAudioLink = false)
        {
            var added = new List<Material>();
            foreach (var material in materials ?? Array.Empty<Material>())
            {
                if (material == null || material.shader == null || !LilToon234Catalogue.Shaders.ContainsKey(material.shader.name)) continue;
                if (!records.ContainsKey(material) && !approximated.Contains(material) && !unbound.Any(each => each.Source == material))
                {
                    Dictionary<string, object> record;
                    var silent = disableAudioLink && LilToonAudioLink.IsOn(material) ? LilToonAudioLink.SilentCopy(material) : null;
                    try { record = ReadMaterial(silent != null ? silent : material); }
                    catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogException(error); continue; }
                    finally { if (silent != null) UnityEngine.Object.DestroyImmediate(silent); }
                    if (record != null) unbound.Add((material, record));
                }
                added.Add(material);
            }
            return added;
        }

        // Reads the AudioLink settings of the materials Capture and AddUnbound
        // read. originals gives, for a material DisableAudioLinkOnCopy made,
        // the one it copied; an unbound material is its own original. Called
        // after both, so the masks follow the textures of the records. Settings
        // that cannot be read are left out alone.
        internal void AddAudioLink(IReadOnlyDictionary<Material, Material> originals)
        {
            foreach (var (material, original) in records.Keys.Where(originals.ContainsKey).Select(material => (material, originals[material]))
                .Concat(unbound.Select(each => (each.Source, each.Source))))
            {
                if (!LilToonAudioLink.Carries(original)) continue;
                try
                {
                    var values = LilToonAudioLink.Values(original);
                    var scale = original.GetTextureScale(LilToonAudioLink.Mask); var offset = original.GetTextureOffset(LilToonAudioLink.Mask);
                    if (!Finite(new Vector4(scale.x, scale.y, offset.x, offset.y))) throw new InvalidDataException(original.name + ": 非有限の値: " + LilToonAudioLink.Mask);
                    var mask = LilToonAudioLink.UsesMask(original) ? original.GetTexture(LilToonAudioLink.Mask) : null;
                    audioLink.Add(material, new Dictionary<string, object> { {"values", values},
                        {"mask", new Dictionary<string, object> { {"texture", mask == null ? -1 : LinearTexture(mask)}, {"st", new List<object> {scale.x, scale.y, offset.x, offset.y}} }} });
                }
                catch (Exception error) when (!(error is OperationCanceledException)) { Debug.LogWarning(original.name + ": the AudioLink settings were not written. " + error.Message); }
            }
        }

        void BindAudioLink(Material source, int index)
        {
            if (audioLink.TryGetValue(source, out var record)) audioLinkRecords[index] = new Dictionary<string, object>(record) { ["materialIndex"] = index };
        }

        // Called while UniVRM's exact Unity-object/node/mesh mapping is alive.
        // The three-argument form stays usable as an afterExport method group.
        internal void Bind(VRVlog.LilToonExporter.Vendor.UniVRM10.ModelExporter converter, VRVlog.LilToonExporter.Vendor.VrmLib.Model model, VRVlog.LilToonExporter.Vendor.UniGLTF.ExportingGltfData storage) =>
            Bind(converter, model, storage, null);

        // added maps each AddUnbound material to the copy the export added to
        // model.Materials.
        internal void Bind(VRVlog.LilToonExporter.Vendor.UniVRM10.ModelExporter converter, VRVlog.LilToonExporter.Vendor.VrmLib.Model model, VRVlog.LilToonExporter.Vendor.UniGLTF.ExportingGltfData storage,
            IReadOnlyDictionary<Material, Material> added)
        {
            if (added != null)
                foreach (var (source, record) in unbound)
                {
                    if (!added.TryGetValue(source, out var copy) || copy == null) continue;
                    var index = model.Materials.IndexOf(copy);
                    if (index < 0 || index >= storage.Gltf.materials.Count || unboundRecords.ContainsKey(index)) continue;
                    var indexed = new Dictionary<string, object>(record);
                    indexed["materialIndex"] = index;
                    unboundRecords.Add(index, indexed);
                    BindAudioLink(source, index);
                }
            foreach (var entry in sources)
            {
                var renderer = entry.Key;
                var node = model.Nodes.IndexOf(converter.Nodes[renderer.gameObject]);
                if (node < 0 || node >= storage.Gltf.nodes.Count) throw new InvalidOperationException("出力nodeの対応が一致しません。");
                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (mesh == null) throw new InvalidOperationException("描画メッシュがありません。");
                // Nodes retain the exact group for this renderer, including
                // shared static meshes with different additional streams.
                var group = converter.Nodes[renderer.gameObject].MeshGroup;
                var meshIndex = model.MeshGroups.IndexOf(group);
                var gltfMesh = storage.Gltf.meshes[meshIndex];
                if (gltfMesh.primitives.Count != entry.Value.Length) throw new InvalidOperationException("マテリアルスロットとprimitiveの対応が一致しません。");
                var materialIndices = new List<object>();
                var originalIds = new List<int>();
                for (var slot = 0; slot < entry.Value.Length; slot++)
                {
                    var index = gltfMesh.primitives[slot].material ?? throw new InvalidDataException("出力primitiveにマテリアル番号がありません。");
                    materialIndices.Add(index);
                    if (entry.Value[slot] != null && records.TryGetValue(entry.Value[slot], out var record))
                    {
                        if (!indexedRecords.ContainsKey(index))
                        {
                            var indexed = new Dictionary<string, object>(record);
                            indexed["materialIndex"] = index;
                            indexedRecords.Add(index, indexed);
                            BindAudioLink(entry.Value[slot], index);
                        }
                    }
                    var used = new SortedSet<int>(mesh.GetIndices(slot));
                    if (used.Count != storage.Gltf.accessors[gltfMesh.primitives[slot].attributes.POSITION].count)
                        throw new InvalidOperationException("元頂点と出力頂点の対応が一致しません。");
                    originalIds.AddRange(used);
                }
                var attributes = new List<object>();
                for (var channel = 0; channel < 8; channel++)
                {
                    var uv = new List<Vector4>(); mesh.GetUVs(channel, uv);
                    if (uv.Count == 0) continue;
                    if (uv.Count != mesh.vertexCount) throw new InvalidDataException("UV数が一致しません。");
                    attributes.Add(new Dictionary<string, object> { {"channel", channel}, {"payload", AddVectors(originalIds.Select(id => uv[id]))} });
                }
                var ids = AddVertexIds(originalIds);
                var bounds=renderer.localBounds;
                // A negative extent is an authoring mistake Unity accepts; abs() is the same box and the contract rejects negatives.
                var extents=bounds.extents;
                if(extents.x<0||extents.y<0||extents.z<0)warnings?.Add(renderer.name+": 描画範囲（Bounds）の大きさが負の値だったため、絶対値にして保存しました。");
                extents=new Vector3(Mathf.Abs(extents.x),Mathf.Abs(extents.y),Mathf.Abs(extents.z));
                List<object> Vec(Vector3 v)=>new List<object>{v.x,v.y,v.z,0};
                var anchor=renderer.probeAnchor;
                var anchorNode=anchor!=null && converter.Nodes.TryGetValue(anchor.gameObject,out var anchorModel)?model.Nodes.IndexOf(anchorModel):-1;
                if(anchor!=null && anchorNode<0)throw new NotSupportedException("アバター外のライトプローブ参照は環境データを必要とします。");
                var state=new Dictionary<string,object>{{"receiveShadows",renderer.receiveShadows},{"shadowCasting",(int)renderer.shadowCastingMode},
                    {"lightProbes",(int)renderer.lightProbeUsage},{"reflectionProbes",(int)renderer.reflectionProbeUsage},{"probeAnchor",anchorNode},
                    {"sortingLayer",SortingLayer.GetLayerValueFromID(renderer.sortingLayerID)},{"sortingOrder",renderer.sortingOrder},
                    {"boundsCenter",Vec(bounds.center)},{"boundsExtents",Vec(extents)}};
                bindings.Add(new Dictionary<string, object> { {"node", node}, {"mesh", meshIndex}, {"vertexCount", originalIds.Count}, {"materials", materialIndices}, {"uv", attributes}, {"vertexIds", ids}, {"renderer",state} });
            }
        }

        internal int AddVertexIds(IEnumerable<int> values)
        {
            using var bytes = new MemoryStream(); using var writer = new BinaryWriter(bytes);
            foreach (var id in values)
            {
                if (id < 0) throw new InvalidDataException("負の元頂点ID。");
                writer.Write((uint)id);
            }
            var index = payloads.Count; payloads.Add(new DeflatePayload(bytes.ToArray())); return index;
        }

        int AddVectors(IEnumerable<Vector4> values)
        {
            using var bytes = new MemoryStream(); using var writer = new BinaryWriter(bytes);
            foreach (var v in values) { if (!Finite(v)) throw new InvalidDataException("非有限の頂点データ。"); writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); writer.Write(v.w); }
            var index = payloads.Count; payloads.Add(new DeflatePayload(bytes.ToArray())); return index;
        }

        internal byte[] Inject(byte[] bytes, string exporterVersion, string installedLilToonVersion)
        {
            // The window stops earlier without lilToon; this guards direct callers.
            // Any installed version is recorded as it is.
            var error = Compatibility.DependencyPolicy.LilToonError(installedLilToonVersion, ExporterLocalization.T);
            if (error != null) throw new NotSupportedException(error);
            var glb = GlbDocument.Read(bytes);
            var views = List(glb.Json, "bufferViews");
            var chunks = new List<object>();
            var offsets = glb.AppendBinaryBatch(payloads.Select(p => p.Encoded).ToArray());
            for (var i = 0; i < payloads.Count; i++)
            {
                var payload = payloads[i];
                chunks.Add(new Dictionary<string, object> { {"bufferView", views.Count}, {"decodedBytes", payload.DecodedBytes}, {"codec", "deflate"} });
                views.Add(new Dictionary<string, object> { {"buffer", 0}, {"byteOffset", offsets[i]}, {"byteLength", payload.Encoded.Length} });
            }
            var extension = new Dictionary<string, object> {
                {"schemaMajor", 2}, {"schemaMinor", 0}, {"sourceLilToonVersion", LilToon234Catalogue.Version}, {"sourceCommit", LilToon234Catalogue.Commit},
                {"exporterVersion", exporterVersion}, {"materials", indexedRecords.OrderBy(p => p.Key).Select(p => (object)p.Value).ToList()},
                {"textures", textures}, {"bindings", bindings}, {"chunks", chunks}
            };
            if (!glb.Json.TryGetValue("extensions", out var raw)) glb.Json["extensions"] = raw = new Dictionary<string, object>();
            ((Dictionary<string, object>)raw)[LilToonMobileProfile.ExtensionName] = extension;
            // A copy a primitive draws with after all keeps its record here only.
            var bound = new HashSet<int>(bindings.SelectMany(binding => (List<object>)((Dictionary<string, object>)binding)["materials"]).Select(Convert.ToInt32));
            var unboundList = unboundRecords.Where(p => !bound.Contains(p.Key) && !indexedRecords.ContainsKey(p.Key)).OrderBy(p => p.Key).Select(p => (object)p.Value).ToList();
            if (unboundList.Count > 0)
                ((Dictionary<string, object>)raw)[UnboundExtensionName] = new Dictionary<string, object> { {"schemaVersion", UnboundSchemaVersion}, {"materials", unboundList} };
            var audioLinkList = audioLinkRecords.Where(p => indexedRecords.ContainsKey(p.Key) || !bound.Contains(p.Key)).OrderBy(p => p.Key).Select(p => (object)p.Value).ToList();
            if (audioLinkList.Count > 0)
                ((Dictionary<string, object>)raw)[LilToonFullContract.AudioLinkExtensionName] = new Dictionary<string, object> { {"schemaVersion", LilToonFullContract.AudioLinkSchemaVersion}, {"materials", audioLinkList} };
            var asset = LilToonFullContract.Object(glb.Json["asset"]);
            if (!asset.TryGetValue("extras", out var extras)) asset["extras"] = extras = new Dictionary<string, object>();
            LilToonFullContract.Object(extras)[LilToonFullContract.SourceColorSpaceKey] = sourceColorSpace;
            LilToonFullContract.Object(extras)[InstalledLilToonVersionKey] = installedLilToonVersion;
            var used = List(glb.Json, "extensionsUsed"); if (!used.Contains(LilToonMobileProfile.ExtensionName)) used.Add(LilToonMobileProfile.ExtensionName);
            if (unboundList.Count > 0 && !used.Contains(UnboundExtensionName)) used.Add(UnboundExtensionName);
            if (audioLinkList.Count > 0 && !used.Contains(LilToonFullContract.AudioLinkExtensionName)) used.Add(LilToonFullContract.AudioLinkExtensionName);
            // モデルの品質: the high tier's chunks go after the ones above, in
            // views of their own, so VRVLOG_materials_liltoon is the same
            // as in a file without the tier.
            if (highTextures.Count > 0)
            {
                var high = highTextures.OrderBy(p => p.Key).ToList();
                var highOffsets = glb.AppendBinaryBatch(high.SelectMany(p => p.Value.Chunks).Select(p => p.Encoded).ToArray());
                var next = 0;
                var entries = new List<object>();
                foreach (var (index, tier) in high)
                {
                    var tierChunks = new List<object>();
                    foreach (var payload in tier.Chunks)
                    {
                        tierChunks.Add(new Dictionary<string, object> { {"bufferView", views.Count}, {"decodedBytes", payload.DecodedBytes}, {"codec", "deflate"} });
                        views.Add(new Dictionary<string, object> { {"buffer", 0}, {"byteOffset", highOffsets[next++]}, {"byteLength", payload.Encoded.Length} });
                    }
                    entries.Add(new Dictionary<string, object> { {"texture", index}, {"width", tier.Width}, {"height", tier.Height}, {"mips", tier.Mips}, {"chunks", tierChunks} });
                }
                ((Dictionary<string, object>)raw)[LilToonQualityContract.ExtensionName] = new Dictionary<string, object> {
                    {"schemaMajor", LilToonQualityContract.SchemaMajor}, {"schemaMinor", LilToonQualityContract.SchemaMinor}, {"high", entries} };
                if (!used.Contains(LilToonQualityContract.ExtensionName)) used.Add(LilToonQualityContract.ExtensionName);
            }
            GlbBinaryOptimizer.Compact(glb);
            if (System.Text.Encoding.UTF8.GetByteCount(JsonDom.Serialize(glb.Json)) > 8 * 1024 * 1024) throw new InvalidDataException("JSONが8MB上限を超えています。");
            var output = glb.Write();
            LilToonFullContract.Validate(glb.Json, output.LongLength, glb.Binary.Length);
            if (highTextures.Count > 0) LilToonQualityContract.Validate(glb.Json, glb.Binary.Length);
            return output;
        }

        static List<object> List(Dictionary<string, object> root, string key)
        { if (!root.TryGetValue(key, out var raw)) root[key] = raw = new List<object>(); return (List<object>)raw; }
    }
}
