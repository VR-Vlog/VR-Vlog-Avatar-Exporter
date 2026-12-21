using System;
using System.Collections.Generic;
using System.IO;
using F = VRVlog.LilToon.LilToonFullContract;

namespace VRVlog.LilToon
{
    // Shared by the exporter and player through VRVlog.AvatarFormats.
    // The high quality tier of the textures of VRVLOG_materials_liltoon. The
    // materials of that extension reference the light tier; this extension
    // holds a larger copy of some of its 2D textures, which a player that
    // chose high quality loads instead. A texture is listed only when its
    // high quality copy is larger than the one VRVLOG_materials_liltoon holds.
    // Its chunks are not in VRVLOG_materials_liltoon's chunks, so a player
    // that does not know this extension reads and budgets the light tier as before.
    public static class LilToonQualityContract
    {
        public const string ExtensionName = "VRVLOG_materials_liltoon_quality";
        public const int SchemaMajor = 1;
        public const int SchemaMinor = 0;

        public static Dictionary<string, object> Root(Dictionary<string, object> gltf)
        {
            if (!gltf.TryGetValue("extensions", out var raw) || !(raw is Dictionary<string, object> ext) || !ext.TryGetValue(ExtensionName, out raw)) return null;
            return F.Object(raw);
        }

        // { schemaMajor, schemaMinor, high: [{ texture, width, height, mips, chunks }] }.
        // texture indexes VRVLOG_materials_liltoon's textures, once each, and
        // only a 2D one (faces 1). The copy takes format, srgb, normal,
        // sampling and wrap from that texture. width and height are at least
        // the texture's and one of them is larger; mips and chunks (mip 0
        // first, each the deflated pixels of one mip, decodedBytes = width *
        // height * bytes per pixel of the format) mean what they mean there.
        // Each chunk has its own bufferView of buffer 0 inside the binary
        // chunk, which nothing else in the file names.
        public static void Validate(Dictionary<string, object> gltf, int binaryLength, long decodedByteBudget = long.MaxValue)
        {
            var root = Root(gltf) ?? throw new InvalidDataException("Missing lilToon quality extension.");
            F.Keys(root, "schemaMajor", "schemaMinor", "high");
            if (F.Int(root, "schemaMajor") != SchemaMajor || F.Int(root, "schemaMinor") != SchemaMinor) Fail("Unsupported lilToon quality version; update the app/exporter.");
            if (!F.List(gltf, "extensionsUsed").Contains(ExtensionName) || gltf.TryGetValue("extensionsRequired", out var required) && F.List(required).Contains(ExtensionName))
                Fail("The lilToon quality extension must be declared and optional.");
            var full = F.Root(gltf) ?? throw new InvalidDataException("The lilToon quality extension needs the full lilToon extension.");
            var textures = F.List(full, "textures");
            var views = F.List(gltf, "bufferViews");
            var high = F.List(root, "high");
            if (high.Count == 0) Fail("Empty lilToon quality extension.");
            var seenTextures = new HashSet<int>();
            var ownViews = new HashSet<int>();
            long decodedBytes = 0;
            foreach (var raw in high)
            {
                var entry = F.Object(raw);
                F.Keys(entry, "texture", "width", "height", "mips", "chunks");
                var id = F.Int(entry, "texture");
                if (!seenTextures.Add(id)) Fail("Duplicate high quality texture.");
                var texture = F.Object(F.At(textures, id));
                if (F.Int(texture, "faces") != 1) Fail("A high quality texture must be 2D.");
                var width = F.Int(entry, "width"); var height = F.Int(entry, "height"); var mips = F.Int(entry, "mips");
                var lightWidth = F.Int(texture, "width"); var lightHeight = F.Int(texture, "height");
                if (width < lightWidth || height < lightHeight || width == lightWidth && height == lightHeight) Fail("A high quality texture must be larger than its light one.");
                var maxMips = 1; for (var size = Math.Max(width, height); size > 1; size >>= 1) maxMips++;
                if (mips < 1 || mips > maxMips) Fail("Invalid mip count.");
                var format = F.Text(texture, "format");
                var pixelBytes = format == "rgba32" ? 4 : format == "rgbaHalf" ? 8 : format == "rgbaFloat" ? 16 : 0;
                if (pixelBytes == 0) Fail("Unsupported pixel format.");
                var chunks = F.List(entry, "chunks");
                if (chunks.Count != mips) Fail("Texture payload count does not match its mip chain.");
                for (var mip = 0; mip < mips; mip++)
                {
                    var chunk = F.Object(chunks[mip]);
                    F.Keys(chunk, "bufferView", "decodedBytes", "codec");
                    if (F.Text(chunk, "codec") != "deflate") Fail("Invalid binary payload.");
                    var expected = checked((long)Math.Max(1, width >> mip) * Math.Max(1, height >> mip) * pixelBytes);
                    if (expected != F.Int(chunk, "decodedBytes")) Fail("Texture payload size does not match its dimensions.");
                    decodedBytes = checked(decodedBytes + expected);
                    if (decodedBytes > decodedByteBudget) throw new OutOfMemoryException("The aggregate decoded high quality payload exceeds the device memory budget.");
                    var viewId = F.Int(chunk, "bufferView");
                    if (!ownViews.Add(viewId)) Fail("A high quality payload shares its bufferView.");
                    var view = F.Object(F.At(views, viewId));
                    if (F.Int(view, "buffer") != 0) Fail("External buffers are not allowed.");
                    var offset = view.ContainsKey("byteOffset") ? F.Int(view, "byteOffset") : 0;
                    var length = F.Int(view, "byteLength");
                    if (offset < 0 || length <= 0 || (long)offset + length > binaryLength) Fail("Binary payload is outside the GLB.");
                }
            }
            // The views are this extension's alone.
            var others = new HashSet<int>();
            foreach (var pair in gltf)
                if (pair.Key != "bufferViews") CollectViews(pair.Key == "extensions" ? WithoutSelf(pair.Value) : pair.Value, others);
            if (others.Overlaps(ownViews)) Fail("A high quality bufferView is also used elsewhere.");
        }

        static object WithoutSelf(object extensions)
        {
            if (!(extensions is Dictionary<string, object> map) || !map.ContainsKey(ExtensionName)) return extensions;
            var copy = new Dictionary<string, object>(map);
            copy.Remove(ExtensionName);
            return copy;
        }

        // Every value of a "bufferView" key.
        static void CollectViews(object value, ISet<int> views)
        {
            if (value is List<object> list) { foreach (var item in list) CollectViews(item, views); return; }
            if (!(value is Dictionary<string, object> map)) return;
            foreach (var pair in map)
            {
                if (pair.Key == "bufferView" && (pair.Value is long || pair.Value is int || pair.Value is double)) views.Add(F.Integer(pair.Value));
                else CollectViews(pair.Value, views);
            }
        }

        static void Fail(string message) => throw new InvalidDataException(message);
    }
}
