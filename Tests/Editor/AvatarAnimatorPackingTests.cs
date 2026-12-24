using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using VRVlog.AvatarAnimator;
using VRVlog.AvatarFormats;

namespace VRVlog.LilToonExporter.Tests
{
    // VRVLOG_avatar_animator in the GLB (schema 2): the document packed into
    // a bufferView of its own, read back, and removed with its bytes.
    public sealed class AvatarAnimatorPackingTests
    {
        // A GLB of two views (an image's and one more) and 10 bytes of binary.
        static GlbDocument Glb()
        {
            var json = (Dictionary<string, object>)JsonDom.Parse(
                "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":10}]," +
                "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":6},{\"buffer\":0,\"byteOffset\":8,\"byteLength\":2}]," +
                "\"images\":[{\"bufferView\":1,\"mimeType\":\"image/png\"}],\"extensionsUsed\":[\"VRMC_vrm\"],\"extensions\":{\"VRMC_vrm\":{}}}");
            return GlbDocument.Create(json, new byte[] { 1, 2, 3, 4, 5, 6, 0, 0, 7, 8 });
        }

        static Dictionary<string, object> Document() => new Dictionary<string, object>
        {
            ["schemaVersion"] = (long)AvatarAnimatorData.SchemaVersion,
            ["clips"] = new List<object> { new Dictionary<string, object> { ["name"] = "Hat", ["tracks"] = new List<object>() } }
        };

        [Test]
        public void PlaceWritesTheDocumentIntoABufferViewOfItsOwn()
        {
            var glb = Glb();
            AvatarAnimatorPacking.Place(glb, Document());
            var read = GlbDocument.Read(glb.Write());

            Assert.That(JsonDom.Serialize(read.Find("extensions")[AvatarAnimatorData.Extension]), Is.EqualTo("{\"schemaVersion\":2,\"bufferView\":2}"));
            Assert.That(((List<object>)read.Json["extensionsUsed"]).Last(), Is.EqualTo(AvatarAnimatorData.Extension));
            var view = (Dictionary<string, object>)((List<object>)read.Json["bufferViews"])[2];
            Assert.That((Convert.ToInt64(view["buffer"]), Convert.ToInt64(view["byteOffset"])), Is.EqualTo((0L, 12L)), "After the binary, on four bytes.");
            Assert.That(((Dictionary<string, object>)((List<object>)read.Json["buffers"])[0])["byteLength"], Is.EqualTo((long)glb.Binary.Length));
            Assert.That(JsonDom.Serialize(AvatarAnimatorPacking.Document(read)), Is.EqualTo(JsonDom.Serialize(Document())));
        }

        [Test]
        public void DocumentReadsAnExtensionWrittenInTheJsonAsItIs()
        {
            var glb = Glb();
            Assert.That(AvatarAnimatorPacking.Document(glb), Is.Null);
            glb.PlaceExtension(AvatarAnimatorData.Extension, Document());
            Assert.That(AvatarAnimatorPacking.Document(glb), Is.SameAs(glb.Find("extensions")[AvatarAnimatorData.Extension]));
        }

        [Test]
        public void DocumentRejectsAViewOutsideTheBinary()
        {
            var glb = Glb();
            AvatarAnimatorPacking.Place(glb, Document());
            var view = (Dictionary<string, object>)((List<object>)glb.Json["bufferViews"])[2];
            view["byteLength"] = (long)view["byteLength"] + 1;
            Assert.Throws<InvalidDataException>(() => AvatarAnimatorPacking.Document(glb));
            view["byteLength"] = (long)view["byteLength"] - 2;
            Assert.Throws<InvalidOperationException>(() => AvatarAnimatorPacking.Document(glb), "A cut document is not one.");
        }

        // Removed, the file is the one written without it, also when a later
        // stage appended a view after it: that view and what names it move down.
        [Test]
        public void RemoveTakesTheViewAndItsBytes()
        {
            var without = Glb();
            var with = Glb();
            AvatarAnimatorPacking.Place(with, Document());
            foreach (var glb in new[] { without, with })
            {
                var offset = glb.AppendBinaryBatch(new[] { new byte[] { 9, 9, 9 } })[0];
                var views = (List<object>)glb.Json["bufferViews"];
                views.Add(new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = (long)offset, ["byteLength"] = 3L });
                ((List<object>)glb.Json["images"]).Add(new Dictionary<string, object> { ["bufferView"] = (long)(views.Count - 1), ["mimeType"] = "image/png" });
            }
            var read = GlbDocument.Read(with.Write());

            Assert.That(AvatarAnimatorPacking.Remove(read), Is.True);
            Assert.That(JsonDom.Serialize(read.Json), Is.EqualTo(JsonDom.Serialize(GlbDocument.Read(without.Write()).Json)));
            Assert.That(read.Binary, Is.EqualTo(without.Binary));
            Assert.That(AvatarAnimatorPacking.Remove(read), Is.False, "Nothing is left to remove.");
        }

        // Last in the binary, it goes with the padding Place put before it: the
        // buffer ends where the last other view ends, as it did without it.
        [Test]
        public void RemoveTakesThePaddingBeforeTheLastView()
        {
            var without = Glb();
            var with = Glb();
            AvatarAnimatorPacking.Place(with, Document());
            var read = GlbDocument.Read(with.Write());
            foreach (var glb in new[] { with, read })
            {
                Assert.That(AvatarAnimatorPacking.Remove(glb), Is.True);
                Assert.That(JsonDom.Serialize(glb.Json), Is.EqualTo(JsonDom.Serialize(without.Json)));
                Assert.That(glb.Binary, Is.EqualTo(without.Binary));
            }
        }

        [Test]
        public void RemoveTakesAnExtensionWrittenInTheJson()
        {
            var glb = Glb();
            var before = JsonDom.Serialize(glb.Json);
            glb.PlaceExtension(AvatarAnimatorData.Extension, Document());
            Assert.That(AvatarAnimatorPacking.Remove(glb), Is.True);
            Assert.That(JsonDom.Serialize(glb.Json), Is.EqualTo(before));
            Assert.That(glb.Binary.Length, Is.EqualTo(10));
        }

        // A view another key also names stays, and so do bytes another view reaches into.
        [Test]
        public void RemoveKeepsAViewOrBytesSomethingElseUses()
        {
            var named = Glb();
            AvatarAnimatorPacking.Place(named, Document());
            ((List<object>)named.Json["images"]).Add(new Dictionary<string, object> { ["bufferView"] = 2L, ["mimeType"] = "image/png" });
            var binary = named.Binary;
            AvatarAnimatorPacking.Remove(named);
            Assert.That(((List<object>)named.Json["bufferViews"]).Count, Is.EqualTo(3));
            Assert.That(named.Binary, Is.SameAs(binary));

            var overlapped = Glb();
            AvatarAnimatorPacking.Place(overlapped, Document());
            var views = (List<object>)overlapped.Json["bufferViews"];
            var packed = (Dictionary<string, object>)views[2];
            views.Add(new Dictionary<string, object> { ["buffer"] = 0L, ["byteOffset"] = packed["byteOffset"], ["byteLength"] = 4L });
            ((List<object>)overlapped.Json["images"]).Add(new Dictionary<string, object> { ["bufferView"] = 3L, ["mimeType"] = "image/png" });
            binary = overlapped.Binary;
            AvatarAnimatorPacking.Remove(overlapped);
            Assert.That(((List<object>)overlapped.Json["bufferViews"]).Count, Is.EqualTo(3));
            Assert.That(((Dictionary<string, object>)((List<object>)overlapped.Json["images"])[1])["bufferView"], Is.EqualTo(2L));
            Assert.That(overlapped.Binary, Is.SameAs(binary));
        }

        // The mark of AvatarAnimatorSemantics and the requirement
        // AvatarRequirements.FxReference, as AvatarAnimatorCapture.Inject
        // places them right after the animator.
        static void Mark(GlbDocument glb)
        {
            glb.PlaceExtension(AvatarAnimatorSemantics.Extension, AvatarAnimatorSemantics.Write(new[] { AvatarAnimatorSemantics.Reference }));
            AvatarAnimatorPacking.Require(glb, AvatarRequirements.FxReference);
        }

        // Remove takes the mark with the animator, so that no file keeps the
        // mark without the animator it is about.
        [Test]
        public void RemoveTakesTheSemanticsMarkWithTheAnimator()
        {
            var without = Glb();
            var with = Glb();
            AvatarAnimatorPacking.Place(with, Document());
            Mark(with);
            var read = GlbDocument.Read(with.Write());
            Assert.That((List<object>)read.Json["extensionsUsed"], Has.Member(AvatarAnimatorSemantics.Extension));
            Assert.That((List<object>)read.Json["extensionsUsed"], Has.Member(AvatarRequirements.Extension));
            Assert.That(read.Json.ContainsKey("extensionsRequired"), Is.False, "Apps that do not know the mark or the requirements still open the file.");
            Assert.That(JsonDom.Serialize(read.Find("extensions")[AvatarRequirements.Extension]), Is.EqualTo("{\"schemaVersion\":1,\"features\":[\"avatar_fx_reference\"]}"));

            Assert.That(AvatarAnimatorPacking.Remove(read), Is.True);
            Assert.That(JsonDom.Serialize(read.Json), Is.EqualTo(JsonDom.Serialize(without.Json)));
            Assert.That(read.Binary, Is.EqualTo(without.Binary));

            // A mark left alone by some other writer goes too.
            var alone = Glb();
            Mark(alone);
            Assert.That(AvatarAnimatorPacking.Remove(alone), Is.True);
            Assert.That(JsonDom.Serialize(alone.Json), Is.EqualTo(JsonDom.Serialize(without.Json)));
        }

        // The required app versions list the mark next to the animator, read
        // from its schemaVersion, without an error.
        [Test]
        public void FormatRequirementsListTheSemanticsMark()
        {
            var glb = Glb();
            AvatarAnimatorPacking.Place(glb, Document());
            Mark(glb);
            var written = GlbDocument.Read(AvatarFormatRequirements.Write(glb.Write()));
            var extras = (Dictionary<string, object>)((Dictionary<string, object>)written.Json["asset"])["extras"];
            var required = (Dictionary<string, object>)extras[AvatarFormatVersions.RequiredAppVersionsKey];
            Assert.That(required[AvatarAnimatorSemantics.Extension], Is.EqualTo("1.2.9"));
            Assert.That(required[AvatarAnimatorData.Extension], Is.EqualTo("1.2.9"));
            Assert.That(AvatarFormatVersions.RequiredAppVersion(AvatarAnimatorSemantics.Extension, AvatarAnimatorSemantics.SchemaVersion), Is.EqualTo("1.2.9"));
            Assert.That(AvatarAnimatorSemantics.Read(written.Find("extensions")[AvatarAnimatorSemantics.Extension]), Is.EqualTo(new[] { AvatarAnimatorSemantics.Reference }));
            Assert.That(required[AvatarRequirements.Extension], Is.EqualTo("1.4.1"));
            Assert.That(AvatarFormatVersions.RequiredAppVersion(AvatarRequirements.Extension, AvatarRequirements.SchemaVersion), Is.EqualTo("1.4.1"));
        }

        // Require adds a feature to those listed, once; Remove takes out only
        // the animator's feature and keeps the others, and the extension goes
        // when nothing is left.
        [Test]
        public void RequirementsKeepOtherFeaturesAndGoWhenEmpty()
        {
            var glb = Glb();
            glb.PlaceExtension(AvatarRequirements.Extension, AvatarRequirements.Write(new[] { "later.feature" }));
            AvatarAnimatorPacking.Place(glb, Document());
            Mark(glb);
            AvatarAnimatorPacking.Require(glb, AvatarRequirements.FxReference);
            Assert.That(AvatarRequirements.Read(glb.Find("extensions")[AvatarRequirements.Extension]), Is.EqualTo(new[] { "later.feature", AvatarRequirements.FxReference }));

            Assert.That(AvatarAnimatorPacking.Remove(glb), Is.True);
            Assert.That(AvatarRequirements.Read(glb.Find("extensions")[AvatarRequirements.Extension]), Is.EqualTo(new[] { "later.feature" }));
            Assert.That((List<object>)glb.Json["extensionsUsed"], Has.Member(AvatarRequirements.Extension));
            Assert.That(AvatarAnimatorPacking.Remove(glb), Is.False, "Nothing of the animator is left.");

            // Only the animator's feature: the extension goes with it.
            var only = Glb();
            Mark(only);
            Assert.That(AvatarAnimatorPacking.Remove(only), Is.True);
            Assert.That(JsonDom.Serialize(only.Json), Is.EqualTo(JsonDom.Serialize(Glb().Json)));

            // A shape the reader refuses goes whole.
            var bad = Glb();
            bad.PlaceExtension(AvatarRequirements.Extension, new Dictionary<string, object> { ["schemaVersion"] = 2L, ["features"] = new List<object> { "x" } });
            Assert.That(AvatarAnimatorPacking.Remove(bad), Is.True);
            Assert.That(JsonDom.Serialize(bad.Json), Is.EqualTo(JsonDom.Serialize(Glb().Json)));
        }
    }
}
