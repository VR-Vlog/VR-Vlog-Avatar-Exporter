using System;
using UnityEditor;
using UnityEngine;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;

namespace VRVlog.LilToonExporter.UploadSend
{
    // The only contact with the VRChat SDK: its public builder API (VRCSdkControlPanel.OnSdkPanelEnable,
    // TryGetBuilder<IVRCSdkAvatarBuilderApi>, the build and upload events, SelectedAvatar and the states).
    // No reflection, no SDK internals, no VRChat account data. Every handler only records and returns,
    // so the SDK's upload and its own result screen go on as they would without the exporter.
    // Compiles only with a supported VRChat Avatars SDK (the asmdef's versionDefines).
    [InitializeOnLoad]
    internal static class VrcSdkUploadEvents
    {
        static IVRCSdkAvatarBuilderApi builder;
        // The avatar of the last build start; SelectedAvatar when a reload lost it.
        static GameObject building;

        static VrcSdkUploadEvents()
        {
            UploadSendCoordinator.SdkBusy = Busy;
            VRCSdkControlPanel.OnSdkPanelEnable += PanelEnabled;
            // The panel may already be open when this assembly loads.
            EditorApplication.delayCall += () => Hook();
        }

        static void PanelEnabled(object sender, EventArgs e)
        {
            Guard(() =>
            {
                UploadSendCoordinator.Activity();
                Hook();
            });
        }

        static void Hook()
        {
            Guard(() =>
            {
                if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var found) || ReferenceEquals(found, builder)) return;
                Unhook();
                builder = found;
                builder.OnSdkBuildStart += BuildStarted;
                builder.OnSdkBuildFinish += Activity;
                builder.OnSdkUploadStart += Activity;
                builder.OnSdkUploadProgress += Progress;
                builder.OnSdkUploadError += Activity;
                builder.OnSdkUploadFinish += Activity;
                builder.OnSdkUploadSuccess += UploadSucceeded;
            });
        }

        static void Unhook()
        {
            if (builder == null) return;
            builder.OnSdkBuildStart -= BuildStarted;
            builder.OnSdkBuildFinish -= Activity;
            builder.OnSdkUploadStart -= Activity;
            builder.OnSdkUploadProgress -= Progress;
            builder.OnSdkUploadError -= Activity;
            builder.OnSdkUploadFinish -= Activity;
            builder.OnSdkUploadSuccess -= UploadSucceeded;
            builder = null;
        }

        static void BuildStarted(object sender, object target) => Guard(() =>
        {
            if (target is GameObject avatar) building = avatar;
            UploadSendCoordinator.Activity();
        });

        static void Activity(object sender, EventArgs e) => Guard(UploadSendCoordinator.Activity);
        static void Activity(object sender, string message) => Guard(UploadSendCoordinator.Activity);
        static void Progress(object sender, (string status, float percentage) progress) => Guard(UploadSendCoordinator.Activity);

        static void UploadSucceeded(object sender, string avatarId) => Guard(() =>
        {
            // The blueprint ID is not used or sent; only which avatar in the scene was uploaded.
            var avatar = building != null ? building : builder?.SelectedAvatar;
            UploadSendCoordinator.UploadSucceeded(avatar);
        });

        static bool Busy()
        {
            try
            {
                return builder != null && (builder.BuildState == SdkBuildState.Building || builder.UploadState == SdkUploadState.Uploading);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Nothing thrown here may reach the SDK.
        static void Guard(Action action)
        {
            try { action(); }
            catch (Exception error) { Debug.LogWarning("[VR Vlog] " + error.Message); }
        }
    }
}
