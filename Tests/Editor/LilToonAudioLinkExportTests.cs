using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using VRVlog.LilToon;
using F = VRVlog.LilToon.LilToonFullContract;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    public sealed class LilToonAudioLinkExportTests
    {
        const string LocalKeyword = "_SUNDISK_HIGH_QUALITY", MultiKeyword = "_MAPPING_6_FRAMES_LAYOUT";
        readonly List<Object> made = new List<Object>();

        [SetUp] public void AllowNoGraphicsDevice() => NoGraphicsDevice.AllowErrorLogs();
        [TearDown] public void Destroy() { foreach (var item in made) Object.DestroyImmediate(item); made.Clear(); }

        T Own<T>(T item) where T : Object { made.Add(item); return item; }

        Material Lil(string name, string shader = "lilToon") => Own(new Material(Shader.Find(shader)) { name = name });

        // Emission that reacts to sound, with a value of its own in every property.
        Material Loud(string name, string shader = "lilToon")
        {
            var material = Lil(name, shader);
            material.SetFloat("_UseEmission", 1); material.SetColor("_EmissionColor", Color.red);
            material.SetFloat("_UseAudioLink", 1); material.SetFloat("_AudioLink2Emission", 1);
            material.SetVector("_AudioLinkDefaultValue", new Vector4(.25f, .5f, 3, .75f));
            material.SetVector("_AudioLinkUVParams", new Vector4(.5f, .125f, .25f, .375f));
            material.SetVector("_AudioLinkVertexStrength", new Vector4(.01f, .02f, .03f, .5f));
            return material;
        }

        Texture2D Image(string name, Color32 color, bool linear)
        {
            var texture = Own(new Texture2D(4, 4, TextureFormat.RGBA32, true, linear) { name = name });
            texture.SetPixels32(Enumerable.Repeat(color, 16).ToArray()); texture.Apply();
            return texture;
        }

        static GlbDocument Export(Material first, Material second, bool disableAudioLink = true, bool autoLightweight = false) =>
            GlbDocument.Read(Bytes(first, second, disableAudioLink, autoLightweight));

        static byte[] Bytes(Material first, Material second, bool disableAudioLink = true, bool autoLightweight = false)
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var skins = fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>();
            skins[0].sharedMaterial = first; skins[1].sharedMaterial = second;
            var bytes = UniVrmOneClickExporter.Export(fixture.Source, "AudioLink", "Tests", exporterVersion: "0.10.0", lilToonVersion: "2.3.4",
                blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None }, disableAudioLink: disableAudioLink, autoLightweight: autoLightweight);
            Assert.That(skins[0].sharedMaterial, Is.SameAs(first)); Assert.That(skins[1].sharedMaterial, Is.SameAs(second));
            var glb = GlbDocument.Read(bytes);
            F.Validate(glb.Json, bytes.Length, glb.Binary.Length);
            return bytes;
        }

        static Dictionary<string, object> Extension(GlbDocument glb) =>
            F.Object(glb.Json["extensions"]).TryGetValue(F.AudioLinkExtensionName, out var raw) ? F.Object(raw) : null;

        static Dictionary<string, object> Named(GlbDocument glb, string name) =>
            F.List(F.Root(glb.Json), "materials").Select(F.Object).Single(material => F.Text(material, "name") == name);

        // The AudioLink record of the glTF material of that name.
        static Dictionary<string, object> Settings(GlbDocument glb, string name)
        {
            var index = F.Int(Named(glb, name), "materialIndex");
            Assert.That(F.Text(F.Object(F.At(F.List(glb.Json, "materials"), index)), "name"), Is.EqualTo(name));
            return F.List(Extension(glb), "materials").Select(F.Object).Single(material => F.Int(material, "materialIndex") == index);
        }

        static float[] Value(Dictionary<string, object> record, string name) =>
            F.Vector(F.Get(F.List(record, "values").Select(F.Object).Single(value => F.Text(value, "name") == name), "value"));

        static Dictionary<string, object> MaskImage(GlbDocument glb, string name) =>
            F.Object(F.At(F.List(F.Root(glb.Json), "textures"), F.Int(F.Object(Settings(glb, name)["mask"]), "texture")));

        static byte[] FirstMip(GlbDocument glb, Dictionary<string, object> texture)
        {
            var chunk = F.Object(F.At(F.List(F.Root(glb.Json), "chunks"), Convert.ToInt32(F.List(texture, "chunks")[0])));
            var view = F.Object(F.At(F.List(glb.Json, "bufferViews"), F.Int(chunk, "bufferView")));
            using var encoded = new MemoryStream(glb.Binary, view.ContainsKey("byteOffset") ? F.Int(view, "byteOffset") : 0, F.Int(view, "byteLength"));
            using var decoder = new DeflateStream(encoded, CompressionMode.Decompress);
            using var decoded = new MemoryStream(); decoder.CopyTo(decoded);
            return decoded.ToArray();
        }

        [Test]
        public void TheExtensionCarriesEveryAudioLinkPropertyOfTheCatalogueButTheLocalOnes()
        {
            Assert.That(LilToonAudioLink.Properties, Is.EquivalentTo(LilToon234Catalogue.Properties
                .Where(pair => pair.Key.Contains("AudioLink") && !pair.Key.Contains("Local") && !pair.Value.StartsWith("texture:", StringComparison.Ordinal)).Select(pair => pair.Key)));
        }

        [Test]
        public void AnAvatarWithoutAudioLinkIsWrittenAsBefore()
        {
            // Settings that stay in a material whose AudioLink is off do nothing.
            var unused = Lil("Unused");
            unused.SetFloat("_AudioLinkUVMode", 3); unused.SetTexture("_AudioLinkMask", Image("Unused mask", Color.white, true));
            var plain = Lil("Plain"); var bytes = Bytes(plain, unused);
            var glb = GlbDocument.Read(bytes);
            Assert.That(Extension(glb), Is.Null);
            Assert.That(F.List(glb.Json, "extensionsUsed"), Has.None.EqualTo(F.AudioLinkExtensionName));
            Assert.That(F.List(F.Root(glb.Json), "textures").Select(F.Object).Select(t => F.Text(t, "name")), Has.None.EqualTo("Unused mask"));
            Assert.That(bytes, Is.EqualTo(Bytes(plain, unused, disableAudioLink: false)));
        }

        [Test]
        public void SettingsFollowTheirMaterialAndTheRecordsStaySilent()
        {
            var mask = Image("Mask", new Color32(64, 128, 255, 255), true);
            var masked = Loud("Masked");
            masked.SetFloat("_AudioLinkUVMode", 3); masked.SetTexture("_AudioLinkMask", mask);
            masked.SetTextureScale("_AudioLinkMask", new Vector2(2, 3)); masked.SetTextureOffset("_AudioLinkMask", new Vector2(.25f, .5f));
            // The same material but for its band: both stay apart.
            var rim = Loud("Rim");
            rim.SetFloat("_AudioLinkUVMode", 1); rim.SetTexture("_AudioLinkMask", mask); rim.SetVector("_AudioLinkUVParams", new Vector4(.5f, 0, 0, .875f));
            var glb = Export(masked, rim);

            var extension = Extension(glb);
            Assert.That(extension.Keys, Is.EquivalentTo(new[] { "schemaVersion", "materials" }));
            Assert.That(F.Int(extension, "schemaVersion"), Is.EqualTo(F.AudioLinkSchemaVersion));
            var indices = F.List(extension, "materials").Select(F.Object).Select(m => F.Int(m, "materialIndex")).ToArray();
            Assert.That(indices, Is.Ordered); Assert.That(indices.Distinct().Count(), Is.EqualTo(2));
            Assert.That(F.List(glb.Json, "extensionsUsed"), Has.Exactly(1).EqualTo(F.AudioLinkExtensionName));
            Assert.That(glb.Json.TryGetValue("extensionsRequired", out var required) && F.List(glb.Json, "extensionsRequired").Contains(F.AudioLinkExtensionName), Is.False);
            var versions = F.Object(F.Object(F.Object(glb.Json["asset"])["extras"])["VRVLOG_requiredAppVersions"]);
            Assert.That(versions.ContainsKey(F.AudioLinkExtensionName), Is.True);

            foreach (var material in new[] { masked, rim })
            {
                var record = Settings(glb, material.name);
                Assert.That(record.Keys, Is.EquivalentTo(new[] { "materialIndex", "values", "mask" }));
                Assert.That(F.List(record, "values").Select(F.Object).Select(value => F.Text(value, "name")), Is.EqualTo(LilToonAudioLink.Properties));
                foreach (var value in F.List(record, "values").Select(F.Object))
                {
                    var name = F.Text(value, "name"); var type = F.Text(value, "type");
                    Assert.That(type + ":external", Is.EqualTo(LilToon234Catalogue.Properties[name]));
                    var expected = type == "float" ? new Vector4(material.GetFloat(name), 0, 0, 0) : material.GetVector(name);
                    Assert.That(F.Vector(F.Get(value, "value")), Is.EqualTo(new[] { expected.x, expected.y, expected.z, expected.w }), name);
                }
            }
            Assert.That(F.Vector(F.Object(Settings(glb, "Masked")["mask"])["st"]), Is.EqualTo(new[] { 2f, 3f, .25f, .5f }));
            Assert.That(F.Int(F.Object(Settings(glb, "Rim")["mask"]), "texture"), Is.EqualTo(-1), "A rim does not read the mask.");
            var image = MaskImage(glb, "Masked");
            Assert.That((F.Text(image, "name"), F.Bool(image, "srgb"), F.Bool(image, "normal"), F.Text(image, "format")), Is.EqualTo(("Mask", false, false, "rgba32")));

            // The lilToon records are those of the same materials without
            // AudioLink; only the mask is added, after their textures.
            foreach (var material in new[] { masked, rim }) foreach (var name in new[] { "_UseAudioLink", "_AudioLink2Emission" }) material.SetFloat(name, 0);
            var silent = F.Root(Export(masked, rim).Json); var root = F.Root(glb.Json);
            Assert.That(JsonDom.Serialize(root["materials"]), Is.EqualTo(JsonDom.Serialize(silent["materials"])));
            var before = F.List(silent, "textures"); var after = F.List(root, "textures");
            Assert.That(after.Count, Is.EqualTo(before.Count + 1)); Assert.That(after.Last(), Is.SameAs(image));
            Assert.That(after.Take(before.Count).Select(t => F.Text(F.Object(t), "name")), Is.EqualTo(before.Select(t => F.Text(F.Object(t), "name"))));
            NoGraphicsDevice.IgnorePixelChecks();
            Assert.That(FirstMip(glb, image).Take(4), Is.EqualTo(new byte[] { 64, 128, 255, 255 }));
        }

        // The vertex mask mode reads the mask too, and the spectrum mode.
        [TestCase(0, 3, true)][TestCase(4, 0, true)][TestCase(2, 2, false)][TestCase(5, 1, false)]
        public void TheMaskIsWrittenWhenAModeReadsIt(int mode, int vertexMode, bool expected)
        {
            var material = Loud("Loud");
            material.SetTexture("_AudioLinkMask", Image("Mask", Color.white, true));
            material.SetFloat("_AudioLinkUVMode", mode); material.SetFloat("_AudioLinkVertexUVMode", vertexMode);
            Assert.That(LilToonAudioLink.UsesMask(material), Is.EqualTo(expected));
            var glb = Export(material, Lil("Plain"));
            Assert.That(F.Int(F.Object(Settings(glb, "Loud")["mask"]), "texture") >= 0, Is.EqualTo(expected));
            Assert.That(F.List(Extension(glb), "materials").Count, Is.EqualTo(1));
        }

        // An image a colour slot reads as sRGB gives the mask the values
        // lilToon reads from it, and the colour slot keeps its own entry.
        [Test]
        public void AnSrgbImageIsWrittenAsLinearDataForTheMask()
        {
            var image = Image("Shared", new Color32(128, 255, 0, 64), false);
            var material = Loud("Loud");
            material.SetTexture("_MainTex", image); material.SetTexture("_AudioLinkMask", image); material.SetFloat("_AudioLinkUVMode", 4);
            var glb = Export(material, Lil("Plain"));
            var entries = F.List(F.Root(glb.Json), "textures").Select(F.Object).Where(t => F.Text(t, "name") == "Shared").ToArray();
            Assert.That(entries.Select(t => F.Bool(t, "srgb")), Is.EqualTo(new[] { true, false }));
            Assert.That(MaskImage(glb, "Loud"), Is.SameAs(entries[1]));
            NoGraphicsDevice.IgnorePixelChecks();
            Assert.That(FirstMip(glb, entries[0]).Take(4), Is.EqualTo(new byte[] { 128, 255, 0, 64 }));
            var seen = QualitySettings.activeColorSpace == ColorSpace.Linear ? 55 : 128;
            Assert.That(FirstMip(glb, entries[1]).Take(4).Select(b => (int)b), Is.EqualTo(new[] { seen, 255, 0, 64 }).Within(1));
        }

        [Test]
        public void ALocalMapOrAnUnusedSwitchIsNotCarried()
        {
            var local = Loud("Local"); local.SetFloat("_AudioLinkAsLocal", 1);
            var off = Loud("Off"); off.SetFloat("_UseAudioLink", 0);
            var glb = Export(local, off);
            Assert.That(Extension(glb), Is.Null);
            Assert.That(F.List(glb.Json, "extensionsUsed"), Has.None.EqualTo(F.AudioLinkExtensionName));
        }

        [TestCase("lilToon", false, true)]
        [TestCase("Hidden/lilToonTransparentOutline", false, true)]
        [TestCase("Hidden/lilToonFur", false, true)]
        [TestCase("Hidden/lilToonLite", false, false)]
        [TestCase("_lil/lilToonMulti", false, false)]
        [TestCase("_lil/lilToonMulti", true, true)]
        [TestCase("Standard", false, false)]
        public void OnlyAShaderThatReactsToSoundIsCarried(string shader, bool keyword, bool expected)
        {
            var material = Loud("Loud"); material.shader = Shader.Find(shader);
            if (keyword) material.EnableKeyword(MultiKeyword);
            Assert.That(LilToonAudioLink.Carries(material), Is.EqualTo(expected));
        }

        [Test]
        public void AMultiMaterialKeepsItsSettingsAndLosesOnlyItsAudioKeywords()
        {
            var multi = Loud("Multi", "_lil/lilToonMulti");
            multi.EnableKeyword("_EMISSION"); multi.EnableKeyword(MultiKeyword);
            var glb = Export(multi, Lil("Plain"));
            Assert.That(Value(Settings(glb, "Multi"), "_AudioLink2Emission")[0], Is.EqualTo(1));
            Assert.That(F.List(Named(glb, "Multi"), "keywords"), Is.EquivalentTo(new[] { "_EMISSION" }));
            multi.DisableKeyword(MultiKeyword); multi.EnableKeyword(LocalKeyword);
            Assert.That(Extension(Export(multi, Lil("Plain"))), Is.Null);
        }

        // The app moves the 2nd layer with sound, so the record keeps it as a
        // layer. Without AudioLink it is drawn in full, as a value of 1 does.
        [Test]
        public void ALayerThatReactsToSoundStaysALayer()
        {
            var main = Image("Main", Color.white, false); var decal = Image("Decal", Color.red, false);
            var material = Loud("Layered");
            material.SetFloat("_AudioLink2Main2nd", 1); material.SetTexture("_MainTex", main);
            material.SetFloat("_UseMain2ndTex", 1); material.SetTexture("_Main2ndTex", decal);
            var glb = Export(material, Lil("Plain"));
            Assert.That(Value(Settings(glb, "Layered"), "_AudioLink2Main2nd")[0], Is.EqualTo(1));
            Assert.That(Value(Named(glb, "Layered"), "_UseMain2ndTex")[0], Is.EqualTo(1));
            string ImageOf(string property) => F.Text(F.Object(F.At(F.List(F.Root(glb.Json), "textures"),
                F.Int(F.List(Named(glb, "Layered"), "textures").Select(F.Object).Single(t => F.Text(t, "name") == property), "texture"))), "name");
            Assert.That((ImageOf("_MainTex"), ImageOf("_Main2ndTex")), Is.EqualTo(("Main", "Decal")));
        }

        // Settings the file cannot hold cost only themselves.
        [Test]
        public void ADynamicMaskLeavesOutItsSettingsAlone()
        {
            var dynamicMask = Own(new RenderTexture(4, 4, 0) { name = "Dynamic mask" });
            var loud = Loud("Dynamic"); loud.SetFloat("_AudioLinkUVMode", 3); loud.SetTexture("_AudioLinkMask", dynamicMask);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Dynamic: the AudioLink settings were not written"));
            var glb = Export(loud, Loud("Still"));
            Assert.That(F.List(F.Root(glb.Json), "materials").Count, Is.EqualTo(2));
            Assert.That(F.List(Extension(glb), "materials").Count, Is.EqualTo(1));
            Assert.That(Settings(glb, "Still"), Is.Not.Null);
        }

        // 自動で軽量化する rewrites the file only when it knows every extension in it.
        [Test]
        public void TheLighteningStepsKnowTheExtension()
        {
            foreach (var type in new[] { typeof(VertexDataLightweight), typeof(FallbackImageLightweight) })
                Assert.That((string[])type.GetField("KnownExtensions", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null), Has.Exactly(1).EqualTo(F.AudioLinkExtensionName), type.Name);
            var loud = Loud("Loud"); loud.SetFloat("_AudioLinkUVMode", 3); loud.SetTexture("_AudioLinkMask", Image("Mask", Color.white, true));
            var glb = Export(loud, Lil("Plain"), autoLightweight: true);
            Assert.That(F.Text(MaskImage(glb, "Loud"), "name"), Is.EqualTo("Mask"));
        }
    }
}
