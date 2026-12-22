using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRVlog.AvatarFormats;
using F = VRVlog.LilToon.LilToonFullContract;
using Q = VRVlog.LilToon.LilToonQualityContract;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // モデルの品質: the light tier in VRVLOG_materials_liltoon and the larger
    // copies of what it made smaller in VRVLOG_materials_liltoon_quality.
    public sealed class LilToonQualityTierTests
    {
        // The fixture's triangles have 5 texels per metre per texel. Tiled
        // 0.25, a 2048 source has 2560 texels per metre: the high tier keeps
        // 2048 (half would be under 2400) and the light tier halves it to 1024.
        // An uncompressed 1024 source has 1280: the high tier keeps 1024 and the
        // light tier halves it to 512. Tiled 1, a 2048 source has 10240: the
        // target brings the high tier to 512 (2560), and the light tier is half
        // of that, 256, where 最大 also has 512. A 32 source is never halved,
        // so the file adds nothing.
        [TestCase(2048, .25f, 1024, 2048)]
        [TestCase(1024, .25f, 512, 1024)]
        [TestCase(2048, 1f, 256, 512)]
        [TestCase(32, .25f, 32, 0)]
        public void TheHighTierIsTheTextureAtTheHighLimitAndTheDensityTarget(int source, float tiling, int light, int high)
        {
            NoGraphicsDevice.AllowErrorLogs();
            // What the light tier halves is LightTierCheckTests' subject.
            using var halve = new LightTierCheckTests.HalveEveryCandidate();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = Pattern(source, "Quality main");
            try
            {
                Use(fixture, material, main, tiling);
                var glb = GlbDocument.Read(Export(fixture, true));
                var index = TextureIndex(glb, main.name);
                var record = F.Object(F.At(F.List(F.Root(glb.Json), "textures"), index));
                Assert.That(F.Int(record, "width"), Is.EqualTo(light));
                Assert.That(F.Int(record, "height"), Is.EqualTo(light));
                var used = F.List(glb.Json, "extensionsUsed");
                var required = (Dictionary<string, object>)F.Object(F.Object(glb.Json["asset"])["extras"])[AvatarFormatVersions.RequiredAppVersionsKey];
                if (high == 0)
                {
                    Assert.That(Q.Root(glb.Json), Is.Null, "Nothing was made smaller only by the light tier.");
                    Assert.That(used, Has.No.Member(Q.ExtensionName));
                    Assert.That(required.ContainsKey(Q.ExtensionName), Is.False);
                    return;
                }
                Q.Validate(glb.Json, glb.Binary.Length);
                var quality = Q.Root(glb.Json);
                Assert.That(quality.Keys, Is.EquivalentTo(new[] { "schemaMajor", "schemaMinor", "high" }));
                Assert.That(F.Int(quality, "schemaMajor"), Is.EqualTo(1));
                Assert.That(F.Int(quality, "schemaMinor"), Is.EqualTo(0));
                var entry = F.Object(F.List(quality, "high").Single());
                Assert.That(entry.Keys, Is.EquivalentTo(new[] { "texture", "width", "height", "mips", "chunks" }));
                Assert.That(F.Int(entry, "texture"), Is.EqualTo(index));
                Assert.That(F.Int(entry, "width"), Is.EqualTo(high));
                Assert.That(F.Int(entry, "height"), Is.EqualTo(high));
                // Not resized: the source's own mips, read as the lilToon
                // extension reads a texture; resized: each mip resized from it.
                var resized = high != source;
                var mips = resized ? (int)Math.Log(high, 2) + 1 : main.mipmapCount;
                Assert.That(F.Int(entry, "mips"), Is.EqualTo(mips));
                var chunks = F.List(entry, "chunks").Select(F.Object).ToList();
                Assert.That(chunks.Count, Is.EqualTo(mips));
                for (var mip = 0; mip < chunks.Count; mip++)
                {
                    Assert.That(chunks[mip].Keys, Is.EquivalentTo(new[] { "bufferView", "decodedBytes", "codec" }));
                    Assert.That(F.Text(chunks[mip], "codec"), Is.EqualTo("deflate"));
                    var expected = resized
                        ? LilToonFullTexture.ReadResized(main, Math.Max(1, high >> mip), Math.Max(1, high >> mip), 0, false, main.isDataSRGB, false)
                        : LilToonFullTexture.Read(main, mip, 0, false, main.isDataSRGB, false);
                    Assert.That(F.Int(chunks[mip], "decodedBytes"), Is.EqualTo(expected.Length));
                    Assert.That(Payload(glb, chunks[mip]), Is.EqualTo(expected), "mip " + mip);
                }
                var lilToonViews = F.List(F.Root(glb.Json), "chunks").Select(chunk => F.Int(F.Object(chunk), "bufferView"));
                Assert.That(chunks.Select(chunk => F.Int(chunk, "bufferView")).Intersect(lilToonViews), Is.Empty, "The light tier's chunks hold none of them.");
                Assert.That(used.Count(name => (string)name == Q.ExtensionName), Is.EqualTo(1));
                Assert.That(glb.Json.TryGetValue("extensionsRequired", out var requiredList) && F.List(requiredList).Contains(Q.ExtensionName), Is.False);
                Assert.That(required[Q.ExtensionName], Is.EqualTo(AvatarFormatVersions.RequiredAppVersion(Q.ExtensionName, Q.SchemaMajor)));
            }
            finally
            {
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // Without the high tier the light tier is written alone, still halved.
        [Test]
        public void WithoutTheHighTierTheFileHasNoQualityExtension()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = Pattern(2048, "Quality main");
            try
            {
                Use(fixture, material, main, .25f);
                var glb = GlbDocument.Read(Export(fixture, false));
                Assert.That(F.Int(F.Object(F.At(F.List(F.Root(glb.Json), "textures"), TextureIndex(glb, main.name))), "width"), Is.EqualTo(1024));
                Assert.That(Q.Root(glb.Json), Is.Null);
                Assert.That(F.List(glb.Json, "extensionsUsed"), Has.No.Member(Q.ExtensionName));
            }
            finally
            {
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // A reader of VRVLOG_materials_liltoon alone, an older app or another
        // VRM app, reads the file with both tiers as the light tier alone:
        // without the quality extension and its bufferViews the rest of the
        // file, with every bufferView reference read as its bytes, is the same.
        [Test]
        public void AReaderWithoutTheQualityExtensionReadsTheLightTierAlone()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = Pattern(2048, "Quality main");
            try
            {
                Use(fixture, material, main, .25f);
                var both = Export(fixture, true);
                var light = Export(fixture, false);
                Assert.That(Q.Root(GlbDocument.Read(both).Json), Is.Not.Null);
                Assert.That(both.Length, Is.GreaterThan(light.Length));
                TestContext.WriteLine("light tier alone: " + light.Length + " bytes, both tiers: " + both.Length + " bytes");
                Assert.That(WithoutQuality(both), Is.EqualTo(WithoutQuality(light)));
            }
            finally
            {
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // Validate keeps to the format: optional, one entry per 2D texture,
        // larger than the light one, the right payload sizes and views of its own.
        [Test]
        public void TheCheckRejectsWhatTheFormatForbids()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var halve = new LightTierCheckTests.HalveEveryCandidate();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = Pattern(1024, "Quality main");
            try
            {
                Use(fixture, material, main, .25f);
                var glb = GlbDocument.Read(Export(fixture, true));
                var length = glb.Binary.Length;
                Q.Validate(glb.Json, length);
                void Rejects(string reason, Action<Dictionary<string, object>> change)
                {
                    var json = (Dictionary<string, object>)JsonDom.Parse(JsonDom.Serialize(glb.Json));
                    change(json);
                    Assert.That(() => Q.Validate(json, length), Throws.TypeOf<InvalidDataException>(), reason);
                }
                Dictionary<string, object> Entry(Dictionary<string, object> json) => F.Object(F.List(Q.Root(json), "high")[0]);
                Dictionary<string, object> Light(Dictionary<string, object> json) => F.Object(F.At(F.List(F.Root(json), "textures"), F.Int(Entry(json), "texture")));
                Rejects("required", json => json["extensionsRequired"] = new List<object> { Q.ExtensionName });
                Rejects("not declared", json => F.List(json, "extensionsUsed").Remove(Q.ExtensionName));
                Rejects("another version", json => Q.Root(json)["schemaMajor"] = 2L);
                Rejects("an unknown key", json => Entry(json)["format"] = "rgba32");
                Rejects("twice", json => F.List(Q.Root(json), "high").Add(JsonDom.Parse(JsonDom.Serialize(Entry(json)))));
                Rejects("a cube", json => Light(json)["faces"] = 6L);
                Rejects("not larger", json => { Entry(json)["width"] = Light(json)["width"]; Entry(json)["height"] = Light(json)["height"]; });
                Rejects("smaller on one side", json => Entry(json)["height"] = (long)F.Int(Light(json), "height") - 1);
                Rejects("a chunk short", json => F.List(Entry(json), "chunks").RemoveAt(0));
                Rejects("a wrong size", json => F.Object(F.List(Entry(json), "chunks")[0])["decodedBytes"] = 4L);
                Rejects("a shared view", json => F.Object(F.List(Entry(json), "chunks")[0])["bufferView"] =
                    (long)F.Int(F.Object(F.List(F.Root(json), "chunks")[0]), "bufferView"));
                Rejects("the same view twice", json => F.Object(F.List(Entry(json), "chunks")[1])["bufferView"] =
                    (long)F.Int(F.Object(F.List(Entry(json), "chunks")[0]), "bufferView"));
                Rejects("outside the binary chunk", json => F.Object(F.At(F.List(json, "bufferViews"), F.Int(F.Object(F.List(Entry(json), "chunks")[0]), "bufferView")))["byteOffset"] = (long)length);
                Rejects("empty", json => F.List(Q.Root(json), "high").Clear());
            }
            finally
            {
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // The result list gives the size of the file without the high tier's
        // textures (what a reader of the light tier alone downloads of them)
        // and with them.
        [Test]
        public void TheResultListGivesTheSizeWithoutAndWithTheHighTier()
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = Pattern(2048, "Quality main");
            try
            {
                Use(fixture, material, main, .25f);
                var warnings = new List<string>();
                var both = Export(fixture, true, warnings);
                var glb = GlbDocument.Read(both);
                var views = F.List(glb.Json, "bufferViews");
                var high = F.List(F.Object(F.List(Q.Root(glb.Json), "high").Single()), "chunks")
                    .Sum(chunk => (long)F.Int(F.Object(F.At(views, F.Int(F.Object(chunk), "bufferView"))), "byteLength"));
                Assert.That(high, Is.GreaterThan(0));
                var line = string.Format(System.Globalization.CultureInfo.InvariantCulture, ExportNoteText.QualityTierSizes,
                    TexelDensity.Plan.Megabytes(both.Length - high), TexelDensity.Plan.Megabytes(both.Length));
                Assert.That(warnings, Has.Member(line));
                var lightWarnings = new List<string>();
                Export(fixture, false, lightWarnings);
                Assert.That(lightWarnings.Where(text => text.StartsWith(ExportNoteText.QualityTierSizes.Substring(0, 8), StringComparison.Ordinal)), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // The light tier halves a 2D texture whose shorter side is at least 64
        // when its long side at the 2048 limit is over 1024, or when it is at
        // most 1024, written with 8 bits a component (block-compressed sources
        // too) and not point-filtered; never past the 1024 of the default.
        [TestCase(4096, 4096, TextureFormat.RGBA32, FilterMode.Bilinear, 1024)]
        [TestCase(2048, 2048, TextureFormat.DXT1, FilterMode.Bilinear, 1024)]
        [TestCase(1024, 1024, TextureFormat.DXT1, FilterMode.Bilinear, 512)]
        [TestCase(1024, 1024, TextureFormat.RGBAHalf, FilterMode.Bilinear, 1024)]
        [TestCase(1024, 1024, TextureFormat.RGBA32, FilterMode.Bilinear, 512)]
        [TestCase(1024, 1024, TextureFormat.RGBA32, FilterMode.Point, 1024)]
        [TestCase(1500, 1500, TextureFormat.RGBA32, FilterMode.Bilinear, 750)]
        [TestCase(512, 32, TextureFormat.RGBA32, FilterMode.Bilinear, 512)]
        [TestCase(2048, 32, TextureFormat.RGBA32, FilterMode.Bilinear, 1024)]
        [TestCase(64, 64, TextureFormat.RGBA32, FilterMode.Bilinear, 32)]
        public void TheLightTierStartsFromTheHalvedSize(int width, int height, TextureFormat format, FilterMode filter, int expected)
        {
            var texture = new Texture2D(width, height, format, false) { filterMode = filter };
            try { Assert.That(LilToonFullSnapshot.LightMaximum(texture), Is.EqualTo(expected)); }
            finally { Object.DestroyImmediate(texture); }
        }

        [Test]
        public void TheTextFollowsTheWordingRulesAndExistsInEveryLocale()
        {
            var texts = new[]
            {
                ExperimentalExpressionCaptureWindow.HighQualityTierLabel, ExperimentalExpressionCaptureWindow.HighQualityTierTooltip,
                ExperimentalExpressionCaptureWindow.HighQualityTierUnavailableTooltip,
            };
            var notes = new[] { ExportNoteText.LightTierKept, ExportNoteText.QualityTierSizes };
            foreach (var text in texts.Concat(notes))
                Assert.That(System.Text.RegularExpressions.Regex.IsMatch(text, "[。、！!\n]|ください|できます|\\d \\S"), Is.False, text);
            var guid = AssetDatabase.FindAssets("ExporterLocale_en t:TextAsset").Single();
            var directory = Path.GetDirectoryName(AssetDatabase.GUIDToAssetPath(guid));
            foreach (var locale in new[] { "en", "ko", "zh-Hans", "zh-Hant" })
            {
                var table = File.ReadAllText(Path.Combine(directory, "ExporterLocale_" + locale + ".json"));
                foreach (var text in texts.Concat(notes))
                    Assert.That(table, Does.Contain("{\"source\":\"" + text + "\",\"translated\":\""), locale + ": " + text);
            }
        }

        internal static Texture2D Pattern(int size, string name)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = name };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                    pixels[y * size + x] = new Color32((byte)(x * 7 + y), (byte)(y * 5), (byte)((x ^ y) * 3), 255);
            texture.SetPixels32(pixels);
            texture.Apply(true, false);
            return texture;
        }

        internal static void Use(AttachmentConnectionTests.Fixture fixture, Material material, Texture2D main, float tiling)
        {
            material.SetTexture("_MainTex", main);
            material.SetTextureScale("_MainTex", new Vector2(tiling, tiling));
            foreach (var skin in fixture.Source.GetComponentsInChildren<SkinnedMeshRenderer>()) skin.sharedMaterial = material;
        }

        internal static byte[] Export(AttachmentConnectionTests.Fixture fixture, bool highTier, List<string> warnings = null) =>
            UniVrmOneClickExporter.Export(fixture.Source, "Quality", "Tests", warnings: warnings ?? new List<string>(),
                exporterVersion: "tests", lilToonVersion: "2.3.4", blinkOptions: new BlinkExportOptions { Mode = BlinkExportMode.None },
                autoLightweight: true, highTier: highTier);

        internal static int TextureIndex(GlbDocument glb, string name)
        {
            var textures = F.List(F.Root(glb.Json), "textures").Select(F.Object).ToList();
            return textures.FindIndex(texture => F.Text(texture, "name") == name);
        }

        static byte[] Payload(GlbDocument glb, Dictionary<string, object> chunk)
        {
            var view = F.Object(F.At(F.List(glb.Json, "bufferViews"), F.Int(chunk, "bufferView")));
            using var encoded = new MemoryStream(glb.Binary, view.ContainsKey("byteOffset") ? F.Int(view, "byteOffset") : 0, F.Int(view, "byteLength"));
            using var decoder = new DeflateStream(encoded, CompressionMode.Decompress);
            using var decoded = new MemoryStream(); decoder.CopyTo(decoded);
            return decoded.ToArray();
        }

        // The glTF JSON without the quality extension, its name and its app
        // version, each bufferView reference replaced by the hash of its bytes.
        static string WithoutQuality(byte[] bytes)
        {
            var glb = GlbDocument.Read(bytes);
            var json = glb.Json;
            var views = F.List(json, "bufferViews");
            using var sha = SHA256.Create();
            string Hash(int index)
            {
                var view = F.Object(F.At(views, index));
                return Convert.ToBase64String(sha.ComputeHash(glb.Binary, view.ContainsKey("byteOffset") ? F.Int(view, "byteOffset") : 0, F.Int(view, "byteLength")));
            }
            object Walk(object value)
            {
                if (value is List<object> list) return list.Select(Walk).ToList();
                if (!(value is Dictionary<string, object> map)) return value;
                var copy = new Dictionary<string, object>();
                foreach (var pair in map)
                    copy[pair.Key] = pair.Key == "bufferView" && !(pair.Value is Dictionary<string, object>) ? Hash(F.Integer(pair.Value)) : Walk(pair.Value);
                return copy;
            }
            F.Object(json["extensions"]).Remove(Q.ExtensionName);
            F.List(json, "extensionsUsed").Remove(Q.ExtensionName);
            var extras = F.Object(F.Object(json["asset"])["extras"]);
            if (extras.TryGetValue(AvatarFormatVersions.RequiredAppVersionsKey, out var required)) F.Object(required).Remove(Q.ExtensionName);
            json.Remove("bufferViews");
            json.Remove("buffers");
            return JsonDom.Serialize(Walk(json));
        }
    }
}
