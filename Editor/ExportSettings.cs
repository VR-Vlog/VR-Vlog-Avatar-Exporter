using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // The choices of one avatar's export: manual exclusions, the gimmick
    // auto-exclusion and its exceptions, blink, poses, the lightweight level, 視線の動く範囲 and the VRM license.
    // The expression board and the app transfer read them; the export itself
    // runs through the board. ExportSettingsStore remembers them per avatar
    // outside the avatar itself.
    // 軽量化 of the export, one choice for the whole avatar.
    // None writes the avatar as it is. Standard writes textures no more
    // detailed than the screen shows, drops unused mips, vertex colors and
    // textures, and packs the bone weights (TexelDensity and the vertex data
    // lightening): the file and the memory get smaller. Max adds the mesh merge
    // by Avatar Optimizer (ExportMeshMerge), which draws faster, and on a VRChat avatar without its own Trace and Optimize the
    // removal of unused bones and objects (ExportTraceAndOptimize); without
    // Avatar Optimizer it writes what Standard writes.
    internal enum LightweightLevel
    {
        None = 0,
        Standard = 1,
        Max = 2
    }

    internal static class LightweightLevels
    {
        // The level of an avatar with nothing saved, of a new board and of the
        // quick transfer. Max: the merge falls back to Standard by itself when
        // Avatar Optimizer is missing or the merged export fails.
        internal const LightweightLevel Default = LightweightLevel.Max;

        internal static bool Lightens(this LightweightLevel level) => level != LightweightLevel.None;
        internal static bool MergesMeshes(this LightweightLevel level) => level == LightweightLevel.Max;

        // The level of the two switches older versions saved: 自動で軽量化する
        // and メッシュをまとめて表示を速くする. Off for the first is None even
        // when the second was on, since that avatar asked for no lightening.
        internal static LightweightLevel FromSwitches(bool lighten, bool merge) =>
            !lighten ? LightweightLevel.None : merge ? LightweightLevel.Max : LightweightLevel.Standard;

        internal static bool IsDefined(int value) => value >= (int)LightweightLevel.None && value <= (int)LightweightLevel.Max;
    }

    internal sealed class ExportSettings
    {
        internal readonly List<GameObject> ExcludedObjects = new List<GameObject>();
        internal bool AutoExcludeGimmicks = true;
        internal readonly List<GameObject> IncludedGimmicks = new List<GameObject>();
        // Kept components of findings that remove only components. They are
        // separate from IncludedGimmicks so keeping one never keeps its object.
        internal readonly List<Component> IncludedGimmickComponents = new List<Component>();
        internal BlinkExportOptions Blink = new BlinkExportOptions();
        internal PoseExportOptions Poses = new PoseExportOptions();
        // 軽量化. LightweightLevels.Default unless the avatar saved another level.
        internal LightweightLevel Lightweight = LightweightLevels.Default;
        // モデルの品質: with a Lightweight level that lightens, the file also
        // carries the high quality tier of its textures. On unless the avatar
        // saved it off; the level is read as before.
        internal bool HighQualityTier = true;
        // 視線の動く範囲. Its default keeps the avatar's own range.
        internal GazeRangeOptions Gaze = new GazeRangeOptions();
        internal AvatarLicenseOptions License = new AvatarLicenseOptions();

        internal GameObject[] Exclusions() => ExcludedObjects.Where(item => item != null).ToArray();

        internal ExportGimmickOptions Gimmicks() => new ExportGimmickOptions
        {
            AutoExclude = AutoExcludeGimmicks,
            IncludedObjects = IncludedGimmicks.Where(item => item != null).ToArray(),
            IncludedComponents = IncludedGimmickComponents.Where(item => item != null).ToArray()
        };

        internal ExportSettings Copy()
        {
            var copy = new ExportSettings
            {
                AutoExcludeGimmicks = AutoExcludeGimmicks,
                Blink = (Blink ?? new BlinkExportOptions()).Copy(),
                Poses = (Poses ?? new PoseExportOptions()).Copy(),
                Lightweight = Lightweight,
                HighQualityTier = HighQualityTier,
                Gaze = (Gaze ?? new GazeRangeOptions()).Copy(),
                License = (License ?? new AvatarLicenseOptions()).Copy()
            };
            copy.ExcludedObjects.AddRange(ExcludedObjects);
            copy.IncludedGimmicks.AddRange(IncludedGimmicks);
            copy.IncludedGimmickComponents.AddRange(IncludedGimmickComponents);
            return copy;
        }

        // Replaces the choices with those of other while keeping this object
        // and its Poses, which an open pose window may be editing.
        internal void Assign(ExportSettings other)
        {
            other = other?.Copy() ?? new ExportSettings();
            ExcludedObjects.Clear(); ExcludedObjects.AddRange(other.ExcludedObjects);
            AutoExcludeGimmicks = other.AutoExcludeGimmicks;
            IncludedGimmicks.Clear(); IncludedGimmicks.AddRange(other.IncludedGimmicks);
            IncludedGimmickComponents.Clear(); IncludedGimmickComponents.AddRange(other.IncludedGimmickComponents);
            Blink = other.Blink;
            if (Poses == null) Poses = new PoseExportOptions();
            Poses.Manual.Clear(); Poses.Manual.AddRange(other.Poses.Manual);
            Poses.Excluded.Clear(); Poses.Excluded.UnionWith(other.Poses.Excluded);
            Poses.Names.Clear(); foreach (var item in other.Poses.Names) Poses.Names[item.Key] = item.Value;
            Lightweight = other.Lightweight;
            HighQualityTier = other.HighQualityTier;
            Gaze = other.Gaze;
            License = other.License;
        }

        // A cheap text that changes whenever a choice changes. Windows compare
        // it to know when to save; it is not stored.
        internal string Signature()
        {
            var text = new StringBuilder();
            void Id(UnityEngine.Object value) => text.Append(value != null ? value.GetInstanceID() : 0).Append(',');
            foreach (var item in ExcludedObjects) Id(item);
            text.Append('|').Append(AutoExcludeGimmicks).Append('|');
            foreach (var item in IncludedGimmicks) Id(item);
            text.Append('|');
            foreach (var item in IncludedGimmickComponents) Id(item);
            var blink = Blink ?? new BlinkExportOptions();
            text.Append('|').Append((int)blink.Mode);
            foreach (var slot in new[] { blink.Both, blink.Left, blink.Right })
            {
                text.Append('|');
                foreach (var binding in slot)
                {
                    Id(binding?.Renderer);
                    text.Append(binding?.Shape).Append('\u001f').Append((binding?.Weight ?? 0).ToString("R", CultureInfo.InvariantCulture)).Append(';');
                }
            }
            var poses = Poses ?? new PoseExportOptions();
            text.Append('|');
            foreach (var pose in poses.Manual)
            {
                Id(pose?.Clip);
                text.Append(pose?.Time.ToString("R", CultureInfo.InvariantCulture)).Append('\u001f').Append(pose?.Name).Append('\u001f').Append(pose?.Category).Append(';');
            }
            text.Append('|').Append(string.Join("\u001f", poses.Excluded.OrderBy(item => item, StringComparer.Ordinal)));
            text.Append('|').Append(string.Join("\u001f", poses.Names.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "\u001e" + item.Value)));
            text.Append('|').Append((int)Lightweight).Append(HighQualityTier ? "" : "-");
            text.Append('|').Append((Gaze ?? new GazeRangeOptions()).Key());
            text.Append('|').Append(JsonUtility.ToJson(License ?? new AvatarLicenseOptions()));
            return text.ToString();
        }
    }
}
