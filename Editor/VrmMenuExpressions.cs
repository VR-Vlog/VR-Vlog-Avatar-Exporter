using System;
using System.Collections.Generic;
using System.Linq;
using VRVlog.Expressions;
using VRVlog.FaceTracking;

namespace VRVlog.LilToonExporter
{
    internal static class VrmMenuExpressions
    {
        internal sealed class Expression
        {
            internal string Name;
            // The text emotion inference reads (the menu path, e.g. "Smile / 1");
            // null reads Name.
            internal string InferenceName;
            // The name Add registered, with any duplicate-name suffix.
            internal string RegisteredName;
            // Set by Add when this face is written as an identical face's
            // registered name instead (RegisteredName stays null).
            internal string MergedInto;
            // Where the expression came from (ExpressionSource), listed in the
            // expression animation extension.
            internal string Source = ExpressionSource.Menu;
            // The gesture clip this face plays, if any (VrChatExpressionMenu.Entry.Clip).
            internal UnityEngine.Object Clip = null;
            // Original BlendShape names this face moves away from rest, with
            // the weight (0-100) it ends on. Emotion inference reads them when
            // the menu label says nothing; the final binds may use baked or
            // renamed targets instead.
            internal readonly List<(string Shape, float Weight)> Shapes = new List<(string Shape, float Weight)>();
            internal readonly List<string> Targets = new List<string>();
            // Shapes on the export copies that reproduce a channel by
            // themselves: the final morph target scaled by Weight.
            internal readonly List<(UnityEngine.SkinnedMeshRenderer Renderer, string Shape, float Weight)> Direct =
                new List<(UnityEngine.SkinnedMeshRenderer Renderer, string Shape, float Weight)>();
            internal ExpressionAnimationData Animation = null;
            // Animation points that move an original shape of the export copy.
            // Other points name a baked morph (Point.Target) or move nothing.
            internal readonly Dictionary<ExpressionAnimationData.Point, (UnityEngine.SkinnedMeshRenderer Renderer, string Shape)> DirectPoints =
                new Dictionary<ExpressionAnimationData.Point, (UnityEngine.SkinnedMeshRenderer Renderer, string Shape)>();
            // The animation ends on the neutral face; the VRM expression only
            // holds a zero marker that keeps it selectable.
            internal bool EndsNeutral = false;
            // Bone and visibility curves the face plays, with the clock they
            // share with Animation. The exporter sets each Node after export.
            internal readonly List<TransformTrack> Transforms = new List<TransformTrack>();
            // The standard expression (ExpressionAnimationData.PresetTransformNames)
            // whose bones and visibility these Transforms are, held at time 0;
            // null for a custom face. Name is then only the label for warnings.
            internal string Preset = null;
            internal double TransformDuration = 0;
            internal bool TransformLoop = false;

            // The time of Animation that the VRM expression shows (ClipFaceTime);
            // unset, the end of the animation.
            internal double? FaceTime { get; set; }

            // The animation's shape at FaceTime: per channel the two points
            // Channel.Weights picks, at 1 - blend and blend. Points that move
            // nothing and zero weights are left out. The value is read as
            // ClipFaceTime.Value does, so a held value is its key value.
            internal IEnumerable<(ExpressionAnimationData.Point Point, float Weight)> FinalPoints()
            {
                if (Animation == null) yield break;
                foreach (var channel in Animation.Channels)
                {
                    var value = FaceTime == null ? channel.Curve.Evaluate(Animation.Duration)
                        : ClipFaceTime.Value(channel.Curve, FaceTime.Value, Animation.Duration);
                    // As Channel.Weights, from the value.
                    var right = 1;
                    while (right < channel.Points.Count - 1 && value > channel.Points[right].Value) right++;
                    var left = right - 1;
                    var blend = (float)Math.Max(0, Math.Min(1,
                        (value - channel.Points[left].Value) / (channel.Points[right].Value - channel.Points[left].Value)));
                    if (1f - blend != 0f && Moves(channel.Points[left])) yield return (channel.Points[left], 1f - blend);
                    if (blend != 0f && Moves(channel.Points[right])) yield return (channel.Points[right], blend);
                }
            }

            bool Moves(ExpressionAnimationData.Point point) => point.Target != null || point.Morph != null || DirectPoints.ContainsKey(point);
        }

        // One property of one object in Unity's local space (one curve per
        // component, x y z (w)). Add writes it in glTF's: UniVRM mirrors X.
        internal sealed class TransformTrack
        {
            // The GameObject on the export copy, and its path for warnings.
            internal UnityEngine.Object Target = null;
            internal string Path = null;
            internal string Property = null;
            // The frame a position, rotation or scale was read in (null for a visibility).
            internal LocalFrame? Frame = null;
            internal readonly List<ExpressionAnimationData.Curve> Curves = new List<ExpressionAnimationData.Curve>();
            internal int Node = -1;
        }

        // Position (-x, y, z), euler (x, -y, -z), quaternion (x, -y, -z, w).
        static bool Mirrored(string property, int component) =>
            property == ExpressionTransformAnimation.Translation ? component == 0 :
            (property == ExpressionTransformAnimation.Euler || property == ExpressionTransformAnimation.Rotation) && (component == 1 || component == 2);

        static ExpressionAnimationData.Curve Negated(ExpressionAnimationData.Curve curve)
        {
            var result = new ExpressionAnimationData.Curve { PreWrap = curve.PreWrap, PostWrap = curve.PostWrap };
            foreach (var key in curve.Keys)
                result.Keys.Add(new ExpressionAnimationData.Key
                {
                    Time = key.Time, Value = -key.Value, InTangent = -key.InTangent, OutTangent = -key.OutTangent,
                    InWeight = key.InWeight, OutWeight = key.OutWeight
                });
            return result;
        }

        // Resolves a direct reference through the optimizer route captured
        // before export, so renamed or merged shapes keep their binding.
        internal interface IDirectBindings
        {
            Dictionary<string, object> MenuBinding(Dictionary<string, object> json, UnityEngine.SkinnedMeshRenderer renderer, string shape, float weight);
        }

        // The expressions Add registered, by final name, with the text emotion
        // inference reads for each: the same text as before names lost their
        // menu path, so a "Smile" submenu still makes its item "1" happy.
        internal static Dictionary<string, string> EmotionCandidates(IEnumerable<Expression> expressions) =>
            (expressions ?? Enumerable.Empty<Expression>()).Where(e => e.RegisteredName != null)
                .ToDictionary(e => e.RegisteredName, e => e.InferenceName ?? e.Name, StringComparer.Ordinal);

        // The original shapes each registered expression moves, by final name.
        internal static Dictionary<string, IReadOnlyList<(string Shape, float Weight)>> EmotionShapes(IEnumerable<Expression> expressions) =>
            (expressions ?? Enumerable.Empty<Expression>()).Where(e => e.RegisteredName != null && e.Shapes.Count > 0)
                .ToDictionary(e => e.RegisteredName, e => (IReadOnlyList<(string Shape, float Weight)>)e.Shapes, StringComparer.Ordinal);

        static readonly HashSet<string> PresetNames = new HashSet<string>(
            Enum.GetNames(typeof(VRVlog.LilToonExporter.Vendor.UniVRM10.ExpressionPreset)).Where(name => name != "custom"), StringComparer.Ordinal);

        // A custom expression must not take a VRM 1.0 preset name (UniVRM keys
        // imported expressions by name, so custom "happy" would collide with
        // the preset) or a face tracking channel name (the app and the
        // tracking output would read it as that channel, and a tracking
        // profile refuses to replace an existing expression). The app drops
        // the whole expression animation extension when a listed name is a
        // preset (exact, case-sensitive), a Perfect Sync or Unified
        // Expressions channel by its own matching, or the rest clip it adds
        // for Unified Expressions; each of those is reserved here.
        internal static bool Reserved(string name) =>
            PresetNames.Contains(name) || TrackingExpressionNames.IsPerfectSync(name) ||
            UnifiedExpressionRegistry.TryCanonicalize(name, out _) || IsUnifiedRest(name);

        // The app names its rest clip RestPrefix, then RestPrefix2, RestPrefix3...
        static bool IsUnifiedRest(string name) =>
            name != null && name.StartsWith(UnifiedExpressionRegistry.RestPrefix, StringComparison.Ordinal) &&
            name.Skip(UnifiedExpressionRegistry.RestPrefix.Length).All(c => c >= '0' && c <= '9');

        // name, or name (2), name (3)... when taken or reserved.
        internal static string UniqueName(string name, Func<string, bool> taken)
        {
            var result = name;
            var suffix = 2;
            while (taken(result) || Reserved(result)) result = name + " (" + suffix++ + ")";
            return result;
        }

        // Register only actual menu entries. Each one binds its composite
        // targets at full weight, the original shapes it moves linearly at
        // their own weight, and its animation's shape at FaceTime;
        // raw shapes do not become selectable expressions. The animation
        // extension (schema 2) lists every registered expression with its
        // source and refers to morphs by node and morph target index.
        // presets (Expression.Preset) are written under "presetTransforms": the
        // bones and visibility of standard expressions, which a VRM expression
        // cannot hold. Their binds stay where the export put them.
        internal static byte[] Add(byte[] bytes, IList<Expression> expressions, IDirectBindings direct = null, ICollection<string> warnings = null,
            IReadOnlyList<Expression> presets = null)
        {
            presets = presets?.Where(preset => preset.Transforms.Count > 0).ToList() ?? new List<Expression>();
            if (expressions.Count == 0 && presets.Count == 0) return bytes;
            var glb = GlbDocument.Read(bytes);
            var vrm = (Dictionary<string, object>)((Dictionary<string, object>)glb.Json["extensions"])["VRMC_vrm"];
            var root = Object(vrm, "expressions");
            var custom = Object(root, "custom");
            var nodes = (List<object>)glb.Json["nodes"];
            var meshes = (List<object>)glb.Json["meshes"];
            var document = new ExpressionAnimationDocument();
            var built = new List<(Expression Expression, List<object> Binds, ExpressionAnimationData Animation)>();
            var transformsOf = new Dictionary<Expression, ExpressionTransformAnimation>();
            foreach (var expression in expressions)
            {
                expression.RegisteredName = null;
                expression.MergedInto = null;
                ExpressionAnimationData.MorphReference Named(string target)
                {
                    var matches = new List<ExpressionAnimationData.MorphReference>();
                    for (var nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
                    {
                        var node = (Dictionary<string, object>)nodes[nodeIndex];
                        if (!node.TryGetValue("mesh", out var meshIndex)) continue;
                        var mesh = (Dictionary<string, object>)meshes[Convert.ToInt32(meshIndex)];
                        if (!mesh.TryGetValue("extras", out var extras) || !((Dictionary<string, object>)extras).TryGetValue("targetNames", out var rawNames)) continue;
                        var names = (List<object>)rawNames;
                        for (var i = 0; i < names.Count; i++)
                        {
                            if (!string.Equals(names[i] as string, target, StringComparison.Ordinal)) continue;
                            foreach (Dictionary<string, object> primitive in (List<object>)mesh["primitives"])
                                if (!primitive.TryGetValue("targets", out var targets) || ((List<object>)targets).Count != names.Count)
                                    throw new InvalidOperationException("表情の出力先モーフ数が一致しません: " + expression.Name);
                            matches.Add(new ExpressionAnimationData.MorphReference { Node = nodeIndex, Index = i });
                        }
                    }
                    if (matches.Count != 1) throw new InvalidOperationException("表情の出力先を一意に特定できません: " + expression.Name);
                    return matches.Single();
                }
                if ((expression.Direct.Count > 0 || expression.DirectPoints.Count > 0) && direct == null)
                    throw new InvalidOperationException("表情の元BlendShapeの出力先を解決できません: " + expression.Name);
                var binds = new List<object>();
                void Bind(Dictionary<string, object> bind, string shape)
                {
                    // Merged source shapes keep the first declaration only,
                    // as UniVRM would otherwise apply one target twice. One
                    // merged target cannot hold two weights; say which was kept.
                    var first = binds.Cast<Dictionary<string, object>>().FirstOrDefault(b => Convert.ToInt64(b["node"]) == Convert.ToInt64(bind["node"]) &&
                        Convert.ToInt64(b["index"]) == Convert.ToInt64(bind["index"]));
                    if (first != null)
                    {
                        if (Math.Abs(Convert.ToDouble(first["weight"]) - Convert.ToDouble(bind["weight"])) > 1e-4)
                            warnings?.Add("表情「" + expression.Name + "」で、最適化ツールが1つにまとめたシェイプキー「" + shape +
                                "」に別々の値が指定されていたため、最初の値だけを使いました。");
                        return;
                    }
                    binds.Add(bind);
                }
                Dictionary<string, object> Weighted(ExpressionAnimationData.MorphReference morph, double weight) =>
                    new Dictionary<string, object> { ["node"] = (long)morph.Node, ["index"] = (long)morph.Index, ["weight"] = weight };
                foreach (var target in expression.Targets) Bind(Weighted(Named(target), 1.0), target);
                foreach (var (renderer, shape, weight) in expression.Direct) Bind(direct.MenuBinding(glb.Json, renderer, shape, weight), shape);
                var fixedMorphs = binds.Cast<Dictionary<string, object>>().Select(b => (Convert.ToInt32(b["node"]), Convert.ToInt32(b["index"]))).ToList();
                ExpressionAnimationData animation = null;
                if (expression.Animation != null)
                {
                    // Copy the program with every point resolved to its output
                    // node and morph target index; null points stay null.
                    var resolved = new Dictionary<ExpressionAnimationData.Point, ExpressionAnimationData.MorphReference>();
                    animation = new ExpressionAnimationData { Duration = expression.Animation.Duration, Loop = expression.Animation.Loop };
                    foreach (var channel in expression.Animation.Channels)
                    {
                        var copy = new ExpressionAnimationData.Channel { Curve = channel.Curve };
                        foreach (var point in channel.Points)
                        {
                            ExpressionAnimationData.MorphReference morph = null;
                            if (point.Target != null) morph = Named(point.Target);
                            else if (expression.DirectPoints.TryGetValue(point, out var shape))
                            {
                                var bind = direct.MenuBinding(glb.Json, shape.Renderer, shape.Shape, 1f);
                                morph = new ExpressionAnimationData.MorphReference { Node = Convert.ToInt32(bind["node"]), Index = Convert.ToInt32(bind["index"]) };
                            }
                            else if (point.Morph != null) morph = point.Morph;
                            if (morph != null) resolved.Add(point, morph);
                            copy.Points.Add(new ExpressionAnimationData.Point { Value = point.Value, Morph = morph });
                        }
                        animation.Channels.Add(copy);
                    }
                    foreach (var (point, weight) in expression.FinalPoints())
                        Bind(Weighted(resolved[point], weight), point.Target ?? (expression.DirectPoints.TryGetValue(point, out var source) ? source.Shape : null));
                    var morphs = resolved.Values.Select(morph => (morph.Node, morph.Index)).ToList();
                    if (morphs.Distinct().Count() != morphs.Count || morphs.Any(fixedMorphs.Contains))
                    {
                        // An optimizer merged two animated shapes, or an
                        // animated shape and a fixed one, into one morph; the
                        // app could not move them apart. Keep the VRM
                        // expression (its face time) without the motion.
                        warnings?.Add(expression.Name + ": 表情のアニメーションが動かす変形が書き出し時にまとめられたため、アニメーションを省いて動かない顔だけを登録しました。");
                        animation = null;
                    }
                }
                ExpressionTransformAnimation transforms = null;
                if (expression.Transforms.Count > 0)
                {
                    // One clock with the BlendShape program when there is one.
                    transforms = GltfTransforms(expression, nodes.Count, null,
                        animation?.Duration ?? expression.TransformDuration, animation?.Loop ?? expression.TransformLoop);
                    transformsOf.Add(expression, transforms);
                }
                if (binds.Count == 0 && transforms == null)
                {
                    // A face that only moved bones or visibility, all of which
                    // the export left out, has nothing to write.
                    if (expression.Targets.Count == 0 && expression.Direct.Count == 0 && expression.Animation == null) continue;
                    throw new InvalidOperationException("表情の出力先がありません: " + expression.Name);
                }
                built.Add((expression, binds, animation));
            }
            foreach (var preset in presets)
            {
                if (!ExpressionAnimationData.PresetTransformNames.Contains(preset.Preset))
                    throw new InvalidOperationException("ボーンを書き出せない標準の表情です: " + preset.Preset);
                document.PresetTransforms.Add(GltfTransforms(preset, nodes.Count, preset.Preset, 0, false));
            }
            // Every face lost its bones and visibility to the export: the file
            // stays as it is without the extension.
            if (built.Count == 0 && document.PresetTransforms.Count == 0) return bytes;
            // Faces that write the same binds (same morphs, exactly the same
            // weights) and the same motion are one face to the app, whatever
            // their clip, label or source: the same clip under two menu items,
            // two clips with the same values, one gesture clip on both hands.
            // The group is written once, where its first face is, under the
            // name of the face whose label emotion inference reads (an
            // emotion first, then neutral), else the first; the others stay
            // unregistered with MergedInto set to that name. A face that moves
            // bones or visibility is always its own.
            var groups = new List<List<(Expression Expression, List<object> Binds, ExpressionAnimationData Animation)>>();
            foreach (var item in built)
            {
                var group = transformsOf.ContainsKey(item.Expression) ? null : groups.FirstOrDefault(g => !transformsOf.ContainsKey(g[0].Expression) &&
                    SameBinds(g[0].Binds, item.Binds) && SameAnimation(g[0].Animation, item.Animation));
                if (group != null) group.Add(item);
                else groups.Add(new List<(Expression Expression, List<object> Binds, ExpressionAnimationData Animation)> { item });
            }
            var kept = groups.Select(group => (Group: group, Face: KeptFace(group))).ToList();
            // A prefix or suffix every written name shares is left out
            // (ExpressionNameAffix). Every reference below takes the final
            // name: the extension, RegisteredName and MergedInto.
            var names = ExpressionNameAffix.Trim(kept.Select(item => item.Face.Expression.Name).ToArray(),
                candidate => Reserved(candidate) || custom.ContainsKey(candidate));
            // The name carries no source prefix; the extension lists the
            // source. Recorded and authored custom faces keep their names.
            // Names are given in the list's order, so a duplicate-name suffix
            // stays on the same face whatever the order written below.
            var taken = new HashSet<string>(custom.Keys, StringComparer.Ordinal);
            var finalNames = new string[kept.Count];
            for (var index = 0; index < kept.Count; index++)
                taken.Add(finalNames[index] = UniqueName(names[index], taken.Contains));
            // The faces are written by source (SourceRank): hand gesture
            // faces, FaceEmo's, then the others without bones or visibility
            // and the others with them, each group in the list's order. A
            // merged group goes where its earliest-ranked face goes and is
            // listed under that face's source, so each face appears once.
            document.Order = ExpressionAnimationDocument.SourceOrder;
            var written = Enumerable.Range(0, kept.Count)
                .Select(index => (Index: index, Source: kept[index].Group.Select(item => item.Expression.Source)
                    .OrderBy(source => SourceRank(source, transformsOf.ContainsKey(kept[index].Face.Expression))).First()))
                .OrderBy(item => SourceRank(item.Source, transformsOf.ContainsKey(kept[item.Index].Face.Expression)))
                .ThenBy(item => item.Index).ToList();
            // The custom expressions already in the file count among the
            // others: after the hand gesture and FaceEmo faces, before the
            // faces written here without bones or visibility.
            var existing = custom.ToArray();
            custom.Clear();
            void PlaceExisting()
            {
                foreach (var pair in existing) custom.Add(pair.Key, pair.Value);
                existing = Array.Empty<KeyValuePair<string, object>>();
            }
            foreach (var (index, source) in written)
            {
                if (SourceRank(source, transformsOf.ContainsKey(kept[index].Face.Expression)) >= OthersRank) PlaceExisting();
                var group = kept[index].Group;
                var (expression, binds, animation) = kept[index].Face;
                var name = finalNames[index];
                // A face with no binds moves only bones or visibility. It
                // leaves blink, mouth and gaze to tracking, so an app that
                // ignores transforms shows the face unchanged.
                var hold = binds.Count > 0 ? "block" : "none";
                custom.Add(name, new Dictionary<string, object>
                {
                    ["morphTargetBinds"] = binds, ["isBinary"] = true,
                    ["overrideBlink"] = hold, ["overrideMouth"] = hold, ["overrideLookAt"] = hold
                });
                document.Expressions.Add(new ExpressionSource { Expression = name, Source = source });
                expression.RegisteredName = name;
                foreach (var other in group) if (other.Expression != expression) other.Expression.MergedInto = name;
                if (animation != null)
                {
                    animation.Expression = name; // Includes any duplicate-name suffix.
                    if (expression.Animation != null) expression.Animation.Expression = name;
                    document.Animations.Add(animation);
                }
                if (transformsOf.TryGetValue(expression, out var transforms))
                {
                    transforms.Expression = name;
                    document.Transforms.Add(transforms);
                }
            }
            PlaceExisting();
            glb.PlaceExtension(ExpressionAnimationData.Extension, ExpressionAnimationData.WriteDocument(document), "既存の表情アニメーション拡張を上書きできません。");
            return glb.Write();
        }

        // The face's tracks on their output nodes, in glTF's space.
        static ExpressionTransformAnimation GltfTransforms(Expression expression, int nodeCount, string name, double duration, bool loop)
        {
            var transforms = new ExpressionTransformAnimation { Expression = name, Duration = duration, Loop = loop };
            foreach (var track in expression.Transforms)
            {
                if (track.Node < 0 || track.Node >= nodeCount)
                    throw new InvalidOperationException("表情のボーンの出力先がありません: " + expression.Name + " / " + track.Path);
                var copy = new ExpressionTransformAnimation.Track { Node = track.Node, Property = track.Property };
                copy.Curves.AddRange(track.Curves.Select((curve, component) => Mirrored(track.Property, component) ? Negated(curve) : curve));
                transforms.Tracks.Add(copy);
            }
            return transforms;
        }

        // The written order of the custom faces (ExpressionAnimationDocument.SourceOrder).
        const int OthersRank = 2;
        internal static int SourceRank(string source, bool withTransforms) =>
            source == ExpressionSource.Gesture ? 0 : source == ExpressionSource.FaceEmo ? 1 : withTransforms ? OthersRank + 1 : OthersRank;

        static (Expression Expression, List<object> Binds, ExpressionAnimationData Animation) KeptFace(
            List<(Expression Expression, List<object> Binds, ExpressionAnimationData Animation)> group)
        {
            string Text((Expression Expression, List<object> Binds, ExpressionAnimationData Animation) item) =>
                item.Expression.InferenceName ?? item.Expression.Name;
            var emotion = group.Select((item, order) => (item, order, match: ExpressionNameInference.MatchMenuPath(Text(item))))
                .Where(entry => entry.match != null).OrderBy(entry => entry.match.Value.Tier).ThenBy(entry => entry.order).Select(entry => entry.item);
            var neutral = group.Where(item => ExpressionNameInference.MatchNeutralMenuPath(Text(item)));
            return emotion.Concat(neutral).Concat(group).First();
        }

        // Binds hold each output morph once (Bind keeps the first), so equal
        // sets mean the same face; weights compare exactly.
        static bool SameBinds(List<object> first, List<object> second) =>
            first.Count == second.Count && first.All(bind => second.Any(other => SameBind(bind, other)));

        static bool SameBind(object first, object second)
        {
            var a = (Dictionary<string, object>)first;
            var b = (Dictionary<string, object>)second;
            return Convert.ToInt64(a["node"]) == Convert.ToInt64(b["node"]) && Convert.ToInt64(a["index"]) == Convert.ToInt64(b["index"]) &&
                Convert.ToDouble(a["weight"]).Equals(Convert.ToDouble(b["weight"]));
        }

        // Equal as written: duration, loop, every curve key and every point's
        // value and output morph.
        static bool SameAnimation(ExpressionAnimationData first, ExpressionAnimationData second)
        {
            if (first == null || second == null) return first == second;
            if (!first.Duration.Equals(second.Duration) || first.Loop != second.Loop || first.Channels.Count != second.Channels.Count) return false;
            for (var c = 0; c < first.Channels.Count; c++)
            {
                var a = first.Channels[c];
                var b = second.Channels[c];
                if (a.Curve.PreWrap != b.Curve.PreWrap || a.Curve.PostWrap != b.Curve.PostWrap ||
                    a.Curve.Keys.Count != b.Curve.Keys.Count || a.Points.Count != b.Points.Count) return false;
                for (var k = 0; k < a.Curve.Keys.Count; k++)
                {
                    var p = a.Curve.Keys[k];
                    var q = b.Curve.Keys[k];
                    if (!p.Time.Equals(q.Time) || !p.Value.Equals(q.Value) || !Nullable.Equals(p.InTangent, q.InTangent) ||
                        !Nullable.Equals(p.OutTangent, q.OutTangent) || !p.InWeight.Equals(q.InWeight) || !p.OutWeight.Equals(q.OutWeight)) return false;
                }
                for (var i = 0; i < a.Points.Count; i++)
                {
                    var p = a.Points[i];
                    var q = b.Points[i];
                    if (!p.Value.Equals(q.Value) || (p.Morph == null) != (q.Morph == null) ||
                        p.Morph != null && (p.Morph.Node != q.Morph.Node || p.Morph.Index != q.Morph.Index)) return false;
                }
            }
            return true;
        }

        private static Dictionary<string, object> Object(Dictionary<string, object> parent, string key)
        {
            if (!parent.TryGetValue(key, out var value)) parent[key] = value = new Dictionary<string, object>();
            return value as Dictionary<string, object> ?? throw new InvalidOperationException("Invalid VRM expression object: " + key);
        }
    }
}
