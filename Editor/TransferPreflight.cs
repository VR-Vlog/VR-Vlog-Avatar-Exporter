using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    public enum TransferProblemKind { MissingShader, NotHumanoid }

    // Where the preview of the preview-first window looks.
    public enum TransferPreviewView { Body, Face, Problem }

    // One thing to fix before the transfer, found without exporting.
    public sealed class TransferProblem
    {
        public TransferProblemKind Kind;
        // Null for a problem of the whole avatar.
        public Renderer Renderer;
        public Material Material;
        // The shader the material was made for, when its saved values tell; null when they do not.
        public string ShaderName;

        // The same problem in two checks, so a page stays on it.
        public bool Same(TransferProblem other) => other != null && Kind == other.Kind && Material == other.Material;
    }

    // What the preview-first transfer window asks the exporter besides IAppTransferExport.
    // A separate interface, so the stand-ins of the current window need nothing new.
    public interface IPreviewFirstTransferExport
    {
        TransferProblem[] Problems(GameObject avatar);
        void LookAt(TransferPreviewView view, TransferProblem problem);
        string Author { get; set; }
        void DrawLicense();
        string[] LightweightLevelNames();
        string[] LightweightLevelNotes();
        int LightweightLevelOf(GameObject avatar);
        void ChooseLightweightLevel(GameObject avatar, int level);
        int ExcludedCount(GameObject avatar);
    }

    // The checks behind Problems. They read the avatar and change nothing.
    internal static class TransferPreflight
    {
        // hidden: what the export leaves out, which needs no fix.
        internal static TransferProblem[] Check(GameObject avatar, Func<Renderer, bool> hidden)
        {
            if (avatar == null) return Array.Empty<TransferProblem>();
            var problems = new List<TransferProblem>();
            if (!UniVrmOneClickExporter.HasHumanoidAnimator(avatar)) problems.Add(new TransferProblem { Kind = TransferProblemKind.NotHumanoid });
            problems.AddRange(UniVrmOneClickExporter.MissingShaderMaterials(avatar, null, hidden)
                .Select(pair => new TransferProblem
                {
                    Kind = TransferProblemKind.MissingShader,
                    Renderer = pair.Renderer,
                    Material = pair.Material,
                    ShaderName = ShaderNameOf(pair.Material)
                }));
            return problems.ToArray();
        }

        // Unity keeps no name of a missing shader, only its GUID. lilToon writes its version into every
        // material, so that one can be told; the others stay unknown.
        internal static string ShaderNameOf(Material material)
        {
            if (material == null) return null;
            using (var saved = new SerializedObject(material))
            {
                foreach (var list in new[] { "m_SavedProperties.m_Floats", "m_SavedProperties.m_Ints" })
                {
                    var values = saved.FindProperty(list);
                    for (var i = 0; values != null && i < values.arraySize; i++)
                        if (values.GetArrayElementAtIndex(i).FindPropertyRelative("first")?.stringValue == "_lilToonVersion") return "lilToon";
                }
            }
            return null;
        }

        // The vertices drawn with material, in the avatar's own axes (as ExcludedObjectsPreview.BodyBounds).
        internal static Bounds? MaterialBounds(Renderer renderer, Material material, Matrix4x4 toBody)
        {
            var baked = new Mesh();
            try
            {
                Mesh mesh;
                var toWorld = renderer.transform.localToWorldMatrix;
                if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
                {
                    skinned.BakeMesh(baked, true);
                    mesh = baked;
                    toWorld = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                }
                else mesh = renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) return null;
                var vertices = mesh.vertices;
                var toFrame = toBody * toWorld;
                Bounds? box = null;
                var slots = renderer.sharedMaterials;
                for (var slot = 0; slot < slots.Length && mesh.subMeshCount > 0; slot++)
                {
                    if (slots[slot] != material) continue;
                    // Slots past the last submesh draw that submesh again.
                    foreach (var index in mesh.GetIndices(Mathf.Min(slot, mesh.subMeshCount - 1)))
                    {
                        var point = toFrame.MultiplyPoint3x4(vertices[index]);
                        if (box.HasValue) { var grown = box.Value; grown.Encapsulate(point); box = grown; }
                        else box = new Bounds(point, Vector3.zero);
                    }
                }
                return box;
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }
    }
}
