using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter.UploadSend
{
    // Whether an avatar goes to VR Vlog after each VRChat upload. Absent until the
    // owner answers once; "今回だけ送る" sends without remembering anything.
    internal enum UploadSendChoice
    {
        Unset,
        Always,
        Never,
    }

    // The answers, per avatar, in the project's UserSettings beside the export settings.
    // An avatar without a stable identity (a scene that was never saved) is never remembered.
    internal static class UploadSendChoices
    {
        [Serializable]
        sealed class Entry
        {
            public string Avatar;
            public bool Send;
        }

        [Serializable]
        sealed class Store
        {
            public int Version = 1;
            public List<Entry> Avatars = new List<Entry>();
        }

        const int MaximumAvatars = 512;

        // Tests point the store elsewhere.
        internal static string PathOverride;

        static string FilePath => PathOverride ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings", "VRVlogLilToonExporter", "UploadSend.json"));

        // The same identity the export settings use: stable across sessions for saved scenes and prefabs.
        internal static string KeyFor(GameObject avatar)
        {
            if (avatar == null) return null;
            var id = GlobalObjectId.GetGlobalObjectIdSlow(avatar);
            return id.identifierType == 0 || id.assetGUID.Empty() ? null : id.ToString();
        }

        internal static UploadSendChoice Load(string key)
        {
            if (string.IsNullOrEmpty(key)) return UploadSendChoice.Unset;
            foreach (var entry in Read(out _).Avatars)
                if (entry != null && entry.Avatar == key) return entry.Send ? UploadSendChoice.Always : UploadSendChoice.Never;
            return UploadSendChoice.Unset;
        }

        // False when it could not be written; the caller then asks again next time.
        internal static bool Save(string key, UploadSendChoice choice)
        {
            if (string.IsNullOrEmpty(key)) return false;
            // A file that is there but unreadable keeps the other avatars' answers: it is not overwritten.
            var store = Read(out var readable);
            if (!readable) return false;
            store.Avatars.RemoveAll(entry => entry == null || entry.Avatar == key);
            if (choice != UploadSendChoice.Unset) store.Avatars.Add(new Entry { Avatar = key, Send = choice == UploadSendChoice.Always });
            if (store.Avatars.Count > MaximumAvatars) store.Avatars.RemoveRange(0, store.Avatars.Count - MaximumAvatars);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var temporary = FilePath + ".tmp";
                File.WriteAllText(temporary, JsonUtility.ToJson(store, true));
                if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null);
                else File.Move(temporary, FilePath);
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                Debug.LogWarning("[VR Vlog] " + ExporterLocalization.T("VR Vlog に送るかどうかの選択を保存できませんでした") + ": " + error.Message);
                return false;
            }
        }

        // A file that cannot be read counts as no answers: nothing is sent until the owner answers again.
        static Store Read(out bool readable)
        {
            readable = true;
            try
            {
                if (!File.Exists(FilePath)) return new Store();
                if (new FileInfo(FilePath).Length <= 1024 * 1024)
                {
                    var store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath));
                    if (store != null && store.Version == 1 && store.Avatars != null) return store;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException) { }
            readable = false;
            return new Store();
        }
    }
}
