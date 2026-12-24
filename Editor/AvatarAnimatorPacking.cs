using System;
using System.Collections.Generic;
using System.IO;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarFormats;

namespace VRVlog.LilToonExporter
{
    // VRVLOG_avatar_animator schema 2 in a GLB: the document (what
    // AvatarAnimatorData.Write returns) in the binary chunk, compressed with
    // AvatarAnimatorData.Pack, and the extension naming its bufferView. The
    // document's clips are most of it and compress well, and the JSON chunk,
    // which the app parses before it shows anything, stays small.
    internal static class AvatarAnimatorPacking
    {
        // Appends the packed document as a new bufferView and places the
        // extension naming it. The uncompressed document is checked by the
        // caller against its own limit.
        internal static void Place(GlbDocument document, Dictionary<string, object> written)
        {
            var packed = AvatarAnimatorData.Pack(JsonDom.Serialize(written));
            var offset = document.AppendBinaryBatch(new[] { packed })[0];
            if (!document.Json.TryGetValue("bufferViews", out var rawViews)) document.Json["bufferViews"] = rawViews = new List<object>();
            var views = (List<object>)rawViews;
            views.Add(new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = (long)offset, ["byteLength"] = (long)packed.Length });
            document.PlaceExtension(AvatarAnimatorData.Extension, AvatarAnimatorData.Packed(views.Count - 1));
        }

        // The document as AvatarAnimatorData.Read takes it: a packed one
        // unpacked, one written in the JSON as it is; null without the extension.
        internal static object Document(GlbDocument document)
        {
            var extensions = document.Find("extensions");
            if (extensions == null || !extensions.TryGetValue(AvatarAnimatorData.Extension, out var value)) return null;
            if (!AvatarAnimatorData.IsPacked(value)) return value;
            var (offset, length) = AvatarAnimatorData.BufferViewRange(document.Json, AvatarAnimatorData.PackedView(value));
            if ((long)offset + length > document.Binary.Length) throw new InvalidDataException("The packed " + AvatarAnimatorData.Extension + " is outside the binary chunk.");
            var packed = new byte[length];
            Buffer.BlockCopy(document.Binary, offset, packed, 0, length);
            return JsonDom.Parse(AvatarAnimatorData.Unpack(packed));
        }

        // Removes the extension and its name in extensionsUsed, and the
        // bufferView of a packed one with its bytes; whether anything went.
        // AvatarAnimatorSemantics and the requirement
        // AvatarRequirements.FxReference go with it, so that no file has the
        // mark or the requirement without the animator they are about.
        internal static bool Remove(GlbDocument document)
        {
            object value = null;
            var extensions = document.Find("extensions");
            var removed = extensions != null && extensions.TryGetValue(AvatarAnimatorData.Extension, out value) && extensions.Remove(AvatarAnimatorData.Extension);
            removed |= extensions != null && extensions.Remove(AvatarAnimatorSemantics.Extension);
            if (document.Json.TryGetValue("extensionsUsed", out var used) && used is List<object> names)
            {
                removed |= names.Remove(AvatarAnimatorData.Extension);
                removed |= names.Remove(AvatarAnimatorSemantics.Extension);
            }
            removed |= Unrequire(document, AvatarRequirements.FxReference);
            if (value != null && AvatarAnimatorData.IsPacked(value)) DropView(document, AvatarAnimatorData.PackedView(value));
            return removed;
        }

        // Adds a feature to VRVLOG_requirements, placing the extension when
        // the file has none and keeping the features already listed.
        internal static void Require(GlbDocument document, string feature)
        {
            var extensions = document.Find("extensions");
            var features = extensions != null && extensions.TryGetValue(AvatarRequirements.Extension, out var existing)
                ? AvatarRequirements.Read(existing) : new List<string>();
            if (!features.Contains(feature)) features.Add(feature);
            document.PlaceExtension(AvatarRequirements.Extension, AvatarRequirements.Write(features));
        }

        // Takes a feature out of VRVLOG_requirements, rewriting the others;
        // the extension and its name in extensionsUsed go when no feature is
        // left, or when it is not what AvatarRequirements.Read takes (this
        // exporter writes none such). Whether anything went.
        static bool Unrequire(GlbDocument document, string feature)
        {
            var extensions = document.Find("extensions");
            if (extensions == null || !extensions.TryGetValue(AvatarRequirements.Extension, out var existing)) return false;
            List<string> features;
            try { features = AvatarRequirements.Read(existing); }
            catch (InvalidOperationException) { features = new List<string>(); }
            var had = features.Remove(feature);
            if (features.Count > 0)
            {
                if (had) extensions[AvatarRequirements.Extension] = AvatarRequirements.Write(features);
                return had;
            }
            extensions.Remove(AvatarRequirements.Extension);
            if (document.Json.TryGetValue("extensionsUsed", out var used) && used is List<object> names) names.Remove(AvatarRequirements.Extension);
            return true;
        }

        // Drops a bufferView nothing else names: the later ones move down one
        // index, and its bytes go with their padding when no other view
        // reaches into them, the later bytes moving down by a multiple of four.
        // The binary is cut to the buffer's byteLength: a GLB read back holds
        // the chunk's padding past it. When nothing comes after them, the
        // padding Place put before them goes too, back to the end of the last
        // other view.
        static void DropView(GlbDocument document, int view)
        {
            var named = false;
            ForEachView(document.Json, (map, index) => named |= index == view);
            if (named) return;
            var (offset, length) = AvatarAnimatorData.BufferViewRange(document.Json, view);
            var views = (List<object>)document.Json["bufferViews"];
            views.RemoveAt(view);
            ForEachView(document.Json, (map, index) => { if (index > view) map["bufferView"] = (long)(index - 1); });
            if (!(JsonAccess.List(document.Json, "buffers") is List<object> buffers) || buffers.Count != 1 ||
                !(buffers[0] is Dictionary<string, object> buffer) || !(buffer.TryGetValue("byteLength", out var rawTotal) && rawTotal is long declared)) return;
            var total = (int)Math.Min(document.Binary.Length, declared);
            var end = Math.Min(total, (offset + length + 3) & ~3);
            if (offset % 4 != 0 || end <= offset) return;
            var others = new List<(Dictionary<string, object> View, long Offset, long End)>();
            foreach (var raw in views)
            {
                if (!(raw is Dictionary<string, object> other)) return;
                if (Convert.ToInt64(other.TryGetValue("buffer", out var otherBuffer) ? otherBuffer : 0L) != 0) continue;
                var start = other.TryGetValue("byteOffset", out var rawOffset) ? Convert.ToInt64(rawOffset) : 0L;
                var stop = start + Convert.ToInt64(other["byteLength"]);
                if (start < end && stop > offset) return;
                others.Add((other, start, stop));
            }
            var from = offset;
            if (end == total)
            {
                long last = 0;
                foreach (var other in others) last = Math.Max(last, other.End);
                from = (int)Math.Max(last, offset - 3);
            }
            var cut = end - from;
            var binary = new byte[total - cut];
            Buffer.BlockCopy(document.Binary, 0, binary, 0, from);
            Buffer.BlockCopy(document.Binary, end, binary, from, total - end);
            foreach (var other in others)
                if (other.Offset >= end) other.View["byteOffset"] = other.Offset - cut;
            document.ReplaceBinary(binary);
        }

        // Each "bufferView" key outside the bufferViews list, with its index.
        static void ForEachView(object value, Action<Dictionary<string, object>, long> visit)
        {
            if (value is List<object> list) foreach (var item in list) ForEachView(item, visit);
            else if (value is Dictionary<string, object> map)
                foreach (var key in new List<string>(map.Keys))
                {
                    if (key == "bufferView") { if (map[key] is long || map[key] is int) visit(map, Convert.ToInt64(map[key])); }
                    else if (key != "bufferViews") ForEachView(map[key], visit);
                }
        }
    }
}
