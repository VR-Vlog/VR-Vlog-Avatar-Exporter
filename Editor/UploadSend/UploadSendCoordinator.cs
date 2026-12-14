using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter.UploadSend
{
    // Turns "VRChat finished uploading this avatar" into one send to VR Vlog.
    // The SDK bridge only records the avatar here and returns; nothing runs inside the
    // SDK's own callbacks. The export starts once the SDK, the editor and its imports have
    // been quiet for a while, so a multi-platform upload (one success per platform, with
    // a platform switch and a domain reload in between) is finished first and sent once.
    [InitializeOnLoad]
    internal static class UploadSendCoordinator
    {
        // Seconds without any SDK build or upload activity, compile or import before the export starts.
        internal static double QuietSeconds = 20d;
        // A multi-platform upload switches the build target after each platform's success. While the target
        // differs from the one of the last success, the chain is taken as still running, up to this long.
        internal static double SwitchedTargetSeconds = 180d;

        const string PendingKey = "VRVlog.UploadSend.Pending";
        const string ActivityKey = "VRVlog.UploadSend.LastActivity";
        const string TargetKey = "VRVlog.UploadSend.Target";

        // True while the SDK builds or uploads. Set by the SDK bridge; false without the SDK.
        internal static Func<bool> SdkBusy = () => false;

        // Tests replace the clock and the screens.
        internal static Func<double> Now = () => EditorApplication.timeSinceStartup;
        internal static Func<bool> EditorBusy = () => EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer;
        internal static Action<GameObject> Ask = avatar => UploadSendWindow.Ask(avatar);
        internal static Action<GameObject> Send = avatar => UploadSendWindow.SendNow(avatar);
        internal static Func<bool> ScreenBusy = () => UploadSendWindow.Busy;
        internal static Func<int> BuildTarget = () => (int)EditorUserBuildSettings.activeBuildTarget;

        // Avatars of an unsaved scene have no stable identity; they are kept only until the next domain reload.
        static readonly List<GameObject> unnamed = new List<GameObject>();
        static bool ticking;
        static double nextCheck;

        static UploadSendCoordinator()
        {
            // A domain reload in the middle of a multi-platform upload counts as activity.
            if (Pending().Count == 0) return;
            Activity();
            StartTicking();
        }

        // Any build or upload event of the SDK, or its panel opening again after a reload.
        internal static void Activity() => SessionState.SetFloat(ActivityKey, (float)Now());

        // Called from the SDK's upload success. Only records; never throws into the SDK.
        internal static void UploadSucceeded(GameObject avatar)
        {
            try
            {
                if (UploadSendDestination.Current == null || avatar == null) return;
                var key = UploadSendChoices.KeyFor(avatar);
                // An avatar set to "送らない" is not even queued.
                if (UploadSendChoices.Load(key) == UploadSendChoice.Never) return;
                if (key == null)
                {
                    if (!unnamed.Contains(avatar)) unnamed.Add(avatar);
                }
                else
                {
                    var pending = Pending();
                    if (!pending.Contains(key)) pending.Add(key);
                    SetPending(pending);
                }
                SessionState.SetInt(TargetKey, BuildTarget());
                Activity();
                StartTicking();
            }
            catch (Exception error)
            {
                Debug.LogWarning("[VR Vlog] " + error.Message);
            }
        }

        internal static IReadOnlyList<string> PendingKeys => Pending();
        internal static int PendingUnnamedCount => unnamed.Count;

        internal static void Clear()
        {
            SessionState.EraseString(PendingKey);
            SessionState.EraseFloat(ActivityKey);
            SessionState.EraseInt(TargetKey);
            unnamed.Clear();
            StopTicking();
        }

        static List<string> Pending() =>
            SessionState.GetString(PendingKey, "").Split('\n').Where(item => item.Length > 0).ToList();

        static void SetPending(List<string> keys)
        {
            if (keys.Count == 0) SessionState.EraseString(PendingKey);
            else SessionState.SetString(PendingKey, string.Join("\n", keys));
        }

        static void StartTicking()
        {
            if (ticking) return;
            ticking = true;
            EditorApplication.update += Update;
        }

        static void StopTicking()
        {
            if (!ticking) return;
            ticking = false;
            EditorApplication.update -= Update;
        }

        // Waiting is checked about once a second, not on every editor update.
        static void Update()
        {
            if (Now() < nextCheck) return;
            nextCheck = Now() + 1d;
            Tick();
        }

        // One avatar at a time, after the quiet time. Returns what it handed on, for tests.
        internal static GameObject Tick()
        {
            try { return Step(); }
            catch (Exception error)
            {
                Debug.LogWarning("[VR Vlog] " + error.Message);
                return null;
            }
        }

        static GameObject Step()
        {
            var pending = Pending();
            unnamed.RemoveAll(item => item == null);
            if (pending.Count == 0 && unnamed.Count == 0)
            {
                StopTicking();
                return null;
            }
            if (SdkBusy() || EditorBusy())
            {
                Activity();
                return null;
            }
            var quiet = Now() - SessionState.GetFloat(ActivityKey, 0f);
            if (ScreenBusy() || quiet < QuietSeconds) return null;
            if (BuildTarget() != SessionState.GetInt(TargetKey, BuildTarget()) && quiet < SwitchedTargetSeconds) return null;
            if (UploadSendDestination.Current == null)
            {
                // The destination went away (a test or a disabled client): drop what was queued.
                Clear();
                return null;
            }
            GameObject avatar;
            string key;
            if (pending.Count > 0)
            {
                key = pending[0];
                pending.RemoveAt(0);
                SetPending(pending);
                avatar = GlobalObjectId.TryParse(key, out var id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as GameObject : null;
            }
            else
            {
                avatar = unnamed[0];
                unnamed.RemoveAt(0);
                key = null;
            }
            // Deleted, or its scene closed since the upload.
            if (avatar == null) return null;
            switch (UploadSendChoices.Load(key ?? UploadSendChoices.KeyFor(avatar)))
            {
                case UploadSendChoice.Never:
                    return null;
                case UploadSendChoice.Always when UploadSendWindow.CanSendWithoutAsking(avatar):
                    Send(avatar);
                    return avatar;
                default:
                    Ask(avatar);
                    return avatar;
            }
        }
    }
}
