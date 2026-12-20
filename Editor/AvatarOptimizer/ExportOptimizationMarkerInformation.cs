using System;
using System.Collections.Generic;
using System.Linq;
using Anatawa12.AvatarOptimizer.API;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    [InitializeOnLoad]
    internal static class ExportAvatarOptimizerAdapter
    {
        static ExportAvatarOptimizerAdapter()
        {
            ExportOptimizationMarker.AvatarOptimizerAdapterAvailable = true;
            ExportOptimizationMarker.AddMergeComponent = AddMerge;
#if VRVLOG_AAO_GENERIC_PLATFORM
            ExportOptimizationMarker.AvatarOptimizerRunsOnGenericPlatform = true;
#endif
#if VRVLOG_AAO_TRACE
            ExportOptimizationMarker.AddTraceAndOptimizeComponent = AddTrace;
#endif
        }

#if VRVLOG_AAO_TRACE
        // Trace and Optimize has no public settings, so its serialized
        // switches are set by name; their names were checked in the sources of
        // AAO 1.8.16 and 1.9.25. Every switch starts off, so one this adapter
        // does not know stays off. On is only the removal of unused objects and
        // bones, which keeps how the avatar looks and moves in VRChat. The rest
        // stays off because the export changes or reads that part itself:
        // BlendShapes (the app moves the face by name, and the export removes
        // unused shapes), PhysBones (written as springs), the FX (copied into the
        // file for the app), the mesh merge (ExportMeshMerge keeps the toggled
        // and face meshes apart) and textures and materials (read for the
        // lilToon extension after Optimizing). End bones stay so spring tips
        // keep their length, and the MMD world compatibility stays on as it is
        // for AAO without Trace and Optimize, so the merge reads the FX as
        // before. The activeness animations AAO would add to the FX, its removal
        // of material properties and textures, and the removal of submeshes
        // without a material that runs whatever the switches say are turned
        // off with AAO's own skip switches. The removal also joins material
        // slots of one renderer that hold the same material, in their order and
        // only where no animation or export route changes the slot.
        static readonly string[] TraceOn = { "removeUnusedObjects", "preserveEndBone", "mmdWorldCompatibility" };
        static readonly string[] TraceSkips =
        {
            "debugOptions.noActivenessAnimation", "debugOptions.skipRemoveMaterialUnusedProperties",
        };
        // Only in some versions: the removal of unused textures and of
        // submeshes without a material.
        static readonly string[] TraceSkipsOfSomeVersions =
        {
            "debugOptions.skipRemoveMaterialUnusedTextures", "debugOptions.skipRemoveUnusedSubMesh",
        };

        static bool AddTrace(GameObject avatar)
        {
            var trace = avatar.AddComponent<Anatawa12.AvatarOptimizer.TraceAndOptimize>();
            using var data = new SerializedObject(trace);
            var property = data.GetIterator();
            for (var enter = true; property.Next(enter); enter = false)
                if (property.propertyType == SerializedPropertyType.Boolean && !property.name.StartsWith("m_", StringComparison.Ordinal))
                    property.boolValue = false;
            var found = true;
            foreach (var name in TraceOn.Concat(TraceSkips))
            {
                var value = data.FindProperty(name);
                if (value == null || value.propertyType != SerializedPropertyType.Boolean) { found = false; break; }
                value.boolValue = true;
            }
            foreach (var name in TraceSkipsOfSomeVersions)
            {
                var value = data.FindProperty(name);
                if (value != null) value.boolValue = true;
            }
            if (!found)
            {
                UnityEngine.Object.DestroyImmediate(trace);
                return false;
            }
            data.ApplyModifiedPropertiesWithoutUndo();
            return true;
        }
#endif

        // Version 1 renames clashing shapes on every supported AAO version.
        // Merging same-named shapes fails on avatars whose animations move the
        // body's and an outfit's shape of one name separately.
        static void AddMerge(GameObject host, IReadOnlyList<SkinnedMeshRenderer> sources)
        {
            var merge = host.AddComponent<Anatawa12.AvatarOptimizer.MergeSkinnedMesh>();
            merge.Initialize(1);
            merge.RemoveEmptyRendererObject = true;
            foreach (var source in sources) merge.SourceSkinnedMeshRenderers.Add(source);
        }
    }

    [ComponentInformation(typeof(ExportOptimizationMarker))]
    internal sealed class ExportOptimizationMarkerInformation : ComponentInformation<ExportOptimizationMarker>
    {
        protected override void CollectDependency(ExportOptimizationMarker component, ComponentDependencyCollector collector)
        {
            collector.MarkEntrypoint();
            collector.MarkBehaviour();
            collector.AddDependency(component.transform, component);
            foreach (var dependency in component.Dependencies)
                if (dependency != null) collector.AddDependency(dependency);
            foreach (var route in component.Morphs)
                if (route.Renderer != null) collector.AddDependency(route.Renderer);
            foreach (var route in component.Materials)
                if (route.Renderer != null) collector.AddDependency(route.Renderer);
            foreach (var mutation in component.PropertyMutations)
                if (mutation.Renderer != null) collector.AddDependency(mutation.Renderer);
        }

        protected override void CollectMutations(ExportOptimizationMarker component, ComponentMutationsCollector collector)
        {
            foreach (var route in component.Morphs)
                if (route.Renderer != null && !route.Removed)
                    collector.ModifyProperties(route.Renderer, "blendShape." + route.Shape);
            foreach (var route in component.Materials)
                if (route.Renderer != null && !route.Removed)
                {
                    collector.ModifyProperties(route.Renderer, route.SlotProperty);
                    collector.ModifyProperties(route.Renderer, route.Mutations);
                }
            foreach (var mutation in component.PropertyMutations)
                if (mutation.Renderer != null) collector.ModifyProperties(mutation.Renderer, mutation.Properties);
        }

        protected override void ApplySpecialMapping(ExportOptimizationMarker component, MappingSource mappingSource)
        {
            // A destroyed Unity component still has its original managed
            // reference. MappingSource explicitly accepts missing components.
            foreach (var route in component.Morphs)
            {
                if (route.Removed || ReferenceEquals(route.Renderer, null)) continue;
                var mapped = mappingSource.GetMappedComponent(route.Renderer);
                if (!mapped.TryMapProperty("blendShape." + route.Shape, out var property))
                {
                    route.Removed = true;
                    continue;
                }
                if (!(property.Component is SkinnedMeshRenderer renderer) || property.Property == null ||
                    !property.Property.StartsWith("blendShape.", StringComparison.Ordinal))
                {
                    component.MappingError = "BlendShape の移動先を解決できません: " + route.Label;
                    continue;
                }
                route.Renderer = renderer;
                route.Shape = property.Property.Substring("blendShape.".Length);
            }
            foreach (var route in component.Materials)
            {
                if (route.Removed || ReferenceEquals(route.Renderer, null)) continue;
                var mapped = mappingSource.GetMappedComponent(route.Renderer);
                if (!mapped.TryMapProperty(route.SlotProperty, out var property))
                {
                    route.Removed = true;
                    continue;
                }
                if (!(property.Component is Renderer renderer) || !OptimizationMaterialRoute.TryParseSlot(property.Property, out var slot))
                {
                    component.MappingError = "マテリアルの移動先を解決できません: " + route.Label;
                    continue;
                }
                route.Renderer = renderer;
                route.Slot = slot;
            }
            component.MappingApplied = true;
        }
    }
}
