using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using VRVlog.AvatarContacts;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // VRVLOG_avatar_contacts: the shared reader's contract without the SDK,
    // and Capture, Rebind and Resolve on real contacts (skipped without the SDK).
    public sealed class AvatarContactsExportTests
    {
        static AvatarContactsData.Contact Receiver(string parameter = "Pat") => new AvatarContactsData.Contact
        {
            Node = 2, Shape = "capsule", Radius = .1, Height = .3, Position = new[] { 0, .1, 0 }, Rotation = new[] { 0, 0, 0, 1d },
            Type = "proximity", Parameter = parameter, AllowSelf = true, AllowOthers = false, LocalOnly = true, MinVelocity = .05,
        };

        static AvatarContactsData Data()
        {
            var data = new AvatarContactsData();
            var sender = new AvatarContactsData.Contact { Node = -1, Radius = .05, Active = false };
            sender.Tags.Add("Hand");
            data.Senders.Add(sender);
            var receiver = Receiver();
            receiver.Tags.Add("Head");
            receiver.Tags.Add("Hand");
            receiver.ContentTypes.Remove("world");
            data.Receivers.Add(receiver);
            data.Omitted.Add(new AvatarContactsData.Omission { Kind = "contactLimit", Count = 2 });
            return data;
        }

        [Test]
        public void SharedReaderReadsBackWhatItWrites()
        {
            var json = AvatarContactsData.Write(Data());
            Assert.That(json["schemaVersion"], Is.EqualTo(2L));
            Assert.That(((Dictionary<string, object>)((List<object>)json["senders"])[0]).Keys,
                Is.EquivalentTo(new[] { "node", "shape", "radius", "height", "position", "rotation", "tags", "active", "contentTypes" }), "A Sender has no Receiver keys.");

            var read = AvatarContactsData.Read(json);
            var sender = read.Senders.Single();
            Assert.That((sender.Node, sender.Shape, sender.Radius, sender.Height), Is.EqualTo((-1, "sphere", .05, 0d)));
            Assert.That(sender.Tags, Is.EqualTo(new[] { "Hand" }));
            Assert.That((sender.Active, read.Receivers.Single().Active), Is.EqualTo((false, true)));
            var receiver = read.Receivers.Single();
            Assert.That((receiver.Node, receiver.Shape, receiver.Radius, receiver.Height, receiver.Type, receiver.Parameter),
                Is.EqualTo((2, "capsule", .1, .3, "proximity", "Pat")));
            Assert.That((receiver.AllowSelf, receiver.AllowOthers, receiver.LocalOnly, receiver.MinVelocity), Is.EqualTo((true, false, true, .05)));
            Assert.That(receiver.Position, Is.EqualTo(new[] { 0, .1, 0 }));
            Assert.That(receiver.Rotation, Is.EqualTo(new[] { 0, 0, 0, 1d }));
            Assert.That(receiver.Tags, Is.EqualTo(new[] { "Head", "Hand" }));
            Assert.That(sender.ContentTypes, Is.EqualTo(new[] { "avatar", "world" }));
            Assert.That(receiver.ContentTypes, Is.EqualTo(new[] { "avatar" }));
            Assert.That(read.Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(new[] { ("contactLimit", 2) }));
        }

        // Schema 1, which an exporter before Content Types wrote, reads with
        // both kinds for every contact.
        [Test]
        public void SharedReaderReadsSchema1AsDetectingBothKinds()
        {
            var json = AvatarContactsData.Write(Data());
            json["schemaVersion"] = 1L;
            foreach (var entry in ((List<object>)json["senders"]).Concat((List<object>)json["receivers"]))
                ((Dictionary<string, object>)entry).Remove("contentTypes");
            var read = AvatarContactsData.Read(json);
            Assert.That(read.Senders.Concat(read.Receivers).Select(c => c.ContentTypes), Is.All.EqualTo(new[] { "avatar", "world" }));
            Assert.That(read.Receivers.Single().Parameter, Is.EqualTo("Pat"));

            json = AvatarContactsData.Write(Data());
            json["schemaVersion"] = 1L;
            Assert.That(() => AvatarContactsData.Read(json), Throws.InvalidOperationException, "Schema 1 has no contentTypes.");
        }

        // When every contact detects both kinds, the table is written as
        // schema 1, which means the same and apps that read only schema 1 keep.
        [Test]
        public void ContactsDetectingBothKindsAreWrittenAsSchema1()
        {
            var data = Data();
            data.Receivers.Single().ContentTypes.Add("world");
            var json = AvatarContactsData.Write(data);
            Assert.That(json["schemaVersion"], Is.EqualTo(1L));
            Assert.That(((List<object>)json["senders"]).Concat((List<object>)json["receivers"]).Cast<Dictionary<string, object>>()
                .Select(entry => entry.ContainsKey("contentTypes")), Is.All.False);
            var read = AvatarContactsData.Read(json);
            Assert.That(read.Senders.Concat(read.Receivers).Select(c => c.ContentTypes), Is.All.EqualTo(new[] { "avatar", "world" }));
            Assert.That(read.Receivers.Single().Parameter, Is.EqualTo("Pat"));
            Assert.That(VRVlog.AvatarFormats.AvatarFormatVersions.RequiredAppVersion(AvatarContactsData.Extension, 1), Is.EqualTo("1.2.8"));
        }

        [Test]
        public void SharedReaderRejectsWhatTheContractDoesNotAllow()
        {
            Dictionary<string, object> Written(Action<Dictionary<string, object>> change)
            {
                var json = AvatarContactsData.Write(Data());
                change(json);
                return json;
            }
            Dictionary<string, object> Entry(Dictionary<string, object> json) => (Dictionary<string, object>)((List<object>)json["receivers"])[0];
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["shape"] = "box")), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["type"] = "onExit")), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["radius"] = -1d)), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["node"] = -2L)), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["rotation"] = new List<object> { 0d, 0d, 1d })), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["tags"] = new List<object> { "" })), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j).Remove("minVelocity"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j).Remove("active"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["active"] = 1L)), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => ((Dictionary<string, object>)((List<object>)j["senders"])[0])["parameter"] = "Pat")),
                Throws.InvalidOperationException, "A Sender has no parameter.");
            Assert.That(() => AvatarContactsData.Read(Written(j => j["receivers"] = Enumerable.Repeat(Entry(j), AvatarContactsData.MaximumReceivers + 1).Cast<object>().ToList())),
                Throws.InvalidOperationException, "The app solves at most 64 Receivers.");
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = new List<object> { new Dictionary<string, object> { ["kind"] = "contactLimit", ["count"] = 0L } })),
                Throws.InvalidOperationException);
            List<object> Omitted(params string[] kinds) => kinds.Select(kind => (object)new Dictionary<string, object> { ["kind"] = kind, ["count"] = 1L }).ToList();
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = Omitted("senderLimit", "contactLimit"))),
                Throws.InvalidOperationException, "Known kinds in OmittedKinds order.");
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = Omitted("tagLimit", "tagLimit"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = Omitted("newer", "newer"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = Omitted("newer", "contactLimit"))),
                Throws.InvalidOperationException, "A newer kind comes after the known ones.");
            Assert.That(() => AvatarContactsData.Read(Written(j => j["omitted"] = Omitted(""))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => j["schemaVersion"] = 3L)), Throws.InvalidOperationException);
            List<object> Kinds(params string[] kinds) => kinds.Cast<object>().ToList();
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["contentTypes"] = Kinds("world", "avatar"))),
                Throws.InvalidOperationException, "Kinds in ContentKinds order.");
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["contentTypes"] = Kinds("avatar", "avatar"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j)["contentTypes"] = Kinds("item"))), Throws.InvalidOperationException);
            Assert.That(() => AvatarContactsData.Read(Written(j => Entry(j).Remove("contentTypes"))), Throws.InvalidOperationException);
            Assert.That(AvatarContactsData.Read(Written(j => Entry(j)["contentTypes"] = Kinds())).Receivers.Single().ContentTypes, Is.Empty, "Nothing.");
            Assert.That(() => AvatarContactsData.Read(Written(j => j.Remove("omitted"))), Throws.InvalidOperationException);
        }

        // A newer exporter adds kinds after the known ones; the reader keeps
        // them, so the table still reads.
        [Test]
        public void SharedReaderKeepsTheOmittedKindsANewerExporterAdds()
        {
            var json = AvatarContactsData.Write(Data());
            json["omitted"] = new[] { ("contactLimit", 2L), ("tagLimit", 3L), ("newerKind", 1L), ("otherNewerKind", 4L) }
                .Select(o => (object)new Dictionary<string, object> { ["kind"] = o.Item1, ["count"] = o.Item2 }).ToList();
            var read = AvatarContactsData.Read(json);
            Assert.That(read.Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(new[] { ("contactLimit", 2), ("tagLimit", 3), ("newerKind", 1), ("otherNewerKind", 4) }));
            Assert.That(read.Receivers.Count, Is.EqualTo(1));
        }

        [Test]
        public void InjectPlacesTheTableAndChecksTheNodes()
        {
            var bytes = GlbDocument.Create(new Dictionary<string, object>
            {
                ["asset"] = new Dictionary<string, object> { ["version"] = "2.0" },
                ["nodes"] = new List<object> { new Dictionary<string, object>(), new Dictionary<string, object>(), new Dictionary<string, object>() },
            }, new byte[0]).Write();
            var document = GlbDocument.Read(AvatarContactsExport.Inject(bytes, Data()));
            Assert.That((List<object>)document.Json["extensionsUsed"], Has.Member(AvatarContactsData.Extension));
            var read = AvatarContactsData.Read(((Dictionary<string, object>)document.Json["extensions"])[AvatarContactsData.Extension]);
            Assert.That(read.Receivers.Single().Parameter, Is.EqualTo("Pat"));
            Assert.That(AvatarContactsExport.Inject(bytes, null), Is.SameAs(bytes));
            Assert.That(() => AvatarContactsExport.Checked(Data(), 2), Throws.InvalidOperationException, "Node 2 is past two nodes.");
        }

        // Every contact, enabled or not, in hierarchy order, but not those under
        // EditorOnly or excluded; each hangs from its root's node or the nearest
        // written ancestor, placed and scaled in that node's space.
        [Test]
        public void CaptureReadsTheShapesAndResolveHangsThemFromWrittenNodes()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
                var head = Child(root.transform, "Head");
                head.localPosition = new Vector3(0, 1.4f, 0);
                head.localScale = Vector3.one * 2;
                // Its own object is not written: it hangs from Head.
                var pat = Child(head, "Pat");
                pat.localPosition = new Vector3(0, .1f, .02f);
                pat.localRotation = Quaternion.Euler(0, 30, 0);
                pat.localScale = Vector3.one * 1.5f;
                var receiver = pat.gameObject.AddComponent(receiverType);
                Set(receiver, "shapeType", "Capsule");
                Set(receiver, "radius", .05f);
                Set(receiver, "height", .2f);
                Set(receiver, "position", new Vector3(0, .01f, 0));
                Set(receiver, "rotation", Quaternion.Euler(90, 0, 0));
                Set(receiver, "collisionTags", new List<string> { "Hand", "", "Finger" });
                Set(receiver, "receiverType", "Proximity");
                Set(receiver, "parameter", "HeadPat");
                Set(receiver, "allowSelf", false);
                Set(receiver, "allowOthers", true);
                Set(receiver, "localOnly", true);
                ((Behaviour)receiver).enabled = false;
                // On another object, with its Root Transform on Head, which is written.
                var holder = Child(root.transform, "Holder");
                var hand = holder.gameObject.AddComponent(senderType);
                Set(hand, "rootTransform", head);
                Set(hand, "radius", .1f);
                Set(hand, "collisionTags", new List<string> { "Head" });
                // Its object is off: written with active false, as the disabled Receiver.
                holder.gameObject.SetActive(false);
                // On the root itself: the model space.
                Set(root.AddComponent(senderType), "radius", .2f);
                var editorOnly = Child(root.transform, "Editor only");
                editorOnly.tag = "EditorOnly";
                editorOnly.gameObject.AddComponent(senderType);
                var excluded = Child(root.transform, "Excluded");
                excluded.gameObject.AddComponent(receiverType);

                var capture = AvatarContactsExport.Capture(root, t => t == excluded);
                Assert.That(capture.Count, Is.EqualTo(3));
                Assert.That(capture.LeftOut, Is.Empty);
                var nodes = new Dictionary<GameObject, int> { [head.gameObject] = 5 };
                var data = AvatarContactsData.Read(AvatarContactsData.Write(capture.Resolve(go => nodes.TryGetValue(go, out var node) ? node : -1)));

                Assert.That(data.Senders.Select(s => (s.Node, s.Shape, s.Height)), Is.EqualTo(new[] { (-1, "sphere", 0d), (5, "sphere", 0d) }));
                Assert.That(data.Senders[0].Radius, Is.EqualTo(.2).Within(1e-6), "On the root, in the model space.");
                Assert.That(data.Senders[1].Radius, Is.EqualTo(.1).Within(1e-6), "On Head's own units: its Root Transform is Head.");
                Assert.That(data.Senders[1].Tags, Is.EqualTo(new[] { "Head" }));
                Assert.That(data.Senders[1].Position, Is.EqualTo(new[] { 0d, 0d, 0d }).Within(1e-6));
                Assert.That(data.Senders.Select(c => c.Active), Is.EqualTo(new[] { true, false }), "An inactive object's contact is not active.");
                Assert.That(data.Receivers.Single().Active, Is.False, "A disabled component is not active.");

                var pad = data.Receivers.Single();
                Assert.That((pad.Node, pad.Shape, pad.Type, pad.Parameter, pad.AllowSelf, pad.AllowOthers, pad.LocalOnly),
                    Is.EqualTo((5, "capsule", "proximity", "HeadPat", false, true, true)));
                Assert.That(pad.Tags, Is.EqualTo(new[] { "Hand", "Finger" }), "Empty tags are not written.");
                // Pat's scale against Head's: 1.5.
                Assert.That(pad.Radius, Is.EqualTo(.075).Within(1e-5));
                Assert.That(pad.Height, Is.EqualTo(.3).Within(1e-5));
                var shape = pat.localToWorldMatrix * Matrix4x4.TRS(new Vector3(0, .01f, 0), Quaternion.Euler(90, 0, 0), Vector3.one);
                var expected = head.worldToLocalMatrix * shape;
                var position = expected.GetColumn(3);
                Assert.That(pad.Position, Is.EqualTo(new double[] { position.x, position.y, position.z }).Within(1e-5));
                var rotation = expected.rotation;
                Assert.That(Math.Abs(pad.Rotation[0] * rotation.x + pad.Rotation[1] * rotation.y + pad.Rotation[2] * rotation.z + pad.Rotation[3] * rotation.w),
                    Is.EqualTo(1).Within(1e-5));

                // Without Head written, everything is in the model space; Head's scale of 2 comes in.
                var model = capture.Resolve(_ => -1);
                Assert.That(model.Receivers.Single().Node, Is.EqualTo(-1));
                Assert.That(model.Receivers.Single().Radius, Is.EqualTo(.15).Within(1e-5));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // The build may rename a Receiver's parameter (Modular Avatar) or
        // remove its object: Rebind reads the kept ones again and measures the
        // removed ones against the ancestors still there.
        [Test]
        public void RebindReadsKeptContactsAgainAndKeepsRemovedOnes()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
                var head = Child(root.transform, "Head");
                var kept = Child(head, "Kept");
                var renamed = kept.gameObject.AddComponent(receiverType);
                Set(renamed, "parameter", "Before");
                var removed = Child(head, "Removed");
                removed.localPosition = new Vector3(0, .2f, 0);
                Set(removed.gameObject.AddComponent(receiverType), "parameter", "Gone");

                var capture = AvatarContactsExport.Capture(root);
                Set(renamed, "parameter", "After");
                // The build turns objects on and off on the copy: active stays as captured.
                kept.gameObject.SetActive(false);
                Object.DestroyImmediate(removed.gameObject);
                capture.Rebind();
                var nodes = new Dictionary<GameObject, int> { [head.gameObject] = 1 };
                var data = capture.Resolve(go => nodes.TryGetValue(go, out var node) ? node : -1);
                Assert.That(data.Receivers.Select(r => (r.Node, r.Parameter, r.Active)), Is.EqualTo(new[] { (1, "After", true), (1, "Gone", true) }));
                Assert.That(data.Receivers[1].Position, Is.EqualTo(new[] { 0, .2, 0 }).Within(1e-6));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // A gimmick at the avatar root that MA's Bone Proxy hangs from Head is
        // removed before the build: its contacts are placed where the build
        // would have moved them, under Head, keeping the gimmick's scale of 2
        // unless Match Scale resets it.
        [TestCase("AsChildAtRoot", false, .2f, .2f)]
        [TestCase("Unset", false, .2f, .2f)]
        [TestCase("AsChildKeepWorldPose", false, .4f, .2f)]
        [TestCase("AsChildAtRoot", true, .1f, .1f)]
        public void ContactsOfARemovedBoneProxyHangFromItsTarget(string mode, bool matchScale, float y, float radius)
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var proxyType = OptionalTools.Find("nadena.dev.modular_avatar.core.ModularAvatarBoneProxy");
            // MA finds the avatar root by its descriptor to resolve the target.
            var descriptorType = OptionalTools.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if (proxyType == null || descriptorType == null) Assert.Ignore("Requires installed Modular Avatar and the VRChat avatar SDK in Unity.");
            var root = new GameObject("Avatar");
            try
            {
                root.AddComponent(descriptorType);
                Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
                var head = Child(root.transform, "Head");
                head.localPosition = new Vector3(0, 1.4f, 0);
                var gimmick = Child(root.transform, "Gimmick");
                gimmick.localPosition = new Vector3(0, 1.6f, 0);
                gimmick.localScale = Vector3.one * 2;
                var proxy = gimmick.gameObject.AddComponent(proxyType);
                // The path MA stores for a target that is not a humanoid bone.
                proxyType.GetField("subPath").SetValue(proxy, "Head");
                var field = proxyType.GetField("attachmentMode");
                field.SetValue(proxy, Enum.Parse(field.FieldType, mode));
                proxyType.GetField("matchScale").SetValue(proxy, matchScale);
                var pat = Child(gimmick, "Pat");
                pat.localPosition = new Vector3(0, .1f, 0);
                var pad = pat.gameObject.AddComponent(receiverType);
                Set(pad, "parameter", "HeadPat");
                Set(pad, "radius", .1f);

                Assert.That(proxyType.GetProperty("target").GetValue(proxy), Is.EqualTo(head), "MA resolves the target.");
                Assert.That(NdmfExportPreparation.FollowingTarget(proxy), Is.EqualTo(head), "The export reads the target.");
                var capture = AvatarContactsExport.Capture(root);
                Object.DestroyImmediate(gimmick.gameObject);
                capture.Rebind();
                var nodes = new Dictionary<GameObject, int> { [head.gameObject] = 1 };
                var receiver = capture.Resolve(go => nodes.TryGetValue(go, out var node) ? node : -1).Receivers.Single();
                Assert.That(receiver.Node, Is.EqualTo(1));
                Assert.That(receiver.Position, Is.EqualTo(new[] { 0, (double)y, 0 }).Within(1e-5));
                Assert.That(receiver.Radius, Is.EqualTo(radius).Within(1e-5));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // A Bone Proxy whose target holds a Bone Proxy too: the build moves
        // the target first, so the contact ends under the last target.
        [Test]
        public void ContactsFollowBoneProxiesThatHangFromEachOther()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var proxyType = OptionalTools.Find("nadena.dev.modular_avatar.core.ModularAvatarBoneProxy");
            var descriptorType = OptionalTools.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
            if (proxyType == null || descriptorType == null) Assert.Ignore("Requires installed Modular Avatar and the VRChat avatar SDK in Unity.");
            var root = new GameObject("Avatar");
            try
            {
                root.AddComponent(descriptorType);
                Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
                void Proxy(Transform on, string path) => proxyType.GetField("subPath").SetValue(on.gameObject.AddComponent(proxyType), path);
                var head = Child(root.transform, "Head");
                head.localPosition = new Vector3(0, 1.4f, 0);
                var mount = Child(root.transform, "Mount");
                mount.localPosition = new Vector3(0, .5f, 0);
                Proxy(mount, "Head");
                var gimmick = Child(root.transform, "Gimmick");
                gimmick.localPosition = new Vector3(0, 1.6f, 0);
                Proxy(gimmick, "Mount");
                var pat = Child(gimmick, "Pat");
                pat.localPosition = new Vector3(0, .1f, 0);
                pat.gameObject.AddComponent(receiverType);

                var capture = AvatarContactsExport.Capture(root);
                Object.DestroyImmediate(gimmick.gameObject);
                Object.DestroyImmediate(mount.gameObject);
                capture.Rebind();
                var nodes = new Dictionary<GameObject, int> { [head.gameObject] = 1 };
                var receiver = capture.Resolve(go => nodes.TryGetValue(go, out var node) ? node : -1).Receivers.Single();
                Assert.That(receiver.Node, Is.EqualTo(1));
                Assert.That(receiver.Position, Is.EqualTo(new[] { 0, .1, 0 }).Within(1e-5));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ReceiversPastTheLimitAreCounted()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                for (var i = 0; i < AvatarContactsData.MaximumReceivers + 2; i++)
                {
                    var t = new GameObject("Receiver" + i).transform;
                    t.SetParent(root.transform, false);
                    Set(t.gameObject.AddComponent(receiverType), "parameter", "P" + i);
                }
                var capture = AvatarContactsExport.Capture(root);
                var data = AvatarContactsData.Read(AvatarContactsData.Write(capture.Resolve(_ => -1)));
                Assert.That(data.Receivers.Count, Is.EqualTo(AvatarContactsData.MaximumReceivers));
                Assert.That(data.Receivers.Last().Parameter, Is.EqualTo("P63"), "The first 64 in hierarchy order.");
                Assert.That(data.Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(new[] { ("contactLimit", 2) }));
                Assert.That(capture.LeftOut, Is.EqualTo(new[] { ExporterLocalization.Format(AvatarContactsExport.LimitNote, 2, AvatarContactsData.MaximumReceivers) }));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void SendersPastTheLimitAreCounted()
        {
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                for (var i = 0; i < AvatarContactsData.MaximumSenders + 3; i++)
                {
                    var t = new GameObject("Sender" + i).transform;
                    t.SetParent(root.transform, false);
                    t.gameObject.AddComponent(senderType);
                }
                var pat = new GameObject("Pat");
                pat.transform.SetParent(root.transform, false);
                var receiver = pat.AddComponent(receiverType);
                Set(receiver, "parameter", "Pat");
                var capture = AvatarContactsExport.Capture(root);
                // Before the limit, Write threw and the whole table was lost.
                var data = AvatarContactsData.Read(AvatarContactsData.Write(capture.Resolve(_ => -1)));
                Assert.That(data.Senders.Count, Is.EqualTo(AvatarContactsData.MaximumSenders));
                Assert.That(data.Receivers.Single().Parameter, Is.EqualTo("Pat"), "A Receiver after them is still written.");
                Assert.That(data.Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(new[] { ("senderLimit", 3) }));
                Assert.That(capture.IndexOf(receiver), Is.EqualTo((AvatarContactsData.MaximumSenders, -1)));
                // Before, only the Receiver limit had a result line.
                Assert.That(capture.LeftOut, Is.EqualTo(new[] { ExporterLocalization.Format(AvatarContactsExport.SenderLimitNote, 3, AvatarContactsData.MaximumSenders) }));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // A shape or Receiver Type the exporter does not know leaves the
        // contact out; tags past 64 or longer than 1024 characters, and a
        // parameter longer than 1024, are left out of the entry. Each is
        // counted by kind; an empty tag matches nothing and is not.
        [Test]
        public void WhatAnEntryCannotCarryIsCounted()
        {
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                Component Add(string name, Type type)
                {
                    var t = new GameObject(name).transform;
                    t.SetParent(root.transform, false);
                    return t.gameObject.AddComponent(type);
                }
                var tags = Enumerable.Range(0, AvatarContactsData.MaximumTags + 2).Select(i => "T" + i).ToList();
                tags.Insert(1, new string('x', AvatarContactsData.MaximumTagLength + 1));
                tags.Insert(2, "");
                Set(Add("Tagged", senderType), "collisionTags", tags);
                Unknown(Add("NewShape", senderType), "shapeType");
                Unknown(Add("NewShapeReceiver", receiverType), "shapeType");
                Unknown(Add("NewType", receiverType), "receiverType");
                var longName = Add("LongName", receiverType);
                Set(longName, "parameter", new string('p', AvatarContactsData.MaximumParameterLength + 1));
                Set(Add("Pat", receiverType), "parameter", "Pat");

                var capture = AvatarContactsExport.Capture(root);
                var data = AvatarContactsData.Read(AvatarContactsData.Write(capture.Resolve(_ => -1)));
                Assert.That(data.Senders.Single().Tags, Is.EqualTo(Enumerable.Range(0, AvatarContactsData.MaximumTags).Select(i => "T" + i)));
                Assert.That(data.Receivers.Select(r => r.Parameter), Is.EqualTo(new[] { "", "Pat" }));
                Assert.That(data.Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(new[]
                {
                    ("unknownShape", 2), ("unknownReceiverType", 1), ("tagLimit", 3), ("parameterLength", 1),
                }));
                Assert.That(capture.IndexOf(longName), Is.EqualTo((1, -1)), "The contacts left out take no index.");
                // Contacts left out whole have a result line; what an entry could not carry is only in the file.
                Assert.That(capture.LeftOut, Is.EqualTo(new[] { ExporterLocalization.Format(AvatarContactsExport.UnknownNote, 3) }));

                // Rebind reads the kept contacts again without counting them twice.
                capture.Rebind();
                Assert.That(capture.Resolve(_ => -1).Omitted.Select(o => (o.Kind, o.Count)), Is.EqualTo(data.Omitted.Select(o => (o.Kind, o.Count))));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // Only contacts left out: nothing to write, but the capture still
        // tells. Before, the count was in no file and no result line.
        [Test]
        public void ACaptureOfOnlyUnknownContactsWritesNothing()
        {
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                var t = new GameObject("NewShape").transform;
                t.SetParent(root.transform, false);
                Unknown(t.gameObject.AddComponent(senderType), "shapeType");
                var capture = AvatarContactsExport.Capture(root);
                Assert.That(capture, Is.Not.Null);
                Assert.That(capture.Resolve(_ => -1), Is.Null);
                Assert.That(capture.LeftOut, Is.EqualTo(new[] { ExporterLocalization.Format(AvatarContactsExport.UnknownNote, 1) }));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // FX's enabled targets of component contact count the senders, then
        // the receivers (#3667), whatever order the hierarchy has them in.
        [Test]
        public void IndexOfCountsTheSendersThenTheReceivers()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                Component Add(string name, Type type)
                {
                    var t = new GameObject(name).transform;
                    t.SetParent(root.transform, false);
                    return t.gameObject.AddComponent(type);
                }
                var pat = Add("Pat", receiverType);
                var hand = Add("Hand", senderType);
                var poke = Add("Poke", receiverType);
                var foot = Add("Foot", senderType);
                var nodes = new Dictionary<GameObject, int> { [poke.gameObject] = 3 };

                var capture = AvatarContactsExport.Capture(root);
                Assert.That(capture.Parts.Select(p => (p.Component, p.Source)),
                    Is.EqualTo(new (string, Component)[] { ("contact", pat), ("contact", hand), ("contact", poke), ("contact", foot) }));
                var data = capture.Resolve(go => nodes.TryGetValue(go, out var node) ? node : -1);
                Assert.That((data.Senders.Count, data.Receivers.Count), Is.EqualTo((2, 2)));
                Assert.That(capture.IndexOf(hand), Is.EqualTo((0, -1)));
                Assert.That(capture.IndexOf(foot), Is.EqualTo((1, -1)));
                Assert.That(capture.IndexOf(pat), Is.EqualTo((2, -1)));
                Assert.That(capture.IndexOf(poke), Is.EqualTo((3, 3)));
            }
            finally { Object.DestroyImmediate(root); }
        }

        // Every contact is written with its Content Types as set, those that
        // detect no avatar included: the app decides whether two meet.
        [Test]
        public void ContactsKeepTheirContentTypes()
        {
            var receiverType = OptionalTools.Require(AvatarContactsExport.ReceiverType, "Real VRChat SDK integration test.");
            var senderType = OptionalTools.Require(AvatarContactsExport.SenderType, "Real VRChat SDK integration test.");
            var root = new GameObject("Avatar");
            try
            {
                Component Add(string name, Type type, string contentTypes)
                {
                    var t = new GameObject(name).transform;
                    t.SetParent(root.transform, false);
                    var component = t.gameObject.AddComponent(type);
                    if (contentTypes != null) Set(component, "contentTypes", contentTypes);
                    return component;
                }
                var probe = Add("Probe", receiverType, null);
                Assume.That(Field(probe, "contentTypes"), Is.Not.Null, "This SDK has no Content Types.");
                Object.DestroyImmediate(probe.gameObject);
                Add("World", senderType, "World");
                Add("Default", senderType, null);
                Add("Avatar", receiverType, "Avatar");
                Add("WorldOnly", receiverType, "World");
                Add("Nothing", receiverType, "0");
                Add("Both", receiverType, "Avatar, World");

                var data = AvatarContactsExport.Capture(root).Resolve(_ => -1);
                Assert.That(data.Senders.Select(c => c.ContentTypes), Is.EqualTo(new[] { new[] { "world" }, new[] { "avatar", "world" } }));
                Assert.That(data.Receivers.Select(c => c.ContentTypes),
                    Is.EqualTo(new[] { new[] { "avatar" }, new[] { "world" }, new string[0], new[] { "avatar", "world" } }));
                Assert.That(data.Omitted, Is.Empty);
                var read = AvatarContactsData.Read(AvatarContactsData.Write(data));
                Assert.That(read.Receivers[1].ContentTypes, Is.EqualTo(new[] { "world" }));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void CaptureOfACopyWithoutContactsIsNull()
        {
            var root = new GameObject("Avatar");
            try { Assert.That(AvatarContactsExport.Capture(root), Is.Null); }
            finally { Object.DestroyImmediate(root); }
        }

        static FieldInfo Field(Component component, string name)
        {
            FieldInfo field = null;
            for (var type = component.GetType(); type != null && field == null; type = type.BaseType)
                field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            return field;
        }

        // Fields by reflection, enums by name: the SDK's own types are not referenced.
        static void Set(Component component, string name, object value)
        {
            var field = Field(component, name);
            Assert.That(field, Is.Not.Null, name);
            field.SetValue(component, value is string text && field.FieldType.IsEnum ? Enum.Parse(field.FieldType, text) : value);
        }

        // An enum field set to a value its type does not name, as a newer SDK's would read.
        static void Unknown(Component component, string name)
        {
            FieldInfo field = null;
            for (var type = component.GetType(); type != null && field == null; type = type.BaseType)
                field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.That(field != null && field.FieldType.IsEnum, Is.True, name);
            field.SetValue(component, Enum.ToObject(field.FieldType, 99));
        }
    }
}
