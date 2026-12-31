using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using UnityEngine;
using F = VRVlog.LilToon.LilToonFullContract;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // モデルの品質: the light tier keeps a texture at its 最大 size when
    // halving it changes the close views of the avatar.
    public sealed class LightTierCheckTests
    {
        // Lets the light tier halve every texture it can, for tests of what
        // the halving writes.
        internal sealed class HalveEveryCandidate : IDisposable
        {
            readonly Func<GameObject, IReadOnlyDictionary<Texture2D, LightTierCheck.Candidate>, HashSet<Texture2D>> previous = LightTierCheck.Judge;
            internal HalveEveryCandidate() { LightTierCheck.Judge = (avatar, candidates) => new HashSet<Texture2D>(); }
            public void Dispose() => LightTierCheck.Judge = previous;
        }

        // Keeps every texture at its 最大 size, for tests of 最大 itself.
        internal sealed class KeepEveryCandidate : IDisposable
        {
            readonly Func<GameObject, IReadOnlyDictionary<Texture2D, LightTierCheck.Candidate>, HashSet<Texture2D>> previous = LightTierCheck.Judge;
            internal KeepEveryCandidate() { LightTierCheck.Judge = (avatar, candidates) => new HashSet<Texture2D>(candidates.Keys); }
            public void Dispose() => LightTierCheck.Judge = previous;
        }

        // A white block of 64 × 64 with L 10 against a black picture: its
        // mean is the largest; a block half over it has half.
        [Test]
        public void TheLargestBlockDifferenceIsTheMeanOfTheMostChangedBlock()
        {
            const int width = 160, height = 128;
            var reference = new float[width * height * 3];
            var changed = new float[width * height * 3];
            for (var y = 20; y < 84; y++)
                for (var x = 30; x < 94; x++) changed[(y * width + x) * 3] = 10;
            Assert.That(LightTierCheck.LargestBlockDifference(changed, reference, width, height), Is.EqualTo(10).Within(1e-6));
            Assert.That(LightTierCheck.LargestBlockDifference(changed, reference, width, height, 128), Is.EqualTo(10 * 64 * 64 / (128.0 * 128)).Within(1e-6));
            Assert.That(LightTierCheck.LargestBlockDifference(reference, reference, width, height), Is.EqualTo(0));
        }

        [Test]
        public void LabMatchesTheReferenceValues()
        {
            var lab = LightTierCheck.Lab(new[] { new Color32(255, 255, 255, 255), new Color32(0, 0, 0, 255), new Color32(255, 0, 0, 255) });
            Assert.That(lab[0], Is.EqualTo(100).Within(.05));
            Assert.That(lab[1], Is.EqualTo(0).Within(.05));
            Assert.That(lab[2], Is.EqualTo(0).Within(.05));
            Assert.That(lab.Skip(3).Take(3), Is.All.EqualTo(0).Within(1e-3));
            Assert.That(lab[6], Is.EqualTo(53.24).Within(.05));
            Assert.That(lab[7], Is.EqualTo(80.09).Within(.1));
            Assert.That(lab[8], Is.EqualTo(67.20).Within(.1));
        }

        // The candidates are the lilToon textures the light tier makes smaller
        // than 最大: an 8-bit 512 (halved), not a Half one, a 2048 one (最大
        // already has 1024) or one of another shader.
        [Test]
        public void TheCandidatesAreWhatTheLightTierMakesSmaller()
        {
            var plain = Texture(512, TextureFormat.RGBA32, "Light tier plain");
            var hdr = Texture(512, TextureFormat.RGBAHalf, "Light tier half");
            var large = Texture(2048, TextureFormat.RGBA32, "Light tier large");
            var other = Texture(512, TextureFormat.RGBA32, "Light tier other shader");
            var lilToon = new Material(Shader.Find("lilToon"));
            var standard = new Material(Shader.Find("Standard"));
            var root = new GameObject("Light tier candidates");
            try
            {
                lilToon.SetTexture("_MainTex", plain);
                lilToon.SetTexture("_ShadowColorTex", hdr);
                lilToon.SetTexture("_EmissionMap", large);
                standard.SetTexture("_MainTex", other);
                var renderer = root.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = new[] { lilToon, standard };
                var candidates = LightTierCheck.Candidates(new Renderer[] { renderer }, new TexelDensity.Plan(null));
                Assert.That(candidates.Keys, Is.EquivalentTo(new[] { plain }));
                var sizes = candidates[plain];
                Assert.That((sizes.MaximumWidth, sizes.MaximumHeight, sizes.LightWidth, sizes.LightHeight), Is.EqualTo((512, 512, 256, 256)));
            }
            finally
            {
                Object.DestroyImmediate(root);
                foreach (var item in new Object[] { plain, hdr, large, other, lilToon, standard }) Object.DestroyImmediate(item);
            }
        }

        // Halving one-texel stripes on a quad filling the view greys them out:
        // the texture keeps its size. A smooth gradient looks the same halved.
        [TestCase(true)]
        [TestCase(false)]
        public void OnlyATextureWhoseHalvingShowsIsKept(bool stripes)
        {
            NoGraphicsDevice.IgnorePixelChecks();
            var texture = new Texture2D(512, 512, TextureFormat.RGBA32, true) { name = "Light tier check" };
            var pixels = new Color32[512 * 512];
            for (var y = 0; y < 512; y++)
                for (var x = 0; x < 512; x++)
                {
                    var value = stripes ? (byte)(x % 2 == 0 ? 0 : 255) : (byte)(x / 2);
                    pixels[y * 512 + x] = new Color32(value, value, value, 255);
                }
            texture.SetPixels32(pixels);
            texture.Apply(true, false);
            var material = new Material(Shader.Find("lilToon"));
            material.SetTexture("_MainTex", texture);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            try
            {
                quad.GetComponent<MeshRenderer>().sharedMaterial = material;
                var candidates = LightTierCheck.Candidates(new Renderer[] { quad.GetComponent<MeshRenderer>() }, new TexelDensity.Plan(null));
                Assert.That(candidates.Keys, Is.EquivalentTo(new[] { texture }));
                var kept = LightTierCheck.Kept(quad, candidates);
                Assert.That(kept, stripes ? (IResolveConstraint)Is.EquivalentTo(new[] { texture }) : Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(quad);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(texture);
            }
        }

        // A texture the check keeps is written at the 最大 size, and the file
        // has no larger copy of it. A check that fails keeps every candidate
        // without the note.
        [TestCase(false)]
        [TestCase(true)]
        public void AKeptTextureIsWrittenAtTheMaximumSize(bool failing)
        {
            NoGraphicsDevice.AllowErrorLogs();
            using var fixture = new AttachmentConnectionTests.Fixture();
            var material = new Material(Shader.Find("lilToon")) { name = "Quality material" };
            var main = LilToonQualityTierTests.Pattern(1024, "Quality main");
            var previous = LightTierCheck.Judge;
            try
            {
                LilToonQualityTierTests.Use(fixture, material, main, .25f);
                LightTierCheck.Judge = (avatar, candidates) =>
                {
                    Assert.That(candidates.Keys, Is.EquivalentTo(new[] { main }));
                    if (failing) throw new InvalidOperationException("The check failed.");
                    return new HashSet<Texture2D>(candidates.Keys);
                };
                if (failing) UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("The check failed"));
                var warnings = new List<string>();
                var glb = GlbDocument.Read(LilToonQualityTierTests.Export(fixture, true, warnings));
                var record = F.Object(F.At(F.List(F.Root(glb.Json), "textures"), LilToonQualityTierTests.TextureIndex(glb, main.name)));
                Assert.That((F.Int(record, "width"), F.Int(record, "height")), Is.EqualTo((1024, 1024)));
                Assert.That(VRVlog.LilToon.LilToonQualityContract.Root(glb.Json), Is.Null);
                // The note counts only what the drawing found to change.
                var note = string.Format(System.Globalization.CultureInfo.InvariantCulture, ExportNoteText.LightTierKept, 1);
                Assert.That(warnings, failing ? (IResolveConstraint)Has.No.Member(note) : Has.Member(note));
            }
            finally
            {
                LightTierCheck.Judge = previous;
                Object.DestroyImmediate(main);
                Object.DestroyImmediate(material);
            }
        }

        // Throws on the nth look-up of a texture's measured density, once armed.
        sealed class FailingLookUp : IEqualityComparer<Texture>
        {
            readonly int failAt;
            int calls;
            internal bool Armed;
            internal FailingLookUp(int failAt) { this.failAt = failAt; }
            public bool Equals(Texture a, Texture b) => a == b;
            public int GetHashCode(Texture texture)
            {
                if (Armed && ++calls == failAt) throw new InvalidOperationException("The listing failed.");
                return texture.GetHashCode();
            }
        }

        // The list of textures to judge fails part way (here at the second
        // texture of the avatar): the export goes on, the judgement is not
        // asked, and every texture, listed or not, keeps its 最大 size and is
        // not counted in the note. A plan marked like that before the check
        // (the animation's materials could not be listed) is not judged either.
        [Test]
        public void AFailingListOfCandidatesKeepsEveryTextureAtTheMaximumSize()
        {
            var listed = Texture(512, TextureFormat.RGBA32, "Light tier listed");
            var unlisted = Texture(512, TextureFormat.RGBA32, "Light tier unlisted");
            var measured = Texture(512, TextureFormat.RGBA32, "Light tier measured");
            var material = new Material(Shader.Find("lilToon"));
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var previous = LightTierCheck.Judge;
            try
            {
                material.SetTexture("_MainTex", listed);
                material.SetTexture("_ShadowColorTex", unlisted);
                quad.GetComponent<MeshRenderer>().sharedMaterial = material;
                // Three look-ups of the density make one texture (the 最大
                // size, the high tier's inside the light tier's, and the light
                // tier's), so the fourth is the second texture's. The measured
                // texture keeps the dictionary from being empty, which would
                // skip the comparer.
                var lookUp = new FailingLookUp(4);
                var plan = new TexelDensity.Plan(new Dictionary<Texture, double>(lookUp) { { measured, 1 } });
                lookUp.Armed = true;
                var judged = false;
                LightTierCheck.Judge = (avatar, candidates) => { judged = true; return new HashSet<Texture2D>(); };
                UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("The listing failed"));
                var warnings = new List<string>();
                Assert.DoesNotThrow(() => LightTierCheck.Apply(quad, plan, warnings));
                Assert.That(judged, Is.False);
                Assert.That(plan.KeepsFromHalving(listed), Is.True);
                Assert.That(plan.KeepsFromHalving(unlisted), Is.True);
                Assert.That(plan.KeepsFromHalving(measured), Is.True);
                Assert.That(warnings, Is.Empty);
                // The listing works now, but the plan is already marked.
                LightTierCheck.Apply(quad, plan, warnings);
                Assert.That(judged, Is.False);
            }
            finally
            {
                LightTierCheck.Judge = previous;
                Object.DestroyImmediate(quad);
                foreach (var item in new Object[] { listed, unlisted, measured, material }) Object.DestroyImmediate(item);
            }
        }

        // A material only an animation sets is not drawn by the check: its
        // textures keep their 最大 size without being judged, and the note
        // does not count them.
        [Test]
        public void ATextureOfAMaterialOnlyAnAnimationSetsIsKeptUnjudged()
        {
            var shown = Texture(512, TextureFormat.RGBA32, "Light tier shown");
            var swapped = Texture(512, TextureFormat.RGBA32, "Light tier swapped");
            var drawn = new Material(Shader.Find("lilToon"));
            var unbound = new Material(Shader.Find("lilToon"));
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var previous = LightTierCheck.Judge;
            try
            {
                drawn.SetTexture("_MainTex", shown);
                unbound.SetTexture("_MainTex", swapped);
                quad.GetComponent<MeshRenderer>().sharedMaterial = drawn;
                IReadOnlyDictionary<Texture2D, LightTierCheck.Candidate> judged = null;
                LightTierCheck.Judge = (avatar, candidates) => { judged = candidates; return new HashSet<Texture2D>(); };
                var plan = new TexelDensity.Plan(null);
                var warnings = new List<string>();
                LightTierCheck.Apply(quad, plan, warnings, new[] { unbound });
                Assert.That(judged?.Keys, Is.EquivalentTo(new[] { shown }));
                Assert.That(plan.KeepsFromHalving(swapped), Is.True);
                Assert.That(plan.KeepsFromHalving(shown), Is.False);
                Assert.That(warnings, Is.Empty);
            }
            finally
            {
                LightTierCheck.Judge = previous;
                Object.DestroyImmediate(quad);
                foreach (var item in new Object[] { shown, swapped, drawn, unbound }) Object.DestroyImmediate(item);
            }
        }

        static Texture2D Texture(int size, TextureFormat format, string name)
        {
            return new Texture2D(size, size, format, true) { name = name };
        }
    }
}
