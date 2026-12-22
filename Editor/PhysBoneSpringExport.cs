using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using VRVlog.LilToonExporter.Vendor.UniGLTF.SpringBoneJobs;
using VRVlog.LilToonExporter.Vendor.UniVRM10;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using static VRVlog.LilToonExporter.NumericChecks;

namespace VRVlog.LilToonExporter
{
    // Optional SDK bridge. Only the owned, post-NDMF export copy is changed.
    internal static class PhysBoneSpringExport
    {
        internal const string PhysBoneType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        internal const string ColliderType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";
        internal const string EndpointName = "VRVlog Spring Endpoint";

        internal sealed class Result
        {
            internal int Sources, Converted, Chains, Joints, Colliders, Skipped;
            internal int ExistingChains, ExistingJoints, ExistingColliders;
        }

        internal static bool IsPhysBone(Component component) => component != null && component.GetType().FullName == PhysBoneType;
        static bool Active(Component component) => component != null && component.gameObject.activeInHierarchy &&
            (!(component is Behaviour behaviour) || behaviour.enabled);

        // Do not let a removed explicit root become the SDK's implicit root.
        internal static void PruneRemovedRoots(GameObject copy, Func<Transform, bool> removed, ICollection<string> warnings)
        {
            foreach (var component in copy.GetComponentsInChildren<Component>(true).Where(IsPhysBone).ToArray())
            {
                var root = Read<Transform>(component, "rootTransform", null);
                if (root == null || !removed(root) || removed(component.transform)) continue;
                warnings?.Add(component.name + ": 除外したボーンを対象とするPhysBoneを省略しました。");
                Object.DestroyImmediate(component);
            }
        }

        internal static Result Convert(GameObject source, GameObject copy, ICollection<string> warnings, ExportFallbackReport fallbacks = null)
        {
            if (source == null || copy == null || source == copy || copy.transform.IsChildOf(source.transform) ||
                source.transform.IsChildOf(copy.transform) || EditorUtility.IsPersistent(copy))
                throw new InvalidOperationException("揺れ物変換には元アバターから独立した一時コピーが必要です。");
            var components = copy.GetComponentsInChildren<Component>(true).Where(IsPhysBone).ToArray();
            var result = new Result { Sources = components.Length };
            if (components.Length == 0)
            {
                PreserveRootColliders(copy, warnings);
                return result;
            }
            var instance = copy.GetComponent<Vrm10Instance>() ?? copy.AddComponent<Vrm10Instance>();
            var authored = instance.SpringBone.Springs.Where(s => s != null).ToArray();
            result.ExistingChains = authored.Length;
            result.ExistingJoints = authored.Sum(s => Math.Max(0, s.Joints.Count - 1));
            result.ExistingColliders = copy.GetComponentsInChildren<VRM10SpringBoneCollider>().Length;
            // Reserve authored terminals and the implicit nodes between joints too.
            // VRM prohibits sharing any joint, including an otherwise unused tail.
            var existing = new HashSet<Transform>();
            foreach (var spring in authored)
            {
                Transform previous = null;
                foreach (var joint in spring.Joints.Where(j => j != null))
                {
                    RequireLocal(copy, joint.transform);
                    existing.Add(joint.transform);
                    if (previous != null && joint.transform != previous && joint.transform.IsChildOf(previous))
                        for (var node = joint.transform.parent; node != previous; node = node.parent)
                            existing.Add(node);
                    previous = joint.transform;
                }
            }
            // Freeze the authored hierarchy before any virtual endpoints/collider
            // anchors are created. One conversion must never extend another PB.
            var children = copy.GetComponentsInChildren<Transform>(true)
                .ToDictionary(t => t, t => t.Cast<Transform>().Where(c => c.gameObject.activeInHierarchy).ToArray());
            // VRChat's Ignore Other Phys Bones skips the root of every other PhysBone
            // on the avatar, enabled or not, so a disabled PB still keeps its bones
            // out of the PB above it. Only active PBs are converted.
            var roots = components.ToDictionary(c => c, c => Root(c));
            var body = BodyBones(copy);
            var plans = new List<SpringPlan>();
            foreach (var component in components)
            {
                if (!Active(component)) { Skip(result, warnings, component, "無効または非表示"); continue; }
                var root = roots[component];
                RequireLocal(copy, root);
                if (!root.gameObject.activeInHierarchy) { Skip(result, warnings, component, "Root Transformが非表示"); continue; }
                plans.Add(Plan(component, root, roots, children, body, warnings));
            }
            // A more local root owns an overlapping moving joint. For the same
            // root, prefer its attached component, then stable hierarchy/component
            // order. Only actual nonzero moving pairs participate in ownership.
            var owners = new Dictionary<Transform, SpringPlan>();
            foreach (var plan in plans.OrderByDescending(p => p.RootDepth)
                .ThenByDescending(p => p.Source.transform == p.Root))
                foreach (var chain in plan.Chains)
                    for (var i = 0; i < chain.Count - 1; i++)
                        if (HasLength(chain[i], chain[i + 1]) && !existing.Contains(chain[i].Node) && !owners.ContainsKey(chain[i].Node))
                            owners.Add(chain[i].Node, plan);
            var used = new HashSet<Transform>(existing);
            // UniVRM renames duplicate node names with one warning each. Name
            // every generated endpoint uniquely against the frozen hierarchy.
            var names = new HashSet<string>(children.Keys.Select(t => t.name), StringComparer.Ordinal);
            var colliders = new Dictionary<Component, VRM10SpringBoneCollider>();
            foreach (var plan in plans)
            {
                var component = plan.Source;
                // A PhysBone with a value that is not a number is left out only here, before
                // it writes anything: its bones stay its own, so no other PhysBone moves them.
                if (plan.NonFinite != null) { SkipNonFinite(result, warnings, fallbacks, copy, component, plan.NonFinite); continue; }
                List<List<PlannedJoint>> normalized;
                var notes = new List<string>();
                var settings = new Dictionary<Transform, JointSettings>();
                try
                {
                    normalized = Normalize(plan, owners, existing, used, notes);
                    foreach (var chain in normalized)
                        for (var i = 0; i < chain.Count - 1; i++)
                        {
                            // Curve coordinates always use the unsplit source PB.
                            var t = plan.MaximumDepth > 0 ? (float)plan.Depths[chain[i].Node] / plan.MaximumDepth : 0;
                            settings.Add(chain[i].Node, ReadSettings(component, t));
                        }
                }
                catch (NonFiniteException error) { SkipNonFinite(result, warnings, fallbacks, copy, component, error); continue; }
                foreach (var note in notes) warnings?.Add(note);
                if (normalized.Count == 0)
                { Skip(result, warnings, component, "有効な連鎖なし（除外・既存VRM・優先するPhysBone・長さを確認）"); continue; }
                var group = ConvertColliders(component, copy, colliders, instance, warnings, fallbacks);
                foreach (var chain in normalized)
                {
                    AddFollowingTail(chain);
                    var spring = new Vrm10InstanceSpringBone.Spring(component.name);
                    if (group != null) spring.ColliderGroups.Add(group);
                    var settled = Quaternion.identity;
                    for (var i = 0; i < chain.Count; i++)
                    {
                        var point = chain[i];
                        var node = point.Node;
                        if (node == null)
                        {
                            node = new GameObject(UniqueName(names, point.Parent.name + "-" + EndpointName)).transform;
                            node.SetParent(point.Parent, false); node.localPosition = point.Offset;
                        }
                        var joint = node.GetComponent<VRM10SpringBoneJoint>() ?? node.gameObject.AddComponent<VRM10SpringBoneJoint>();
                        if (i < chain.Count - 1)
                        {
                            var bone = chain[i + 1].Position - node.position;
                            if (chain[i + 1].Follows) ApplyFollow(joint, bone);
                            else ApplyForces(joint, settings[node], bone, ref settled);
                            result.Joints++;
                        }
                        spring.Joints.Add(joint);
                    }
                    instance.SpringBone.Springs.Add(spring); result.Chains++;
                }
                result.Converted++;
                ReportApproximations(component, warnings);
            }
            result.Colliders = colliders.Count;
            PreserveRootColliders(copy, warnings);
            warnings?.Add($"PhysBone変換: 元{result.Sources}件 / 変換{result.Converted}件 / 連鎖{result.Chains}件 / 関節{result.Joints}件 / コライダー{result.Colliders}件 / 省略{result.Skipped}件。");
            if (result.Converted > 0 && (result.Chains == 0 || result.Joints == 0))
                throw new InvalidOperationException("PhysBone変換対象から揺れ設定を作成できませんでした。");
            return result;
        }

        // Short enough that the extra tail rarely meets a collider; only its
        // direction matters.
        const float FollowingTailLength = .25f;

        sealed class PlannedJoint
        {
            internal Transform Node, Parent;
            internal Vector3 Offset;
            internal bool Follows;
            internal Vector3 Position => Node != null ? Node.position : Parent.TransformPoint(Offset);
        }

        sealed class SpringPlan
        {
            internal Component Source;
            internal Transform Root;
            internal int RootDepth, MaximumDepth;
            // Set when the shape of the chains has a value that is not a number.
            internal NonFiniteException NonFinite;
            internal readonly List<List<PlannedJoint>> Chains = new List<List<PlannedJoint>>();
            internal readonly Dictionary<Transform, int> Depths = new Dictionary<Transform, int>();
        }

        // Everything from a humanoid bone up to the root is the body: a bone left
        // unmapped between two humanoid bones still carries the limbs under it.
        static HashSet<Transform> BodyBones(GameObject copy)
        {
            var body = new HashSet<Transform>();
            foreach (var bone in ConstraintExport.HumanoidBones(copy))
                for (var node = bone; node != null && body.Add(node); node = node.parent) { }
            return body;
        }

        static SpringPlan Plan(Component source, Transform root, Dictionary<Component, Transform> roots,
            Dictionary<Transform, Transform[]> hierarchy, HashSet<Transform> body, ICollection<string> warnings)
        {
            var plan = new SpringPlan { Source = source, Root = root };
            for (var parent = root.parent; parent != null; parent = parent.parent) plan.RootDepth++;
            var ignored = new HashSet<Transform>(Items(Read<object>(source, "ignoreTransforms", null)).OfType<Transform>());
            if (Read(source, "ignoreOtherPhysBones", true))
                ignored.UnionWith(roots.Where(p => p.Key != source && p.Value != root).Select(p => p.Value));
            Vector3 endpoint;
            try { endpoint = Vector(source, "endpointPosition", Vector3.zero); }
            // Any length will do: the plan is only used to keep the bones its own.
            catch (NonFiniteException error) { plan.NonFinite = error; endpoint = Vector3.up; }
            var multi = EnumNumber(source, "multiChildType", 0);
            if (multi < 0 || multi > 2) throw Unsupported(source, "Multi-Child Type");
            var leftHumanoid = false;
            void Add(List<PlannedJoint> chain) { if (chain.Count >= 2) plan.Chains.Add(chain); }
            void Walk(Transform node, List<PlannedJoint> path, int depth)
            {
                if (depth > 256) throw Unsupported(source, "256段を超えるボーン階層");
                plan.Depths[node] = depth; plan.MaximumDepth = Math.Max(plan.MaximumDepth, depth);
                // The solver overwrites a joint's rotation every frame, so a body bone
                // in a chain would stop following the animation. Keep the bone out and
                // let what hangs from it swing as chains of its own. Nothing above a
                // body bone can be in a chain, so the path is always empty here.
                if (body.Contains(node))
                {
                    var next = hierarchy[node].Where(t => !ignored.Contains(t)).ToArray();
                    // A bone with several children and Multi-Child Ignore never moved.
                    leftHumanoid |= next.Length == 1 || (next.Length > 1 ? multi != 0 : endpoint.sqrMagnitude > 1e-12f);
                    foreach (var child in next) Walk(child, new List<PlannedJoint>(), depth + 1);
                    return;
                }
                path.Add(new PlannedJoint { Node = node });
                var children = hierarchy[node].Where(t => !ignored.Contains(t)).ToArray();
                if (children.Length == 0)
                {
                    if (endpoint.sqrMagnitude > 1e-12f)
                    {
                        path.Add(new PlannedJoint { Parent = node, Offset = endpoint });
                        plan.MaximumDepth = Math.Max(plan.MaximumDepth, depth + 1);
                    }
                    Add(path); return;
                }
                if (children.Length == 1) { Walk(children[0], path, depth + 1); return; }
                if (multi == 1)
                {
                    Walk(children[0], path, depth + 1);
                    foreach (var child in children.Skip(1)) Walk(child, new List<PlannedJoint>(), depth + 1);
                }
                else
                {
                    if (multi == 2)
                    {
                        var offset = children.Aggregate(Vector3.zero, (sum, t) => sum + t.localPosition) / children.Length;
                        if (offset.sqrMagnitude > 1e-12f) path.Add(new PlannedJoint { Parent = node, Offset = offset });
                        else warnings?.Add(source.name + ": 分岐の平均位置がゼロのため分岐元は固定しました。");
                    }
                    Add(path);
                    foreach (var child in children) Walk(child, new List<PlannedJoint>(), depth + 1);
                }
            }
            if (!ignored.Contains(root)) Walk(root, new List<PlannedJoint>(), 0);
            if (leftHumanoid) warnings?.Add(source.name + ": Humanoidのボーンはアニメーションに従うよう揺れものから外しました。");
            foreach (var point in plan.Chains.SelectMany(c => c))
                if (!Finite(point.Position.x) || !Finite(point.Position.y) || !Finite(point.Position.z))
                    plan.NonFinite = plan.NonFinite ?? new NonFiniteException("ボーンの位置", point.Position);
            foreach (var chain in plan.Chains)
                for (var i = 0; i < chain.Count - 1; i++)
                {
                    var length = Vector3.Distance(chain[i].Position, chain[i + 1].Position);
                    if (!Finite(length)) plan.NonFinite = plan.NonFinite ?? new NonFiniteException("ボーンの長さ", length);
                }
            return plan;
        }

        static bool HasLength(PlannedJoint a, PlannedJoint b)
        {
            // Unity's approximate Vector3 equality would also remove small but
            // valid bones. Only coincident finite points have no driving segment.
            var p = a.Position; var q = b.Position;
            return p.x != q.x || p.y != q.y || p.z != q.z;
        }

        static List<List<PlannedJoint>> Normalize(SpringPlan plan, Dictionary<Transform, SpringPlan> owners,
            HashSet<Transform> existing, HashSet<Transform> used, ICollection<string> warnings)
        {
            var output = new List<List<PlannedJoint>>();
            var overlaps = new HashSet<SpringPlan>();
            var reserved = false; var zeroLength = false; var boundary = false;
            foreach (var chain in plan.Chains)
            {
                List<PlannedJoint> run = null;
                bool Keep(int i) => i < chain.Count - 1 && HasLength(chain[i], chain[i + 1]) &&
                    owners.TryGetValue(chain[i].Node, out var owner) && owner == plan;
                for (var i = 0; i < chain.Count - 1; i++)
                {
                    if (!HasLength(chain[i], chain[i + 1])) zeroLength = true;
                    if (existing.Contains(chain[i].Node)) reserved = true;
                    else if (owners.TryGetValue(chain[i].Node, out var owner) && owner != plan) overlaps.Add(owner);
                    if (!Keep(i)) continue;
                    if (run == null) run = new List<PlannedJoint>();
                    if (!used.Add(chain[i].Node)) throw Unsupported(plan.Source, "正規化した関節の重複");
                    run.Add(chain[i]);
                    if (Keep(i + 1)) continue;
                    var terminal = chain[i + 1];
                    if (terminal.Node != null && (owners.ContainsKey(terminal.Node) || used.Contains(terminal.Node)))
                    {
                        // Keep the parent's exact rest length/direction without
                        // reusing a child owner's joint, even as an inert tail.
                        var parent = chain[i].Node;
                        var offset = parent.InverseTransformPoint(terminal.Position);
                        if (!Finite(offset.x) || !Finite(offset.y) || !Finite(offset.z))
                            throw new NonFiniteException("ボーンの位置", offset);
                        terminal = new PlannedJoint { Parent = parent, Offset = offset }; boundary = true;
                    }
                    else if (terminal.Node != null) used.Add(terminal.Node);
                    run.Add(terminal); output.Add(run); run = null;
                }
            }
            if (overlaps.Count > 0)
                warnings?.Add(plan.Source.name + ": 重複するPhysBoneの可動ボーンは、より局所のRoot Transformを優先しました。同じRootではRoot上のコンポーネント、次に階層・コンポーネント順を優先します。優先対象: " +
                    string.Join(", ", overlaps.Select(p => p.Source.name + " / " + p.Root.name).OrderBy(n => n, StringComparer.Ordinal)) + "。残る連鎖と各設定を保持したVRM向けの近似です。");
            if (reserved) warnings?.Add(plan.Source.name + ": 既存VRMの関節・末端を優先し、重ならない連鎖を保持しました。");
            if (boundary) warnings?.Add(plan.Source.name + ": 関節の共有を避けるため境界に専用末端を作り、元の位置と長さを保持しました。");
            if (zeroLength) warnings?.Add(plan.Source.name + ": 長さゼロの区間のみ揺れの駆動を省略しました。元のボーン・姿勢と残る連鎖を保持します。");
            return output;
        }

        // The solver only rotates joints that have a tail, and every other
        // transform it tracks gets its pulled world rotation written back. A last
        // bone therefore never turns with the chain above it, and neither does
        // anything under it or skinned to it. PhysBone turns it with its parent,
        // so give it a short tail that does nothing but follow.
        static void AddFollowingTail(List<PlannedJoint> chain)
        {
            var last = chain[chain.Count - 1];
            if (last.Node == null) return;
            var incoming = last.Node.position - chain[chain.Count - 2].Position;
            var tail = new PlannedJoint
            {
                Parent = last.Node,
                Offset = last.Node.InverseTransformVector(incoming * FollowingTailLength),
                Follows = true
            };
            // A bone scaled to zero has no length to give a tail, and it is not visible to follow.
            if (Finite(tail.Offset.x) && Finite(tail.Offset.y) && Finite(tail.Offset.z) && HasLength(last, tail)) chain.Add(tail);
        }

        // Holds the tail on its rest direction every frame, without momentum.
        static void ApplyFollow(VRM10SpringBoneJoint joint, Vector3 bone)
        {
            var scale = joint.transform.lossyScale;
            var largest = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            joint.m_stiffnessForce = largest > 0 ? PhysBoneMotionMapping.HoldingForce(bone.magnitude / largest) : 0;
            joint.m_dragForce = 1;
            joint.m_gravityPower = 0;
            joint.m_gravityDir = Vector3.down;
            joint.m_jointRadius = 0;
            joint.m_anglelimitType = AnglelimitTypes.None;
        }

        // One joint's values of the PhysBone, at the joint's place on the curves.
        struct JointSettings
        {
            internal PhysBoneMotionMapping.Settings Motion;
            internal float Radius, Pitch, Yaw;
            internal AnglelimitTypes Limit;
            internal Quaternion LimitSpace;
        }

        static JointSettings ReadSettings(Component source, float depth)
        {
            var settings = new JointSettings
            {
                Motion = new PhysBoneMotionMapping.Settings
                {
                    Pull = Mathf.Clamp01(Curve(source, "pull", depth, .2f)),
                    Spring = Mathf.Clamp01(Curve(source, "spring", depth, .2f)),
                    Stiffness = Mathf.Clamp01(Curve(source, "stiffness", depth, 0)),
                    Gravity = Mathf.Clamp(Curve(source, "gravity", depth, 0), -1, 1),
                    Falloff = Mathf.Clamp01(Curve(source, "gravityFalloff", depth, 0)),
                    Immobile = EnumNumber(source, "immobileType", 0) == 0 ? Mathf.Clamp01(Curve(source, "immobile", depth, 0)) : 0,
                    Advanced = EnumNumber(source, "integrationType", 0) == 1,
                    GravityTurnsRest = EnumNumber(source, "version", 1) >= 1
                },
                Radius = Mathf.Max(0, Curve(source, "radius", depth, 0))
            };
            var limit = EnumNumber(source, "limitType", 0);
            if (limit < 0 || limit > 3) throw Unsupported(source, "Limit Type");
            settings.Limit = limit == 0 ? AnglelimitTypes.None : limit == 1 ? AnglelimitTypes.Cone :
                limit == 2 ? AnglelimitTypes.Hinge : AnglelimitTypes.Spherical;
            // Without a limit the file holds no angle, so none of these can stop the swing.
            settings.LimitSpace = Quaternion.identity;
            if (limit == 0) return settings;
            var rotation = Vector(source, "limitRotation", Vector3.zero);
            rotation.x *= CurveMultiplier(source, "limitRotationXCurve", depth);
            rotation.y *= CurveMultiplier(source, "limitRotationYCurve", depth);
            rotation.z *= CurveMultiplier(source, "limitRotationZCurve", depth);
            if (!Finite(rotation.x) || !Finite(rotation.y) || !Finite(rotation.z)) throw new NonFiniteException(Label("limitRotation"), rotation);
            settings.LimitSpace = Quaternion.Euler(rotation);
            settings.Pitch = Mathf.Clamp(Curve(source, "maxAngleX", depth, 45), 0, 180) * Mathf.Deg2Rad;
            // Only Polar has a second angle.
            if (limit == 3) settings.Yaw = Mathf.Clamp(Curve(source, "maxAngleZ", depth, 45), 0, 90) * Mathf.Deg2Rad;
            return settings;
        }

        static void ApplyForces(VRM10SpringBoneJoint joint, in JointSettings settings, Vector3 bone, ref Quaternion settled)
        {
            // A documented approximation, not SDK solver equivalence.
            // The solver multiplies the force by this bone's world scale, so
            // the force is written for the bone's length without that scale.
            var scale = joint.transform.lossyScale;
            var largest = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            var length = largest > 0 ? bone.magnitude / largest : 0;
            var rest = settled * bone.normalized;
            var forces = PhysBoneMotionMapping.Map(settings.Motion, length, rest);
            joint.m_stiffnessForce = forces.Stiffness;
            joint.m_dragForce = forces.Drag;
            joint.m_gravityPower = forces.GravityPower;
            joint.m_gravityDir = forces.GravityDirection;
            settled = Quaternion.FromToRotation(rest, forces.Settled) * settled;
            joint.m_jointRadius = settings.Radius;
            joint.m_anglelimitType = settings.Limit;
            joint.m_limitSpaceOffset = settings.LimitSpace;
            joint.m_pitch = settings.Pitch;
            joint.m_yaw = settings.Yaw;
        }

        static VRM10SpringBoneColliderGroup ConvertColliders(Component source, GameObject copy,
            Dictionary<Component, VRM10SpringBoneCollider> cache, Vrm10Instance instance, ICollection<string> warnings, ExportFallbackReport fallbacks = null)
        {
            var list = new List<VRM10SpringBoneCollider>();
            foreach (var item in Items(Read<object>(source, "colliders", null)))
            {
                if (!(item is Component collider) || collider == null) continue;
                if (!Active(collider)) { warnings?.Add(source.name + ": 無効なPhysBoneコライダーを省略しました。"); continue; }
                if (collider.GetType().FullName != ColliderType)
                {
                    WarnOnce(warnings, source.name + ": 未対応の種類のコライダーを当たり判定から外しました（" + collider.name + "）");
                    fallbacks?.Add(ExportFallbackKind.ColliderSkipped, collider.name, copy.transform, collider.transform);
                    continue;
                }
                var colliderRoot = Root(collider); RequireLocal(copy, colliderRoot);
                if (!colliderRoot.gameObject.activeInHierarchy)
                { warnings?.Add(source.name + ": 非表示のRoot Transformを持つコライダーを省略しました。"); continue; }
                if (!cache.TryGetValue(collider, out var converted))
                {
                    var root = colliderRoot;
                    var shape = EnumNumber(collider, "shapeType", 0);
                    var inside = Read(collider, "insideBounds", false);
                    if (shape < 0 || shape > 2)
                    {
                        WarnOnce(warnings, source.name + ": 形を変換できないコライダーを当たり判定から外しました（" + collider.name + "）");
                        fallbacks?.Add(ExportFallbackKind.ColliderSkipped, collider.name, copy.transform, collider.transform);
                        continue;
                    }
                    // Only the values this shape uses.
                    var rotation = Quaternion.identity; Vector3 position; float radius = 0, height = 0;
                    try
                    {
                        position = Vector(collider, "position", Vector3.zero);
                        if (shape != 0) rotation = Rotation(collider, "rotation");
                        if (shape != 2) radius = Mathf.Max(0, Number(collider, "radius", 0));
                        if (shape == 1) height = Number(collider, "height", 0);
                    }
                    catch (NonFiniteException error)
                    {
                        WarnOnce(warnings, source.name + ": " + error.Message + "のコライダーを当たり判定から外しました（" + collider.name + "）");
                        fallbacks?.Add(ExportFallbackKind.ColliderSkipped, collider.name, copy.transform, collider.transform);
                        continue;
                    }
                    // VRM has no inside plane. Export the plane itself and name the
                    // collider whose Inside Bounds flag is not reproduced.
                    if (shape == 2 && inside)
                    {
                        warnings?.Add(source.name + ": 平面コライダーのInside Boundsは再現せず通常の平面で書き出しました（" + collider.name + "）");
                        fallbacks?.Add(ExportFallbackKind.PlaneInsideBounds, collider.name, copy.transform, collider.transform);
                        inside = false;
                    }
                    converted = root.gameObject.AddComponent<VRM10SpringBoneCollider>();
                    converted.ColliderType = shape == 0 ? (inside ? VRM10SpringBoneColliderTypes.SphereInside : VRM10SpringBoneColliderTypes.Sphere) :
                        shape == 1 ? (inside ? VRM10SpringBoneColliderTypes.CapsuleInside : VRM10SpringBoneColliderTypes.Capsule) : VRM10SpringBoneColliderTypes.Plane;
                    converted.Offset = position;
                    converted.Radius = radius;
                    if (shape == 1)
                    {
                        var offset = rotation * Vector3.up * Mathf.Max(0, height * .5f - converted.Radius);
                        converted.Tail = converted.Offset + offset; converted.Offset -= offset;
                        // A capsule no longer than its diameter has no length. The solver's
                        // inside capsule divides by that length, gets NaN and never collides,
                        // so it goes out as the sphere it is.
                        if (inside && converted.Tail == converted.Offset) converted.ColliderType = VRM10SpringBoneColliderTypes.SphereInside;
                    }
                    if (shape == 2) converted.Normal = rotation * Vector3.up;
                    // The solver multiplies an outer collider's radius by the node's world
                    // scale but reads an inside one as it is, so a scaled inside collider
                    // would shrink and pull the bones into it.
                    if (inside)
                    {
                        var scale = root.lossyScale;
                        converted.Radius *= Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                    }
                    cache.Add(collider, converted);
                }
                if (!list.Contains(converted)) list.Add(converted);
            }
            if (list.Count == 0) return null;
            var group = source.gameObject.AddComponent<VRM10SpringBoneColliderGroup>();
            group.Colliders.AddRange(list); instance.SpringBone.ColliderGroups.Add(group);
            return group;
        }

        static void ReportApproximations(Component source, ICollection<string> warnings)
        {
            void Note(string sentence) => warnings?.Add(ExportNoteText.Spring(source.name, sentence));
            // Values the file does not hold: one that is not a number counts as 0, as in the PhysBone table.
            float Unwritten(string name)
            {
                var value = Read(source, name, 0f);
                if (Finite(value)) return value;
                Note(new NonFiniteException(Label(name), value).Message + "のため、0として扱いました。");
                return 0;
            }
            Note(ExportNoteText.SpringForces);
            if (EnumNumber(source, "integrationType", 0) != 0) Note(ExportNoteText.SpringAdvanced);
            if (Unwritten("immobile") != 0)
                Note(EnumNumber(source, "immobileType", 0) == 0 ? ExportNoteText.SpringImmobileAllMotion : ExportNoteText.SpringImmobileWorld);
            if (Unwritten("gravityFalloff") != 0) Note(ExportNoteText.SpringGravityFalloff);
            // Not short-circuited: each value that is not a number has its own note.
            if (Unwritten("maxStretch") != 0 | Unwritten("maxSquish") != 0 | Unwritten("stretchMotion") != 0)
                Note(ExportNoteText.SpringStretch);
            if (Read(source, "isAnimated", false)) Note(ExportNoteText.SpringAnimated);
            if (EnumNumber(source, "limitType", 0) != 0) Note(ExportNoteText.SpringLimit);
            Note(ExportNoteText.SpringNotConverted);
        }

        static void PreserveRootColliders(GameObject copy, ICollection<string> warnings)
        {
            // UniVRM 0.131 omits the scene root from model.Nodes, but indexes
            // collider groups against the unfiltered component array. Preserve
            // root colliders on an identity child so neither data nor indices
            // are lost. Do this after building chains to keep the helper out
            // of PhysBone hierarchy traversal. Only the export copy is changed.
            var rootColliders = copy.GetComponents<VRM10SpringBoneCollider>();
            if (rootColliders.Length == 0) return;
            var anchor = new GameObject("VRVlog Spring Colliders");
            anchor.transform.SetParent(copy.transform, false);
            var groups = copy.GetComponentsInChildren<VRM10SpringBoneColliderGroup>(true);
            foreach (var original in rootColliders)
            {
                var relocated = anchor.AddComponent<VRM10SpringBoneCollider>();
                EditorUtility.CopySerialized(original, relocated);
                foreach (var group in groups)
                    for (var i = 0; i < group.Colliders.Count; i++)
                        if (group.Colliders[i] == original) group.Colliders[i] = relocated;
                Object.DestroyImmediate(original);
            }
            warnings?.Add("アバター最上位のコライダーを出力用の子オブジェクトへ移し、位置と衝突参照を保持しました。");
        }

        internal static void VerifyOutput(byte[] bytes, Result result)
        {
            if (result == null || result.Converted == 0) return;
            var document = GlbDocument.Read(bytes);
            var extensions = document.Json.TryGetValue("extensions", out var raw) ? raw as Dictionary<string, object> : null;
            var springs = extensions != null && extensions.TryGetValue("VRMC_springBone", out raw) ? raw as Dictionary<string, object> : null;
            var chains = springs != null && springs.TryGetValue("springs", out raw) ? raw as List<object> : null;
            var movingJoints = chains?.OfType<Dictionary<string, object>>().Sum(chain =>
                chain.TryGetValue("joints", out var joints) && joints is List<object> list ? Math.Max(0, list.Count - 1) : 0) ?? 0;
            var colliderCount = springs != null && springs.TryGetValue("colliders", out raw) && raw is List<object> colliderList ? colliderList.Count : 0;
            if (chains == null || chains.Count < result.ExistingChains + result.Chains ||
                movingJoints < result.ExistingJoints + result.Joints || colliderCount < result.ExistingColliders + result.Colliders)
                throw new InvalidOperationException("出力VRMから変換済みの揺れ設定が失われました。ファイルは保存しません。");
        }

        static Transform Root(Component c)
        {
            var root = Read<Transform>(c, "rootTransform", null);
            // Unity's missing-object sentinel is not CLR null.
            return root != null ? root : c.transform;
        }
        static void RequireLocal(GameObject copy, Transform node)
        {
            if (node == null || node != copy.transform && !node.IsChildOf(copy.transform))
                throw new InvalidOperationException("PhysBoneの参照先がアバターの外にあります。");
        }
        // Deterministic in creation order: "<parent>-<name>", then " 2", " 3"...
        internal static string UniqueName(HashSet<string> used, string preferred)
        {
            var name = preferred;
            for (var i = 2; !used.Add(name); i++) name = preferred + " " + i;
            return name;
        }
        static void Skip(Result result, ICollection<string> warnings, Component component, string reason)
        { result.Skipped++; warnings?.Add(component.name + ": PhysBoneを省略 — " + reason); }
        static void SkipNonFinite(Result result, ICollection<string> warnings, ExportFallbackReport fallbacks, GameObject copy,
            Component component, NonFiniteException error)
        {
            Skip(result, warnings, component, error.Message + "のため、揺らさずに書き出しました。");
            fallbacks?.Add(ExportFallbackKind.PhysBoneSkipped, component.name, copy.transform, component.transform);
        }
        // A skipped collider shared by several PhysBones is reported once per PhysBone name.
        static void WarnOnce(ICollection<string> warnings, string message)
        {
            if (warnings != null && !warnings.Contains(message)) warnings.Add(message);
        }
        static Exception Unsupported(Component component, string reason) => new InvalidOperationException(component.name + ": PhysBoneを変換できません: " + reason);
        static IEnumerable<object> Items(object value) => value is IEnumerable items ? items.Cast<object>() : Enumerable.Empty<object>();
        // A value that is NaN or infinite. Only the PhysBone or the collider that has
        // it is left out; one broken value must not cost the avatar its export.
        sealed class NonFiniteException : Exception
        {
            internal NonFiniteException(string label, object value) :
                base(label + "が数値でない値（" + System.Convert.ToString(value, CultureInfo.InvariantCulture) + "）") { }
        }
        // The name the Inspector shows: "maxStretch" is "Max Stretch".
        static string Label(string name) => ObjectNames.NicifyVariableName(name);
        static float Number(Component source, string name, float fallback)
        { var value = Read(source, name, fallback); if (!Finite(value)) throw new NonFiniteException(Label(name), value); return value; }
        static Vector3 Vector(Component source, string name, Vector3 fallback)
        { var v = Read(source, name, fallback); if (!Finite(v.x) || !Finite(v.y) || !Finite(v.z)) throw new NonFiniteException(Label(name), v); return v; }
        static Quaternion Rotation(Component source, string name)
        { var q = Read(source, name, Quaternion.identity); if (!Finite(q.x) || !Finite(q.y) || !Finite(q.z) || !Finite(q.w)) throw new NonFiniteException(Label(name), q); return q; }
        static float Curve(Component source, string name, float depth, float fallback)
        { var value = Number(source, name, fallback) * CurveMultiplier(source, name + "Curve", depth); if (!Finite(value)) throw new NonFiniteException(Label(name + "Curve"), value); return value; }
        static float CurveMultiplier(Component source, string name, float depth)
        { var curve = Read<AnimationCurve>(source, name, null); var value = curve == null || curve.length == 0 ? 1 : curve.Evaluate(depth); if (!Finite(value)) throw new NonFiniteException(Label(name), value); return value; }
        static int EnumNumber(Component source, string name, int fallback) => System.Convert.ToInt32(Member(source, name) ?? fallback);
        static T Read<T>(Component source, string name, T fallback) => Member(source, name) is T value ? value : fallback;
        static object Member(Component source, string name)
        {
            for (var type = source.GetType(); type != null; type = type.BaseType)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                var field = type.GetField(name, flags); if (field != null) return field.GetValue(source);
                var property = type.GetProperty(name, flags); if (property != null) return property.GetValue(source);
            }
            return null;
        }
    }
}
