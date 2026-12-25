using System;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // What the "アプリに転送" window asks the exporter. The window ships with the
    // optional QR module, which references this assembly; this one never names it.
    // Tests give the window a stand-in through this interface.
    public interface IAppTransferExport
    {
        void SelectAvatar(GameObject avatar);
        bool HasAuthor();
        int LastMissingShaderCount();
        int LastOmittedStageCount();
        string[] LastNotes();
        Func<string> LastDiagnostics();
        Func<string> LastNamedDiagnostics();
        Action<string, string> LastResult();
        string RememberedName(GameObject avatar);
        string SettingsSummary(GameObject avatar, bool detailed);
        string DetailedProblem(GameObject avatar);
        bool DetailedNeedsFix(GameObject avatar);
        bool EditDetails(GameObject avatar);
        void DrawTerms(bool markAuthor);
        string LightweightNote(GameObject avatar);
        void DrawLightweight(GameObject avatar, Rect rect);
        string Export(GameObject avatar, string name, string destination, Action saved);
        string ExportDetailed(GameObject avatar, string name, string destination, Action saved);
        string SaveCopy(GameObject avatar, string name, bool detailed, Action<string, int> saved);
        string SaveFileName(GameObject avatar);
        string TermsKey();
        void RememberTransferName(GameObject avatar, string name);
        object SourceStamp(GameObject avatar, bool detailed);
        bool SourceUnchanged(object stamp, GameObject avatar);
        bool ChoicesUnchanged(object stamp);
        bool DrawQuickPreview(GameObject avatar, Rect rect);
        bool QuickPreviewChanged(GameObject avatar);
        bool QuickPreviewFailed();
        void ReleaseQuickPreview();
    }

    // Export side of the "アプリに転送" window.
    public sealed class AppTransferExport : IAppTransferExport, IPreviewFirstTransferExport
    {
        // Only the open/closed state of the section. The author is remembered
        // per avatar through ExportAuthor, like the export windows.
        private const string TermsFoldoutPreference = "VRVlog.AppTransfer.ShowVrmTerms";
        // The detailed transfer exports what the expression board shows; without it there is nothing to export.
        internal const string BoardClosed = "表情の割り当て画面が開いていません";
        // The board's next step names what to fix, as it does before saving a file.
        internal const string BoardNeedsFix = "表情の割り当てを直すと作れます";
        private string author = "";
        // The avatar's remembered export settings, the same ones the export
        // window shows and saves. Only the license is edited here.
        private ExportSettings settings = new ExportSettings();
        private AvatarLicenseOptions license { get => settings.License; set => settings.License = value; }
        private bool showTerms = EditorPrefs.GetBool(TermsFoldoutPreference, false);
        private GUIStyle summaryStyle, missingLabelStyle, missingLineStyle;
        // The window asks for the summary several times a second; the store is read again only after a save.
        private GameObject countedAvatar;
        private int countedRevision = -1, excludedCount;
        // Materials whose shader was missing in the last saved export. The window warns under its QR.
        private int lastMissingShaderCount;
        // Failing stages the last saved export left out, as LastOmittedStageCount of the board.
        private int lastOmittedStageCount;
        // The notes of the last saved export, as LastNotes of the board.
        private string[] lastNotes = Array.Empty<string>();
        private ExportDiagnostics lastDiagnostics;
        // Opens the result list of the last transfer export, given the heading and a note, or null.
        private Action<string, string> lastResult;

        // The author is the avatar's remembered one, else what this window
        // already holds. The license is the avatar's remembered settings; an
        // avatar without any starts from the default. The expression board does
        // not show either: they are asked here.
        public void SelectAvatar(GameObject avatar)
        {
            settings = ExportSettingsStore.Load(avatar);
            if (avatar != null) author = ExportAuthor.Replace(author, ExportAuthor.ForSelection(ExportAuthor.Remembered(avatar), author));
        }

        public bool HasAuthor() => ExportAuthor.IsValid(author);

        // The number of materials whose shader was missing in the export last saved
        // by Export or ExportDetailed. 0 before a save and after a clean one.
        public int LastMissingShaderCount() => lastMissingShaderCount;

        // The number of failing stages the export last saved by Export or ExportDetailed left out.
        // "VRMを保存" stops at them, so such a file is not saved as it is.
        public int LastOmittedStageCount() => lastOmittedStageCount;

        // The notes of the export last saved by Export, ExportDetailed or SaveCopy, each once.
        public string[] LastNotes() => lastNotes;

        // Name-free text about the export last saved by Export, ExportDetailed or SaveCopy, made when asked, or null.
        public Func<string> LastDiagnostics() => lastDiagnostics == null ? null : (Func<string>)lastDiagnostics.Text;

        // The same text with the names and paths left in, for a private message, or null.
        public Func<string> LastNamedDiagnostics() => lastDiagnostics == null ? null : (Func<string>)lastDiagnostics.NamedText;

        // Opens the result list of the export last handed to a transfer by Export or ExportDetailed,
        // given the heading and a note beside it; null when there is nothing to show. The transfer
        // screen opens it once the transfer has ended.
        public Action<string, string> LastResult() => lastResult;

        // The name of the avatar's last successful transfer, or null.
        public string RememberedName(GameObject avatar) => ExportSettingsStore.LoadTransferName(avatar);

        public int ExcludedCount(GameObject avatar)
        {
            if (avatar == null) return 0;
            if (avatar != countedAvatar || countedRevision != ExportSettingsStore.Revision)
            {
                countedAvatar = avatar;
                countedRevision = ExportSettingsStore.Revision;
                excludedCount = ExportSettingsStore.Load(avatar).Exclusions().Length;
            }
            return excludedCount;
        }

        // The line above the form: what the export takes from elsewhere.
        // Detailed without a board says nothing here; the reason line says why.
        public string SettingsSummary(GameObject avatar, bool detailed)
        {
            if (avatar == null) return "";
            if (!detailed)
            {
                // The quick transfer prepares the board as "通常" opens it: the
                // avatar's last assignment, automatic where there is none.
                return string.Format(ExporterLocalization.T("表情は前回の割り当て（なければ自動）\n書き出さないオブジェクト{0}件"), ExcludedCount(avatar));
            }
            var board = ExperimentalExpressionCaptureWindow.ForTransfer(avatar);
            return board == null ? "" : string.Format(ExporterLocalization.T("VRMの表情{0}/{1}\n書き出さないオブジェクト{2}件"),
                board.SlotCount, ExperimentalExpressionCaptureWindow.MainSlotCount, board.ExcludedObjectCount);
        }

        // Null when the detailed transfer can export this avatar.
        public string DetailedProblem(GameObject avatar) =>
            ExperimentalExpressionCaptureWindow.ForTransfer(avatar) == null ? ExporterLocalization.T(BoardClosed) : null;

        // True while the open board has something to fix before it exports.
        public bool DetailedNeedsFix(GameObject avatar) => ExperimentalExpressionCaptureWindow.ForTransfer(avatar)?.BlocksExport ?? false;

        // Opens the expression board for this avatar. False
        // when the board kept another avatar.
        public bool EditDetails(GameObject avatar) => ExperimentalExpressionCaptureWindow.OpenForTransfer(avatar);

        // The VRM meta fields of the export window. The author is required and
        // always shown; the license is optional and starts folded, like the export
        // windows, and this window remembers whether it was opened. markAuthor draws
        // the author's label and the line under it in red, after "QRコードを作る" was pressed without one.
        public void DrawTerms(bool markAuthor)
        {
            if (summaryStyle == null) summaryStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = false, clipping = TextClipping.Clip };
            if (missingLabelStyle == null)
            {
                var red = ExporterColors.TransferError;
                missingLabelStyle = new GUIStyle(EditorStyles.label);
                missingLabelStyle.normal.textColor = missingLabelStyle.focused.textColor = missingLabelStyle.hover.textColor = red;
                missingLineStyle = new GUIStyle(EditorStyles.miniLabel);
                missingLineStyle.normal.textColor = red;
            }
            var previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 164f;
            try
            {
                var label = new GUIContent(ExporterLocalization.T("作者名"), ExporterLocalization.T("VRMファイルに記録される作者名です。"));
                var rect = EditorGUILayout.GetControlRect();
                // Without an id the label takes the text field's, so clicking it focuses the field as a labelled field does.
                var field = EditorGUI.PrefixLabel(rect, label, markAuthor ? missingLabelStyle : EditorStyles.label);
                author = EditorGUI.TextField(field, author);
            }
            finally { EditorGUIUtility.labelWidth = previousLabelWidth; }
            // The line is always reserved so typing does not move the rows below.
            EditorGUILayout.LabelField(HasAuthor() ? "" : ExporterLocalization.T(ExportAuthor.Required), markAuthor ? missingLineStyle : EditorStyles.miniLabel);
            DrawLicense();
        }

        // The VRM terms alone, folded or open, for a window that has its own author field.
        public void DrawLicense()
        {
            if (summaryStyle == null) summaryStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = false, clipping = TextClipping.Clip };
            var open = EditorGUILayout.Foldout(showTerms, ExporterLocalization.T("VRMの利用条件"), true);
            if (open != showTerms)
            {
                showTerms = open;
                EditorPrefs.SetBool(TermsFoldoutPreference, open);
            }
            if (!showTerms)
            {
                // Folded, the section still says what the VRM will carry.
                var rect = EditorGUILayout.GetControlRect(false, 16f);
                rect.xMin += 14f;
                GUI.Label(rect, AvatarLicenseSettingsUi.Summary(license), summaryStyle);
                return;
            }
            AvatarLicenseSettingsUi.DrawFields(license);
        }

        // Writes what "通常" writes for this avatar when nothing on the expression
        // board is touched: a board is prepared out of sight, as opening "通常"
        // prepares it, and exports with the name, author and license of this
        // window. Only the result list is not shown; it goes to the Console.
        // Returns null when it saved (saved has run) or the user canceled, and the
        // reason when it failed. After a failure the recovery window is open;
        // saving from there writes the same destination and then runs saved.
        public string Export(GameObject avatar, string name, string destination, Action saved) => Export(avatar, name, destination, saved, false);

        // Writes what the expression board for this avatar shows, with the name,
        // author and license of this window. Returns like Export; without that
        // board it returns why and writes nothing.
        public string ExportDetailed(GameObject avatar, string name, string destination, Action saved) => Export(avatar, name, destination, saved, true);

        private string Export(GameObject avatar, string name, string destination, Action saved, bool detailed)
        {
            if (saved == null) throw new ArgumentNullException(nameof(saved));
            var open = detailed ? ExperimentalExpressionCaptureWindow.ForTransfer(avatar) : null;
            if (detailed && open == null) return ExporterLocalization.T(BoardClosed);
            // The window does not start without an author; a retry or
            // another caller stops here before any file or recovery session starts.
            if (!HasAuthor()) return ExporterLocalization.T(ExportAuthor.Required);
            lastMissingShaderCount = 0;
            lastOmittedStageCount = 0;
            lastNotes = Array.Empty<string>();
            lastResult = null;
            var targetAuthor = author;
            var targetSettings = RememberTerms(avatar, targetAuthor);
            if (open != null) return ExportFrom(open, avatar, name, targetAuthor, targetSettings, destination, saved, true);
            ExperimentalExpressionCaptureWindow board;
            try { board = ExperimentalExpressionCaptureWindow.PrepareHidden(avatar); }
            catch (OperationCanceledException) { return null; }
            try { return ExportFrom(board, avatar, name, targetAuthor, targetSettings, destination, saved, false); }
            finally { UnityEngine.Object.DestroyImmediate(board); }
        }

        // "VRMを保存" on the transfer screen: what the transfer would send (detailed: the open board,
        // quick: a board prepared out of sight), saved as the board's own save does, to a file the user picks.
        // saved gets the path and the missing shader count once the file is written. Returns null when
        // it saved or the user canceled, and the reason when it failed.
        public string SaveCopy(GameObject avatar, string name, bool detailed, Action<string, int> saved)
        {
            if (saved == null) throw new ArgumentNullException(nameof(saved));
            if (!HasAuthor()) return ExporterLocalization.T(ExportAuthor.Required);
            var open = detailed ? ExperimentalExpressionCaptureWindow.ForTransfer(avatar) : null;
            if (detailed && open == null) return ExporterLocalization.T(BoardClosed);
            var destination = EditorUtility.SaveFilePanel(ExporterLocalization.T("VRMの保存先"), "",
                ExperimentalExpressionCaptureWindow.SaveFileName(avatar), "vrm");
            if (string.IsNullOrEmpty(destination)) return null;
            var targetAuthor = author;
            var license = RememberTerms(avatar, targetAuthor).License.Copy();
            // The notes go with the file: a transfer that sends it later shows them.
            Action<string, int> SavedFrom(ExperimentalExpressionCaptureWindow from) => (path, missing) =>
            {
                lastNotes = from.LastNotes;
                lastDiagnostics = from.LastDiagnostics;
                saved(path, missing);
            };
            if (open != null) return open.SaveTransferCopy(name, targetAuthor, license, destination, SavedFrom(open));
            ExperimentalExpressionCaptureWindow board;
            try { board = ExperimentalExpressionCaptureWindow.PrepareHidden(avatar); }
            catch (OperationCanceledException) { return null; }
            try { return board.SaveTransferCopy(name, targetAuthor, license, destination, SavedFrom(board)); }
            finally { UnityEngine.Object.DestroyImmediate(board); }
        }

        // The file name "VRMを保存" suggests for this avatar.
        public string SaveFileName(GameObject avatar) => ExperimentalExpressionCaptureWindow.SaveFileName(avatar);

        // The author and VRM terms an export would write now. Equal strings write the same meta.
        public string TermsKey() => author + "\n" + JsonUtility.ToJson(license ?? new AvatarLicenseOptions());

        // A transfer that sends a file saved earlier remembers its name as an exported one does.
        public void RememberTransferName(GameObject avatar, string name) => ExportSettingsStore.SaveTransferName(avatar, name);

        // What a file written now is made of besides its name and terms: the avatar as the recovery window
        // checks it, and the choices the expression boards and the export window save. Taken once the file
        // is written; SourceUnchanged is true while none of them has changed since.
        // The detailed transfer also records the inputs of its open board; the quick one exports from a
        // hidden board that starts from the stores every time.
        public object SourceStamp(GameObject avatar, bool detailed) => avatar == null ? null
            : new WrittenSource(ExportRecoverySourceStamp.Capture(avatar), ExportSettingsStore.Revision, ExpressionPresetStore.Revision,
                avatar, detailed ? BoardInputs(avatar) : null);

        // Empty when no board is open for the avatar: the detailed export then has nothing to write from.
        private static string BoardInputs(GameObject avatar) => ExperimentalExpressionCaptureWindow.ForTransfer(avatar)?.InputsKey() ?? "";

        public bool SourceUnchanged(object stamp, GameObject avatar) => stamp is WrittenSource written && written.Matches(avatar);

        // The cheap part of SourceUnchanged, for a line redrawn several times a second.
        public bool ChoicesUnchanged(object stamp) => stamp is WrittenSource written && written.ChoicesMatch();

        private sealed class WrittenSource
        {
            private readonly ExportRecoverySourceStamp source;
            private readonly int settingsRevision, presetRevision;
            private readonly GameObject avatar;
            // Null for the quick transfer.
            private readonly string boardInputs;

            internal WrittenSource(ExportRecoverySourceStamp source, int settingsRevision, int presetRevision, GameObject avatar, string boardInputs)
            {
                this.source = source;
                this.settingsRevision = settingsRevision;
                this.presetRevision = presetRevision;
                this.avatar = avatar;
                this.boardInputs = boardInputs;
            }

            internal bool ChoicesMatch() => settingsRevision == ExportSettingsStore.Revision && presetRevision == ExpressionPresetStore.Revision &&
                (boardInputs == null || boardInputs == BoardInputs(avatar));
            internal bool Matches(GameObject avatar) => ChoicesMatch() && source.Matches(avatar);
        }

        // The one export of both transfers: the board writes the VRM; a saved
        // transfer remembers its name for the avatar.
        private string ExportFrom(ExperimentalExpressionCaptureWindow board, GameObject avatar, string name, string targetAuthor,
            ExportSettings targetSettings, string destination, Action saved, bool interactive)
        {
            return board.TransferExport(name, targetAuthor, targetSettings.License.Copy(), destination, () =>
            {
                // The board sets the count before it calls back. A plain field:
                // still read when the recovery window saves after the board closed.
                lastMissingShaderCount = board.LastMissingShaderCount;
                lastOmittedStageCount = board.LastOmittedStageCount;
                lastNotes = board.LastNotes;
                lastDiagnostics = board.LastDiagnostics;
                lastResult = board.LastResult;
                ExportSettingsStore.SaveTransferName(avatar, name);
                saved();
            }, interactive);
        }

        // The author and the license edited here are remembered for the next
        // export. Choices saved by the export window since this avatar was
        // selected apply too.
        private ExportSettings RememberTerms(GameObject avatar, string targetAuthor)
        {
            ExportAuthor.Remember(avatar, targetAuthor);
            var targetSettings = ExportSettingsStore.Load(avatar);
            targetSettings.License = (license ?? new AvatarLicenseOptions()).Copy();
            ExportSettingsStore.Save(avatar, targetSettings);
            return targetSettings;
        }

        // The full-body preview beside the quick transfer's form.
        private readonly QuickTransferPreview quickPreview = new QuickTransferPreview();

        public bool DrawQuickPreview(GameObject avatar, Rect rect) => quickPreview.Draw(avatar, rect);

        // 軽量化 of the quick transfer: the avatar's saved level, the one the
        // board shows and saves, so both transfers write the same level.
        private GameObject levelAvatar;
        private int levelRevision = -1;
        private LightweightLevel level;

        // Read again only after a save, like the summary.
        private LightweightLevel Level(GameObject avatar)
        {
            if (avatar == null) return LightweightLevels.Default;
            if (avatar != levelAvatar || levelRevision != ExportSettingsStore.Revision)
            {
                levelAvatar = avatar;
                levelRevision = ExportSettingsStore.Revision;
                level = LightweightChoice.Saved(avatar);
            }
            return level;
        }

        public string LightweightNote(GameObject avatar) =>
            avatar == null ? "" : LightweightChoice.Note(Level(avatar), ExportMeshMerge.Available);

        public void DrawLightweight(GameObject avatar, Rect rect)
        {
            using (new EditorGUI.DisabledScope(avatar == null))
                LightweightChoice.Draw(rect, avatar, Level(avatar), ExportMeshMerge.Available);
        }

        // Cheap: whether the next paint would show another avatar or other exclusions.
        public bool QuickPreviewChanged(GameObject avatar) => quickPreview.Stale(avatar);

        // True while the preview shows the failure line instead of the avatar.
        public bool QuickPreviewFailed() => quickPreview.Error != null;

        public void ReleaseQuickPreview() => quickPreview.Dispose();

        // The preview-first window (IPreviewFirstTransferExport).
        public TransferProblem[] Problems(GameObject avatar)
        {
            // The preview knows what the saved choices leave out.
            quickPreview.Update(avatar);
            return TransferPreflight.Check(avatar, quickPreview.Hides);
        }

        public bool LacksShader(Material material) => material != null && UniVrmOneClickExporter.LacksShader(material);

        public bool MadeForLilToon(Material material) => TransferPreflight.MadeForLilToon(material);

        public void LookAt(TransferPreviewView view, TransferProblem problem) => quickPreview.LookAt(view, problem);

        public void ShowArmsDown(bool on) => quickPreview.ArmsDown = on;

        public string Author { get => author; set => author = value ?? ""; }

        public string[] LightweightLevelNames() => Array.ConvertAll(ExperimentalExpressionCaptureWindow.LightweightLevelNames, ExporterLocalization.T);

        public string[] LightweightLevelNotes()
        {
            var notes = new string[ExperimentalExpressionCaptureWindow.LightweightLevelNames.Length];
            for (var i = 0; i < notes.Length; i++) notes[i] = LightweightChoice.Tooltip((LightweightLevel)i, ExportMeshMerge.Available);
            return notes;
        }

        public int LightweightLevelOf(GameObject avatar) => (int)Level(avatar);

        public void ChooseLightweightLevel(GameObject avatar, int level) => LightweightChoice.Choose(avatar, (LightweightLevel)level);

    }
}
