using System;
using System.Collections.Generic;
using System.Linq;
using VRVlog.AvatarFormats;

// Reads through ContractJson in ExpressionAnimationData.cs, so a copy of this
// file needs that file too. No Unity/Editor dependency.
namespace VRVlog.AvatarContacts
{
    // VRVLOG_avatar_contacts: the avatar's VRChat Contact Senders and
    // Receivers, with the shape, tags and parameter the app needs to solve
    // their overlaps and feed the Receivers' parameters. Each entry is one
    // VRCContactSender or VRCContactReceiver component, enabled or not, in
    // hierarchy order. Active tells whether it is on as exported (its object
    // active and its component enabled); an inactive contact neither touches
    // nor is touched until something turns it on.
    //
    // Node is the glTF node the contact hangs from: the node of its Root
    // Transform (its own object when none is set) or, when the export left
    // that object out, of its nearest written ancestor; -1 for the avatar
    // root, the VRM model space. Position and Rotation place the shape in
    // that node's space; Rotation is x, y, z, w. Radius and Height are in the
    // node's units: the app scales them by the largest absolute component of
    // the node's world scale, as VRChat scales them by its Root Transform's.
    // Height is the capsule's whole length along its local Y, the end caps
    // included; a sphere's is 0.
    //
    // A Receiver adds its Receiver Type, Parameter, Allow Self, Allow Others,
    // Local Only and Min Velocity. FX parameters of the Receivers' names are
    // the app's to write before each Advance.
    //
    // ContentTypes (schema 2) are the kinds of contact it detects, as its
    // Content Types: "avatar", "world", both (Everything) or none (Nothing).
    // Every contact in this extension is on the avatar, so it is of the
    // avatar kind. A Sender and a Receiver meet only when each one's
    // ContentTypes hold the other's kind. Schema 1 has no ContentTypes; a
    // reader takes both kinds, as an exporter before schema 2 wrote every
    // contact. Write keeps schema 1 when every contact detects both kinds.
    //
    // Omitted counts what the exporter left out: contactLimit, Receivers
    // past the first MaximumReceivers in hierarchy order; senderLimit,
    // Senders past the first MaximumSenders; unknownShape, contacts of a
    // shape this exporter does not know, and unknownReceiverType, Receivers
    // of a Receiver Type it does not know, both left out whole; tagLimit,
    // tags past the first MaximumTags of a contact or longer than
    // MaximumTagLength; parameterLength, Receivers written with an empty
    // Parameter because theirs was longer than MaximumParameterLength.
    public sealed class AvatarContactsData
    {
        public const string Extension = "VRVLOG_avatar_contacts";
        public const int SchemaVersion = 2;
        // The Receivers the app solves per avatar; the exporter counts more as contactLimit.
        public const int MaximumReceivers = 64;
        public const int MaximumSenders = 4096;
        public const int MaximumTags = 64;
        public const int MaximumTagLength = 1024;
        // The longest parameter read, as other contracts limit their strings.
        public const int MaximumParameterLength = 1024;
        public static readonly string[] Shapes = { "sphere", "capsule" };
        public static readonly string[] ReceiverTypes = { "constant", "onEnter", "proximity" };
        // The kinds a contact may detect, in the order they are written.
        public static readonly string[] ContentKinds = { "avatar", "world" };
        // The order the omitted kinds are written in. A newer exporter adds
        // kinds at the end; a reader keeps those it does not know (see Read).
        public static readonly string[] OmittedKinds = { "contactLimit", "senderLimit", "unknownShape", "unknownReceiverType", "tagLimit", "parameterLength" };
        // The omitted kinds a reader takes, those it does not know included.
        public const int MaximumOmittedKinds = 64;

        public readonly List<Contact> Senders = new List<Contact>();
        public readonly List<Contact> Receivers = new List<Contact>();
        public readonly List<Omission> Omitted = new List<Omission>();

        public sealed class Contact
        {
            public int Node = -1;
            public string Shape = "sphere";
            public double Radius, Height;
            public double[] Position = { 0, 0, 0 };
            public double[] Rotation = { 0, 0, 0, 1 };
            public readonly List<string> Tags = new List<string>();
            public bool Active = true;
            // The kinds it detects, in ContentKinds order; both by default.
            public readonly List<string> ContentTypes = new List<string>(ContentKinds);
            // Receivers only.
            public string Type = "constant";
            public string Parameter = "";
            public bool AllowSelf, AllowOthers, LocalOnly;
            public double MinVelocity;
        }

        public sealed class Omission
        {
            public string Kind;
            public int Count;
        }

        static readonly string[] SenderKeys1 = { "node", "shape", "radius", "height", "position", "rotation", "tags", "active" };
        static readonly string[] ReceiverExtra = { "type", "parameter", "allowSelf", "allowOthers", "localOnly", "minVelocity" };
        static readonly string[] SenderKeys = SenderKeys1.Concat(new[] { "contentTypes" }).ToArray();
        static readonly string[] ReceiverKeys1 = SenderKeys1.Concat(ReceiverExtra).ToArray();
        static readonly string[] ReceiverKeys = SenderKeys.Concat(ReceiverExtra).ToArray();

        public static Dictionary<string, object> Write(AvatarContactsData data)
        {
            if (data == null) throw Json.Bad();
            // Schema 1 when every contact detects both kinds: it means the
            // same, and apps that read only schema 1 keep the contacts.
            var version = data.Senders.Concat(data.Receivers).All(c => c != null && c.ContentTypes.SequenceEqual(ContentKinds)) ? 1 : SchemaVersion;
            var result = new Dictionary<string, object>
            {
                ["schemaVersion"] = (long)version,
                ["senders"] = data.Senders.Select(c => (object)WriteContact(c, false, version)).ToList(),
                ["receivers"] = data.Receivers.Select(c => (object)WriteContact(c, true, version)).ToList(),
                ["omitted"] = data.Omitted.Select(o => (object)new Dictionary<string, object> { ["kind"] = o.Kind, ["count"] = (long)o.Count }).ToList(),
            };
            Read(result); // The exporter and runtime enforce the same contract.
            return result;
        }

        static Dictionary<string, object> WriteContact(Contact c, bool receiver, int version)
        {
            if (c == null || c.Position == null || c.Rotation == null) throw Json.Bad();
            var entry = new Dictionary<string, object>
            {
                ["node"] = (long)c.Node, ["shape"] = c.Shape, ["radius"] = c.Radius, ["height"] = c.Height,
                ["position"] = c.Position.Select(v => (object)v).ToList(), ["rotation"] = c.Rotation.Select(v => (object)v).ToList(),
                ["tags"] = c.Tags.Select(t => (object)t).ToList(), ["active"] = c.Active,
            };
            if (version > 1) entry["contentTypes"] = c.ContentTypes.Select(t => (object)t).ToList();
            if (receiver)
            {
                entry["type"] = c.Type; entry["parameter"] = c.Parameter; entry["allowSelf"] = c.AllowSelf;
                entry["allowOthers"] = c.AllowOthers; entry["localOnly"] = c.LocalOnly; entry["minVelocity"] = c.MinVelocity;
            }
            return entry;
        }

        public static AvatarContactsData Read(object value)
        {
            var root = Json.Obj(value, "schemaVersion", "senders", "receivers", "omitted");
            var version = Json.Integer(root["schemaVersion"]);
            if (version != 1 && version != SchemaVersion) throw Json.Bad();
            var data = new AvatarContactsData();
            foreach (var raw in Json.Arr(root["senders"], 0, MaximumSenders)) data.Senders.Add(ReadContact(raw, false, version));
            foreach (var raw in Json.Arr(root["receivers"], 0, MaximumReceivers)) data.Receivers.Add(ReadContact(raw, true, version));
            // Each kind once with a count: the known kinds in OmittedKinds
            // order, then the kinds a newer exporter added.
            var known = -1;
            var newer = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in Json.Arr(root["omitted"], 0, MaximumOmittedKinds))
            {
                var o = Json.Obj(raw, "kind", "count");
                var kind = Json.Text(o["kind"]);
                var count = Json.NonNegative(o["count"]);
                if (count == 0) throw Json.Bad();
                var at = Array.IndexOf(OmittedKinds, kind);
                if (at < 0 ? !newer.Add(kind) : at <= known || newer.Count > 0) throw Json.Bad();
                known = Math.Max(known, at);
                data.Omitted.Add(new Omission { Kind = kind, Count = count });
            }
            return data;
        }

        static Contact ReadContact(object raw, bool receiver, int version)
        {
            var o = Json.Obj(raw, version == 1 ? receiver ? ReceiverKeys1 : SenderKeys1 : receiver ? ReceiverKeys : SenderKeys);
            var c = new Contact
            {
                Node = Json.Integer(o["node"]) is var node && node >= -1 ? node : throw Json.Bad(),
                Shape = Choice(o["shape"], Shapes),
                Radius = NonNegative(o["radius"]), Height = NonNegative(o["height"]),
                Position = Numbers(o["position"], 3), Rotation = Numbers(o["rotation"], 4),
            };
            foreach (var tag in Json.Arr(o["tags"], 0, MaximumTags)) c.Tags.Add(Json.Text(tag));
            c.Active = Flag(o["active"]);
            if (version > 1)
            {
                // Each kind once, in ContentKinds order.
                c.ContentTypes.Clear();
                var last = -1;
                foreach (var kind in Json.Arr(o["contentTypes"], 0, ContentKinds.Length))
                {
                    var at = Array.IndexOf(ContentKinds, Choice(kind, ContentKinds));
                    if (at <= last) throw Json.Bad();
                    last = at;
                    c.ContentTypes.Add(ContentKinds[at]);
                }
            }
            if (receiver)
            {
                c.Type = Choice(o["type"], ReceiverTypes);
                c.Parameter = o["parameter"] is string s && s.Length <= MaximumParameterLength ? s : throw Json.Bad();
                c.AllowSelf = Flag(o["allowSelf"]); c.AllowOthers = Flag(o["allowOthers"]); c.LocalOnly = Flag(o["localOnly"]);
                c.MinVelocity = NonNegative(o["minVelocity"]);
            }
            return c;
        }

        static string Choice(object value, string[] choices) =>
            value is string s && Array.IndexOf(choices, s) >= 0 ? s : throw Json.Bad();
        static double[] Numbers(object value, int count) => Json.Arr(value, count, count).Select(Json.Number).ToArray();
        static double NonNegative(object value) { var v = Json.Number(value); return v >= 0 ? v : throw Json.Bad(); }
        static bool Flag(object value) => value is bool b ? b : throw Json.Bad();

        static readonly ContractJson Json = new ContractJson("Avatar contact data is invalid or exceeds the supported limits.");
    }
}
