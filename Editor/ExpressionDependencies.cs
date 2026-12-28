using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static VRVlog.LilToonExporter.NumericChecks;

namespace VRVlog.LilToonExporter
{
    internal sealed class ExpressionDependencies
    {
        static readonly Dictionary<Type, bool> InertAuthoringMarkers = new Dictionary<Type, bool>();

        // MA can leave this build-time flag on generated machines when MMD
        // support is disabled. Its current sealed type contains serialized
        // data and property accessors only, with no animation/lifecycle code.
        // Prove that exact API before omitting it from an owned native probe;
        // future callbacks or additional members remain unsupported.
        internal static bool IsInertAuthoringMarker(StateMachineBehaviour behaviour)
        {
            if (behaviour == null) return false;
            var type = behaviour.GetType();
            if (type.FullName != "nadena.dev.modular_avatar.core.ModularAvatarMMDLayerControl" ||
                type.Assembly.GetName().Name != "nadena.dev.modular-avatar.core") return false;
            if (InertAuthoringMarkers.TryGetValue(type, out var known)) return known;
            const BindingFlags declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var fields = type.GetFields(declared);
            var properties = type.GetProperties(declared);
            var methods = type.GetMethods(declared);
            var constructors = type.GetConstructors(declared);
            var field = fields.Length == 1 ? fields[0] : null;
            var property = properties.Length == 1 ? properties[0] : null;
            var getter = property?.GetGetMethod(true);
            var setter = property?.GetSetMethod(true);
            var valid = type.IsSealed && type.BaseType == typeof(StateMachineBehaviour) && type.TypeInitializer == null &&
                constructors.Length == 1 && constructors[0].GetParameters().Length == 0 &&
                field != null && !field.IsStatic && field.Name == "m_DisableInMMDMode" && field.FieldType == typeof(bool) &&
                field.GetCustomAttributes(typeof(SerializeField), false).Length == 1 &&
                property != null && property.Name == "DisableInMMDMode" && property.PropertyType == typeof(bool) &&
                property.GetIndexParameters().Length == 0 && getter != null && setter != null &&
                getter.IsPublic && setter.IsPublic && !getter.IsStatic && !setter.IsStatic && !getter.IsVirtual && !setter.IsVirtual &&
                getter.GetParameters().Length == 0 && getter.ReturnType == typeof(bool) &&
                setter.ReturnType == typeof(void) && setter.GetParameters().Length == 1 && setter.GetParameters()[0].ParameterType == typeof(bool) &&
                methods.Length == 2 && methods.All(method => method == getter || method == setter) && type.GetEvents(declared).Length == 0;
            InertAuthoringMarkers[type] = valid;
            return valid;
        }

        // Structural checks on the authored graph run before the evaluation
        // copy drops callbacks whose every operation has an unread destination.
        private static bool Inert(StateMachineBehaviour behaviour, ISet<string> readable) =>
            IsInertAuthoringMarker(behaviour) || readable != null && VrChatParameterDriver.IsDriver(behaviour) &&
                VrChatParameterDriver.Read(behaviour, "", readable).IgnoredOnly;

        internal static bool HasEffectfulBehaviours(IEnumerable<StateMachineBehaviour> behaviours, ISet<string> readable) =>
            behaviours.Any(behaviour => !Inert(behaviour, readable));

        // One FX layer as Inspect walked it. FxAnalysis hands the same Layer
        // to every caller of one export, so nothing changes it after the walk;
        // a caller that narrows one works on its own Copy().
        internal sealed class Layer
        {
            internal readonly HashSet<string> Reads = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> ControlReads = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<(string Source, string Destination)> CopyInputs = new HashSet<(string Source, string Destination)>();
            internal readonly HashSet<string> Writes = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> DriverWrites = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> CurveWrites = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<EditorCurveBinding> Morphs = new HashSet<EditorCurveBinding>();
            internal readonly HashSet<EditorCurveBinding> DynamicMorphs = new HashSet<EditorCurveBinding>();
            internal readonly HashSet<AnimationClip> Clips = new HashSet<AnimationClip>();
            internal readonly List<VrChatParameterDriver.Program> DriverPrograms = new List<VrChatParameterDriver.Program>();
            internal readonly Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program> FxCommands = new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>();
            internal readonly Dictionary<StateMachineBehaviour, SdkLayerWeightControl> WeightControls = new Dictionary<StateMachineBehaviour, SdkLayerWeightControl>();
            // Names this layer reads that no controller declares, while a reached
            // driver of the same controller writes them. Only a walk with fixed
            // inputs records them. The effects of the walk are still known, so
            // only the callers that evaluate the resting face refuse them.
            internal readonly HashSet<string> DanglingReads = new HashSet<string>(StringComparer.Ordinal);
            internal bool WriteDefaults, HasBindings, EmptyMotion, FxControl, Timed, NonMorphBindings;

            internal Layer Copy()
            {
                var copy = new Layer
                {
                    WriteDefaults = WriteDefaults, HasBindings = HasBindings, EmptyMotion = EmptyMotion,
                    FxControl = FxControl, Timed = Timed, NonMorphBindings = NonMorphBindings
                };
                copy.Reads.UnionWith(Reads); copy.ControlReads.UnionWith(ControlReads); copy.DanglingReads.UnionWith(DanglingReads); copy.CopyInputs.UnionWith(CopyInputs);
                copy.Writes.UnionWith(Writes); copy.DriverWrites.UnionWith(DriverWrites); copy.CurveWrites.UnionWith(CurveWrites);
                copy.Morphs.UnionWith(Morphs); copy.DynamicMorphs.UnionWith(DynamicMorphs); copy.Clips.UnionWith(Clips);
                copy.DriverPrograms.AddRange(DriverPrograms);
                foreach (var pair in FxCommands) copy.FxCommands.Add(pair.Key, pair.Value);
                foreach (var pair in WeightControls) copy.WeightControls.Add(pair.Key, pair.Value);
                return copy;
            }
        }

        internal readonly HashSet<int> Layers = new HashSet<int>();
        internal readonly HashSet<int> NativeSupportLayers = new HashSet<int>();
        internal bool HasFxControls;
        internal readonly HashSet<StateMachineBehaviour> IgnoredWeightControls = new HashSet<StateMachineBehaviour>();
        internal readonly Dictionary<StateMachineBehaviour, SdkLayerWeightControl> EvaluatedWeightControls = new Dictionary<StateMachineBehaviour, SdkLayerWeightControl>();
        internal readonly HashSet<int> WeightControlLayers = new HashSet<int>();
        internal bool RequireSettledWeightControls;
        internal readonly HashSet<string> NeutralRelaySignals = new HashSet<string>(StringComparer.Ordinal);
        internal int IndependentTopOverrideLayer = -1;
        internal readonly HashSet<string> Parameters = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<EditorCurveBinding> Morphs = new HashSet<EditorCurveBinding>();
        // Output capture can be restricted by a prepared neutral plan. Keep
        // the complete morph dependency closure for independence diagnostics;
        // a coupled automatic writer must not become independent just because
        // its companion channels are outside this particular capture group.
        internal readonly HashSet<EditorCurveBinding> NeutralDependencyMorphs = new HashSet<EditorCurveBinding>();
        // Explicit morph/parameter connections form one prepared component.
        // Keep those distinct from implicit WD/additive execution support: a
        // separately proved final scalar override may make support-only output
        // independent, but must not split a parameter-connected configuration.
        internal readonly HashSet<EditorCurveBinding> NeutralCoupledMorphs = new HashSet<EditorCurveBinding>();
        internal readonly Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program> Drivers = new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>();
        internal readonly Dictionary<string, float> NeutralFixedValues = new Dictionary<string, float>(StringComparer.Ordinal);

        internal static string[] DanglingReads(IEnumerable<Layer> layers) => layers.SelectMany(layer => layer.DanglingReads).Distinct()
            .Select(name => ExporterLocalization.T("参照先のパラメーターに宣言がありません: ") + name).ToArray();

        internal static AnimatorController Controller(RuntimeAnimatorController runtime)
        {
            if (runtime is AnimatorOverrideController overrides) runtime = overrides.runtimeAnimatorController;
            return AnimatorNesting.Check(runtime as AnimatorController ?? throw new InvalidOperationException("FX Animator Controllerを取得できません。"));
        }

        // Unity resolves a repeated parameter name to one parameter. Collapse repeats only when every
        // declaration agrees on type and defaults; conflicting ones stay for the callers' strict checks.
        internal static AnimatorControllerParameter[] UniqueParameters(RuntimeAnimatorController runtime)
        {
            var parameters = Controller(runtime).parameters;
            var first = new Dictionary<string, AnimatorControllerParameter>(StringComparer.Ordinal);
            foreach (var parameter in parameters.Where(parameter => parameter != null))
            {
                if (!first.TryGetValue(parameter.name, out var seen)) { first.Add(parameter.name, parameter); continue; }
                if (seen.type != parameter.type || seen.defaultBool != parameter.defaultBool ||
                    seen.defaultInt != parameter.defaultInt || !seen.defaultFloat.Equals(parameter.defaultFloat)) return parameters;
            }
            if (first.Count == parameters.Count(parameter => parameter != null)) return parameters;
            var names = new HashSet<string>(StringComparer.Ordinal);
            return parameters.Where(parameter => parameter == null || names.Add(parameter.name)).ToArray();
        }

        internal static Dictionary<AnimationClip, AnimationClip> Overrides(RuntimeAnimatorController runtime)
        {
            var result = new Dictionary<AnimationClip, AnimationClip>();
            if (runtime is AnimatorOverrideController overrides)
            {
                var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                overrides.GetOverrides(pairs);
                foreach (var pair in pairs) if (pair.Value != null) result[pair.Key] = pair.Value;
            }
            return result;
        }

        // A reduced probe controller has no authored state callbacks. Validate
        // those callbacks on the original graph before reconstruction so layer
        // controls cannot silently turn a permanent effect on, off or down.
        internal static Layer[] ValidateProbeBehaviours(RuntimeAnimatorController runtime, Func<string, bool> excludedPath, HashSet<string> readable, FxAnalysis analysis = null)
        {
            var unknown = new List<string>();
            var layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), unknown, readable, analysis: analysis);
            if (unknown.Count > 0)
                throw new InvalidOperationException("FXの影響範囲を確定できないState Behaviourがあります: " + string.Join(", ", unknown));
            return layers;
        }

        internal static HashSet<string> SelectedLayerDriverWrites(RuntimeAnimatorController runtime, int layerIndex, Func<string, bool> excludedPath, HashSet<string> readable, FxAnalysis analysis = null)
        {
            var unknown = new List<string>();
            var layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), unknown, readable, analysis: analysis);
            if (unknown.Count > 0)
                throw new InvalidOperationException("FXの影響範囲を確定できないState Behaviourがあります: " + string.Join(", ", unknown));
            var omittedWeight = layers[layerIndex].WeightControls.Values.FirstOrDefault(control => control.Playable == "FX");
            if (omittedWeight != null)
                throw new InvalidOperationException("選択したFXレイヤー制御の元状態を特定できません: " + omittedWeight.Location);
            return new HashSet<string>(layers[layerIndex].DriverWrites, StringComparer.Ordinal);
        }

        internal static void ValidateAdditionalProbeBehaviours(RuntimeAnimatorController runtime,
            VrChatExpressionMenu.Source source, FixedExpressionContext fixedContext, ISet<EditorCurveBinding> morphs, FxAnalysis analysis = null)
        {
            foreach (var other in InspectOtherControllers(runtime, source, fixedContext, analysis: analysis))
            {
                var writes = other.Layers.SelectMany(layer => layer.Morphs).Where(morphs.Contains)
                    .Select(binding => binding.path + "/" + binding.propertyName).Distinct();
                var unresolved = other.Unknown.Concat(writes).ToArray();
                if (unresolved.Length > 0)
                    throw new InvalidOperationException("FX以外のPlayable Layerからの変更を再現できません: " +
                        other.Runtime.name + " / " + string.Join(", ", unresolved));
                var weight = other.Layers.SelectMany(layer => layer.WeightControls.Values).FirstOrDefault(control => control.Playable == "FX");
                if (weight != null) throw WeightControlCapability(weight, false);
            }
        }

        internal static ExpressionDependencies Analyze(RuntimeAnimatorController runtime, IEnumerable<string> selected,
            Func<string, bool> excludedPath, VrChatExpressionMenu.Source source = null, IDictionary<string, float> defaults = null, IDictionary<string, float> selection = null,
            IEnumerable<EditorCurveBinding> initialMorphs = null, bool preserveNativeBasePose = false, FixedExpressionContext fixedContext = null, FxAnalysis analysis = null)
            => AnalyzeCore(runtime, selected, excludedPath, source, defaults, selection, null,
                fixedContext: fixedContext, initialMorphs: initialMorphs, preserveNativeBasePose: preserveNativeBasePose, analysis: analysis);

        internal static IEnumerable<HashSet<EditorCurveBinding>> NeutralRoots(RuntimeAnimatorController runtime, Func<string, bool> excludedPath,
            VrChatExpressionMenu.Source source, ISet<EditorCurveBinding> automatic = null, FixedExpressionContext fixedContext = null, FxAnalysis analysis = null)
        {
            var unknown = new List<string>();
            var readable = source?.ReadableNames(runtime);
            var layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), unknown, readable, true, analysis: analysis);
            if (layers.All(layer => layer.Morphs.Count == 0)) return Array.Empty<HashSet<EditorCurveBinding>>();
            if (unknown.Count > 0)
                throw new InvalidOperationException("FXの影響範囲を確定できないState Behaviourがあります: " + string.Join(", ", unknown));
            var trackingValues = FixedNeutralValues(runtime, source, layers, excludedPath, analysis: analysis);
            var trackingLayers = fixedContext == null ? null : Inspect(runtime, excludedPath,
                new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), new List<string>(), readable, true, trackingValues, analysis: analysis);
            var fixedValues = fixedContext == null ? trackingValues : FixedNeutralValues(runtime, source, layers, excludedPath, fixedContext, analysis: analysis);
            layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(),
                new List<string>(), readable, true, fixedValues, analysis: analysis);
            RemoveIndependentAutomaticWriters(layers, automatic, source, trackingValues, trackingLayers);
            return layers.Where(layer => layer.Morphs.Count > 0).Select(layer => new HashSet<EditorCurveBinding>(layer.Morphs));
        }

        internal static ExpressionDependencies AnalyzeNeutral(RuntimeAnimatorController runtime, ISet<EditorCurveBinding> morphs,
            Func<string, bool> excludedPath, VrChatExpressionMenu.Source source, ISet<EditorCurveBinding> automatic = null,
            FixedExpressionContext fixedContext = null, bool preserveCommittedMorphs = false, bool evaluateLayerWeights = false,
            int weightLayerOffset = 0, FxAnalysis analysis = null)
        {
            var defaults = new Dictionary<string, float>(source.Defaults, StringComparer.Ordinal);
            if (fixedContext != null)
                foreach (var input in fixedContext.Values) defaults[input.Key] = input.Value;
            return AnalyzeCore(runtime, Array.Empty<string>(), excludedPath, source, defaults,
                new Dictionary<string, float>(), morphs, automatic, fixedContext, initialMorphs: morphs, preserveNativeBasePose: true,
                preserveCommittedMorphs: preserveCommittedMorphs, evaluateLayerWeights: evaluateLayerWeights, weightLayerOffset: weightLayerOffset, analysis: analysis);
        }

        // Appearance ownership includes custom menu alternatives. Normal
        // external inputs and proven transient cross-playable signals may
        // rule out dormant branches; authored wardrobe defaults alone cannot.
        internal static Layer[] NormalInputLayers(RuntimeAnimatorController runtime,
            VrChatExpressionMenu.Source source, FixedExpressionContext fixedContext, Func<string, bool> excludedPath,
            IDictionary<string, float> selection = null, FxAnalysis analysis = null)
        {
            var unknown = new List<string>();
            var readable = source?.ReadableNames(runtime);
            var raw = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), unknown, readable, true, analysis: analysis);
            if (fixedContext == null) return raw;
            var rawOther = new List<Layer>();
            var declarations = new Dictionary<string, List<AnimatorControllerParameter>>(StringComparer.Ordinal);
            foreach (var controller in new[] { runtime }.Concat(source?.OtherControllers.Where(value => value != null) ??
                Enumerable.Empty<RuntimeAnimatorController>()))
            {
                foreach (var parameter in UniqueParameters(controller))
                {
                    if (!declarations.TryGetValue(parameter.name, out var values))
                        declarations.Add(parameter.name, values = new List<AnimatorControllerParameter>());
                    values.Add(parameter);
                }
                if (controller != runtime)
                    rawOther.AddRange(Inspect(controller, null, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), unknown, readable,
                        typedConditions: true, fxLayerCount: Controller(runtime).layers.Length, analysis: analysis));
            }
            // Unknown callbacks can invalidate every constant. Retain their
            // complete clip graph so the dependency guards diagnose them.
            if (unknown.Count > 0) return raw;
            var fxWritten = new HashSet<string>(raw.SelectMany(layer => layer.Writes), StringComparer.Ordinal);
            var otherWritten = new HashSet<string>(rawOther.SelectMany(layer => layer.Writes), StringComparer.Ordinal);
            var written = new HashSet<string>(fxWritten, StringComparer.Ordinal); written.UnionWith(otherWritten);
            var incompatible = new HashSet<string>(declarations.Where(pair => pair.Value.Select(value => value.type).Distinct().Count() != 1)
                .Select(pair => pair.Key), StringComparer.Ordinal);
            var invariant = fixedContext.Values.Where(pair => !written.Contains(pair.Key) && !incompatible.Contains(pair.Key) &&
                    (selection == null || !selection.TryGetValue(pair.Key, out var selected) || selected == pair.Value))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var driverValues = new Dictionary<string, HashSet<float>>(StringComparer.Ordinal);
            var driverTypes = new Dictionary<string, (AnimatorControllerParameterType Type, bool Declared)>(StringComparer.Ordinal);
            // VRChat stores a Set as the parameter's type; declared Ints clamp to a byte.
            float? SetValue(VrChatParameterDriver.Operation op, (AnimatorControllerParameterType Type, bool Declared) target)
            {
                if (op.Kind != "Set" || op.Error != null || !Finite(op.Value)) return null;
                if (target.Type == AnimatorControllerParameterType.Bool) return op.Value == 0 ? 0 : 1;
                var value = Math.Truncate((double)op.Value);
                if (target.Declared) value = Math.Max(0, Math.Min(255, value));
                return value < int.MinValue || value > int.MaxValue ? (float?)null : (float)value;
            }
            if (source?.NeutralInputInventoryComplete == true)
            {
                var normalOther = InspectOtherControllers(runtime, source, fixedContext, selection: selection, analysis: analysis);
                if (normalOther.All(item => item.Unknown.Count == 0))
                {
                    var reachableWrites = new HashSet<string>(normalOther.SelectMany(item => item.Layers).SelectMany(layer => layer.Writes), StringComparer.Ordinal);
                    var locallyNormal = !written.Contains("IsLocal") && !incompatible.Contains("IsLocal") &&
                        (selection == null || !selection.TryGetValue("IsLocal", out var selectedLocal) || selectedLocal == 1) &&
                        (fixedContext.Values.TryGetValue("IsLocal", out var local) ? local == 1 :
                            source.Defaults.TryGetValue("IsLocal", out local) && local == 1);
                    float Default(AnimatorControllerParameter value) => value.type == AnimatorControllerParameterType.Bool ? (value.defaultBool ? 1 : 0) :
                        value.type == AnimatorControllerParameterType.Int ? value.defaultInt : value.defaultFloat;
                    foreach (var parameter in UniqueParameters(runtime))
                    {
                        var name = parameter.name;
                        // Only a signal with actual cross-playable producers
                        // can qualify. Unwritten user options never become an
                        // ownership constant merely from their default value.
                        if (!otherWritten.Contains(name) || fxWritten.Contains(name) || reachableWrites.Contains(name) ||
                            incompatible.Contains(name) || VrChatParameterDriver.BuiltIn.Contains(name) || source.ExternalParameters.Contains(name) ||
                            source.MenuInputs.Contains(name) || selection?.ContainsKey(name) == true ||
                            !source.ExpressionParameters.Contains(name) || !source.ParameterPersistence.TryGetValue(name, out var persistence) ||
                            persistence.Saved || persistence.NetworkSynced && !locallyNormal ||
                            !source.ExpressionParameterTypes.TryGetValue(name, out var declaredType) || declaredType != parameter.type.ToString() ||
                            parameter.type == AnimatorControllerParameterType.Trigger) continue;
                        var initial = Default(parameter);
                        if (!Finite(initial) || !source.Defaults.TryGetValue(name, out var declaredDefault) ||
                            !Finite(declaredDefault) || declaredDefault != initial ||
                            declarations[name].Any(value => !Finite(Default(value)) || Default(value) != initial)) continue;
                        invariant[name] = initial;
                    }
                    // An internal signal that only FX Set drivers write holds its
                    // initial, menu or a Set value. Other writers, Add/Copy/Random,
                    // curves, saved or remote values leave its domain unknown.
                    var fxOperations = raw.SelectMany(layer => layer.DriverPrograms).SelectMany(program => program.Operations).ToArray();
                    var curveWritten = new HashSet<string>(raw.SelectMany(layer => layer.CurveWrites), StringComparer.Ordinal);
                    foreach (var parameter in UniqueParameters(runtime))
                    {
                        var name = parameter.name;
                        var declared = source.ExpressionParameters.Contains(name);
                        if (!fxWritten.Contains(name) || otherWritten.Contains(name) || curveWritten.Contains(name) || incompatible.Contains(name) ||
                            parameter.type != AnimatorControllerParameterType.Int && parameter.type != AnimatorControllerParameterType.Bool ||
                            VrChatParameterDriver.BuiltIn.Contains(name) || source.ExternalParameters.Contains(name) ||
                            source.MenuContinuous.Contains(name) || selection?.ContainsKey(name) == true ||
                            declared && (!source.ParameterPersistence.TryGetValue(name, out var persistence) ||
                                persistence.Saved || persistence.NetworkSynced && !locallyNormal ||
                                !source.ExpressionParameterTypes.TryGetValue(name, out var declaredType) || declaredType != parameter.type.ToString())) continue;
                        var initial = Default(parameter);
                        var target = (parameter.type, declared);
                        if (declarations[name].Any(item => Default(item) != initial) ||
                            declared && (!source.Defaults.TryGetValue(name, out var declaredDefault) || declaredDefault != initial) ||
                            fxOperations.Any(op => op.Destination == name && SetValue(op, target) == null)) continue;
                        var values = new HashSet<float> { initial };
                        if (fixedContext.Values.TryGetValue(name, out var supplied)) values.Add(supplied);
                        // A released toggle, button or puppet returns its parameter to 0.
                        if (source.MenuValues.TryGetValue(name, out var menu)) { values.UnionWith(menu); values.Add(0); }
                        driverValues.Add(name, values); driverTypes.Add(name, target);
                    }
                }
            }
            var layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(),
                new List<string>(), readable, true, invariant, analysis: analysis);
            // Sets in dormant states cannot select a branch. Fewer reached
            // states only shrink the domains, so the loop terminates.
            Dictionary<string, ISet<float>> domains = null;
            while (driverValues.Count > 0)
            {
                var next = driverValues.ToDictionary(item => item.Key, item => (ISet<float>)new HashSet<float>(item.Value), StringComparer.Ordinal);
                foreach (var op in layers.SelectMany(layer => layer.DriverPrograms).SelectMany(program => program.Operations))
                    if (op.Destination != null && next.TryGetValue(op.Destination, out var values) && SetValue(op, driverTypes[op.Destination]) is float value)
                        values.Add(value);
                if (domains != null && next.All(item => domains[item.Key].SetEquals(item.Value))) break;
                domains = next;
                layers = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(),
                    new List<string>(), readable, true, invariant, domains: domains, analysis: analysis);
            }
            return layers;
        }

        internal static HashSet<AnimationClip> NeutralClips(RuntimeAnimatorController runtime, IDictionary<string, float> fixedValues,
            Func<string, bool> excludedPath, HashSet<string> readable, FxAnalysis analysis = null) =>
            new HashSet<AnimationClip>(NeutralLayerClips(runtime, fixedValues, excludedPath, readable, analysis).SelectMany(clips => clips));

        // The same clips per FX layer, in the order of Inspect: a clip shared
        // by two layers is a rest clip only in the layer that reaches it.
        internal static HashSet<AnimationClip>[] NeutralLayerClips(RuntimeAnimatorController runtime, IDictionary<string, float> fixedValues,
            Func<string, bool> excludedPath, HashSet<string> readable, FxAnalysis analysis = null) => Inspect(runtime, excludedPath,
                new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), new List<string>(), readable, true, fixedValues, analysis: analysis)
                .Select(layer => new HashSet<AnimationClip>(layer.Clips)).ToArray();

        private static ExpressionDependencies AnalyzeCore(RuntimeAnimatorController runtime, IEnumerable<string> selected,
            Func<string, bool> excludedPath, VrChatExpressionMenu.Source source, IDictionary<string, float> defaults,
            IDictionary<string, float> selection, ISet<EditorCurveBinding> neutralMorphs, ISet<EditorCurveBinding> automatic = null,
            FixedExpressionContext fixedContext = null, IEnumerable<EditorCurveBinding> initialMorphs = null, bool preserveNativeBasePose = false,
            bool preserveCommittedMorphs = false, bool evaluateLayerWeights = false, int weightLayerOffset = 0, FxAnalysis analysis = null)
        {
            var result = new ExpressionDependencies();
            var requiredMorphs = new HashSet<EditorCurveBinding>(initialMorphs ?? Enumerable.Empty<EditorCurveBinding>());
            result.Morphs.UnionWith(requiredMorphs);
            var controller = Controller(runtime);
            var unknown = new List<string>();
            var readable = source?.ReadableNames(runtime);
            var info = Inspect(runtime, excludedPath, result.Drivers, unknown, readable, true, analysis: analysis);
            evaluateLayerWeights |= neutralMorphs == null;
            void RemapWeights(Layer[] inspected)
            {
                if (weightLayerOffset == 0) return;
                foreach (var control in inspected.SelectMany(layer => layer.WeightControls.Values))
                    if (control.AnimatorLayer && control.Playable == "FX")
                    {
                        control.LayerIndex += weightLayerOffset;
                        if (control.LayerIndex >= controller.layers.Length)
                            throw new InvalidOperationException("評価用FXのレイヤー制御先を特定できません: " + control.Location);
                    }
            }
            RemapWeights(info);
            var rawInfo = info;
            var rawWeightControls = info.SelectMany(layer => layer.WeightControls.Keys).ToArray();
            var nativeHasBindings = info.Select(layer => layer.HasBindings).ToArray();
            result.HasFxControls = info.Any(layer => layer.FxControl);
            // Arbitrary behaviours can affect any parameter, layer or scene
            // object. No name/path-based independence claim is safe for them.
            if (unknown.Count > 0) throw new InvalidOperationException("FXの影響範囲を確定できないState Behaviourがあります: " + string.Join(", ", unknown));
            var otherControllers = InspectOtherControllers(runtime, source, fixedContext, defaults, selection, analysis: analysis);
            var preservedParameterWrites = AdditionalParameterConstants.Prove(runtime, source, fixedContext, defaults, selection, analysis: analysis);
            if (neutralMorphs != null)
            {
                var trackingValues = FixedNeutralValues(runtime, source, info, excludedPath, analysis: analysis);
                var trackingLayers = fixedContext == null ? null : Inspect(runtime, excludedPath,
                    new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), new List<string>(), readable, true, trackingValues, analysis: analysis);
                var fixedValues = fixedContext == null ? trackingValues : FixedNeutralValues(runtime, source, info, excludedPath, fixedContext, analysis: analysis);
                foreach (var pair in fixedValues) result.NeutralFixedValues.Add(pair.Key, pair.Value);
                // Keep all driver programs for the private controller copy, but
                // root neutral dependencies only in reachable default states.
                info = Inspect(runtime, excludedPath, result.Drivers, new List<string>(), readable, true, result.NeutralFixedValues, analysis: analysis);
                RemapWeights(info);
                // Live automatic layers still contribute native defaults to
                // additive and fractional blending. Remember their activity
                // before removing their morphs from neutral capture.
                nativeHasBindings = info.Select(layer => layer.HasBindings).ToArray();
                RemoveIndependentAutomaticWriters(info, automatic, source, trackingValues, trackingLayers);
                // A generated relay can begin at the declared zero and then
                // animate a different constant. Preserve both state entries
                // and execute their SDK commands; never substitute its final
                // parameter value into startup reachability.
                if (CanEvaluateNeutralRelay(runtime, source, rawInfo, info,
                    result.NeutralFixedValues, otherControllers, fixedContext, out var relaySignals, analysis: analysis))
                {
                    evaluateLayerWeights = true;
                    result.RequireSettledWeightControls = true;
                    result.NeutralRelaySignals.UnionWith(relaySignals);
                }
            }
            var weightScope = info;
            if (evaluateLayerWeights && neutralMorphs == null)
            {
                // Only unchanged inputs without any authored writer can make a
                // command dormant throughout both startup and menu selection.
                var written = new HashSet<string>(info.Concat(otherControllers.SelectMany(other => other.Layers))
                    .SelectMany(layer => layer.Writes), StringComparer.Ordinal);
                written.ExceptWith(preservedParameterWrites.Keys);
                var invariant = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (var parameter in UniqueParameters(controller))
                {
                    var name = parameter.name;
                    if (written.Contains(name) || parameter.type == AnimatorControllerParameterType.Trigger ||
                        otherControllers.Any(other => other.Unknown.Count > 0) ||
                        fixedContext?.Values.ContainsKey(name) != true && (VrChatParameterDriver.BuiltIn.Contains(name) || source?.ExternalParameters.Contains(name) == true)) continue;
                    var initial = parameter.type == AnimatorControllerParameterType.Bool ? (parameter.defaultBool ? 1f : 0f) :
                        parameter.type == AnimatorControllerParameterType.Int ? parameter.defaultInt : parameter.defaultFloat;
                    if (defaults != null && defaults.TryGetValue(name, out var supplied)) initial = supplied;
                    if (fixedContext != null && fixedContext.Values.TryGetValue(name, out supplied)) initial = supplied;
                    var final = selection != null && selection.TryGetValue(name, out supplied) ? supplied : initial;
                    if (Finite(initial) && Finite(final) && initial == final) invariant[name] = initial;
                }
                weightScope = Inspect(runtime, excludedPath, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), new List<string>(), readable, true, invariant, analysis: analysis);
                RemapWeights(weightScope);
                // Selected probes need the same post-startup relay proof as
                // neutral capture. The input seeds above exclude every raw
                // writer and every normal-to-selected change; the original
                // graph and SDK callbacks still establish the native order.
                if (CanEvaluateNeutralRelay(runtime, source, rawInfo, weightScope,
                    invariant, otherControllers, fixedContext, out var relaySignals,
                    new HashSet<string>(selection?.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal), analysis: analysis))
                {
                    result.RequireSettledWeightControls = true;
                    result.NeutralRelaySignals.UnionWith(relaySignals);
                }
            }
            var weightCommands = weightScope.SelectMany((layer, index) => layer.WeightControls.Select(pair =>
                (SourceLayer: index, Behaviour: pair.Key, Control: pair.Value))).Where(item => item.Control.Playable == "FX").ToArray();
            var relevantWeights = new HashSet<StateMachineBehaviour>();
            var gateExternal = new HashSet<string>(StringComparer.Ordinal);
            var unsafeFxCommands = new List<VrChatParameterDriver.Program>();
            if (result.HasFxControls)
            {
                var writers = new HashSet<string>(info.SelectMany(layer => layer.Writes), StringComparer.Ordinal);
                foreach (var other in otherControllers)
                {
                    writers.UnionWith(other.Layers.SelectMany(layer => layer.Writes));
                    // An arbitrary callback could invalidate any constant.
                    if (other.Unknown.Count > 0) writers.UnionWith(controller.parameters.Select(p => p.name));
                }
                if (otherControllers.All(other => other.Unknown.Count == 0)) writers.ExceptWith(preservedParameterWrites.Keys);
                var fixedValues = new Dictionary<string, float>(StringComparer.Ordinal);
                if (defaults != null && selection != null)
                    foreach (var parameter in UniqueParameters(controller))
                    {
                        var suppliedInput = fixedContext?.Values.ContainsKey(parameter.name) == true;
                        if (writers.Contains(parameter.name) || parameter.type == AnimatorControllerParameterType.Trigger ||
                            !suppliedInput && (VrChatParameterDriver.BuiltIn.Contains(parameter.name) ||
                            source?.ExternalParameters.Contains(parameter.name) == true)) continue;
                        var initial = parameter.type == AnimatorControllerParameterType.Bool ? (parameter.defaultBool ? 1f : 0f) :
                            parameter.type == AnimatorControllerParameterType.Int ? parameter.defaultInt : parameter.defaultFloat;
                        if (defaults.TryGetValue(parameter.name, out var supplied)) initial = supplied;
                        var final = selection.TryGetValue(parameter.name, out supplied) ? supplied : initial;
                        float Normalize(float value) => parameter.type == AnimatorControllerParameterType.Bool ? (value == 0 ? 0 : 1) :
                            parameter.type == AnimatorControllerParameterType.Int ? Mathf.RoundToInt(value) : value;
                        if (!float.IsNaN(initial) && !float.IsInfinity(initial) && !float.IsNaN(final) && !float.IsInfinity(final) &&
                            Normalize(initial) == Normalize(final)) fixedValues.Add(parameter.name, Normalize(initial));
                    }
                for (var index = 0; index < info.Length; index++)
                    if (info[index].FxControl)
                    {
                        HashSet<StateMachineBehaviour> reachedCommands = null;
                        if (fixedContext != null && controller.layers[index].syncedLayerIndex < 0 &&
                            FixedExpressionContext.TryReachableFxCommands(controller.layers[index].stateMachine, fixedValues, UniqueParameters(controller), out var fixedReached))
                            reachedCommands = fixedReached;
                        else if (controller.layers[index].syncedLayerIndex < 0 &&
                            TryFixedGateReads(controller.layers[index].stateMachine, UniqueParameters(controller), fixedValues, readable, out var reads, out var reached))
                        {
                            info[index] = info[index].Copy();
                            info[index].Reads.IntersectWith(reads);
                            reachedCommands = reached;
                        }
                        // Native callbacks can omit states entered and exited
                        // within one Evaluate. A command cannot be accepted just
                        // because its callback was absent from the sample.
                        unsafeFxCommands.AddRange(info[index].FxCommands.Where(pair => pair.Value.FxWeight != 1 &&
                            (reachedCommands == null || reachedCommands.Contains(pair.Key))).Select(pair => pair.Value));
                        gateExternal.UnionWith(info[index].Reads.Where(VrChatParameterDriver.BuiltIn.Contains));
                    }
            }
            var changed = new HashSet<string>(selected, StringComparer.Ordinal);
            var read = new HashSet<string>(StringComparer.Ordinal);
            bool AdditiveDefaults(int index) => index > 0 && nativeHasBindings[index] &&
                controller.layers[index].blendingMode == AnimatorLayerBlendingMode.Additive &&
                (controller.layers[index].defaultWeight > 0 || evaluateLayerWeights && weightCommands.Any(item =>
                    item.Control.AnimatorLayer && item.Control.LayerIndex == index && item.Control.GoalWeight > 0));
            // Unity's additive generic-property stream includes authored
            // defaults for other animated morphs, even with WD Off. A clip
            // binding only a pupil can therefore add to a base face setting.
            // Keep disjoint layers as support, rather than baking their live
            // automatic or unrelated morphs into this dependency root.
            for (var index = 1; index < info.Length; index++)
                if (AdditiveDefaults(index) && !info[index].Morphs.Overlaps(requiredMorphs))
                    result.NativeSupportLayers.Add(index);
            // Classify native base support before Write Defaults closure can
            // promote it into the evaluation graph. An unrelated base motion
            // stays outside capture even when its native defaults matter.
            var needsNativeBasePose = preserveNativeBasePose && info.Length > 0 && nativeHasBindings[0] &&
                Enumerable.Range(1, Math.Max(0, info.Length - 1)).Any(index =>
                    (AdditiveDefaults(index) || controller.layers[index].blendingMode == AnimatorLayerBlendingMode.Override &&
                    (controller.layers[index].defaultWeight > 0 && controller.layers[index].defaultWeight < 1 ||
                     evaluateLayerWeights && weightCommands.Any(item => item.Control.AnimatorLayer && item.Control.LayerIndex == index &&
                         item.Control.GoalWeight > 0 && item.Control.GoalWeight < 1))) &&
                    info[index].Morphs.Overlaps(requiredMorphs));
            if (needsNativeBasePose)
            {
                gateExternal.UnionWith(info[0].Reads.Where(name => VrChatParameterDriver.BuiltIn.Contains(name) &&
                    (neutralMorphs == null || !result.NeutralFixedValues.ContainsKey(name))));
                if (!info[0].Morphs.Overlaps(requiredMorphs))
                {
                    result.NativeSupportLayers.Add(0);
                    read.UnionWith(info[0].Reads);
                }
            }
            if (neutralMorphs != null) result.Morphs.UnionWith(neutralMorphs);
            bool modified;
            do
            {
                modified = false;
                for (var i = 0; i < info.Length; i++)
                {
                    var layer = info[i];
                    var drivenBySelection = layer.Reads.Overlaps(changed);
                    var defaultsMayReset = result.Layers.Any(l => info[l].WriteDefaults) && layer.HasBindings;
                    var implicitWriter = result.Morphs.Count > 0 && (layer.WriteDefaults || layer.EmptyMotion || AdditiveDefaults(i));
                    if (!result.Layers.Contains(i) && !layer.FxControl && !drivenBySelection && !layer.Writes.Overlaps(read) &&
                        !layer.Morphs.Overlaps(result.Morphs) && !defaultsMayReset && !implicitWriter) continue;
                    modified |= result.Layers.Add(i);
                    if (drivenBySelection || layer.Morphs.Overlaps(requiredMorphs)) result.NativeSupportLayers.Remove(i);
                    // A layer included only to check implicit defaults is not
                    // evidence that its unrelated drivers were menu selections.
                    if (drivenBySelection) foreach (var name in layer.Writes) modified |= changed.Add(name);
                    foreach (var name in layer.Reads) modified |= read.Add(name);
                    if (!result.NativeSupportLayers.Contains(i))
                        foreach (var morph in layer.Morphs) modified |= result.Morphs.Add(morph);
                }
                if (evaluateLayerWeights)
                    foreach (var command in weightCommands.Where(item => item.Control.AnimatorLayer))
                    {
                        var target = command.Control.LayerIndex;
                        var targetInfo = info[target];
                        var selectedSource = info[command.SourceLayer].Reads.Overlaps(changed) ||
                            info[command.SourceLayer].Morphs.Overlaps(requiredMorphs);
                        if (!relevantWeights.Contains(command.Behaviour) && !selectedSource &&
                            !targetInfo.Morphs.Overlaps(result.Morphs) && !targetInfo.Writes.Overlaps(read) &&
                            !(result.Morphs.Count > 0 && (targetInfo.WriteDefaults || targetInfo.EmptyMotion || AdditiveDefaults(target)))) continue;
                        modified |= relevantWeights.Add(command.Behaviour);
                        modified |= result.Layers.Add(command.SourceLayer);
                        modified |= result.Layers.Add(target);
                        if (!info[command.SourceLayer].Morphs.Overlaps(requiredMorphs)) result.NativeSupportLayers.Add(command.SourceLayer);
                        result.WeightControlLayers.Add(command.SourceLayer);
                    }
            } while (modified);
            if (neutralMorphs != null)
            {
                result.NeutralDependencyMorphs.UnionWith(result.Morphs);
                result.NeutralCoupledMorphs.UnionWith(requiredMorphs);
                var coupledLayers = new HashSet<int>();
                var coupledReads = new HashSet<string>(StringComparer.Ordinal);
                var coupledWrites = new HashSet<string>(StringComparer.Ordinal);
                var coupledChanged = new HashSet<string>(selected, StringComparer.Ordinal);
                bool connected;
                do
                {
                    connected = false;
                    for (var index = 0; index < info.Length; index++)
                    {
                        var layer = info[index];
                        var selectedInput = layer.Reads.Overlaps(coupledChanged);
                        if (coupledLayers.Contains(index) || !selectedInput && !layer.Writes.Overlaps(coupledReads) &&
                            !layer.Reads.Overlaps(coupledWrites) &&
                            !layer.Morphs.Overlaps(result.NeutralCoupledMorphs)) continue;
                        connected |= coupledLayers.Add(index);
                        result.NeutralCoupledMorphs.UnionWith(layer.Morphs);
                        coupledReads.UnionWith(layer.Reads);
                        coupledWrites.UnionWith(layer.Writes);
                        if (selectedInput) coupledChanged.UnionWith(layer.Writes);
                    }
                } while (connected);
            }
            if (preserveCommittedMorphs)
            {
                // A neutral plan owns its explicit morph roots. WD, drivers
                // and additive defaults still require the full native closure,
                // but they must not promote unrelated appearance channels into
                // that plan's output. Keep their states as native support.
                result.Morphs.IntersectWith(requiredMorphs);
                foreach (var index in result.Layers)
                    if (!info[index].Morphs.Overlaps(requiredMorphs)) result.NativeSupportLayers.Add(index);
                if (neutralMorphs != null)
                    result.IndependentTopOverrideLayer = NeutralParameterDependencies.IndependentTopOverride(runtime, result.Morphs, excludedPath, readable, analysis: analysis);
            }
            if (result.Layers.Count == 0) throw new InvalidOperationException("このメニューに対応するFXの表情がありません。");
            result.Parameters.UnionWith(read);
            // Parameters supplied by the menu can be reset by a driver after
            // the selection; never reapply them on every sampled frame.
            result.Parameters.UnionWith(selected);
            if (result.Layers.Concat(result.NativeSupportLayers).Any(i => controller.layers[i].syncedLayerIndex >= 0))
                throw new InvalidOperationException("このメニューに影響する同期Animatorレイヤーの表情変換は未対応です。");
            var external = gateExternal.Concat(source?.ExternalParameters ?? Enumerable.Empty<string>())
                .Concat(fixedContext != null ? VrChatParameterDriver.BuiltIn : Enumerable.Empty<string>())
                .Concat(neutralMorphs == null ? Enumerable.Empty<string>() : VrChatParameterDriver.BuiltIn.Where(name => !result.NeutralFixedValues.ContainsKey(name)))
                .Where(name => result.Parameters.Contains(name) && fixedContext?.Values.ContainsKey(name) != true)
                .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();
            // Fixed menu sampling has no authored-rest fallback. Preserve its
            // existing actionable missing-input diagnostic precedence.
            if (external.Length > 0 && neutralMorphs == null)
                throw new InvalidOperationException("外部入力に依存する表情の値を確定できません: " + string.Join(", ", external));
            foreach (var other in otherControllers)
            {
                var writes = other.Layers.SelectMany(l => l.Writes).Where(name => result.Parameters.Contains(name) &&
                    !preservedParameterWrites.ContainsKey(name)).Distinct().ToArray();
                // Validate every controller's unbounded effects before a known
                // morph writer can retain prepared rest. A later callback or
                // parameter writer must not be hidden by an earlier refusal.
                var dangling = neutralMorphs == null ? Array.Empty<string>() : DanglingReads(other.Layers);
                if (writes.Length > 0 || other.Unknown.Count > 0 || dangling.Length > 0)
                    throw new InvalidOperationException("FX以外のPlayable Layerからの変更を再現できません: " + other.Runtime.name + " / " +
                        string.Join(", ", writes.Concat(other.Unknown).Concat(dangling)));
            }
            var otherMorphs = neutralMorphs == null && fixedContext == null ? Array.Empty<string>() : otherControllers
                .Select(other => (other.Runtime, Bindings: other.Layers.SelectMany(layer => layer.Morphs).Where(result.Morphs.Contains).Distinct().ToArray()))
                .Where(other => other.Bindings.Length > 0).Select(other => other.Runtime.name + " / " +
                    string.Join(", ", other.Bindings.Select(binding => binding.path + "/" + binding.propertyName))).ToArray();
            var evaluatedWeights = weightCommands.Where(item => !item.Control.AnimatorLayer || relevantWeights.Contains(item.Behaviour)).ToArray();
            void ValidateWeightConflicts()
            {
                foreach (var target in evaluatedWeights.Where(item => item.Control.AnimatorLayer).GroupBy(item => item.Control.LayerIndex))
                    if (target.Select(item => item.Control.GoalWeight).Distinct().Count() > 1 &&
                        (target.Select(item => item.SourceLayer).Distinct().Count() > 1 ||
                         target.GroupBy(item => item.Control.SourceState).Any(state => state.Select(item => item.Control.GoalWeight).Distinct().Count() > 1)))
                        throw new InvalidOperationException("複数のFXレイヤー制御が競合するため、固定表情の重みを確定できません: " +
                            target.First().Control.Location + " / VRCAnimatorLayerControl");
            }
            // A known additional morph effect must not conceal contradictory
            // commands in a relay that otherwise requests native evaluation.
            // Other paths retain their existing capability precedence below.
            if (evaluateLayerWeights && neutralMorphs != null && otherMorphs.Length > 0) ValidateWeightConflicts();
            if (otherMorphs.Length > 0)
            {
                var message = "FX以外のPlayable Layerからの変更を再現できません: " + string.Join("; ", otherMorphs);
                // VRChat's cross-playable masks, weights and ordering are not
                // part of the FX-only native probe. Preserve the complete
                // prepared neutral component rather than choosing an FX value
                // while silently discarding a locomotion/action contribution.
                // Explicit selected endpoints still require a faithful result.
                if (neutralMorphs != null) throw new NeutralShapeSamplingException(message, dependencyMorphs: result.NeutralDependencyMorphs, coupledMorphs: result.NeutralCoupledMorphs);
                throw new InvalidOperationException(message);
            }
            if (unsafeFxCommands.Count > 0)
            {
                var message = unsafeFxCommands[0].Location + " / VRCPlayableLayerControl: FXの重みを変更する状態は固定表情に変換できません。";
                if (neutralMorphs != null) throw new NeutralShapeSamplingException(message, dependencyMorphs: result.NeutralDependencyMorphs, coupledMorphs: result.NeutralCoupledMorphs);
                throw new InvalidOperationException(message);
            }
            var additionalWeights = otherControllers.SelectMany(other => other.Layers).SelectMany(layer => layer.WeightControls.Values)
                .Where(control => control.Playable == "FX").ToArray();
            var weightControls = weightCommands.Select(item => item.Control).Concat(additionalWeights).ToArray();
            // A documented SDK weight command is a known effect, not an arbitrary
            // callback. Retain prepared rest if its effect cannot be reproduced.
            // Only a final explicit full override can make all captured scalars
            // independent of every controlled lower layer. Global/top controls
            // invalidate that proof even when their goal happens to be one.
            if (evaluateLayerWeights)
            {
                var relevant = evaluatedWeights;
                var unsupported = relevant.FirstOrDefault(item => !item.Control.AnimatorLayer || item.Control.BlendDuration != 0 || item.Control.SourceState == null);
                if (unsupported.Control != null) throw WeightControlCapability(unsupported.Control, false, result.NeutralDependencyMorphs, result.NeutralCoupledMorphs);
                ValidateWeightConflicts();
                if (additionalWeights.Length > 0) throw WeightControlCapability(additionalWeights[0], false, result.NeutralDependencyMorphs, result.NeutralCoupledMorphs);
                foreach (var command in relevant) result.EvaluatedWeightControls.Add(command.Behaviour, command.Control);
                if (relevant.Any(item => item.Control.LayerIndex >= result.IndependentTopOverrideLayer)) result.IndependentTopOverrideLayer = -1;
            }
            else
            {
                // An instant per-layer Set cannot change a weight already at
                // that value. Prove every reachable producer of the target
                // together; a competing/global/blended command invalidates it.
                var idempotentTargets = new HashSet<int>(weightControls.Where(control => control.AnimatorLayer)
                    .Select(control => control.LayerIndex).Distinct().Where(target =>
                    {
                        var producers = weightControls.Where(control => !control.AnimatorLayer || control.LayerIndex == target).ToArray();
                        return producers.All(control => control.AnimatorLayer && control.SourceState != null && control.BlendDuration == 0 &&
                            Finite(controller.layers[target].defaultWeight) &&
                            control.GoalWeight == (control.FixedBaseLayer ? 1 : controller.layers[target].defaultWeight));
                    }));
                var unresolvedWeight = weightControls.FirstOrDefault(control => !control.AnimatorLayer ||
                    !idempotentTargets.Contains(control.LayerIndex) && (result.IndependentTopOverrideLayer < 0 ||
                    control.LayerIndex >= result.IndependentTopOverrideLayer));
                if (unresolvedWeight != null) throw WeightControlCapability(unresolvedWeight, true, result.NeutralDependencyMorphs, result.NeutralCoupledMorphs);
            }
            // The controller copy retains every state, including states proven
            // unreachable from fixed inputs. These exact validated identities
            // can be removed only after the capability/reachability guards pass.
            result.IgnoredWeightControls.UnionWith(rawWeightControls);
            result.IgnoredWeightControls.ExceptWith(result.EvaluatedWeightControls.Keys);
            // Missing live inputs can retain authored neutral weights, but must
            // not hide unsupported writers or callbacks found in the same graph.
            // A final explicit full override fixes every captured morph even
            // while the retained lower layers read unresolved live inputs.
            if (external.Length > 0 && result.IndependentTopOverrideLayer < 0)
            {
                var message = "外部入力に依存する表情の値を確定できません: " + string.Join(", ", external);
                throw new NeutralShapeSamplingException(message, dependencyMorphs: result.NeutralDependencyMorphs, coupledMorphs: result.NeutralCoupledMorphs);
            }
            return result;
        }

        // Opt neutral capture into the existing native SDK layer evaluator only
        // for a bounded constant-motion relay. Unknown/live/timed producers keep
        // the prepared-rest fallback. Native evaluation still establishes the
        // real startup order and verifies a terminal control state and weight.
        private static bool CanEvaluateNeutralRelay(RuntimeAnimatorController runtime, VrChatExpressionMenu.Source source,
            Layer[] raw, Layer[] reachable, IDictionary<string, float> fixedValues,
            IEnumerable<OtherControllerInspection> otherControllers, FixedExpressionContext fixedContext,
            out HashSet<string> provenSignals, ISet<string> selectedInputs = null, FxAnalysis analysis = null)
        {
            provenSignals = null;
            var readable = source?.ReadableNames(runtime);
            var controller = Controller(runtime);
            var layers = controller.layers;
            var other = otherControllers.ToArray();
            var commands = reachable.SelectMany((layer, index) => layer.WeightControls.Values
                .Where(control => control.Playable == "FX").Select(control => (Owner: index, Control: control))).ToArray();
            if (commands.Length == 0 || other.Any(item => item.Unknown.Count != 0 ||
                item.Layers.Any(layer => layer.FxControl || layer.WeightControls.Values.Any(control => control.Playable == "FX"))) ||
                commands.Any(item => !item.Control.AnimatorLayer || item.Control.SourceState == null || item.Control.BlendDuration != 0) ||
                commands.GroupBy(item => item.Control.LayerIndex).Any(group => group.Select(item => item.Owner).Distinct().Count() != 1)) return false;
            if (raw.Any(layer => layer.FxControl))
            {
                if (source == null) return false;
                var rawOthers = new List<Layer>();
                var unknown = new List<string>();
                foreach (var additional in source.OtherControllers.Where(value => value != null))
                    rawOthers.AddRange(Inspect(additional, null, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(),
                        unknown, readable, allowFxControls: true, typedConditions: true, fxLayerCount: layers.Length, analysis: analysis));
                if (unknown.Count != 0 || rawOthers.Any(layer => layer.FxControl ||
                    layer.WeightControls.Values.Any(control => control.Playable == "FX")) ||
                    !HeldAutomaticExpressionLayers.HasOnlyUnchangedUnitFxCommands(runtime, source, raw, rawOthers, fixedContext, selectedInputs, analysis: analysis)) return false;
            }
            var owners = new HashSet<int>(commands.Select(item => item.Owner));
            var targets = new HashSet<int>(commands.Select(item => item.Control.LayerIndex));
            if (owners.Overlaps(targets)) return false;
            var replacements = Overrides(runtime);
            var signals = new HashSet<string>(owners.SelectMany(index => raw[index].Reads)
                .Where(name => !fixedValues.ContainsKey(name)), StringComparer.Ordinal);
            if (signals.Count == 0) return false;
            foreach (var signal in signals)
            {
                var declarations = UniqueParameters(controller).Where(parameter => parameter.name == signal).ToArray();
                if (declarations.Length != 1 || declarations[0].type != AnimatorControllerParameterType.Float ||
                    !Finite(declarations[0].defaultFloat) || VrChatParameterDriver.BuiltIn.Contains(signal) ||
                    source?.ExternalParameters.Contains(signal) == true || source?.MenuInputs.Contains(signal) == true ||
                    source?.ExpressionParameters.Contains(signal) == true || raw.Any(layer => layer.DriverWrites.Contains(signal)) ||
                    other.Any(item => item.Layers.Any(layer => layer.Writes.Contains(signal)))) return false;
                if (!raw.Any(layer => layer.CurveWrites.Contains(signal))) return false;
            }
            var visiting = new HashSet<Motion>();
            bool StaticMotion(Motion motion)
            {
                if (motion == null) return true;
                if (!visiting.Add(motion)) return false;
                try
                {
                    if (motion is BlendTree tree)
                    {
                        var children = tree.children;
                        var inputs = tree.blendType == BlendTreeType.Direct ? children.Select(child => child.directBlendParameter) :
                            tree.blendType == BlendTreeType.Simple1D ? new[] { tree.blendParameter } : new[] { tree.blendParameter, tree.blendParameterY };
                        return inputs.All(input => !string.IsNullOrEmpty(input) && fixedValues.TryGetValue(input, out var value) &&
                            Finite(value)) && children.All(child => Finite(child.threshold) &&
                            Finite(child.position.x) && Finite(child.position.y) &&
                            Finite(child.timeScale) && Finite(child.cycleOffset) && StaticMotion(child.motion));
                    }
                    if (!(motion is AnimationClip clip)) return false;
                    if (replacements.TryGetValue(clip, out var replacement)) clip = replacement;
                    if (AnimationUtility.GetAnimationEvents(clip).Length != 0 || AnimationUtility.GetObjectReferenceCurveBindings(clip).Length != 0 ||
                        AnimationUtility.GetAnimationClipSettings(clip).hasAdditiveReferencePose) return false;
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        var curve = AnimationUtility.GetEditorCurve(clip, binding);
                        // A non-finite Transform value is not constant, so it
                        // leaves the relay unproven instead of failing the rest.
                        VrChatExpressionSampler.ValidateNativeParameterCurve(curve, clip.name + " / " + binding.propertyName,
                            NeutralShapePlan.ChecksCurveValues(binding));
                        if (!CurveChecks.Constant(curve, emptyIsConstant: false)) return false;
                    }
                    return true;
                }
                finally { visiting.Remove(motion); }
            }
            bool UniformLayer(int index, bool control)
            {
                var layer = layers[index]; var machine = layer.stateMachine;
                if (layer.syncedLayerIndex >= 0 || layer.iKPass || machine == null || HasEffectfulBehaviours(machine.behaviours, readable) ||
                    machine.stateMachines.Length != 0 || machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0 ||
                    machine.states.Length == 0 || targets.Contains(index)) return false;
                var states = machine.states.Select(child => child.state).ToArray();
                var members = new HashSet<AnimatorState>(states);
                if (members.Contains(null) || machine.defaultState == null || !members.Contains(machine.defaultState)) return false;
                var first = states[0];
                var motion = controller.GetStateEffectiveMotion(first, index) ?? first.motion;
                if (!StaticMotion(motion)) return false;
                foreach (var state in states)
                {
                    if (state.writeDefaultValues != first.writeDefaultValues || state.iKOnFeet || state.timeParameterActive ||
                        state.speedParameterActive || state.mirrorParameterActive || state.cycleOffsetParameterActive ||
                        !Finite(state.speed) || !Finite(state.cycleOffset) ||
                        (controller.GetStateEffectiveMotion(state, index) ?? state.motion) != motion ||
                        state.transitions.Any(transition => transition.isExit || transition.destinationStateMachine != null ||
                            !members.Contains(transition.destinationState) || control &&
                            (!Finite(transition.duration) || transition.duration < 0 ||
                                !Finite(transition.exitTime) || transition.exitTime < 0 ||
                                !Finite(transition.offset)))) return false;
                    foreach (var behaviour in controller.GetStateEffectiveBehaviours(state, index) ?? Array.Empty<StateMachineBehaviour>())
                    {
                        if (Inert(behaviour, readable)) continue;
                        var command = control ? SdkLayerWeightControl.Read(behaviour, state.name, layers.Length) : null;
                        if (command == null || !command.AnimatorLayer || command.Playable != "FX" || command.BlendDuration != 0 ||
                            command.LayerIndex == index) return false;
                    }
                }
                return true;
            }
            // Identical constant motions keep the relay invariant through a
            // finite state blend. Native capture still rejects an active blend
            // and every current-state edge not disproved independently of its
            // exit-time gate, including a delayed unconditional future exit.
            // A changing WD stream can implicitly reset a relay without an
            // explicit Animator binding. Its observed value is insufficient.
            for (var index = 0; index < raw.Length; index++)
                if ((owners.Contains(index) || raw[index].CurveWrites.Overlaps(signals) || raw[index].WriteDefaults) &&
                    !UniformLayer(index, owners.Contains(index))) return false;
            foreach (var item in other)
                foreach (var signal in signals)
                    if (Controller(item.Runtime).parameters.Any(parameter => parameter.name == signal) &&
                        item.Layers.Any(layer => layer.WriteDefaults)) return false;
            provenSignals = signals;
            return true;
        }

        private static InvalidOperationException WeightControlCapability(SdkLayerWeightControl control, bool neutral,
            IEnumerable<EditorCurveBinding> morphs = null, IEnumerable<EditorCurveBinding> coupledMorphs = null)
        {
            var message = ExporterLocalization.T("FXのレイヤー重み制御の影響範囲を固定表情として再現できません: ") +
                control.Location + " / " + (control.AnimatorLayer ? "VRCAnimatorLayerControl" : "VRCPlayableLayerControl") +
                " / " + control.Playable + (control.AnimatorLayer ? " layer " + control.LayerIndex : "") +
                " / goalWeight=" + control.GoalWeight.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " / blendDuration=" + control.BlendDuration.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return neutral ? new NeutralShapeSamplingException(message, dependencyMorphs: morphs, coupledMorphs: coupledMorphs) : new InvalidOperationException(message);
        }

        // A permanent override does not read a menu parameter, so parameter-
        // rooted dependency traversal alone cannot discover it. Seed only a
        // proven stationary default clip; gesture and timed layers still enter
        // the graph solely through their real property/parameter dependencies.
        internal static HashSet<EditorCurveBinding> StationaryMorphBindings(RuntimeAnimatorController runtime,
            Func<string, bool> excludedPath = null, FxAnalysis analysis = null) =>
            StationaryMorphBindings(StationaryLayers(runtime, VrChatParameterDriver.EveryName, excludedPath, analysis), excludedPath, analysis);

        // Takes the result of StationaryLayers for the same runtime and
        // exclusion, so one caller does not prove the same layers twice.
        internal static HashSet<EditorCurveBinding> StationaryMorphBindings(Dictionary<int, AnimationClip> stationaryLayers,
            Func<string, bool> excludedPath, FxAnalysis analysis = null)
        {
            var result = new HashSet<EditorCurveBinding>();
            foreach (var clip in stationaryLayers.Values)
                result.UnionWith((analysis?.CurveBindings(clip) ?? AnimationUtility.GetCurveBindings(clip)).Where(binding => excludedPath?.Invoke(binding.path) != true));
            return result;
        }

        internal static Dictionary<int, AnimationClip> StationaryLayers(RuntimeAnimatorController runtime,
            HashSet<string> readable, Func<string, bool> excludedPath = null, FxAnalysis analysis = null)
        {
            var result = new Dictionary<int, AnimationClip>();
            foreach (var (index, clip) in analysis?.StationaryCandidates(runtime, readable) ?? StationaryCandidates(runtime, readable))
            {
                if ((analysis?.ObjectBindings(clip) ?? AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    .Any(binding => excludedPath?.Invoke(binding.path) != true)) continue;
                var bindings = (analysis?.CurveBindings(clip) ?? AnimationUtility.GetCurveBindings(clip))
                    .Where(binding => excludedPath?.Invoke(binding.path) != true).ToArray();
                if (bindings.Length == 0 || bindings.Any(binding => !PoseSampling.IsBlendShape(binding) ||
                    !(analysis?.Constant(clip, binding) ?? CurveChecks.Constant(AnimationUtility.GetEditorCurve(clip, binding))))) continue;
                result.Add(index, clip);
            }
            return result;
        }

        // The graph-only part of StationaryLayers. It does not depend on path
        // exclusion; the binding checks above run again for every caller.
        internal static (int Index, AnimationClip Clip)[] StationaryCandidates(RuntimeAnimatorController runtime, HashSet<string> readable)
        {
            var result = new List<(int Index, AnimationClip Clip)>();
            var controller = Controller(runtime);
            var replacements = Overrides(runtime);
            var layers = controller.layers;
            for (var index = 0; index < layers.Length; index++)
            {
                var layer = layers[index];
                var machine = layer.stateMachine;
                if (layer.syncedLayerIndex >= 0 || layer.iKPass || index > 0 && layer.defaultWeight <= 0 ||
                    machine == null || HasEffectfulBehaviours(machine.behaviours, readable) || machine.stateMachines.Length != 0 ||
                    machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0) continue;
                var state = machine.defaultState;
                if (state == null || state.transitions.Length != 0 || HasEffectfulBehaviours(state.behaviours, readable) || state.iKOnFeet ||
                    state.timeParameterActive || state.speedParameterActive || state.mirrorParameterActive || state.cycleOffsetParameterActive ||
                    !(state.motion is AnimationClip clip)) continue;
                if (replacements.TryGetValue(clip, out var replacement)) clip = replacement;
                result.Add((index, clip));
            }
            return result.ToArray();
        }

        private static void RemoveIndependentAutomaticWriters(Layer[] layers, ISet<EditorCurveBinding> automatic,
            VrChatExpressionMenu.Source source, IDictionary<string, float> fixedValues, Layer[] trackingLayers = null)
        {
            if (automatic == null) return;
            for (var index = 0; index < layers.Length; index++)
            {
                var layer = layers[index];
                // Classify live tracking before the fixed export environment
                // selects its quiet input. Otherwise Viseme=0 could turn an
                // independent lip-sync layer into a baked neutral writer.
                var tracking = trackingLayers == null ? layer : trackingLayers[index];
                if (tracking.Morphs.Count == 0 || !tracking.Morphs.All(automatic.Contains) || tracking.WriteDefaults || tracking.FxControl ||
                    tracking.Writes.Count != 0 || tracking.NonMorphBindings) continue;
                var external = tracking.Reads.Any(name => !fixedValues.ContainsKey(name) &&
                    (VrChatParameterDriver.BuiltIn.Contains(name) || source?.ExternalParameters.Contains(name) == true));
                // A timed initializer may write a constant zero and then hold
                // it forever with WD Off. Keep those writes; the sampler checks
                // whether its eventual active state still has a timed exit.
                if (tracking.DynamicMorphs.Count == 0 && !external) continue;
                // A live tracking layer may share its automatic channel with a
                // constant DEFAULT FACE underlay. Its other effects must be
                // empty before it can be left out of the neutral graph. Live
                // input drives every channel; a timed clip drives only its
                // varying ones, so a constant channel held beside a blink
                // loop (a closed-mouth viseme) stays the default face.
                layers[index] = layer = layer.Copy();
                if (external) layer.Morphs.Clear(); else layer.Morphs.ExceptWith(tracking.DynamicMorphs);
                if (layer.Morphs.Count == 0) { layer.HasBindings = false; layer.EmptyMotion = false; }
            }
        }

        internal static Dictionary<string, float> FixedNeutralValues(RuntimeAnimatorController runtime, VrChatExpressionMenu.Source source, Layer[] layers,
            Func<string, bool> excludedPath, FixedExpressionContext fixedContext = null, FxAnalysis analysis = null)
        {
            var controller = Controller(runtime);
            var written = new HashSet<string>(layers.SelectMany(layer => layer.Writes), StringComparer.Ordinal);
            var preservedWrites = AdditionalParameterConstants.Prove(runtime, source, fixedContext, analysis: analysis);
            var otherWritten = new HashSet<string>(StringComparer.Ordinal);
            foreach (var other in InspectOtherControllers(runtime, source, fixedContext, analysis: analysis))
            {
                otherWritten.UnionWith(other.Layers.SelectMany(layer => layer.Writes));
                if (other.Unknown.Count > 0) otherWritten.UnionWith(controller.parameters.Select(parameter => parameter.name));
            }
            otherWritten.ExceptWith(preservedWrites.Keys);
            var result = new Dictionary<string, float>(StringComparer.Ordinal);
            var initial = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var parameter in UniqueParameters(controller))
            {
                var suppliedInput = fixedContext?.Values.ContainsKey(parameter.name) == true;
                if (otherWritten.Contains(parameter.name) || !suppliedInput && source?.ExternalParameters.Contains(parameter.name) == true ||
                    parameter.type == AnimatorControllerParameterType.Trigger) continue;
                var gesture = parameter.name == "GestureLeft" || parameter.name == "GestureRight" ||
                    parameter.name == "GestureLeftWeight" || parameter.name == "GestureRightWeight";
                var semanticZero = gesture || parameter.name == "AFK";
                if (!suppliedInput && VrChatParameterDriver.BuiltIn.Contains(parameter.name) && !semanticZero && parameter.name != "IsLocal" && parameter.name != "TrackingType") continue;
                var value = semanticZero ? 0f : parameter.type == AnimatorControllerParameterType.Bool ? (parameter.defaultBool ? 1f : 0f) :
                    parameter.type == AnimatorControllerParameterType.Int ? parameter.defaultInt : parameter.defaultFloat;
                if (!semanticZero && source != null && source.Defaults.TryGetValue(parameter.name, out var supplied)) value = supplied;
                if (suppliedInput) value = fixedContext.Values[parameter.name];
                if (float.IsNaN(value) || float.IsInfinity(value)) continue;
                value = parameter.type == AnimatorControllerParameterType.Bool ? (value == 0 ? 0 : 1) :
                    parameter.type == AnimatorControllerParameterType.Int ? Mathf.RoundToInt(value) : value;
                initial.Add(parameter.name, value);
                if (!written.Contains(parameter.name) || preservedWrites.ContainsKey(parameter.name)) result.Add(parameter.name, value);
            }
            // Reachability can prove that a generated driver's only possible
            // writes preserve the initial value. Propagate those constants,
            // never a changed startup value or a guessed external input.
            var readable = source?.ReadableNames(runtime);
            bool changed;
            do
            {
                changed = false;
                var programs = new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>();
                var reachable = Inspect(runtime, excludedPath, programs, new List<string>(), readable, true, result, analysis: analysis);
                var curveWrites = new HashSet<string>(reachable.SelectMany(layer => layer.CurveWrites), StringComparer.Ordinal);
                foreach (var parameter in UniqueParameters(controller).Where(parameter => initial.ContainsKey(parameter.name) && !result.ContainsKey(parameter.name)))
                {
                    if (curveWrites.Contains(parameter.name)) continue;
                    var operations = programs.Values.SelectMany(program => program.Operations).Where(operation => operation.Destination == parameter.name).ToArray();
                    float Normalize(float value)
                    {
                        if (parameter.type == AnimatorControllerParameterType.Bool) return value == 0 ? 0 : 1;
                        if (parameter.type == AnimatorControllerParameterType.Int) value = (float)Math.Truncate(value);
                        if (source?.ExpressionParameters.Contains(parameter.name) == true)
                        {
                            if (parameter.type == AnimatorControllerParameterType.Int) value = Mathf.Clamp(value, 0, 255);
                            else if (parameter.type == AnimatorControllerParameterType.Float) value = Mathf.Clamp(value, -1, 1);
                        }
                        return value;
                    }
                    if (operations.Any(operation => operation.Kind != "Set" || operation.Error != null ||
                        float.IsNaN(operation.Value) || float.IsInfinity(operation.Value) || Normalize(operation.Value) != initial[parameter.name])) continue;
                    result.Add(parameter.name, initial[parameter.name]); changed = true;
                }
            } while (changed);
            return result;
        }

        internal sealed class OtherControllerInspection
        {
            internal RuntimeAnimatorController Runtime;
            internal Layer[] Layers;
            internal readonly List<string> Unknown = new List<string>();
        }

        internal static List<OtherControllerInspection> InspectNeutralOtherControllers(RuntimeAnimatorController runtime,
            VrChatExpressionMenu.Source source, FixedExpressionContext fixedContext, FxAnalysis analysis = null) =>
            InspectOtherControllers(runtime, source, fixedContext, analysis: analysis);

        // Other playable layers share the avatar's inputs. A dormant AFK or
        // station branch cannot write the sampled face when its fixed input
        // proves the branch unreachable. Keep unknown callbacks and exclude
        // every authored parameter writer from that proof across all layers.
        private static List<OtherControllerInspection> InspectOtherControllers(RuntimeAnimatorController runtime,
            VrChatExpressionMenu.Source source, FixedExpressionContext fixedContext, IDictionary<string, float> defaults = null,
            IDictionary<string, float> selection = null, FxAnalysis analysis = null)
        {
            var readable = source?.ReadableNames(runtime);
            var result = new List<OtherControllerInspection>();
            if (source == null) return result;
            foreach (var other in source.OtherControllers.Where(value => value != null))
            {
                var item = new OtherControllerInspection { Runtime = other };
                item.Layers = Inspect(other, null, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), item.Unknown, readable,
                    typedConditions: true, fxLayerCount: Controller(runtime).layers.Length, analysis: analysis);
                result.Add(item);
            }
            if (fixedContext == null || result.Count == 0 || result.Any(item => item.Unknown.Count > 0))
                return result;
            var fxUnknown = new List<string>();
            var fx = Inspect(runtime, null, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(), fxUnknown, readable, true, analysis: analysis);
            if (fxUnknown.Count > 0) return result;
            var written = new HashSet<string>(fx.SelectMany(layer => layer.Writes)
                .Concat(result.SelectMany(item => item.Layers).SelectMany(layer => layer.Writes)), StringComparer.Ordinal);
            var declarations = new[] { runtime }.Concat(result.Select(item => item.Runtime))
                .SelectMany(value => UniqueParameters(value)).GroupBy(parameter => parameter.name, StringComparer.Ordinal);
            var incompatible = new HashSet<string>(declarations.Where(group => group.Select(parameter => parameter.type).Distinct().Count() != 1)
                .Select(group => group.Key), StringComparer.Ordinal);
            var preservedWrites = AdditionalParameterConstants.Prove(runtime, source, fixedContext, defaults, selection, analysis: analysis);
            foreach (var item in result)
            {
                var controller = Controller(item.Runtime);
                var inputs = FixedExpressionContext.Create(item.Runtime, defaults ?? source.Defaults, source);
                var invariant = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (var parameter in UniqueParameters(controller))
                {
                    if (written.Contains(parameter.name) || incompatible.Contains(parameter.name) ||
                        parameter.type != AnimatorControllerParameterType.Bool && parameter.type != AnimatorControllerParameterType.Int &&
                        parameter.type != AnimatorControllerParameterType.Float || !inputs.Values.TryGetValue(parameter.name, out var initial)) continue;
                    if (fixedContext.Values.TryGetValue(parameter.name, out var supplied)) initial = supplied;
                    var final = selection != null && selection.TryGetValue(parameter.name, out supplied) ? supplied : initial;
                    float Normalize(float value) => parameter.type == AnimatorControllerParameterType.Bool ? (value == 0 ? 0 : 1) :
                        parameter.type == AnimatorControllerParameterType.Int ? Mathf.RoundToInt(value) : value;
                    if (float.IsNaN(initial) || float.IsInfinity(initial) || float.IsNaN(final) || float.IsInfinity(final) ||
                        Normalize(initial) != Normalize(final)) continue;
                    invariant.Add(parameter.name, Normalize(initial));
                }
                foreach (var pair in preservedWrites.Where(pair => controller.parameters.Any(parameter => parameter.name == pair.Key)))
                    invariant[pair.Key] = pair.Value;
                // Known SDK weight commands cannot mutate an Animator input,
                // so they do not invalidate this typed reachability proof.
                // Keep each reachable effect separate from arbitrary callbacks,
                // including commands on an active ancestor machine.
                item.Unknown.Clear();
                item.Layers = Inspect(item.Runtime, null, new Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program>(),
                    item.Unknown, readable, neutralFixed: invariant, typedConditions: true,
                    fxLayerCount: Controller(runtime).layers.Length, analysis: analysis);
            }
            return result;
        }

        // domains: unfixed inputs proved to hold one of a few values at rest.
        internal static bool IsFalse(AnimatorTransitionBase transition, IDictionary<string, float> fixedValues,
            IDictionary<string, ISet<float>> domains = null)
        {
            if (fixedValues == null) return false;
            foreach (var condition in transition.conditions)
            {
                if (fixedValues.TryGetValue(condition.parameter, out var value)) { if (IsFalse(condition, value)) return true; }
                else if (domains != null && !string.IsNullOrEmpty(condition.parameter) &&
                    domains.TryGetValue(condition.parameter, out var domain) && domain.All(item => IsFalse(condition, item))) return true;
            }
            return false;
        }

        private static bool IsFalse(AnimatorCondition condition, float value) => AnimatorConditions.Evaluate(condition, value) == false;

        // Every condition is known and holds. An edge without conditions
        // holds as well.
        internal static bool IsTrue(AnimatorTransitionBase transition, IDictionary<string, float> fixedValues)
        {
            if (fixedValues == null) return false;
            foreach (var condition in transition.conditions)
            {
                // An ordered comparison with NaN is not a known false here.
                if (!fixedValues.TryGetValue(condition.parameter, out var value) || !AnimatorConditions.Known(condition.mode) ||
                    AnimatorConditions.Evaluate(condition, value) == false) return false;
            }
            return true;
        }

        private static bool? TypedCondition(AnimatorCondition condition, IDictionary<string, float> fixedValues,
            IDictionary<string, AnimatorControllerParameterType> types, IDictionary<string, ISet<float>> domains = null)
        {
            if (fixedValues == null || string.IsNullOrEmpty(condition.parameter)) return null;
            if (fixedValues.TryGetValue(condition.parameter, out var value)) return TypedCondition(condition, value, types);
            // Only a condition false for every possible value is pruned.
            return domains != null && domains.TryGetValue(condition.parameter, out var domain) &&
                domain.All(item => TypedCondition(condition, item, types) == false) ? false : (bool?)null;
        }

        private static bool? TypedCondition(AnimatorCondition condition, float value, IDictionary<string, AnimatorControllerParameterType> types) =>
            types.TryGetValue(condition.parameter, out var type) ? AnimatorConditions.Evaluate(condition, value, type) : null;

        private static bool IsTypedFalse(AnimatorTransitionBase transition, IDictionary<string, float> fixedValues,
            IDictionary<string, AnimatorControllerParameterType> types, IDictionary<string, ISet<float>> domains = null) =>
            transition.conditions.Any(condition => TypedCondition(condition, fixedValues, types, domains) == false);

        private sealed class NeutralReachability
        {
            internal readonly HashSet<AnimatorState> States = new HashSet<AnimatorState>();
            internal readonly HashSet<AnimatorStateMachine> Machines = new HashSet<AnimatorStateMachine>();
        }

        // With no fixed inputs every condition remains possible. Reuse the
        // same native default/Entry/nested Exit/AnyState route closure to avoid
        // manufacturing a selectable state from an orphan motion inventory.
        internal static ISet<AnimatorState> StructurallyReachableStates(AnimatorStateMachine root) =>
            NeutralStates(root, new Dictionary<string, float>(StringComparer.Ordinal))?.States;

        // Over-approximate every state reachable from fixed neutral inputs,
        // including nested entry/exit and ancestor Any State transitions. A
        // transition is pruned only when an AND condition is provably false.
        private static NeutralReachability NeutralStates(AnimatorStateMachine root, IDictionary<string, float> fixedValues,
            IDictionary<string, AnimatorControllerParameterType> conditionTypes = null, IDictionary<string, ISet<float>> domains = null)
        {
            if (fixedValues == null) return null;
            var graph = AnimatorGraph.Build(root);
            if (graph == null) return null;
            var parents = graph.Parents; var owners = graph.Owners;
            IEnumerable<AnimatorTransitionBase> Enabled(IEnumerable<AnimatorTransitionBase> values) => AnimatorConditions.Enabled(values).Where(value =>
                !(conditionTypes == null ? IsFalse(value, fixedValues, domains) : IsTypedFalse(value, fixedValues, conditionTypes, domains)));
            bool Always(AnimatorTransitionBase transition) => transition.conditions.All(condition => conditionTypes != null
                ? TypedCondition(condition, fixedValues, conditionTypes) == true
                : fixedValues.TryGetValue(condition.parameter, out var value) && AnimatorConditions.Evaluate(condition, value) == true);
            var reached = new NeutralReachability();
            var pending = new Queue<AnimatorState>();
            var entered = new HashSet<AnimatorStateMachine>();
            var exited = new HashSet<AnimatorStateMachine>();
            var malformed = false;
            void Activate(AnimatorStateMachine machine)
            {
                if (machine == null || !parents.ContainsKey(machine)) { malformed = true; return; }
                if (!reached.Machines.Add(machine)) return;
                if (parents[machine] != null) Activate(parents[machine]);
                foreach (var transition in Enabled(machine.anyStateTransitions)) Destination(transition, machine);
            }
            void Enter(AnimatorStateMachine machine)
            {
                if (machine == null || !parents.ContainsKey(machine)) { malformed = true; return; }
                Activate(machine);
                if (!entered.Add(machine)) return;
                foreach (var transition in Enabled(machine.entryTransitions))
                {
                    Destination(transition, machine);
                    if (Always(transition)) return;
                }
                if (machine.defaultState != null) pending.Enqueue(machine.defaultState);
                else foreach (var child in machine.stateMachines) Enter(child.stateMachine);
            }
            void Exit(AnimatorStateMachine machine)
            {
                if (!parents.TryGetValue(machine, out var parent) || parent == null || !exited.Add(machine)) return;
                foreach (var transition in Enabled(parent.GetStateMachineTransitions(machine))) Destination(transition, parent);
                // If an exit falls through, Unity re-enters the parent flow.
                // Include that flow conservatively even when an exit is taken.
                Enter(parent);
            }
            void Destination(AnimatorTransitionBase transition, AnimatorStateMachine owner)
            {
                if (transition.isExit) { Exit(owner); return; }
                if (transition.destinationState != null) pending.Enqueue(transition.destinationState);
                else if (transition.destinationStateMachine != null) Enter(transition.destinationStateMachine);
                else malformed = true;
            }
            Enter(root);
            while (pending.Count > 0)
            {
                var state = pending.Dequeue();
                if (!owners.TryGetValue(state, out var owner)) { malformed = true; continue; }
                Activate(owner);
                if (!reached.States.Add(state)) continue;
                foreach (var transition in Enabled(state.transitions)) Destination(transition, owner);
            }
            return malformed ? null : reached;
        }

        // This proof applies only to a flat, motionless command layer. An
        // unwritten, unchanged non-external parameter may block an entire AND
        // transition regardless of every external input. Keep all other reads.
        private static bool TryFixedGateReads(AnimatorStateMachine machine, AnimatorControllerParameter[] parameters,
            IDictionary<string, float> fixedValues, ISet<string> readable, out HashSet<string> reads, out HashSet<StateMachineBehaviour> commands)
        {
            reads = new HashSet<string>(StringComparer.Ordinal);
            commands = new HashSet<StateMachineBehaviour>();
            if (machine == null || HasEffectfulBehaviours(machine.behaviours, readable) || machine.stateMachines.Length != 0 ||
                machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0) return false;
            var states = new HashSet<AnimatorState>(machine.states.Select(child => child.state));
            if (machine.defaultState == null || !states.Contains(machine.defaultState) || states.Contains(null)) return false;
            foreach (var state in states)
            {
                if (state.motion != null || state.writeDefaultValues || state.iKOnFeet || state.timeParameterActive || state.speedParameterActive ||
                    state.mirrorParameterActive || state.cycleOffsetParameterActive || state.behaviours.Any(b =>
                    !Inert(b, readable) && !VrChatParameterDriver.IsTracking(b) && !VrChatParameterDriver.IsNonFxPlayableControl(b) && !VrChatParameterDriver.IsTemporaryPoseSpace(b) && !VrChatParameterDriver.IsLocomotionControl(b) &&
                    !VrChatParameterDriver.ReadInstantFxControl(b, state.name, out _))) return false;
                if (state.transitions.Any(t => t.isExit || t.destinationStateMachine != null || !states.Contains(t.destinationState) ||
                    t.hasExitTime || t.duration != 0)) return false;
            }
            var types = parameters.ToDictionary(p => p.name, p => p.type, StringComparer.Ordinal);
            bool IsFalse(AnimatorCondition condition)
            {
                if (!fixedValues.TryGetValue(condition.parameter, out var value) || !types.TryGetValue(condition.parameter, out var type)) return false;
                // Bool reads only If/IfNot. Any other type compares with a
                // finite threshold; a whole Int value is not required here.
                var boolean = condition.mode == AnimatorConditionMode.If || condition.mode == AnimatorConditionMode.IfNot;
                return (type == AnimatorControllerParameterType.Bool ? boolean : !boolean && Finite(condition.threshold)) &&
                    AnimatorConditions.Evaluate(condition, value) == false;
            }
            var visited = new HashSet<AnimatorState>();
            var pending = new Stack<AnimatorState>(); pending.Push(machine.defaultState);
            while (pending.Count > 0)
            {
                var state = pending.Pop(); if (!visited.Add(state)) continue;
                commands.UnionWith(state.behaviours);
                foreach (var transition in AnimatorConditions.Enabled(state.transitions))
                {
                    if (transition.conditions.Any(IsFalse)) continue;
                    foreach (var condition in transition.conditions) if (!string.IsNullOrEmpty(condition.parameter)) reads.Add(condition.parameter);
                    pending.Push(transition.destinationState);
                }
            }
            return true;
        }

        internal static Layer[] Inspect(RuntimeAnimatorController runtime, Func<string, bool> excludedPath,
            Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program> drivers, List<string> unknown, HashSet<string> readable,
            bool allowFxControls = false, IDictionary<string, float> neutralFixed = null, bool typedConditions = false, int? fxLayerCount = null,
            IDictionary<string, ISet<float>> domains = null, FxAnalysis analysis = null)
        {
            Layer[] Fresh(Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program> into, List<string> unknownInto) =>
                Walk(runtime, excludedPath, into, unknownInto, allowFxControls, neutralFixed, typedConditions, fxLayerCount, domains, analysis, readable);
            var key = analysis?.Signature(runtime, allowFxControls, neutralFixed, typedConditions, fxLayerCount, domains);
            return key == null ? Fresh(drivers, unknown) : analysis.Inspect(key, excludedPath, readable, drivers, unknown, Fresh);
        }

        // The type of each parameter name declared once; repeated names are left out.
        internal static Dictionary<string, AnimatorControllerParameterType> ParameterTypes(RuntimeAnimatorController runtime,
            FxAnalysis analysis = null) => analysis?.ParameterTypes(runtime) ?? ReadParameterTypes(runtime);

        internal static Dictionary<string, AnimatorControllerParameterType> ReadParameterTypes(RuntimeAnimatorController runtime) =>
            UniqueParameters(runtime).GroupBy(parameter => parameter.name, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().type, StringComparer.Ordinal);

        private static Layer[] Walk(RuntimeAnimatorController runtime, Func<string, bool> excludedPath,
            Dictionary<StateMachineBehaviour, VrChatParameterDriver.Program> drivers, List<string> unknown, bool allowFxControls,
            IDictionary<string, float> neutralFixed, bool typedConditions, int? fxLayerCount,
            IDictionary<string, ISet<float>> domains, FxAnalysis analysis, HashSet<string> readable)
        {
            void Driver(StateMachineBehaviour behaviour, VrChatParameterDriver.Program program)
            {
                if (!drivers.ContainsKey(behaviour)) drivers.Add(behaviour, program);
            }
            var excludedPaths = excludedPath == null ? null : new Dictionary<string, bool>(StringComparer.Ordinal);
            var controller = Controller(runtime);
            var replacements = Overrides(runtime);
            var layers = controller.layers;
            var result = new Layer[layers.Length];
            var conditionTypes = !typedConditions && neutralFixed == null ? null : ParameterTypes(controller, analysis);
            HashSet<string> ignored = null;
            for (var index = 0; index < layers.Length; index++)
            {
                var info = result[index] = new Layer();
                var sourceIndex = index;
                var chain = new HashSet<int>();
                while (sourceIndex >= 0 && sourceIndex < layers.Length && layers[sourceIndex].syncedLayerIndex >= 0)
                {
                    if (!chain.Add(sourceIndex)) throw new InvalidOperationException("FXの同期レイヤー参照が循環しています。");
                    sourceIndex = layers[sourceIndex].syncedLayerIndex;
                }
                if (sourceIndex < 0 || sourceIndex >= layers.Length) throw new InvalidOperationException("FXの同期レイヤー参照が不正です。");
                var reached = layers[index].syncedLayerIndex < 0 ? NeutralStates(layers[sourceIndex].stateMachine, neutralFixed, conditionTypes, domains) : null;
                void ReadParameter(string name) { if (!string.IsNullOrEmpty(name)) info.Reads.Add(name); }
                void ReadControl(string name) { ReadParameter(name); if (!string.IsNullOrEmpty(name)) info.ControlReads.Add(name); }
                void Conditions(IEnumerable<AnimatorTransitionBase> transitions)
                {
                    foreach (var transition in AnimatorConditions.Enabled(transitions).Where(t =>
                        !(conditionTypes == null ? IsFalse(t, neutralFixed, domains) : IsTypedFalse(t, neutralFixed, conditionTypes, domains))))
                    {
                        if (transition is AnimatorStateTransition timed && timed.hasExitTime) info.Timed = true;
                        foreach (var condition in transition.conditions) ReadControl(condition.parameter);
                    }
                }
                void Behaviours(IEnumerable<StateMachineBehaviour> behaviours, string path, bool onState = false, AnimatorState sourceState = null)
                {
                    foreach (var behaviour in behaviours)
                    {
                        if (IsInertAuthoringMarker(behaviour)) continue;
                        var sdkWeight = SdkLayerWeightControl.Read(behaviour, path, fxLayerCount ?? layers.Length);
                        if (sdkWeight != null)
                        {
                            sdkWeight.SourceState = sourceState;
                            if (allowFxControls && onState && VrChatParameterDriver.ReadInstantFxControl(behaviour, path, out var control))
                            {
                                info.FxControl = true;
                                if (!info.FxCommands.ContainsKey(behaviour)) info.FxCommands.Add(behaviour, control);
                                Driver(behaviour, control);
                            }
                            else if (!info.WeightControls.ContainsKey(behaviour)) info.WeightControls.Add(behaviour, sdkWeight);
                            continue;
                        }
                        if (VrChatParameterDriver.IsTracking(behaviour) ||
                            VrChatParameterDriver.IsTemporaryPoseSpace(behaviour) || VrChatParameterDriver.IsLocomotionControl(behaviour)) continue;
                        if (!VrChatParameterDriver.IsDriver(behaviour))
                        {
                            unknown.Add(path + " / " + (behaviour == null ? "欠けたBehaviour" : behaviour.GetType().Name));
                            continue;
                        }
                        var program = VrChatParameterDriver.Read(behaviour, path, readable);
                        // The evaluation copy must still recognize this callback.
                        Driver(behaviour, program);
                        if (neutralFixed != null && program.IgnoredDestinations != null)
                            (ignored ??= new HashSet<string>(StringComparer.Ordinal)).UnionWith(program.IgnoredDestinations);
                        if (program.IgnoredOnly) continue;
                        info.DriverPrograms.Add(program);
                        if (program.Error != null) { unknown.Add(path + " / Parameter Driver: " + program.Error); continue; }
                        foreach (var op in program.Operations)
                        {
                            info.Writes.Add(op.Destination);
                            info.DriverWrites.Add(op.Destination);
                            if (op.Kind == "Copy")
                            {
                                ReadParameter(op.Source);
                                if (op.Error == null) info.CopyInputs.Add((op.Source, op.Destination));
                            }
                            if (op.Kind == "Add") ReadParameter(op.Destination);
                        }
                    }
                }
                var motions = new HashSet<Motion>();
                void InspectMotion(Motion motion)
                {
                    if (motion == null) { info.EmptyMotion = true; return; }
                    if (!motions.Add(motion)) throw new InvalidOperationException("FXのBlendTreeが循環しています。");
                    try
                    {
                        if (motion is BlendTree tree)
                        {
                            if (tree.blendType != BlendTreeType.Direct)
                            {
                                ReadControl(tree.blendParameter);
                                if (tree.blendType != BlendTreeType.Simple1D) ReadControl(tree.blendParameterY);
                            }
                            foreach (var child in tree.children)
                            {
                                if (tree.blendType == BlendTreeType.Direct) ReadControl(child.directBlendParameter);
                                InspectMotion(child.motion);
                            }
                        }
                        if (!(motion is AnimationClip clip)) return;
                        if (replacements.TryGetValue(clip, out var replacement)) clip = replacement;
                        info.Clips.Add(clip);
                        InspectClipBindings(info, clip, excludedPath, excludedPaths, neutralFixed != null, analysis);
                    }
                    finally { motions.Remove(motion); }
                }
                var machines = new HashSet<AnimatorStateMachine>();
                void Visit(AnimatorStateMachine machine, string path)
                {
                    if (reached != null && !reached.Machines.Contains(machine)) return;
                    if (machine == null || !machines.Add(machine)) throw new InvalidOperationException("FXのStateMachine参照が不正です。");
                    Behaviours(machine.behaviours, path);
                    Conditions(machine.anyStateTransitions); Conditions(machine.entryTransitions);
                    foreach (var child in machine.states)
                    {
                        var state = child.state;
                        if (reached != null && !reached.States.Contains(state)) continue;
                        info.WriteDefaults |= state.writeDefaultValues;
                        // Synced slots may replace the source state's callbacks
                        // independently of its motion. Use the effective list
                        // for both dropped-driver checks and dependency closure;
                        // an intentionally empty override must stay empty.
                        var behaviours = layers[index].syncedLayerIndex < 0 ? state.behaviours :
                            controller.GetStateEffectiveBehaviours(state, index) ?? Array.Empty<StateMachineBehaviour>();
                        Behaviours(behaviours, path + "/" + state.name, true, state);
                        Conditions(state.transitions);
                        if (state.timeParameterActive) ReadControl(state.timeParameter);
                        if (state.speedParameterActive) ReadControl(state.speedParameter);
                        if (state.cycleOffsetParameterActive) ReadControl(state.cycleOffsetParameter);
                        if (state.mirrorParameterActive) ReadControl(state.mirrorParameter);
                        InspectMotion(controller.GetStateEffectiveMotion(state, index) ?? state.motion);
                    }
                    foreach (var child in machine.stateMachines)
                    {
                        if (reached != null && !reached.Machines.Contains(child.stateMachine)) continue;
                        Conditions(machine.GetStateMachineTransitions(child.stateMachine));
                        Visit(child.stateMachine, path + "/" + child.stateMachine.name);
                    }
                    machines.Remove(machine);
                }
                Visit(layers[sourceIndex].stateMachine, layers[index].name);
            }
            // Only a reachable write and read in the same fixed-input walk
            // indicate a dangling reference. Raw walks include dormant menus.
            if (ignored != null)
                foreach (var layer in result)
                    layer.DanglingReads.UnionWith(layer.ControlReads.Where(ignored.Contains));
            return result;
        }

        // excludedPaths remembers the caller's answer per path for one call;
        // large FX graphs repeat the same few renderer paths in every clip.
        private static void InspectClipBindings(Layer info, AnimationClip clip, Func<string, bool> excludedPath,
            Dictionary<string, bool> excludedPaths, bool readRanges, FxAnalysis analysis)
        {
            var bindings = analysis?.Bindings(clip) ?? ReadBindings(clip);
            if (bindings.Length == 0) info.EmptyMotion = true;
            foreach (var binding in bindings)
            {
                // Animator parameters are global even if a caller
                // happens to exclude the animator's transform path.
                if (binding.type == typeof(Animator)) { info.Writes.Add(binding.propertyName); info.CurveWrites.Add(binding.propertyName); info.HasBindings = true; continue; }
                if (excludedPath != null)
                {
                    if (!excludedPaths.TryGetValue(binding.path, out var excluded))
                        excludedPaths.Add(binding.path, excluded = excludedPath(binding.path));
                    if (excluded) continue;
                }
                info.HasBindings = true;
                if (PoseSampling.IsBlendShape(binding))
                {
                    info.Morphs.Add(binding);
                    if (readRanges && (analysis == null ? ReadDynamic(clip, binding) : analysis.Dynamic(clip, binding)) == true) info.DynamicMorphs.Add(binding);
                }
                else info.NonMorphBindings = true;
            }
        }

        internal static EditorCurveBinding[] ReadBindings(AnimationClip clip) =>
            AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).ToArray();

        internal static bool? ReadDynamic(AnimationClip clip, EditorCurveBinding binding)
        {
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null) return null;
            VrChatGestureExpressions.ReadCurve(curve).Range(out var minimum, out var maximum);
            return minimum != maximum;
        }
    }
}
