using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter.UploadSend
{
    // The one screen of the feature: the first-time choice for an avatar, then the send.
    // It opens after VRChat's upload has finished and never blocks the editor.
    internal sealed class UploadSendWindow : EditorWindow
    {
        internal const string TermsUrl = "https://vrvlog.fun/terms/";
        static readonly Vector2 AskSize = new Vector2(560f, 250f), JobSize = new Vector2(560f, 120f);

        // Tests and the screenshot harness replace how the export is made.
        internal static System.Func<IAppTransferExport> NewExport = () => new AppTransferExport();

        [SerializeField] GameObject avatar;
        [SerializeField] bool asking;
        [System.NonSerialized] bool consented;
        [System.NonSerialized] IAppTransferExport export;
        [System.NonSerialized] UploadSendJob job;
        [System.NonSerialized] GUIStyle heading, failureStyle;

        internal GameObject Avatar => avatar;
        internal bool Asking => asking;
        internal UploadSendJob Job => job;

        // Open while it asks or a send runs; the next avatar waits.
        internal static bool Busy
        {
            get
            {
                foreach (var window in Resources.FindObjectsOfTypeAll<UploadSendWindow>())
                    if (window.asking || window.job != null && (window.job.Current == UploadSendJob.Stage.Exporting || window.job.Current == UploadSendJob.Stage.Sending))
                        return true;
                return false;
            }
        }

        // "毎回送る" sends on its own only while the avatar has an author to write; otherwise it asks.
        internal static bool CanSendWithoutAsking(GameObject avatar)
        {
            var export = NewExport();
            export.SelectAvatar(avatar);
            return export.HasAuthor();
        }

        internal static UploadSendWindow Ask(GameObject avatar)
        {
            var window = Open();
            window.Show(avatar, true);
            return window;
        }

        internal static UploadSendWindow SendNow(GameObject avatar)
        {
            var window = Open();
            window.Show(avatar, false);
            window.StartSend();
            return window;
        }

        static UploadSendWindow Open()
        {
            var windows = Resources.FindObjectsOfTypeAll<UploadSendWindow>();
            var window = windows.Length > 0 ? windows[0] : CreateInstance<UploadSendWindow>();
            window.titleContent = new GUIContent(ExporterLocalization.T("VR Vlog に送る"));
            window.minSize = new Vector2(420f, 110f);
            window.ShowUtility();
            return window;
        }

        void Show(GameObject target, bool ask)
        {
            job?.Cancel();
            job = null;
            avatar = target;
            asking = ask;
            consented = false;
            export = NewExport();
            export.SelectAvatar(target);
            Fit(ask ? AskSize : JobSize);
            Repaint();
        }

        // The question needs room for the terms; the send is one bar or one message.
        void Fit(Vector2 size)
        {
            var current = position;
            position = new Rect(current.x, current.y, size.x, size.y);
        }

        void StartSend()
        {
            if (avatar == null) return;
            asking = false;
            if (export == null)
            {
                export = NewExport();
                export.SelectAvatar(avatar);
            }
            Fit(JobSize);
            var name = export.RememberedName(avatar);
            if (string.IsNullOrWhiteSpace(name)) name = avatar.name;
            job = UploadSendJob.Start(avatar, export, name.Trim(), UploadSendDestination.Current);
            job.Changed += Repaint;
            Repaint();
        }

        void Choose(UploadSendChoice choice)
        {
            // "今回だけ送る" leaves a saved answer as it is.
            if (choice != UploadSendChoice.Unset) UploadSendChoices.Save(UploadSendChoices.KeyFor(avatar), choice);
            if (choice == UploadSendChoice.Never)
            {
                Close();
                return;
            }
            StartSend();
        }

        void OnEnable()
        {
            // After a domain reload the question is still open; the export helper is made again.
            if (asking && avatar != null && export == null)
            {
                export = NewExport();
                export.SelectAvatar(avatar);
            }
        }

        void OnDisable()
        {
            // Closing the window, or a reload, ends the send; nothing goes out without this screen.
            job?.Cancel();
            job = null;
        }

        void OnGUI()
        {
            if (heading == null)
            {
                heading = new GUIStyle(EditorStyles.boldLabel) { fontSize = 14, wordWrap = true };
                failureStyle = new GUIStyle(EditorStyles.wordWrappedLabel);
                failureStyle.normal.textColor = EditorGUIUtility.isProSkin ? new Color32(0xe0, 0x67, 0x5f, 0xff) : new Color32(0xb3, 0x26, 0x1e, 0xff);
            }
            if (avatar == null || export == null || !asking && job == null)
            {
                // Deleted avatar, or a reload cut the send off.
                EditorGUILayout.Space(8f);
                if (GUILayout.Button(ExporterLocalization.T("閉じる"))) Close();
                return;
            }
            EditorGUILayout.Space(6f);
            if (asking) DrawChoice();
            else DrawJob();
        }

        void DrawChoice()
        {
            EditorGUILayout.LabelField(ExporterLocalization.T("VR Vlog にも送りますか"), heading);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField(avatar, typeof(GameObject), true);
            EditorGUILayout.Space(6f);
            export.DrawTerms(!export.HasAuthor());
            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                consented = EditorGUILayout.ToggleLeft(ExporterLocalization.T("利用規約に同意する"), consented);
                if (EditorGUILayout.LinkButton(ExporterLocalization.T("利用規約を読む"))) Application.OpenURL(TermsUrl);
            }
            GUILayout.FlexibleSpace();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(ExporterLocalization.T("このアバターは送らない"))) Choose(UploadSendChoice.Never);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!consented || !export.HasAuthor()))
                {
                    if (GUILayout.Button(ExporterLocalization.T("今回だけ送る"))) Choose(UploadSendChoice.Unset);
                    if (GUILayout.Button(ExporterLocalization.T("毎回送る"), GUILayout.MinWidth(96f))) Choose(UploadSendChoice.Always);
                }
            }
            EditorGUILayout.Space(6f);
        }

        void DrawJob()
        {
            EditorGUILayout.LabelField(avatar.name, heading);
            EditorGUILayout.Space(6f);
            switch (job.Current)
            {
                case UploadSendJob.Stage.Exporting:
                case UploadSendJob.Stage.Sending:
                    var exporting = job.Current == UploadSendJob.Stage.Exporting;
                    var rect = EditorGUILayout.GetControlRect(false, 20f);
                    EditorGUI.ProgressBar(rect, exporting ? 0f : job.Progress,
                        ExporterLocalization.T(exporting ? "書き出しています" : "送っています"));
                    GUILayout.FlexibleSpace();
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(ExporterLocalization.T("中止"))) job.Cancel();
                    }
                    break;
                case UploadSendJob.Stage.Failed:
                    EditorGUILayout.LabelField(ExporterLocalization.T("送れませんでした"), failureStyle);
                    EditorGUILayout.LabelField(job.Failure ?? "", EditorStyles.wordWrappedLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(ExporterLocalization.T("閉じる"))) Close();
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(ExporterLocalization.T("もう一度"), GUILayout.MinWidth(96f))) StartSend();
                    }
                    break;
                default:
                    EditorGUILayout.LabelField(ExporterLocalization.T(job.Current == UploadSendJob.Stage.Sent ? "VR Vlog に送りました" : "中止しました"),
                        EditorStyles.wordWrappedLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(ExporterLocalization.T("閉じる"), GUILayout.MinWidth(96f))) Close();
                    }
                    break;
            }
            EditorGUILayout.Space(6f);
        }
    }
}
