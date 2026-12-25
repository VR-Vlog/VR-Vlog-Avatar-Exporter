using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VRVlog.LilToonExporter.Compatibility;

namespace VRVlog.LilToonExporter.LanTransfer
{
    // Japanese sources of the preview-first layout. Editor/Locales carries the other languages.
    internal static class PreviewFirstText
    {
        internal const string Switch = "姿を見ながら送る画面（試作）";
        internal const string Change = "変更";
        internal const string NoAvatar = "アバターを選んでください";
        internal const string NoAvatarInScene = "シーンにアバターがありません";
        internal const string Body = "全身";
        internal const string Face = "顔";
        internal const string ShaderMissing = "{0}のシェーダーがありません";
        internal const string ShaderMissingMore = "{0}ほか{1}件のシェーダーがありません";
        internal const string FindOnPage = "{0}の配布ページで必要なシェーダーを確認してください";
        internal const string GetFromPage = "{0}の配布ページでシェーダーのファイルを入手してください";
        internal const string OpenProblem = "警告の詳細へ";
        internal const string NotHumanoid = "人型（Humanoid）の設定がないため送れません";
        internal const string NotHumanoidFix = "モデルのRigをHumanoidに変更";
        internal const string OpenModel = "モデルを開く";
        internal const string Object = "オブジェクト";
        internal const string Material = "マテリアル";
        internal const string ShaderName = "シェーダー";
        internal const string LilToonBased = "lilToon系";
        internal const string Unknown = "不明";
        internal const string LeaveAsIs = "直さず転送画面へ";
        internal const string ToFix = "シェーダーの追加へ";
        internal const string BackToProblem = "警告に戻る";
        internal const string CopyMissing = "不足情報をコピー";
        internal const string Copied = "コピーしました";
        internal const string OpenFile = "入手したファイルを開く...";
        internal const string Loaded = "シェーダーを読み込みました";
        internal const string Recheck = "再確認して転送画面へ";
        internal const string Destination = "出力先";
        internal const string ToFile = "VRMファイル";
        internal const string Author = "作者名";
        internal const string Required = "必須";
        internal const string Details = "詳細設定";
        internal const string Expressions = "表情";
        internal const string Gaze = "視線";
        internal const string Items = "衣装・小物";
        internal const string Images = "画像";
        internal const string Poses = "ポーズ";
        internal const string Excluded = "除外 {0}";
        internal const string CloudNote = "暗号化したVRMをクラウドに一時保存します";
        internal const string Create = "アップロードしてQR作成";
        internal const string Stop = "中止";
        internal const string Deadline = "QR期限まで {0}:{1:00}";
        internal const string FileSize = "ファイルサイズ";
        internal const string ExportDetails = "書き出しの詳細";
        internal const string Diagnostics = "診断情報";
        internal const string BackToEdit = "編集に戻る";
        internal const string Other = "その他";

        internal static readonly string[] All =
        {
            Switch, Change, NoAvatar, NoAvatarInScene, Body, Face, ShaderMissing, ShaderMissingMore, FindOnPage, GetFromPage, OpenProblem,
            NotHumanoid, NotHumanoidFix, OpenModel, Object, Material, ShaderName, LilToonBased, Unknown, LeaveAsIs, ToFix, BackToProblem, CopyMissing,
            Copied, OpenFile, Loaded, Recheck, Destination, ToFile, Author, Required, Details, Expressions, Gaze, Items, Images, Poses,
            Excluded, CloudNote, Create, Stop, Deadline, FileSize, ExportDetails, Diagnostics, BackToEdit, Other
        };
    }

    // A prototype layout of the quick window: the avatar as it will be sent at the left, the settings at
    // the right, and what is wrong with it named under the preview before anything is exported.
    // Only the layout differs. The export, the upload and the QR are the same code as the current
    // window's, so the VRM is too. Off until chosen in the window's menu (AppTransferWindow.PreviewFirst).
    public sealed partial class AppTransferPanel
    {
        private const string PreviewFirstLayoutGuid = "2b454c545ad395142beeb4612e96dd69", PreviewFirstStyleGuid = "07360d53ec6c7384cbe17106d6a22985";
        private static readonly Vector2 PreviewFirstSize = new Vector2(880f, 640f), PreviewFirstMinimumSize = new Vector2(420f, 480f);
        private const double ProblemInterval = 0.5;

        internal enum PreviewFirstPage { Form, Problem, Fix }

        // Kept through the script reload that importing a shader package causes.
        [SerializeField] private PreviewFirstPage page;
        [SerializeField] private string draftAuthor = "";
        [SerializeField] private bool toFile, faceView;
        [SerializeField] private Renderer problemRenderer;
        [SerializeField] private Material problemMaterial;
        [SerializeField] private string problemName = "";
        [SerializeField] private bool problemForLilToon;

        // The layout on screen; the wanted one is PreviewFirst.
        [NonSerialized] private bool builtPreviewFirst;
        [NonSerialized] private StyleSheet addedSheet;
        [NonSerialized] private TransferProblem[] problems = Array.Empty<TransferProblem>();
        [NonSerialized] private double nextProblemCheck;
        [NonSerialized] private long sentSize;
        [NonSerialized] private string detailsBuiltFor;
        [NonSerialized] private bool doneShown;
        [NonSerialized] private VisualElement views, alert, problemPage, problemNotice, fixedRow, facts, cloudFields, donePage, levels;
        [NonSerialized] private Label avatarName2, part, alertTitle, alertBody, problemTitle, problemBody, fixedText, destinationLabel, authorLabel, requiredLabel, cloudNote, deadline, doneTitle;
        [NonSerialized] private Button changeButton, moreButton, bodyButton, faceButton, fitButton, alertOpen, secondaryButton, thirdButton, primaryButton, stopButton;
        [NonSerialized] private DropdownField destination;
        [NonSerialized] private Image avatarIcon;
        [NonSerialized] private VisualElement underQr, cover, saveRow;
        [NonSerialized] private TextField authorField;
        [NonSerialized] private Foldout details;
        [NonSerialized] private ScrollView doneScroll;

        private bool PreviewFirst => Window != null && !detailed && AppTransferWindow.PreviewFirst;
        private IPreviewFirstTransferExport Entry => Exporter as IPreviewFirstTransferExport;
        // Nothing can be exported from this avatar; unlike a missing shader it stops the transfer.
        private bool Blocked => problems.Any(problem => problem.Kind == TransferProblemKind.NotHumanoid);

        private void BuildPreviewFirst()
        {
            var warn = EditorGUIUtility.IconContent("console.warnicon").image;
            Image Icon(string name, Texture image)
            {
                var icon = root.Q<Image>(name);
                icon.image = image;
                icon.scaleMode = ScaleMode.ScaleToFit;
                return icon;
            }
            avatarIcon = root.Q<Image>("pf-avatar-icon");
            avatarIcon.scaleMode = ScaleMode.ScaleToFit;
            Icon("pf-alert-icon", warn);
            Icon("pf-problem-icon", warn);
            Icon("pf-fixed-icon", EditorGUIUtility.IconContent("TestPassed").image);
            Icon("pf-done-icon", EditorGUIUtility.IconContent("TestPassed").image);
            avatarName2 = root.Q<Label>("pf-avatar");
            changeButton = root.Q<Button>("pf-change");
            moreButton = root.Q<Button>("pf-more");
            views = root.Q("pf-views");
            bodyButton = root.Q<Button>("pf-body");
            faceButton = root.Q<Button>("pf-face");
            part = root.Q<Label>("pf-part");
            fitButton = root.Q<Button>("pf-fit");
            fitButton.Add(new FitGlyph());
            alert = root.Q("pf-alert");
            alertTitle = root.Q<Label>("pf-alert-title");
            alertBody = root.Q<Label>("pf-alert-body");
            alertOpen = root.Q<Button>("pf-alert-open");
            problemPage = root.Q("pf-problem");
            problemNotice = root.Q("pf-problem-box");
            problemTitle = root.Q<Label>("pf-problem-title");
            problemBody = root.Q<Label>("pf-problem-body");
            fixedRow = root.Q("pf-fixed");
            fixedText = root.Q<Label>("pf-fixed-text");
            facts = root.Q("pf-facts");
            destinationLabel = root.Q<Label>("pf-destination-label");
            destination = root.Q<DropdownField>("pf-destination");
            authorLabel = root.Q<Label>("pf-author-label");
            requiredLabel = root.Q<Label>("pf-required");
            authorField = root.Q<TextField>("pf-author");
            levels = root.Q("pf-levels");
            details = root.Q<Foldout>("pf-details");
            cloudFields = root.Q("pf-cloud");
            cloudNote = root.Q<Label>("pf-cloud-note");
            deadline = root.Q<Label>("pf-deadline");
            underQr = root.Q("pf-under-qr");
            cover = root.Q("pf-cover");
            saveRow = root.Q("save-row");
            donePage = root.Q("pf-done");
            doneTitle = root.Q<Label>("pf-done-title");
            doneScroll = root.Q<ScrollView>("pf-done-scroll");
            secondaryButton = root.Q<Button>("pf-secondary");
            thirdButton = root.Q<Button>("pf-third");
            primaryButton = root.Q<Button>("pf-primary");
            stopButton = root.Q<Button>("pf-stop");
            detailsBuiltFor = null;
            doneShown = false;

            termsView.onGUIHandler = DrawLicenseOnly;
            changeButton.clicked += ShowAvatars;
            moreButton.clicked += () =>
            {
                var menu = new GenericMenu();
                AppTransferWindow.AddPreviewFirstItem(menu);
                menu.DropDown(moreButton.worldBound);
            };
            bodyButton.clicked += () => View(false);
            faceButton.clicked += () => View(true);
            fitButton.clicked += LookAgain;
            alertOpen.clicked += OpenProblem;
            authorField.RegisterValueChangedCallback(changed =>
            {
                draftAuthor = changed.newValue ?? "";
                if (Entry != null) Entry.Author = draftAuthor;
                Refresh();
            });
            destination.RegisterValueChangedCallback(_ => { toFile = destination.index == 1; Refresh(); });
            details.value = false;
            details.RegisterValueChangedCallback(changed => { if (changed.target == details) Refresh(); });
            secondaryButton.clicked += Secondary;
            thirdButton.clicked += Third;
            primaryButton.clicked += Primary;
            stopButton.clicked += StopTransfer;
            // The saved draft outlives a script reload; the exporter only remembers an author it has exported.
            if (Entry != null && !Exporter.HasAuthor() && draftAuthor.Length > 0) Entry.Author = draftAuthor;
            LookAgain();
        }

        // Another avatar starts on the settings again.
        private void SelectPreviewFirst()
        {
            page = PreviewFirstPage.Form;
            problemRenderer = null;
            problemMaterial = null;
            faceView = false;
            problems = Array.Empty<TransferProblem>();
            nextProblemCheck = 0;
            if (builtPreviewFirst) LookAgain();
        }

        // Opens wide enough for both columns; the user can still make it narrow or dock it.
        internal void FitPreviewFirst()
        {
            if (!builtPreviewFirst || Window.docked) return;
            var rect = Window.position;
            Window.position = new Rect(rect.x, rect.y, Mathf.Max(rect.width, PreviewFirstSize.x), Mathf.Max(rect.height, PreviewFirstSize.y));
        }

        private void PlacePreviewFirst()
        {
            var narrow = columns.contentRect.width < FormColumnWidth + PreviewMinimumWidth;
            columns.EnableInClassList("pf-narrow", narrow);
            mainColumn.style.width = narrow ? new StyleLength(StyleKeyword.Null) : 420f;
            // Always there when narrow, so the fields end where the rows below them do.
            root.Q<ScrollView>("form-scroll").verticalScrollerVisibility = narrow ? ScrollerVisibility.AlwaysVisible : ScrollerVisibility.Auto;
        }

        private void CheckProblems()
        {
            if (!builtPreviewFirst || Entry == null || AtForm == false) return;
            var time = EditorApplication.timeSinceStartup;
            if (time < nextProblemCheck) return;
            nextProblemCheck = time + ProblemInterval;
            var found = Entry.Problems(avatar);
            var same = found.Length == problems.Length && found.Zip(problems, (a, b) => a.Same(b)).All(equal => equal);
            problems = found;
            if (!same) previewView.MarkDirtyRepaint();
        }

        private TransferProblem Shown => new TransferProblem { Kind = TransferProblemKind.MissingShader, Renderer = problemRenderer, Material = problemMaterial, Name = problemName };
        private bool ShownIsFixed => Entry != null && problemMaterial != null && !Entry.LacksShader(problemMaterial);
        // Deleted, hidden or left out of the export while its page was open: nothing is left to fix there.
        private bool ShownIsGone => problemMaterial == null || problemRenderer == null || !ShownIsFixed && !problems.Any(problem => problem.Same(Shown));
        private string ShownShader => T(problemForLilToon ? PreviewFirstText.LilToonBased : PreviewFirstText.Unknown);

        private void OpenProblem()
        {
            var blocking = problems.FirstOrDefault(problem => problem.Kind == TransferProblemKind.NotHumanoid);
            if (blocking != null) { OpenModel(); return; }
            var first = problems.FirstOrDefault(problem => problem.Kind == TransferProblemKind.MissingShader);
            if (first == null) return;
            problemRenderer = first.Renderer;
            problemMaterial = first.Material;
            problemName = first.Name;
            problemForLilToon = Entry.MadeForLilToon(problemMaterial);
            Turn(PreviewFirstPage.Problem);
        }

        private void Turn(PreviewFirstPage next)
        {
            page = next;
            // The Inspector shows the material that lacks its shader, the Project window where it is.
            if (next == PreviewFirstPage.Fix && problemMaterial != null)
            {
                Selection.activeObject = problemMaterial;
                EditorGUIUtility.PingObject(problemMaterial);
            }
            nextProblemCheck = 0;
            LookAgain();
            Refresh();
        }

        // The model whose Rig decides whether the avatar is a humanoid.
        private void OpenModel()
        {
            var animator = avatar != null ? avatar.GetComponent<Animator>() : null;
            var asset = animator != null && animator.avatar != null ? AssetDatabase.GetAssetPath(animator.avatar) : null;
            if (string.IsNullOrEmpty(asset) && avatar != null)
                asset = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(skin => AssetDatabase.GetAssetPath(skin.sharedMesh))
                    .FirstOrDefault(path => AssetImporter.GetAtPath(path) is ModelImporter);
            var model = string.IsNullOrEmpty(asset) ? null : AssetDatabase.LoadMainAssetAtPath(asset);
            if (model == null) model = avatar;
            Selection.activeObject = model;
            EditorGUIUtility.PingObject(model);
        }

        private void View(bool face) { faceView = face; LookAgain(); Refresh(); }

        private void LookAgain()
        {
            var onProblem = page != PreviewFirstPage.Form;
            Entry?.LookAt(onProblem ? TransferPreviewView.Problem : faceView ? TransferPreviewView.Face : TransferPreviewView.Body, onProblem ? Shown : null);
            previewView.MarkDirtyRepaint();
        }

        // The avatars of the open scenes.
        private void ShowAvatars()
        {
            var menu = new GenericMenu();
            var found = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Select(animator => animator.gameObject).Where(ExporterMenu.IsAvatarRoot).OrderBy(item => item.name, StringComparer.CurrentCulture).ToArray();
            // "/" would make a submenu.
            foreach (var item in found)
                menu.AddItem(new GUIContent(item.name.Replace('/', '∕')), item == avatar, () => { if (item != null && item != avatar) Select(item, true); });
            if (found.Length == 0) menu.AddDisabledItem(new GUIContent(T(PreviewFirstText.NoAvatarInScene)));
            menu.DropDown(changeButton.worldBound);
        }

        private void DrawLicenseOnly()
        {
            var entry = Entry;
            if (entry == null) return;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode)) entry.DrawLicense();
            if (EditorGUI.EndChangeCheck()) root.schedule.Execute(Refresh);
        }

        // The buttons of the row at the bottom, by what is on screen.
        private void Secondary()
        {
            if (!AtForm) { StopTransfer(); return; }
            Turn(page == PreviewFirstPage.Fix ? PreviewFirstPage.Problem : PreviewFirstPage.Form);
        }

        private void Third()
        {
            if (AtForm)
            {
                EditorGUIUtility.systemCopyBuffer = MissingText();
                thirdButton.text = T(PreviewFirstText.Copied);
                thirdButton.schedule.Execute(Refresh).ExecuteLater(1500);
                return;
            }
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(T(AppTransferText.TransferAgain)), false, Retry);
            if (CanSaveCopy) menu.AddItem(new GUIContent(T(SaveCopyText)), false, SaveCopy);
            else menu.AddDisabledItem(new GUIContent(T(SaveCopyText)));
            menu.DropDown(thirdButton.worldBound);
        }

        private void Primary()
        {
            if (ShownIsFixed) { Turn(PreviewFirstPage.Form); return; }
            if (page == PreviewFirstPage.Problem) { Turn(PreviewFirstPage.Fix); return; }
            var file = EditorUtility.OpenFilePanel(T(PreviewFirstText.OpenFile), "", "unitypackage");
            // Unity's own dialog lists what the package adds before anything is written.
            if (!string.IsNullOrEmpty(file)) AssetDatabase.ImportPackage(file, true);
        }

        // What to look for, for a question to the shop. A missing shader leaves only its GUID.
        private string MissingText()
        {
            var path = problemMaterial != null ? AssetDatabase.GetAssetPath(problemMaterial) : "";
            var guid = "";
            if (path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    // A package's files are not under the project folder.
                    var match = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(FileUtil.GetPhysicalPath(path)), @"m_Shader:\s*\{[^}]*guid:\s*([0-9a-f]{32})");
                    if (match.Success) guid = match.Groups[1].Value;
                }
                catch (Exception exception) when (exception is System.IO.IOException || exception is UnauthorizedAccessException) { Debug.LogException(exception); }
            }
            return string.Join("\n", new[]
            {
                T(PreviewFirstText.Object) + ": " + problemName,
                T(PreviewFirstText.Material) + ": " + (problemMaterial != null ? problemMaterial.name : ""),
                T(PreviewFirstText.ShaderName) + ": " + ShownShader,
                "Shader GUID: " + (guid.Length > 0 ? guid : T(PreviewFirstText.Unknown)),
                "Unity: " + Application.unityVersion
            });
        }

        private void RefreshPreviewFirst(AppTransferView view)
        {
            if (!builtPreviewFirst) return;
            CheckProblems();
            var entry = Entry;
            var atForm = view == AppTransferView.Form;
            if (atForm && page != PreviewFirstPage.Form && (entry == null || ShownIsGone)) { page = PreviewFirstPage.Form; LookAgain(); }
            var onForm = atForm && page == PreviewFirstPage.Form;
            var onProblem = atForm && !onForm;
            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            var completed = view == AppTransferView.Completed;

            avatarName2.text = avatar != null ? avatar.name : T(PreviewFirstText.NoAvatar);
            // As in the Hierarchy: a prefab's cube is blue.
            avatarIcon.image = avatar != null ? AssetPreview.GetMiniThumbnail(avatar) : EditorGUIUtility.IconContent("GameObject Icon").image;
            changeButton.text = T(PreviewFirstText.Change);
            changeButton.SetEnabled(onForm && !playing);
            Show(views, !onProblem);
            views.SetEnabled(onForm);
            bodyButton.text = T(PreviewFirstText.Body);
            faceButton.text = T(PreviewFirstText.Face);
            bodyButton.EnableInClassList("pf-segment--on", !faceView);
            faceButton.EnableInClassList("pf-segment--on", faceView);
            Show(part, onProblem);
            part.text = problemName;
            fitButton.tooltip = onProblem ? problemName : T(faceView ? PreviewFirstText.Face : PreviewFirstText.Body);

            RefreshAlert(onForm);
            Show(form, onForm);
            Show(problemPage, onProblem);
            if (onForm) RefreshSettings(entry, playing);
            if (onProblem) RefreshProblem();

            // The transfer: the notice, the QR and its deadline, then the result.
            if (flow.UploadSize > 0) sentSize = flow.UploadSize;
            Show(donePage, completed);
            transferScroll.style.display = completed ? DisplayStyle.None : DisplayStyle.Flex;
            var showQr = view == AppTransferView.Waiting && qrTexture != null;
            var waiting = view == AppTransferView.Waiting;
            slot.EnableInClassList("slot--qr", showQr);
            // Their places are kept from the start, so the area above them never changes size.
            Show(cover, waiting && !showQr);
            Show(hideQrButton, true);
            Reserve(hideQrButton, showQr);
            hideQrButton.text = T(AppTransferText.HideQr);
            Show(warningRow, AppTransferFlow.ShowsDoNotShare(view));
            Reserve(scanCaption, showQr);
            underQr.style.width = SlotSide;
            deadline.text = waiting && flow.StatusUnknown ? T(AppTransferText.StatusUnknown) : waiting ? string.Format(T(PreviewFirstText.Deadline), flow.Remaining / 60, flow.Remaining % 60) : "";
            if (completed != doneShown)
            {
                doneShown = completed;
                if (completed) BuildPreviewFirstDone();
            }

            var ended = !atForm && !Transferring && view != AppTransferView.Exporting;
            Show(secondaryButton, onProblem && !ShownIsFixed || ended);
            secondaryButton.text = T(ended ? PreviewFirstText.BackToEdit : page == PreviewFirstPage.Fix ? PreviewFirstText.BackToProblem : PreviewFirstText.LeaveAsIs);
            Show(thirdButton, onProblem && page == PreviewFirstPage.Fix && !ShownIsFixed || completed);
            if (completed) thirdButton.text = T(PreviewFirstText.Other) + " ▾";
            else if (thirdButton.text != T(PreviewFirstText.Copied) || !onProblem) thirdButton.text = T(PreviewFirstText.CopyMissing);
            Show(primaryButton, onProblem);
            primaryButton.text = T(ShownIsFixed ? PreviewFirstText.Recheck : page == PreviewFirstPage.Problem ? PreviewFirstText.ToFix : PreviewFirstText.OpenFile);
            Show(stopButton, Transferring);
            stopButton.text = T(PreviewFirstText.Stop);
            Show(saveRow, !string.IsNullOrEmpty(saveResult.text));
            Show(createButton, onForm && !toFile);
            createButton.text = T(PreviewFirstText.Create);
            Show(saveButton, onForm && toFile || Transferring);
            saveButton.EnableInClassList("primary", onForm);
            saveButton.EnableInClassList("pf-primary", onForm);
            saveButton.style.marginLeft = onForm ? new StyleLength(StyleKeyword.Auto) : 0f;
            Show(closeButton, ended);
            closeButton.EnableInClassList("primary", completed);
            // The current window greys nothing and marks what is missing once pressed; here the row says 必須.
            createButton.SetEnabled(!playing && entry != null && !Blocked && Reason() == null);
            if (Blocked) saveButton.SetEnabled(false);
        }

        private void RefreshAlert(bool onForm)
        {
            var missing = problems.Where(problem => problem.Kind == TransferProblemKind.MissingShader).ToArray();
            Show(alert, onForm && problems.Length > 0);
            if (!onForm) return;
            if (Blocked)
            {
                alertTitle.text = T(PreviewFirstText.NotHumanoid);
                alertBody.text = T(PreviewFirstText.NotHumanoidFix);
                alertOpen.text = T(PreviewFirstText.OpenModel);
            }
            else if (missing.Length > 0)
            {
                var name = missing[0].Name;
                alertTitle.text = missing.Length == 1 ? string.Format(T(PreviewFirstText.ShaderMissing), name) : string.Format(T(PreviewFirstText.ShaderMissingMore), name, missing.Length - 1);
                alertBody.text = string.Format(T(PreviewFirstText.FindOnPage), name);
                alertOpen.text = T(PreviewFirstText.OpenProblem);
            }
        }

        private void RefreshSettings(IPreviewFirstTransferExport entry, bool playing)
        {
            // The create button stays grey, so a name the app cannot take says why.
            var wrongName = avatar != null && (MarkedInputs(true) & RequiredInput.Name) != 0;
            Show(nameHint, wrongName);
            if (wrongName) nameHint.text = T(Reason());
            nameHint.EnableInClassList("missing", wrongName);
            destinationLabel.text = T(PreviewFirstText.Destination);
            var choices = new List<string> { "VR Vlog", T(PreviewFirstText.ToFile) };
            if (destination.choices == null || !destination.choices.SequenceEqual(choices)) destination.choices = choices;
            destination.SetValueWithoutNotify(choices[toFile ? 1 : 0]);
            authorLabel.text = T(PreviewFirstText.Author);
            requiredLabel.text = T(PreviewFirstText.Required);
            if (entry != null && authorField.value != entry.Author) authorField.SetValueWithoutNotify(entry.Author);
            if (entry != null) draftAuthor = entry.Author;

            soundToggle.text = T(AppTransferText.QrReadySound);
            soundToggle.SetValueWithoutNotify(AppTransferWindow.QrReadySound);
            Show(soundToggle, !toFile);
            Show(consentFields, !toFile);
            cloudNote.text = T(PreviewFirstText.CloudNote);
            // The one consent sentence, with its last part as the link to the terms.
            var link = AppTransferFlow.ConsentText.IndexOf('（');
            consentText.text = AppTransferFlow.ConsentText.Substring(0, link);
            readTerms.text = AppTransferFlow.ConsentText.Substring(link);

            var names = entry?.LightweightLevelNames() ?? Array.Empty<string>();
            if (levels.childCount != names.Length)
            {
                levels.Clear();
                for (var i = 0; i < names.Length; i++)
                {
                    var level = i;
                    var button = new Button(() => { Entry?.ChooseLightweightLevel(avatar, level); Refresh(); });
                    button.AddToClassList("pf-segment");
                    if (i == 0) button.AddToClassList("pf-segment--first");
                    if (i == names.Length - 1) button.AddToClassList("pf-segment--last");
                    levels.Add(button);
                }
            }
            var notes = entry?.LightweightLevelNotes();
            for (var i = 0; i < names.Length; i++)
            {
                var button = (Button)levels[i];
                button.text = names[i];
                button.tooltip = notes[i];
                button.EnableInClassList("pf-segment--on", entry.LightweightLevelOf(avatar) == i);
            }
            levels.SetEnabled(avatar != null);

            details.text = T(PreviewFirstText.Details);
            details.SetEnabled(avatar != null);
            var excluded = string.Format(T(PreviewFirstText.Excluded), entry?.ExcludedCount(avatar) ?? 0);
            if (detailsBuiltFor == excluded) return;
            detailsBuiltFor = excluded;
            details.Clear();
            // The expression board has all of them.
            foreach (var name in new[] { PreviewFirstText.Expressions, PreviewFirstText.Gaze, PreviewFirstText.Items, PreviewFirstText.Images, PreviewFirstText.Poses })
            {
                var row = new VisualElement();
                row.AddToClassList("pf-detail");
                row.Add(Text(T(name)));
                row.Add(Fill());
                if (name == PreviewFirstText.Items) row.Add(Text(excluded, "grey"));
                row.Add(Text("›", "grey", "pf-chevron"));
                row.RegisterCallback<ClickEvent>(_ => EditDetails());
                details.Add(row);
            }
        }

        private void RefreshProblem()
        {
            var done = ShownIsFixed;
            var name = problemName;
            Show(problemNotice, !done);
            Show(fixedRow, done);
            fixedText.text = T(PreviewFirstText.Loaded);
            problemTitle.text = string.Format(T(page == PreviewFirstPage.Fix ? PreviewFirstText.GetFromPage : PreviewFirstText.ShaderMissing), name);
            problemBody.text = page == PreviewFirstPage.Fix ? "" : string.Format(T(PreviewFirstText.FindOnPage), name);
            Show(problemBody, problemBody.text.Length > 0);
            var key = page + "|" + done + "|" + problemMaterial.GetInstanceID() + "|" + T(PreviewFirstText.Object);
            if (facts.userData as string == key) return;
            facts.userData = key;
            facts.Clear();
            Fact(PreviewFirstText.Object, name, problemRenderer.gameObject);
            Fact(PreviewFirstText.Material, problemMaterial.name, problemMaterial);
            if (page == PreviewFirstPage.Fix && !done) Fact(PreviewFirstText.ShaderName, ShownShader, null);
        }

        // A name and its value; a value in the project or the scene is shown there on a click.
        private void Fact(string label, string value, UnityEngine.Object target)
        {
            var row = new VisualElement();
            row.AddToClassList("pf-fact");
            row.Add(Text(T(label)));
            row.Add(Fill());
            var shown = new VisualElement();
            shown.AddToClassList("pf-fact-value");
            if (target != null)
            {
                var icon = new Image { image = EditorGUIUtility.ObjectContent(null, target.GetType()).image, scaleMode = ScaleMode.ScaleToFit };
                icon.AddToClassList("pf-icon");
                shown.Add(icon);
                shown.RegisterCallback<ClickEvent>(_ => { if (target != null) EditorGUIUtility.PingObject(target); });
            }
            var text = Text(value);
            text.tooltip = value;
            shown.Add(text);
            row.Add(shown);
            facts.Add(row);
        }

        private void BuildPreviewFirstDone()
        {
            doneTitle.text = T(AppTransferText.Completed);
            doneScroll.Clear();
            var size = new VisualElement();
            size.AddToClassList("pf-size");
            size.Add(Text(T(PreviewFirstText.FileSize), "grey"));
            size.Add(Text(EditorUtility.FormatBytes(sentSize), "bold"));
            doneScroll.Add(size);
            if (missingShaders > 0)
            {
                var box = new HelpBox(string.Format(T(MissingShadersText), missingShaders), HelpBoxMessageType.Warning);
                box.AddToClassList("box");
                doneScroll.Add(box);
            }
            if (exportNotes.NoteCount > 0 || exportNotes.Records.Count > 0 || exportNotes.HasConversion)
            {
                var notes = new Foldout { text = T(PreviewFirstText.ExportDetails), value = false };
                AddNotes(notes.contentContainer);
                doneScroll.Add(notes);
            }
            var diagnostics = exportNotes.Diagnostics;
            if (diagnostics == null) return;
            var fold = new Foldout { text = T(PreviewFirstText.Diagnostics), value = false };
            var copy = new Button { text = T(AppTransferText.CopyDiagnostics), tooltip = T(AppTransferText.DiagnosticsHint) };
            copy.style.alignSelf = Align.FlexStart;
            copy.clicked += () => { EditorGUIUtility.systemCopyBuffer = diagnostics(); copy.text = T(AppTransferText.DiagnosticsCopied); };
            fold.Add(copy);
            doneScroll.Add(fold);
        }

        private static Label Text(string text, params string[] classes)
        {
            var label = new Label(text);
            label.AddToClassList("t");
            foreach (var name in classes) label.AddToClassList(name);
            return label;
        }

        private static VisualElement Fill()
        {
            var fill = new VisualElement();
            fill.AddToClassList("fill");
            return fill;
        }

        // Four corners: the whole avatar in view again.
        private sealed class FitGlyph : VisualElement
        {
            public FitGlyph()
            {
                pickingMode = PickingMode.Ignore;
                style.flexGrow = 1;
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext context)
            {
                var r = contentRect;
                if (r.width <= 0f || r.height <= 0f) return;
                var p = context.painter2D;
                p.strokeColor = resolvedStyle.color;
                p.lineWidth = 1.3f;
                var arm = r.width * 0.3f;
                foreach (var (corner, x, y) in new[] { (new Vector2(r.xMin, r.yMin), 1f, 1f), (new Vector2(r.xMax, r.yMin), -1f, 1f), (new Vector2(r.xMin, r.yMax), 1f, -1f), (new Vector2(r.xMax, r.yMax), -1f, -1f) })
                {
                    p.BeginPath();
                    p.MoveTo(corner + new Vector2(x * arm, y * 0.6f));
                    p.LineTo(corner + new Vector2(x * 0.6f, y * 0.6f));
                    p.LineTo(corner + new Vector2(x * 0.6f, y * arm));
                    p.Stroke();
                }
            }
        }
    }
}
