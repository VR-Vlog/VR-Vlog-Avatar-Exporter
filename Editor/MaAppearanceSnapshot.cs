using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter
{
    // Optional, API-checked bridge to MA's own preview evaluation. Do not
    // implement a second menu/condition evaluator or write into the source.
    internal static class MaAppearanceSnapshot
    {
        const string Ma = "nadena.dev.modular_avatar.core.";
        const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        static readonly HashSet<string> Frozen = new HashSet<string> {
            "ModularAvatarShapeChanger", "ModularAvatarObjectToggle", "ModularAvatarMaterialSetter",
            "ModularAvatarMaterialSwap", "ModularAvatarMeshCutter"
        };

        public static void Apply(GameObject source, GameObject clone, ICollection<Mesh> owned,
            ExportObjectExclusions exclusions = null, ICollection<string> warnings = null)
        {
            var components = clone.GetComponentsInChildren<Component>(true).Where(c => c != null &&
                c.GetType().Namespace == Ma.TrimEnd('.') && Frozen.Contains(c.GetType().Name)).ToArray();
            var map = new Dictionary<Object, Object>();
            if (components.Length > 0) Map(source.transform, clone.transform, map);
            // Excluded authoring rules must not affect retained body/clothing.
            // Evaluate the pruned copy when exclusions are present; preserve
            // the simulator's object-based parameters through the identity map.
            exclusions?.Apply(clone, warnings);
            components = components.Where(c => c != null).ToArray();
            if (components.Length == 0) return;
            // The reflected preview API is not there before ModularAvatarMinimum;
            // name it before touching that API rather than failing on a missing member.
            // A newer or unreadable version does not stop here; the API decides.
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(components[0].GetType().Assembly);
            var installed = package?.name == "nadena.dev.modular-avatar" ? package.version : null;
            var unsupported = Compatibility.DependencyPolicy.ModularAvatarAppearanceError(installed, ExporterLocalization.T);
            if (unsupported != null) throw new InvalidOperationException(unsupported);
            var unknownVersion = Compatibility.DependencyPolicy.ModularAvatarVersionUnknown(installed);
            try
            {
                var contextType = Required("nadena.dev.ndmf.preview.ComputeContext");
                var context = contextType.GetProperty("NullContext", Members)?.GetValue(null)
                    ?? contextType.GetField("NullContext", Members)?.GetValue(null);
                if (context == null) throw new MissingMemberException("ComputeContext.NullContext");
                var analyzerType = Required(Ma + "editor.ReactiveObjectAnalyzer");
                var analyzer = analyzerType.GetConstructor(new[] { contextType }).Invoke(new[] { context });
                var analyzeClone = exclusions?.HasAny == true;
                var parameterMap = analyzeClone ? ParameterMap(analyzer, map) : null;
                // Fresh analysis for every export; cached SceneView analysis can
                // still describe the previous frame after an Inspector edit.
                var simulator = Required(Ma + "editor.Simulator.ROSimulator");
                CopyOverride(simulator, analyzer, "PropertyOverrides", "ForcePropertyOverrides", parameterMap, analyzeClone ? map : null);
                CopyOverride(simulator, analyzer, "MenuItemOverrides", "ForceMenuItems", parameterMap, analyzeClone ? map : null);
                var analysis = analyzerType.GetMethod("Analyze").Invoke(analyzer, new object[] { analyzeClone ? clone : source });
                var states = InitialStates(analysis);
                // Simulator selections describe the appearance to freeze, not
                // the complete set of states a menu can select. Analyze the
                // unforced copy separately so selecting a menu in SceneView
                // cannot erase its other expressions before MA generates FX.
                var authored = analyzerType.GetConstructor(new[] { contextType }).Invoke(new[] { context });
                analyzerType.GetField("OptimizeShapes", Members).SetValue(authored, false);
                var authoredAnalysis = analyzerType.GetMethod("Analyze").Invoke(authored, new object[] { clone });
                var dynamic = DynamicProperties(clone, (IDictionary)Field(authoredAnalysis, "Shapes"));
                var retained = new HashSet<Component>();
                foreach (DictionaryEntry shape in (IDictionary)Field(authoredAnalysis, "Shapes"))
                    if (dynamic.Contains(Property(shape.Key)))
                        foreach (var rule in (IEnumerable)Field(shape.Value, "actionGroups"))
                            if (Field(rule, "ControllingObject") is Component controller) retained.Add(controller);
                // MA 1.18 describes Shape Changer Delete and
                // Mesh Cutter as IMeshSelector, 1.14 to 1.17 as IVertexFilter.
                // Up to 1.13 a delete is a float on deletedShape.<name> and MA
                // removes the vertices that blend shape moves (1.13 passes the
                // value as the threshold; earlier versions delete above 0.5).
                var selectorType = Optional(Ma + "editor.IMeshSelector") ?? Optional(Ma + "editor.IVertexFilter");
                if (selectorType == null && components.Any(c => c.GetType().Name == "ModularAvatarMeshCutter"))
                    throw new TypeLoadException(Ma + "editor.IMeshSelector");
                MethodInfo removeShapes = null;
                var selectors = new Dictionary<SkinnedMeshRenderer, IList>();
                // Freeze irreversible geometry and constant appearance using
                // MA's own resolved simulator selection. Reversible reactions
                // stay authored so the canonical build can generate their FX.
                foreach (var state in states)
                {
                    var (original, name) = Property(state.Key);
                    if (original == null) continue;
                    var target = original;
                    if (!analyzeClone && !map.TryGetValue(original, out target)) continue;
                    // The original weights/material/visibility are the off
                    // endpoint from which MA generates reversible reactions.
                    // Writing the currently selected pose here would turn both
                    // endpoints into the same expression.
                    if (dynamic.Contains((target, name))) continue;
                    if (target is GameObject go && name == "m_IsActive" && state.Value is float active)
                        go.SetActive(active > .5f);
                    else if (target is SkinnedMeshRenderer skin && name.StartsWith("blendShape.", StringComparison.Ordinal) && state.Value is float weight)
                    {
                        var index = skin.sharedMesh == null ? -1 : skin.sharedMesh.GetBlendShapeIndex(name.Substring(11));
                        if (index >= 0) skin.SetBlendShapeWeight(index, Mathf.Clamp(weight, 0, 100));
                    }
                    else if (target is Renderer renderer && name.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal) && state.Value is Material replacement)
                    {
                        var index = int.Parse(name.Substring(23).TrimEnd(']'));
                        var slots = renderer.sharedMaterials;
                        if (index >= 0 && index < slots.Length) { slots[index] = replacement; renderer.sharedMaterials = slots; }
                    }
                    else if (target is SkinnedMeshRenderer cut && state.Value != null && selectorType != null && selectorType.IsInstanceOfType(state.Value))
                    {
                        if (!selectors.TryGetValue(cut, out var list))
                            selectors.Add(cut, list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(selectorType)));
                        list.Add(state.Value);
                    }
                    else if (target is SkinnedMeshRenderer deleted && selectorType == null && name.StartsWith("deletedShape.", StringComparison.Ordinal) && state.Value is float threshold)
                    {
                        removeShapes = removeShapes ?? Required(Ma + "editor.RemoveBlendShapeFromMesh").GetMethod("RemoveBlendshapes", Members)
                            ?? throw new MissingMethodException(Ma + "editor.RemoveBlendShapeFromMesh", "RemoveBlendshapes");
                        // IEnumerable<(int, float)> from 1.13, IEnumerable<int> before.
                        var item = removeShapes.GetParameters()[1].ParameterType.GetGenericArguments()[0];
                        var index = deleted.sharedMesh == null ? -1 : deleted.sharedMesh.GetBlendShapeIndex(name.Substring(13));
                        if (index < 0 || item == typeof(int) && threshold <= .5f) continue;
                        if (!selectors.TryGetValue(deleted, out var list))
                            selectors.Add(deleted, list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item)));
                        list.Add(item == typeof(int) ? (object)index : (index, threshold));
                    }
                }
                foreach (var pair in selectors)
                {
                    if (pair.Key.sharedMesh == null) continue;
                    Mesh mesh;
                    if (selectorType == null) mesh = (Mesh)removeShapes.Invoke(null, new object[] { pair.Key.sharedMesh, pair.Value });
                    else
                    {
                        var remove = Required(Ma + "editor.RemoveVerticesFromMesh");
                        var primitives = remove.GetMethod("FilterPrimitivesOnly", Members);
                        if (primitives != null) mesh = (Mesh)primitives.Invoke(null, new object[] { pair.Key, pair.Key.sharedMesh, pair.Value });
                        else
                        {
                            // 1.14 to 1.17 take (TargetProp, IVertexFilter) and read only the filter.
                            var vertices = remove.GetMethod("RemoveVertices", Members) ?? throw new MissingMethodException(remove.FullName, "RemoveVertices");
                            var tuple = vertices.GetParameters()[2].ParameterType.GetGenericArguments()[0];
                            var targets = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(tuple));
                            var none = Activator.CreateInstance(tuple.GetGenericArguments()[0]);
                            foreach (var selector in pair.Value) targets.Add(Activator.CreateInstance(tuple, none, selector));
                            mesh = (Mesh)vertices.Invoke(null, new object[] { pair.Key, pair.Key.sharedMesh, targets });
                        }
                    }
                    owned.Add(mesh);
                    pair.Key.sharedMesh = mesh;
                }
                // Frozen operations must not generate animation or delete
                // morphs again during the following NDMF build passes.
                foreach (var component in components)
                {
                    if (retained.Contains(component))
                    {
                        if (component.GetType().Name != "ModularAvatarShapeChanger") continue;
                        // Delete is an irreversible geometry snapshot. A mixed
                        // component can still generate its independent Set rules.
                        var shapes = (IList)component.GetType().GetProperty("Shapes").GetValue(component);
                        for (var i = shapes.Count - 1; i >= 0; i--)
                            if (Field(shapes[i], "ChangeType").ToString() == "Delete") shapes.RemoveAt(i);
                        if (shapes.Count != 0) continue;
                    }
                    if (component.GetType().Name == "ModularAvatarMeshCutter")
                        foreach (var filter in component.GetComponents<Component>())
                            if (filter != null && filter.GetType().GetInterfaces().Any(i => i.FullName == Ma + "vertex_filters.IMeshSelectorBehavior" ||
                                i.FullName == Ma + "vertex_filters.IVertexFilterBehavior"))
                                Object.DestroyImmediate(filter);
                    Object.DestroyImmediate(component);
                }
            }
            catch (Exception error)
            {
                if (unknownVersion)
                    throw new InvalidOperationException(Compatibility.DependencyPolicy.ModularAvatarUnknownVersionError(installed, ExporterLocalization.T), error);
                throw new InvalidOperationException(Compatibility.DependencyPolicy.ModularAvatarFreezeFailedError(installed, ExporterLocalization.T), error);
            }
        }

        // MA 1.18 and 1.19.0-alpha.0 key the analysis by TargetProp and report
        // InitialStates. 1.19.0-alpha.1 keys it by typed targets and reports
        // the initially active action per target instead. Both are read as the
        // 1.18 (object, property name) key and value, so the freeze below is
        // the same for either. Other targets (Reactive Move, parameters) are
        // not frozen and read as (null, null).
        static (Object Target, string Name) Property(object key)
        {
            switch (key.GetType().Name)
            {
                case "TargetProp":
                case "PropertyTarget": return ((Object)Field(key, "TargetObject"), (string)Field(key, "PropertyName"));
                case "ObjectActiveTarget": return ((Object)Field(key, "Target"), "m_IsActive");
                case "ShapeKeyTarget": return ((Object)Field(key, "Renderer"), "blendShape." + Field(key, "ShapeName"));
                case "MaterialSlotTarget": return ((Object)Field(key, "Renderer"), "m_Materials.Array.data[" + Field(key, "MaterialIndex") + "]");
                case "MeshSectionTarget":
                    return ((Object)Field(key, "Renderer"), (bool)Field(key, "IsShape")
                        ? "deletedShape." + Field(key, "ShapeName") : "deletedMeshByMask." + Field(key, "Selector"));
                default: return (null, null);
            }
        }

        // 1.18 values: active 1/0, shape weight, Material, and IMeshSelector
        // for a deletion (null keeps the section).
        static List<KeyValuePair<object, object>> InitialStates(object analysis)
        {
            var result = new List<KeyValuePair<object, object>>();
            var states = analysis.GetType().GetField("InitialStates", Members);
            if (states != null)
            {
                foreach (DictionaryEntry entry in (IDictionary)states.GetValue(analysis))
                    result.Add(new KeyValuePair<object, object>(entry.Key, entry.Value));
                return result;
            }
            foreach (DictionaryEntry action in (IDictionary)Field(analysis, "InitialActions"))
            {
                object value;
                switch (action.Value.GetType().Name)
                {
                    case "DriveActiveState": value = (bool)Field(action.Value, "Active") ? 1f : 0f; break;
                    case "SetShapeKey":
                    case "FloatPropAction":
                    case "ObjectPropAction": value = Field(action.Value, "Value"); break;
                    case "SetMaterial": value = Field(action.Value, "Material"); break;
                    case "HideMeshSection": value = Field(action.Value, "Selector"); break;
                    // Other actions (Reactive Move, parameter drivers) are not frozen.
                    // A new MA release must be checked for new action types.
                    default: continue;
                }
                result.Add(new KeyValuePair<object, object>(action.Key, value));
            }
            return result;
        }

        // Let MA describe dependencies between reactions. Menu conditions and
        // authored activation curves can vary; object toggles propagate that
        // variability to any reaction controlled by the affected hierarchy.
        static HashSet<(Object Target, string Name)> DynamicProperties(GameObject root, IDictionary properties)
        {
            var animated = AnimatedActivationObjects(root);
            var result = new HashSet<(Object, string)>();
            bool changed;
            do
            {
                changed = false;
                foreach (DictionaryEntry property in properties)
                {
                    var key = Property(property.Key);
                    if (key.Target == null || key.Name.StartsWith("deletedShape.", StringComparison.Ordinal) || result.Contains(key)) continue;
                    foreach (var rule in (IEnumerable)Field(property.Value, "actionGroups"))
                        foreach (var condition in (IEnumerable)Field(rule, "ControllingConditions"))
                        {
                            var reference = Field(condition, "DebugReference") as Component;
                            var gameObject = Field(condition, "ReferenceObject") as GameObject;
                            var menu = reference != null && reference.GetType().FullName == Ma + "ModularAvatarMenuItem";
                            if (menu || gameObject != null && (animated.Contains(gameObject) || result.Contains((gameObject, "m_IsActive"))))
                                changed |= result.Add(key);
                        }
                }
            } while (changed);
            return result;
        }

        static HashSet<GameObject> AnimatedActivationObjects(GameObject root)
        {
            var result = new HashSet<GameObject>();
            void Collect(AnimationClip clip, Transform basis)
            {
                if (clip == null || basis == null) return;
                foreach (var binding in UnityEditor.AnimationUtility.GetCurveBindings(clip))
                {
                    if (binding.type != typeof(GameObject) || binding.propertyName != "m_IsActive") continue;
                    // Duplicate paths remain the build/sampler's diagnostic;
                    // retain every possible dependency instead of freezing one.
                    foreach (var node in basis.GetComponentsInChildren<Transform>(true))
                        if (UnityEditor.AnimationUtility.CalculateTransformPath(node, basis) == binding.path)
                            result.Add(node.gameObject);
                }
            }
            void CollectMotion(Motion motion, Transform basis)
            {
                // Merge Motion stores a Motion asset rather than a controller.
                // SerializedObject does not descend into referenced BlendTree
                // assets, so visit the complete authored graph explicitly.
                var pending = new Stack<Motion>();
                var visited = new HashSet<Motion>();
                if (motion != null) pending.Push(motion);
                while (pending.Count != 0)
                {
                    var current = pending.Pop();
                    if (current == null || !visited.Add(current)) continue;
                    if (visited.Count > 8192)
                        throw new InvalidOperationException("Modular Avatar activation Motion graph exceeds the supported analysis limit.");
                    if (current is AnimationClip clip) Collect(clip, basis);
                    else if (current is UnityEditor.Animations.BlendTree tree)
                        foreach (var child in tree.children)
                            if (child.motion != null) pending.Push(child.motion);
                }
            }
            foreach (var component in root.GetComponentsInChildren<Component>(true).Where(value => value != null))
            {
                var basis = root.transform;
                if (component is Animator animator) basis = animator.transform;
                else
                {
                    var type = component.GetType();
                    var animatorMerge = type.FullName == Ma + "ModularAvatarMergeAnimator";
                    var motionMerge = type.FullName == Ma + "ModularAvatarMergeBlendTree";
                    if ((animatorMerge || motionMerge) &&
                        type.GetField(animatorMerge ? "pathMode" : "PathMode").GetValue(component).ToString() == "Relative")
                    {
                        var reference = type.GetField(animatorMerge ? "relativePathRoot" : "RelativePathRoot").GetValue(component);
                        // MA resolves both relative roots against the build's
                        // avatar root, even when the component is nested under
                        // another root marker, then falls back to its own object.
                        var target = reference?.GetType().GetMethod("Get", new[] { typeof(Component) })
                            .Invoke(reference, new object[] { root.transform }) as GameObject;
                        basis = target == null ? component.transform : target.transform;
                    }
                }
                using (var serialized = new UnityEditor.SerializedObject(component))
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyType != UnityEditor.SerializedPropertyType.ObjectReference) continue;
                        if (property.objectReferenceValue is RuntimeAnimatorController controller)
                            foreach (var clip in controller.animationClips) Collect(clip, basis);
                        else if (property.objectReferenceValue is Motion motion) CollectMotion(motion, basis);
                    }
                }
            }
            return result;
        }

        static Dictionary<string, string> ParameterMap(object analyzer, Dictionary<Object, Object> objects)
        {
            var result = new Dictionary<string, string>();
            var getter = analyzer.GetType().GetMethod("GetGameObjectStateProperty")
                ?? throw new MissingMethodException(analyzer.GetType().FullName, "GetGameObjectStateProperty");
            var menuItemType = Required(Ma + "ModularAvatarMenuItem");
            string MenuParameter(Object item)
            {
                // Auto parameters contain the component identity, so they must
                // be remapped along with the selected MenuItem object.
                var condition = item == null ? null : SimulatedMenuItemCondition(item);
                return condition == null ? null : (string)Field(condition, "Parameter");
            }
            void Add(string before, string after)
            {
                if (before == null) return;
                // Shared named parameters stay valid for surviving controls.
                if (!result.ContainsKey(before) || after != null) result[before] = after;
            }
            foreach (var pair in objects)
            {
                if (pair.Key is GameObject from)
                    Add((string)getter.Invoke(analyzer, new object[] { from }),
                        pair.Value == null ? null : (string)getter.Invoke(analyzer, new object[] { pair.Value }));
                else if (menuItemType.IsInstanceOfType(pair.Key)) Add(MenuParameter(pair.Key), MenuParameter(pair.Value));
            }
            return result;
        }

        // Same read-only simulation path as MA's simulator UI:
        // AssignMenuItemParameter(item, forceSimulation: true). MA adds optional
        // parameters between versions (1.19.5 added configuredBoolDefault), so the
        // call passes the item and forceSimulation and leaves the rest at MA's defaults.
        static MethodInfo assignMenuItemParameter;
        internal static object SimulatedMenuItemCondition(Object item)
        {
            var assign = assignMenuItemParameter ??= Required(Ma + "editor.ParameterAssignerPass").GetMethod("AssignMenuItemParameter", Members)
                ?? throw new MissingMethodException("ParameterAssignerPass.AssignMenuItemParameter");
            var parameters = assign.GetParameters();
            if (!parameters.Any(parameter => parameter.Name == "forceSimulation"))
                throw new MissingMethodException("ParameterAssignerPass.AssignMenuItemParameter(forceSimulation)");
            var arguments = new object[parameters.Length];
            arguments[0] = item;
            for (var i = 1; i < parameters.Length; i++)
                arguments[i] = parameters[i].Name == "forceSimulation" ? true
                    : parameters[i].HasDefaultValue ? parameters[i].DefaultValue
                    : throw new MissingMethodException("ParameterAssignerPass.AssignMenuItemParameter(" + parameters[i].Name + ")");
            return assign.Invoke(null, arguments);
        }

        static void CopyOverride(Type simulator, object analyzer, string field, string property,
            Dictionary<string, string> parameters, Dictionary<Object, Object> objects)
        {
            var published = simulator.GetField(field, Members).GetValue(null);
            var value = published.GetType().GetProperty("Value").GetValue(published);
            if (value == null) return;
            if (parameters != null)
            {
                var mapped = value.GetType().GetMethod("Clear").Invoke(value, null);
                var set = value.GetType().GetMethod("SetItem");
                foreach (var item in (IEnumerable)value)
                {
                    var key = (string)item.GetType().GetProperty("Key").GetValue(item);
                    var entry = item.GetType().GetProperty("Value").GetValue(item);
                    if (parameters.TryGetValue(key, out var replacement)) key = replacement;
                    if (key == null) continue;
                    if (entry is Object original && objects.TryGetValue(original, out var copy))
                    { if (copy == null) continue; entry = copy; }
                    mapped = set.Invoke(mapped, new[] { key, entry });
                }
                value = mapped;
            }
            analyzer.GetType().GetProperty(property).SetValue(analyzer, value);
        }
        // 1.19 targets and actions expose properties where 1.18 had fields.
        static object Field(object obj, string name)
        {
            var type = obj.GetType();
            var field = type.GetField(name, Members);
            if (field != null) return field.GetValue(obj);
            return (type.GetProperty(name, Members) ?? throw new MissingMemberException(type.FullName, name)).GetValue(obj);
        }
        static Type Required(string name) => Optional(name) ?? throw new TypeLoadException(name);
        static Type Optional(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false))
            .FirstOrDefault(t => t != null);
        static void Map(Transform source, Transform clone, IDictionary<Object, Object> map)
        {
            map.Add(source.gameObject, clone.gameObject);
            var from = source.GetComponents<Component>(); var to = clone.GetComponents<Component>();
            // Callback-safe staging can remove an entire non-authoring script
            // type. Array indices across different types are no longer identity.
            foreach (var group in from.Where(component => component != null).GroupBy(component => component.GetType()))
            {
                var originals = group.ToArray();
                var copies = to.Where(component => component != null && component.GetType() == group.Key).ToArray();
                if (copies.Length == 0) continue;
                if (copies.Length != originals.Length)
                    throw new InvalidOperationException("Owned avatar components no longer match source identity.");
                for (var i = 0; i < originals.Length; i++) map.Add(originals[i], copies[i]);
            }
            for (var i = 0; i < source.childCount; i++) Map(source.GetChild(i), clone.GetChild(i), map);
        }
    }
}
