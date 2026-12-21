using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter
{
    // Per-avatar ExportSettings in the project's UserSettings, keyed by the
    // avatar's GlobalObjectId like ExpressionPresetStore. The avatar, its scene
    // and its prefab stay unchanged. Objects are kept by GlobalObjectId too and
    // are only restored when they still belong to the avatar; anything that no
    // longer resolves is skipped, so a stale entry never blocks an export.
    internal static class ExportSettingsStore
    {
        [Serializable]
        sealed class Binding
        {
            public string Renderer;
            public string Shape = "";
            public float Weight = 100f;
        }

        [Serializable]
        sealed class Pose
        {
            public string Clip;
            public float Time;
            public string Name;
            public string Category;
        }

        [Serializable]
        sealed class PoseName
        {
            public string Key;
            public string Value;
        }

        [Serializable]
        sealed class AvatarEntry
        {
            public string Avatar;
            public List<string> Excluded = new List<string>();
            public bool AutoExcludeGimmicks = true;
            public List<string> Included = new List<string>();
            public List<string> IncludedComponents = new List<string>();
            public BlinkExportMode BlinkMode;
            public List<Binding> BlinkBoth = new List<Binding>();
            public List<Binding> BlinkLeft = new List<Binding>();
            public List<Binding> BlinkRight = new List<Binding>();
            public List<Pose> ManualPoses = new List<Pose>();
            public List<string> ExcludedPoses = new List<string>();
            public List<PoseName> PoseNames = new List<PoseName>();
            public AvatarLicenseOptions License = new AvatarLicenseOptions();
            // 軽量化 as a LightweightLevel. Missing (-1) in entries saved
            // before the levels existed: the level is read once from the two
            // switches below, so an avatar keeps what it had chosen.
            public int Lightweight = -1;
            // 1 in entries saved once the default became Max. Before that,
            // Standard was the default and an entry held it whenever anything
            // else was saved (a transfer name, another setting), so a Standard
            // without this mark is read as the default, now Max. A Standard
            // saved with the mark was chosen and stays.
            public int LightweightDefaultMax;
            // The two switches older versions saved (自動で軽量化する and
            // メッシュをまとめて表示を速くする). Missing in still older
            // entries, where nobody chose: 自動で軽量化する on and no merge, so
            // the level is Standard, the default. Released versions before the
            // levels saved only the first. They are written to match the level
            // so an older version reads the same choice.
            public bool AutoLightweight = true;
            public bool MergeMeshes;
            // モデルの品質. Missing in older entries: on, the default.
            public bool HighQualityTier = true;
            // 視線の動く範囲. Missing in older entries: all 0, the avatar's own range.
            public GazeRangeOptions Gaze = new GazeRangeOptions();
            // The name of the last successful "アプリに転送". It is not part of
            // ExportSettings, so it never changes the settings' signature.
            public string TransferName;
            // Poses left out the last time they exceeded the app's limits
            // (PoseLimitChooser). Empty when the default was kept. Not part of
            // ExportSettings either.
            public List<string> LimitExcludedPoses = new List<string>();
        }

        [Serializable]
        sealed class Store : UserSettingsFile.IStore
        {
            public int Version = 1;
            public List<AvatarEntry> Avatars = new List<AvatarEntry>();
            int UserSettingsFile.IStore.Version => Version;
            bool UserSettingsFile.IStore.HasAvatars => Avatars != null;
        }

        const int MaximumAvatars = 256;
        internal static string PathOverride;
        static string FilePath => PathOverride ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings", "VRVlogLilToonExporter", "ExportSettings.json"));

        // Avatars without a stable key (an unsaved scene) keep their settings
        // here until the editor reloads scripts.
        static readonly Dictionary<int, ExportSettings> Unsaved = new Dictionary<int, ExportSettings>();
        static readonly Dictionary<int, string> UnsavedNames = new Dictionary<int, string>();
        static readonly Dictionary<int, List<string>> UnsavedLimits = new Dictionary<int, List<string>>();

        // Increases on every save that stores something, so an open window can
        // notice that another window saved and reload what it shows.
        internal static int Revision { get; private set; }

        internal static ExportSettings Load(GameObject avatar) => Load(avatar, out _);

        internal static ExportSettings Load(GameObject avatar, out int skipped)
        {
            skipped = 0;
            if (avatar == null) return new ExportSettings();
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null) return Unsaved.TryGetValue(avatar.GetInstanceID(), out var held) ? held.Copy() : new ExportSettings();
            var entry = (Read(out _) ?? new Store()).Avatars.FirstOrDefault(item => item != null && item.Avatar == key);
            return entry == null ? new ExportSettings() : Restore(avatar, entry, ref skipped);
        }

        internal static void Save(GameObject avatar, ExportSettings settings)
        {
            if (avatar == null || settings == null) return;
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null) { Unsaved[avatar.GetInstanceID()] = settings.Copy(); Revision++; return; }
            // A file from another format version or one that cannot be read is
            // left untouched, so other avatars' entries are never lost.
            var store = Read(out var problem);
            if (problem != null) { Failed(problem); return; }
            store = store ?? new Store();
            var existing = store.Avatars.FirstOrDefault(item => item != null && item.Avatar == key);
            var transferName = existing?.TransferName;
            var limitChoice = existing?.LimitExcludedPoses ?? new List<string>();
            store.Avatars.RemoveAll(item => item == null || item.Avatar == key);
            // Defaults are not written, so the file only lists adjusted avatars
            // and avatars with a remembered transfer name or pose choice.
            if (settings.Signature() != new ExportSettings().Signature() || !string.IsNullOrEmpty(transferName) || limitChoice.Count > 0)
            {
                var entry = Capture(key, avatar, settings);
                entry.TransferName = transferName;
                entry.LimitExcludedPoses = limitChoice;
                store.Avatars.Add(entry);
            }
            if (Write(store)) Revision++;
        }

        internal static string LoadTransferName(GameObject avatar)
        {
            if (avatar == null) return null;
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null) return UnsavedNames.TryGetValue(avatar.GetInstanceID(), out var held) ? held : null;
            var name = (Read(out _) ?? new Store()).Avatars.FirstOrDefault(item => item != null && item.Avatar == key)?.TransferName;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }

        internal static void SaveTransferName(GameObject avatar, string name)
        {
            if (avatar == null) return;
            name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null)
            {
                if (name == null) UnsavedNames.Remove(avatar.GetInstanceID()); else UnsavedNames[avatar.GetInstanceID()] = name;
                return;
            }
            var store = Read(out var problem);
            if (problem != null) { Failed(problem); return; }
            store = store ?? new Store();
            var entry = store.Avatars.FirstOrDefault(item => item != null && item.Avatar == key) ?? Capture(key, avatar, new ExportSettings());
            store.Avatars.RemoveAll(item => item == null || item.Avatar == key);
            entry.TransferName = name;
            // An entry that only held the name is dropped with it.
            var skipped = 0;
            if (name != null || entry.LimitExcludedPoses?.Count > 0 ||
                Restore(avatar, entry, ref skipped).Signature() != new ExportSettings().Signature()) store.Avatars.Add(entry);
            Write(store);
        }

        // The poses the user left out when they exceeded the app's limits.
        // Every export of this avatar, the quick transfer too, starts from it.
        internal static IReadOnlyCollection<string> LoadLimitChoice(GameObject avatar)
        {
            if (avatar == null) return Array.Empty<string>();
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null) return UnsavedLimits.TryGetValue(avatar.GetInstanceID(), out var held) ? held.ToArray() : Array.Empty<string>();
            var ids = (Read(out _) ?? new Store()).Avatars.FirstOrDefault(item => item != null && item.Avatar == key)?.LimitExcludedPoses;
            return ids?.Where(id => id != null).ToArray() ?? Array.Empty<string>();
        }

        internal static void SaveLimitChoice(GameObject avatar, IEnumerable<string> dropped)
        {
            if (avatar == null) return;
            var ids = (dropped ?? Enumerable.Empty<string>()).Where(id => id != null).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
            var key = ExpressionPresetStore.KeyFor(avatar);
            if (key == null)
            {
                if (ids.Count == 0) UnsavedLimits.Remove(avatar.GetInstanceID()); else UnsavedLimits[avatar.GetInstanceID()] = ids;
                return;
            }
            var store = Read(out var problem);
            if (problem != null) { Failed(problem); return; }
            store = store ?? new Store();
            var entry = store.Avatars.FirstOrDefault(item => item != null && item.Avatar == key) ?? Capture(key, avatar, new ExportSettings());
            store.Avatars.RemoveAll(item => item == null || item.Avatar == key);
            entry.LimitExcludedPoses = ids;
            // An entry that only held the choice is dropped with it.
            var skipped = 0;
            if (ids.Count > 0 || !string.IsNullOrEmpty(entry.TransferName) ||
                Restore(avatar, entry, ref skipped).Signature() != new ExportSettings().Signature()) store.Avatars.Add(entry);
            // Like the transfer name, the choice does not change what the
            // export windows show, so they are not told to reload.
            Write(store);
        }

        static bool Write(Store store)
        {
            // Remembering is a convenience: a file that cannot be written never stops an export.
            try
            {
                UserSettingsFile.Write(FilePath, store, store.Avatars, MaximumAvatars);
                Problem = null;
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Failed(string.Format(ExporterLocalization.T("書き出し設定を保存できませんでした: {0}"), error.Message));
                return false;
            }
        }

        // Why the last save stored nothing, until a save is written. The console
        // warns of each problem once, so the windows that save show this instead.
        internal static string Problem { get; set; }

        static void Failed(string message)
        {
            Problem = message;
            WarnOnce(message);
        }

        // Each different problem is shown once, so a second problem is not
        // hidden behind the first one.
        static readonly HashSet<string> Warned = new HashSet<string>();

        internal static bool WarnOnce(string message)
        {
            if (!Warned.Add(message)) return false;
            Debug.LogWarning(message);
            return true;
        }

        static AvatarEntry Capture(string key, GameObject avatar, ExportSettings settings)
        {
            string Id(Object value) => value == null ? null : GlobalObjectId.GetGlobalObjectIdSlow(value).ToString();
            List<Binding> Bindings(IEnumerable<BlinkShapeBinding> values) => values.Where(value => value != null)
                .Select(value => new Binding { Renderer = Id(value.Renderer), Shape = value.Shape ?? "", Weight = value.Weight }).ToList();
            var blink = settings.Blink ?? new BlinkExportOptions();
            var poses = settings.Poses ?? new PoseExportOptions();
            return new AvatarEntry
            {
                Avatar = key,
                Excluded = settings.ExcludedObjects.Where(item => item != null).Select(Id).ToList(),
                AutoExcludeGimmicks = settings.AutoExcludeGimmicks,
                Included = settings.IncludedGimmicks.Where(item => item != null).Select(Id).ToList(),
                IncludedComponents = settings.IncludedGimmickComponents.Where(item => item != null).Select(Id).ToList(),
                BlinkMode = blink.Mode,
                BlinkBoth = Bindings(blink.Both),
                BlinkLeft = Bindings(blink.Left),
                BlinkRight = Bindings(blink.Right),
                ManualPoses = poses.Manual.Where(pose => pose != null && pose.Clip != null)
                    .Select(pose => new Pose { Clip = Id(pose.Clip), Time = pose.Time, Name = pose.Name, Category = pose.Category }).ToList(),
                ExcludedPoses = poses.Excluded.OrderBy(item => item, StringComparer.Ordinal).ToList(),
                PoseNames = poses.Names.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => new PoseName { Key = item.Key, Value = item.Value }).ToList(),
                License = (settings.License ?? new AvatarLicenseOptions()).Copy(),
                Lightweight = (int)settings.Lightweight,
                LightweightDefaultMax = 1,
                AutoLightweight = settings.Lightweight.Lightens(),
                MergeMeshes = settings.Lightweight.MergesMeshes(),
                HighQualityTier = settings.HighQualityTier,
                Gaze = (settings.Gaze ?? new GazeRangeOptions()).Validated()
            };
        }

        static ExportSettings Restore(GameObject avatar, AvatarEntry entry, ref int skipped)
        {
            var missing = 0;
            T Resolve<T>(string id) where T : Object
            {
                if (string.IsNullOrEmpty(id)) return null;
                T value = null;
                if (GlobalObjectId.TryParse(id, out var parsed)) value = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as T;
                if (value == null) missing++;
                return value;
            }
            // Scene objects must still be part of this avatar.
            T Inside<T>(string id) where T : Object
            {
                var value = Resolve<T>(id);
                var transform = value is Component component ? component.transform : value is GameObject gameObject ? gameObject.transform : null;
                if (value == null || transform != null && (transform == avatar.transform || transform.IsChildOf(avatar.transform))) return value;
                missing++;
                return null;
            }
            // A binding whose renderer is gone is dropped: it would fail the
            // blink check and the export would then leave out all blinking.
            List<BlinkShapeBinding> Bindings(IEnumerable<Binding> values)
            {
                var bindings = new List<BlinkShapeBinding>();
                foreach (var value in values ?? Enumerable.Empty<Binding>())
                {
                    if (value == null) continue;
                    var renderer = Inside<SkinnedMeshRenderer>(value.Renderer);
                    if (renderer == null && !string.IsNullOrEmpty(value.Renderer)) continue;
                    bindings.Add(new BlinkShapeBinding { Renderer = renderer, Shape = value.Shape ?? "", Weight = Mathf.Clamp(value.Weight, 0f, 100f) });
                }
                return bindings;
            }

            var lightweight = LightweightLevels.IsDefined(entry.Lightweight) ? (LightweightLevel)entry.Lightweight
                : LightweightLevels.FromSwitches(entry.AutoLightweight, entry.MergeMeshes);
            if (lightweight == LightweightLevel.Standard && entry.LightweightDefaultMax == 0) lightweight = LightweightLevels.Default;
            var settings = new ExportSettings
            {
                AutoExcludeGimmicks = entry.AutoExcludeGimmicks,
                Lightweight = lightweight,
                HighQualityTier = entry.HighQualityTier,
                Gaze = (entry.Gaze ?? new GazeRangeOptions()).Validated()
            };
            settings.ExcludedObjects.AddRange((entry.Excluded ?? new List<string>()).Select(Inside<GameObject>).Where(item => item != null && item != avatar).Distinct());
            settings.IncludedGimmicks.AddRange((entry.Included ?? new List<string>()).Select(Inside<GameObject>).Where(item => item != null && item != avatar).Distinct());
            settings.IncludedGimmickComponents.AddRange((entry.IncludedComponents ?? new List<string>()).Select(Inside<Component>).Where(item => item != null).Distinct());
            settings.Blink = new BlinkExportOptions
            {
                Mode = Enum.IsDefined(typeof(BlinkExportMode), entry.BlinkMode) ? entry.BlinkMode : BlinkExportMode.Auto,
                Both = Bindings(entry.BlinkBoth),
                Left = Bindings(entry.BlinkLeft),
                Right = Bindings(entry.BlinkRight)
            };
            foreach (var pose in entry.ManualPoses ?? new List<Pose>())
            {
                var clip = pose == null ? null : Resolve<AnimationClip>(pose.Clip);
                if (clip == null) continue;
                var manual = new ManualPose { Clip = clip, Time = Mathf.Max(0f, pose.Time), Name = pose.Name };
                if (!string.IsNullOrEmpty(pose.Category)) manual.Category = pose.Category;
                settings.Poses.Manual.Add(manual);
            }
            settings.Poses.Excluded.UnionWith((entry.ExcludedPoses ?? new List<string>()).Where(item => item != null));
            foreach (var name in entry.PoseNames ?? new List<PoseName>())
                if (name?.Key != null && name.Value != null) settings.Poses.Names[name.Key] = name.Value;
            settings.License = entry.License != null ? entry.License.Copy() : new AvatarLicenseOptions();
            skipped += missing;
            return settings;
        }

        // problem is the warning to show instead of saving, when the file is
        // there but from another format version or cannot be read.
        static Store Read(out string problem) => UserSettingsFile.Read<Store>(FilePath,
            path => ExporterLocalization.T("別の版の書き出し設定ファイルがあるため、書き出し設定を保存しませんでした。"), Unreadable, Unreadable, out problem);

        static string Unreadable(string path) =>
            string.Format(ExporterLocalization.T("書き出し設定ファイルを読み込めないため、書き出し設定を保存しませんでした。ファイルを直すか削除すると、また保存できます: {0}"), path);
    }
}
