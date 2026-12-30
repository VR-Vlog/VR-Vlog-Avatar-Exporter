using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VRVlog.LilToon;

namespace VRVlog.LilToonExporter
{
    // モデルの品質 (Documentation~/decisions/2026-12-22-light-tier-check.md):
    // the light tier halves textures that 軽量化 最大 kept (LilToonFullSnapshot.LightMaximum).
    // Halving a texture with small letters, thin lines or a mask edge can show,
    // so the avatar is drawn close up with each halved texture at both sizes,
    // and the textures whose halving changes the picture by more than
    // MaximumIncrease keep their 最大 size. The views and the measure are those
    // the light tier was chosen with: six close views of 1080 pixels, and the
    // largest mean CIE76 colour difference of a 64-pixel block against the
    // picture with the textures at full size.
    internal static class LightTierCheck
    {
        // How much the light tier may raise the largest block difference over 最大.
        internal const double MaximumIncrease = 1.5;
        internal const int BlockSize = 64;
        internal const int ViewSize = 1080;
        const float FieldOfView = 20f;

        // Tests replace the judgement; null draws the avatar.
        internal static Func<GameObject, IReadOnlyDictionary<Texture2D, Candidate>, HashSet<Texture2D>> Judge;

        // The sizes a halved texture has at 最大 and in the light tier.
        internal readonly struct Candidate
        {
            internal readonly int MaximumWidth, MaximumHeight, LightWidth, LightHeight;
            internal Candidate(Tuple<int, int> maximum, Tuple<int, int> light)
            {
                MaximumWidth = maximum.Item1; MaximumHeight = maximum.Item2; LightWidth = light.Item1; LightHeight = light.Item2;
            }
        }

        // Marks in plan the textures whose halving shows. A texture the check
        // cannot see keeps its 最大 size: one of a material only an animation
        // sets (unbound, not drawn here), and every one when the avatar cannot
        // be drawn (no graphics device, or the drawing fails) or the textures
        // to judge cannot be listed. The light tier is lighter than 最大 only
        // where the check passed. The note counts the textures the drawing
        // found to change.
        internal static void Apply(GameObject avatar, TexelDensity.Plan plan, ICollection<string> warnings, IEnumerable<Material> unbound = null)
        {
            // A plan that already keeps every texture has nothing to judge.
            if (plan == null || plan.KeepsEveryTextureFromHalving) return;
            Dictionary<Texture2D, Candidate> candidates;
            try
            {
                var renderers = ExportRendererSelection.ExportedMeshRenderers(avatar);
                var unseen = Candidates(Array.Empty<Renderer>(), plan, unbound);
                candidates = Candidates(renderers, plan);
                plan.KeepFromHalving(unseen.Keys);
                foreach (var texture in unseen.Keys) candidates.Remove(texture);
            }
            catch (Exception error) when (!(error is OperationCanceledException))
            {
                // The list of what to judge is incomplete, so no texture is
                // known to be safe to halve.
                Debug.LogException(error);
                plan.KeepEveryTextureFromHalving();
                return;
            }
            if (candidates.Count == 0) return;
            HashSet<Texture2D> kept;
            try
            {
                if (Judge == null && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                {
                    plan.KeepFromHalving(candidates.Keys);
                    return;
                }
                kept = Judge != null ? Judge(avatar, candidates) : Kept(avatar, candidates);
            }
            catch (Exception error) when (!(error is OperationCanceledException))
            {
                Debug.LogException(error);
                plan.KeepFromHalving(candidates.Keys);
                return;
            }
            plan.KeepFromHalving(kept);
            if (kept.Count > 0)
                warnings?.Add(string.Format(CultureInfo.InvariantCulture, ExporterLocalization.T(ExportNoteText.LightTierKept), kept.Count));
        }

        // The lilToon textures the light tier makes smaller than 最大 would,
        // of the renderers' materials and of extra ones.
        internal static Dictionary<Texture2D, Candidate> Candidates(IEnumerable<Renderer> renderers, TexelDensity.Plan plan, IEnumerable<Material> extra = null)
        {
            var materials = renderers.SelectMany(renderer => renderer.sharedMaterials).Concat(extra ?? Array.Empty<Material>())
                .Where(material => material != null && material.shader != null && LilToon234Catalogue.Shaders.ContainsKey(material.shader.name)).Distinct().ToList();
            var masks = LilToonFullSnapshot.DeleteMeshMasks(materials.Select(LilToonFullSnapshot.OutlineMaskReference));
            var result = new Dictionary<Texture2D, Candidate>();
            foreach (var material in materials)
                foreach (var name in material.GetTexturePropertyNames())
                {
                    if (!(material.GetTexture(name) is Texture2D texture) || result.ContainsKey(texture) || masks.Contains(texture)) continue;
                    var maximum = TextureResizePolicy.Size(texture.width, texture.height, plan.Reduced(texture, LilToonMobileProfile.DefaultMaximumTextureSize));
                    var light = TextureResizePolicy.Size(texture.width, texture.height, plan.Reduced(texture, LilToonFullSnapshot.LightMaximum(texture, plan)));
                    if (light.Item1 < maximum.Item1 || light.Item2 < maximum.Item2) result.Add(texture, new Candidate(maximum, light));
                }
            return result;
        }

        // The candidates to keep at 最大: none when the light tier raises the
        // largest block difference of no view by more than MaximumIncrease.
        // Otherwise the textures are kept one at a time, the one whose halving
        // alone shows most first, until the rest pass together.
        // The Editor's texture quality settings (a mipmap limit, mip
        // streaming) would draw the original textures smaller than the
        // resized ones, so they are set to full size while drawing.
        internal static HashSet<Texture2D> Kept(GameObject avatar, IReadOnlyDictionary<Texture2D, Candidate> candidates)
        {
            var mipmapLimit = QualitySettings.globalTextureMipmapLimit;
            var streaming = QualitySettings.streamingMipmapsActive;
            try
            {
                QualitySettings.globalTextureMipmapLimit = 0;
                QualitySettings.streamingMipmapsActive = false;
                using var stage = new Stage(avatar, candidates);
                var kept = new HashSet<Texture2D>();
                if (stage.Increase(kept, null) <= MaximumIncrease) return kept;
                var alone = candidates.Keys.ToDictionary(texture => texture, texture => stage.Increase(null, texture));
                foreach (var texture in alone.OrderByDescending(pair => pair.Value).Select(pair => pair.Key))
                {
                    kept.Add(texture);
                    if (kept.Count == candidates.Count || stage.Increase(kept, null) <= MaximumIncrease) break;
                }
                return kept;
            }
            finally
            {
                QualitySettings.globalTextureMipmapLimit = mipmapLimit;
                QualitySettings.streamingMipmapsActive = streaming;
            }
        }

        // The largest mean colour difference of a size × size block, over the
        // blocks inside the picture.
        internal static double LargestBlockDifference(float[] lab, float[] reference, int width, int height, int size = BlockSize)
        {
            if (width < size || height < size) size = Math.Min(width, height);
            var sums = new double[(width + 1) * (height + 1)];
            for (var y = 0; y < height; y++)
            {
                double row = 0;
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 3;
                    double l = lab[i] - reference[i], a = lab[i + 1] - reference[i + 1], b = lab[i + 2] - reference[i + 2];
                    row += Math.Sqrt(l * l + a * a + b * b);
                    sums[(y + 1) * (width + 1) + x + 1] = sums[y * (width + 1) + x + 1] + row;
                }
            }
            double largest = 0;
            for (var y = size; y <= height; y++)
                for (var x = size; x <= width; x++)
                {
                    var sum = sums[y * (width + 1) + x] - sums[(y - size) * (width + 1) + x] - sums[y * (width + 1) + x - size] + sums[(y - size) * (width + 1) + x - size];
                    if (sum > largest) largest = sum;
                }
            return largest / ((double)size * size);
        }

        static float[] linear;

        // CIELAB (D65) of 8-bit sRGB pixels.
        internal static float[] Lab(Color32[] pixels)
        {
            linear ??= Enumerable.Range(0, 256).Select(v => v / 255.0).Select(c => (float)(c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4))).ToArray();
            var result = new float[pixels.Length * 3];
            static double F(double t) => t > .008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
            for (var i = 0; i < pixels.Length; i++)
            {
                double r = linear[pixels[i].r], g = linear[pixels[i].g], b = linear[pixels[i].b];
                var fx = F((.4124 * r + .3576 * g + .1805 * b) / .9505);
                var fy = F(.2126 * r + .7152 * g + .0722 * b);
                var fz = F((.0193 * r + .1192 * g + .9505 * b) / 1.089);
                result[i * 3] = (float)(116 * fy - 16);
                result[i * 3 + 1] = (float)(500 * (fx - fy));
                result[i * 3 + 2] = (float)(200 * (fy - fz));
            }
            return result;
        }

        // The six close views of the light tier's evaluation, from the head,
        // chest, hips, right hand and right foot of a humanoid; the front and
        // the back of the whole bounds otherwise.
        internal static List<(Vector3 Position, Vector3 Target)> Views(GameObject avatar, Bounds bounds)
        {
            var views = new List<(Vector3, Vector3)>();
            var root = avatar.transform;
            var animator = avatar.GetComponent<Animator>();
            var human = animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            var head = human ? HumanoidBones.Resolve(animator, HumanBodyBones.Head) : null;
            if (head == null)
            {
                var distance = bounds.extents.magnitude / Mathf.Tan(FieldOfView * .5f * Mathf.Deg2Rad) + bounds.extents.z;
                views.Add((bounds.center + root.forward * distance, bounds.center));
                views.Add((bounds.center - root.forward * distance, bounds.center));
                return views;
            }
            var up = root.up;
            var height = Mathf.Max(.3f, Vector3.Dot(head.position - root.position, up) + .12f);
            var scale = height / 1.3f;
            Vector3 Bone(HumanBodyBones bone, Vector3 fallback) => HumanoidBones.Resolve(animator, bone) is Transform found ? found.position : fallback;
            void Near(Vector3 at, Vector3 from, float width)
            {
                var distance = width * scale * .5f / Mathf.Tan(FieldOfView * .5f * Mathf.Deg2Rad);
                views.Add((at + root.rotation * from.normalized * distance, at));
            }
            var face = head.position + up * .06f * scale;
            var chest = Bone(HumanBodyBones.Chest, head.position - up * .25f * scale);
            var hips = Bone(HumanBodyBones.Hips, root.position + (head.position - root.position) * .55f);
            var hand = Bone(HumanBodyBones.RightHand, chest);
            hand += (hand - Bone(HumanBodyBones.RightLowerArm, hand)) * .35f;
            var foot = Bone(HumanBodyBones.RightFoot, root.position);
            Near(face - up * .01f * scale, Vector3.forward, .24f);
            Near(face + up * .04f * scale, new Vector3(.4f, .25f, -1f), .4f);
            Near(chest, Vector3.forward, .34f);
            Near(hips, Vector3.forward, .45f);
            Near(hand, new Vector3(0, .3f, 1f), .28f);
            Near(foot + up * .05f * scale, new Vector3(.4f, .3f, 1f), .4f);
            return views;
        }

        // A copy of what the avatar shows, in a preview scene with the lights of
        // the exporter's previews, whose halved textures can be swapped.
        sealed class Stage : IDisposable
        {
            readonly PreviewRenderUtility preview = new PreviewRenderUtility();
            readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
            readonly List<(Material Copy, string Property, Texture2D Source)> slots = new List<(Material, string, Texture2D)>();
            readonly Dictionary<Texture2D, (Texture Maximum, Texture Light)> sizes = new Dictionary<Texture2D, (Texture, Texture)>();
            readonly List<(Vector3 Position, Vector3 Target)> views;
            readonly List<float[]> references = new List<float[]>();
            readonly List<double> baselines = new List<double>();
            readonly RenderTexture target;
            readonly Texture2D readback;

            internal Stage(GameObject avatar, IReadOnlyDictionary<Texture2D, Candidate> candidates)
            {
                try
                {
                    var root = new GameObject("Light tier check") { hideFlags = HideFlags.HideAndDontSave };
                    owned.Add(root);
                    var copies = new Dictionary<Material, Material>();
                    var drawn = new List<Bounds>();
                    foreach (var renderer in ExportRendererSelection.ExportedMeshRenderers(avatar))
                    {
                        if (!Shown(renderer, avatar.transform)) continue;
                        Mesh mesh;
                        if (renderer is SkinnedMeshRenderer skin)
                        {
                            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                            owned.Add(mesh);
                            skin.BakeMesh(mesh, true);
                        }
                        else mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                        var proxy = new GameObject(renderer.name) { hideFlags = HideFlags.HideAndDontSave };
                        proxy.transform.SetParent(root.transform, false);
                        proxy.transform.SetPositionAndRotation(renderer.transform.position, renderer.transform.rotation);
                        proxy.transform.localScale = renderer.transform.lossyScale;
                        proxy.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var drawer = proxy.AddComponent<MeshRenderer>();
                        drawer.sharedMaterials = renderer.sharedMaterials.Select(material => Copy(material, copies, candidates)).ToArray();
                        drawn.Add(renderer.bounds);
                    }
                    var bounds = drawn.Count > 0 ? drawn[0] : new Bounds(avatar.transform.position, Vector3.one);
                    foreach (var b in drawn.Skip(1)) bounds.Encapsulate(b);
                    views = Views(avatar, bounds);
                    preview.AddSingleGO(root);
                    PreviewRendering.Apply(preview);
                    preview.camera.fieldOfView = FieldOfView;
                    preview.camera.farClipPlane = Mathf.Max(100, bounds.extents.magnitude * 20);
                    target = new RenderTexture(ViewSize, ViewSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave };
                    readback = new Texture2D(ViewSize, ViewSize, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                    foreach (var pair in candidates)
                        sizes.Add(pair.Key, (Resized(pair.Key, pair.Value.MaximumWidth, pair.Value.MaximumHeight), Resized(pair.Key, pair.Value.LightWidth, pair.Value.LightHeight)));
                    Set(null, null, light: false, original: true);
                    for (var v = 0; v < views.Count; v++) references.Add(Lab(Draw(v)));
                    Set(null, null, light: false);
                    for (var v = 0; v < views.Count; v++) baselines.Add(LargestBlockDifference(Lab(Draw(v)), references[v], ViewSize, ViewSize));
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            // The largest rise of a view's block difference over 最大: every
            // candidate halved except kept, or only alone halved.
            internal double Increase(ISet<Texture2D> kept, Texture2D alone)
            {
                Set(kept, alone, light: true);
                double largest = double.NegativeInfinity;
                for (var v = 0; v < views.Count; v++)
                    largest = Math.Max(largest, LargestBlockDifference(Lab(Draw(v)), references[v], ViewSize, ViewSize) - baselines[v]);
                return largest;
            }

            void Set(ISet<Texture2D> kept, Texture2D alone, bool light, bool original = false)
            {
                foreach (var (copy, property, source) in slots)
                {
                    var halved = light && (alone != null ? source == alone : kept == null || !kept.Contains(source));
                    copy.SetTexture(property, original ? source : halved ? sizes[source].Light : sizes[source].Maximum);
                }
            }

            Color32[] Draw(int view)
            {
                var (position, at) = views[view];
                var camera = preview.camera;
                camera.transform.position = position;
                camera.transform.LookAt(at, Vector3.up);
                camera.aspect = 1;
                camera.targetTexture = target;
                var active = RenderTexture.active;
                Unsupported.SetOverrideLightingSettings(camera.scene);
                try
                {
                    RenderSettings.ambientMode = AmbientMode.Flat;
                    RenderSettings.ambientLight = preview.ambientColor;
                    preview.Render(false, false);
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0, 0, ViewSize, ViewSize), 0, 0, false);
                }
                finally
                {
                    Unsupported.RestoreOverrideLightingSettings();
                    RenderTexture.active = active;
                    camera.targetTexture = null;
                }
                return readback.GetPixels32();
            }

            Material Copy(Material material, Dictionary<Material, Material> copies, IReadOnlyDictionary<Texture2D, Candidate> candidates)
            {
                if (material == null) return null;
                if (copies.TryGetValue(material, out var copy)) return copy;
                copy = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
                owned.Add(copy);
                copies.Add(material, copy);
                foreach (var name in copy.GetTexturePropertyNames())
                    if (copy.GetTexture(name) is Texture2D texture && candidates.ContainsKey(texture)) slots.Add((copy, name, texture));
                return copy;
            }

            // source at width × height, made by halving it on the GPU (each
            // halving averages 2 × 2 texels) and one last bilinear step, with
            // mips like an imported texture.
            Texture Resized(Texture2D source, int width, int height)
            {
                var srgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
                var format = GraphicsFormatUtility.IsHalfFormat(source.graphicsFormat) || GraphicsFormatUtility.IsIEEE754Format(source.graphicsFormat) ||
                    source.graphicsFormat == GraphicsFormat.RGB_BC6H_UFloat || source.graphicsFormat == GraphicsFormat.RGB_BC6H_SFloat
                    ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
                var readWrite = srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
                Texture from = source;
                RenderTexture step = null;
                int w = source.width, h = source.height;
                while (w / 2 >= width && h / 2 >= height && (w > width || h > height))
                {
                    w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
                    var next = RenderTexture.GetTemporary(w, h, 0, format, readWrite);
                    next.filterMode = FilterMode.Bilinear;
                    Graphics.Blit(from, next);
                    if (step != null) RenderTexture.ReleaseTemporary(step);
                    from = step = next;
                }
                var mips = source.mipmapCount > 1;
                var result = new RenderTexture(width, height, 0, format, readWrite)
                {
                    useMipMap = mips, autoGenerateMips = false, filterMode = source.filterMode, anisoLevel = source.anisoLevel,
                    wrapModeU = source.wrapModeU, wrapModeV = source.wrapModeV, mipMapBias = source.mipMapBias, hideFlags = HideFlags.HideAndDontSave,
                };
                owned.Add(result);
                Graphics.Blit(from, result);
                if (step != null) RenderTexture.ReleaseTemporary(step);
                if (mips) result.GenerateMips();
                return result;
            }

            // Whether the app shows the renderer: enabled, with every object up
            // to the avatar's root active.
            static bool Shown(Renderer renderer, Transform root)
            {
                if (!renderer.enabled) return false;
                for (var t = renderer.transform; t != null && t != root; t = t.parent)
                    if (!t.gameObject.activeSelf) return false;
                return true;
            }

            public void Dispose()
            {
                preview.Cleanup();
                if (target != null) UnityEngine.Object.DestroyImmediate(target);
                if (readback != null) UnityEngine.Object.DestroyImmediate(readback);
                foreach (var item in owned)
                    if (item != null) UnityEngine.Object.DestroyImmediate(item);
                owned.Clear();
            }
        }
    }
}
