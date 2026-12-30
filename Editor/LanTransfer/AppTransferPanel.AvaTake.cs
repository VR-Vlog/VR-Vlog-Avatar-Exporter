using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static VRVlog.LilToonExporter.ExporterLocalization;

namespace VRVlog.LilToonExporter.LanTransfer
{
    // "このPCのAvaTakeにも送る" beside "VRMを保存", on the form of the standard transfer only.
    // Sending by QR does not send to AvaTake.
    public sealed partial class AppTransferPanel
    {
        internal const string SendToAvaTakeKey = "VRVlog.LilToonExporter.SendToAvaTake";
        internal const string AvaTakeToggleText = "このPCのAvaTakeにも送る";
        internal const string SaveAndSendText = "VRMを保存して送る";
        internal const string AvaTakeInstallText = "AvaTakeをインストールすると使えます"; // 画面の文言
        internal const string AvaTakeUpdateText = "AvaTakeを更新すると使えます";
        // {0} is the line about the saved file.
        internal const string AvaTakeSendingText = "{0}・AvaTakeに送っています";
        internal const string AvaTakeSentText = "{0}・AvaTakeに送りました";
        internal const string AvaTakeFailedText = "{0}・AvaTakeに送れませんでした: {1}";
        // How often the form looks again, so that installing or updating AvaTake shows without a restart.
        private const double AvaTakeLookSeconds = 2.0;

        // The user's choice, kept for the next Editor. On until it is turned off. Without an AvaTake
        // that can take the file the box shows off, and the choice stays as it was.
        internal static bool SendToAvaTake
        {
            get => EditorPrefs.GetBool(SendToAvaTakeKey, true);
            set => EditorPrefs.SetBool(SendToAvaTakeKey, value);
        }

        [NonSerialized] private VisualElement avaTakeBox, aboveSave;
        [NonSerialized] private Toggle avaTakeToggle;
        [NonSerialized] private AvaTakeInstall avaTake;
        [NonSerialized] private double nextAvaTakeLook;
        // The send of the saved file on screen; null when it was saved without sending.
        [NonSerialized] private AvaTakeSend avaTakeSend;

        private bool OffersAvaTake => avaTakeBox != null && detailed && AtForm;
        // What pressing "VRMを保存" does now.
        private bool SendsToAvaTake => OffersAvaTake && avaTake.State == AvaTakeState.Ready && SendToAvaTake;

        private void BuildAvaTake()
        {
            avaTakeBox = aboveSave = null;
            avaTakeToggle = null;
            if (builtPreviewFirst) return;
            avaTakeToggle = new Toggle { name = "avatake-toggle" };
            avaTakeToggle.RegisterValueChangedCallback(changed =>
            {
                SendToAvaTake = changed.newValue;
                // A window and the board can show the same choice at once.
                foreach (var panel in Live.Where(panel => panel != this && panel.built).ToArray()) panel.RefreshSaveRow();
                RefreshSaveRow();
            });
            avaTakeBox = new VisualElement { name = "avatake" };
            avaTakeBox.AddToClassList("avatake");
            avaTakeBox.Add(avaTakeToggle);
            var actions = saveButton.parent;
            aboveSave = new VisualElement { name = "above-save" };
            aboveSave.AddToClassList("above-save");
            actions.parent.Insert(actions.parent.IndexOf(actions), aboveSave);
            actions.RegisterCallback<GeometryChangedEvent>(_ => PlaceAvaTake());
            avaTakeBox.RegisterCallback<GeometryChangedEvent>(_ => PlaceAvaTake());
            LookForAvaTake();
            AvaTakeLink.ClearLeftovers();
        }

        private void LookForAvaTake()
        {
            avaTake = AvaTakeLink.Locate();
            nextAvaTakeLook = EditorApplication.timeSinceStartup + AvaTakeLookSeconds;
        }

        // Beside "VRMを保存" when the row has room, else on a row of its own above it. The buttons
        // keep their places and widths.
        private void PlaceAvaTake()
        {
            if (avaTakeBox == null) return;
            if (!OffersAvaTake)
            {
                avaTakeBox.RemoveFromHierarchy();
                Show(aboveSave, false);
                return;
            }
            var actions = saveButton.parent;
            var beside = FitsBesideSave(actions, avaTakeBox.layout.width);
            if (!beside && avaTakeBox.parent != aboveSave) aboveSave.Add(avaTakeBox);
            else if (beside && avaTakeBox.parent != actions) actions.Insert(actions.IndexOf(saveButton), avaTakeBox);
            Show(aboveSave, !beside);
        }

        // True until both widths are known.
        private bool FitsBesideSave(VisualElement actions, float box)
        {
            var row = actions.layout.width;
            if (float.IsNaN(row) || float.IsNaN(box)) return true;
            var needed = actions.resolvedStyle.paddingLeft + actions.resolvedStyle.paddingRight + box + 4f;
            foreach (var child in actions.Children())
                if (child != avaTakeBox && !child.ClassListContains("fill") && child.resolvedStyle.display != DisplayStyle.None)
                    needed += child.resolvedStyle.width + child.resolvedStyle.marginLeft + child.resolvedStyle.marginRight;
            return row >= needed;
        }

        private void RefreshAvaTake()
        {
            if (avaTakeBox == null) return;
            PlaceAvaTake();
            var ready = avaTake.State == AvaTakeState.Ready;
            avaTakeToggle.text = T(AvaTakeToggleText);
            avaTakeToggle.SetValueWithoutNotify(ready && SendToAvaTake);
            avaTakeToggle.SetEnabled(ready && Exporter != null && !EditorApplication.isPlayingOrWillChangePlaymode);
            avaTakeBox.tooltip = ready ? "" : T(avaTake.State == AvaTakeState.NotInstalled ? AvaTakeInstallText : AvaTakeUpdateText);
            // A disabled control shows no tooltip: the pointer goes to the box around it instead.
            avaTakeToggle.pickingMode = ready ? PickingMode.Position : PickingMode.Ignore;
            avaTakeToggle.Query().Descendents<VisualElement>().ForEach(part => part.pickingMode = avaTakeToggle.pickingMode);
        }

        // Starts sending the file just saved. The save has succeeded whatever happens here.
        private static AvaTakeSend SendToAvaTakeNow(string path, string name) =>
            AvaTakeSend.Start(path, name, AvaTakeLink.Locate(), EditorApplication.timeSinceStartup);

        // The saved file's line with what became of its send.
        private string WithAvaTake(string saved) =>
            avaTakeSend.Result == AvaTakeResult.Sending ? string.Format(T(AvaTakeSendingText), saved)
            : avaTakeSend.Result == AvaTakeResult.Sent ? string.Format(T(AvaTakeSentText), saved)
            : string.Format(T(AvaTakeFailedText), saved, T(AvaTakeReason(avaTakeSend.Result)));

        private bool AvaTakeFailed => avaTakeSend != null && avaTakeSend.Result != AvaTakeResult.Sending && avaTakeSend.Result != AvaTakeResult.Sent;

        internal static string AvaTakeReason(AvaTakeResult result)
        {
            switch (result)
            {
                case AvaTakeResult.NoResponse: return "AvaTakeから応答がありません";
                case AvaTakeResult.NotStarted: return "AvaTakeを起動できません";
                case AvaTakeResult.NoHandoffFile: return "受け渡し用のファイルを作れません";
                case AvaTakeResult.FolderNotWritable: return "AvaTakeの保存先に書き込めません";
                case AvaTakeResult.UnreadableVrm: return "AvaTakeがVRMを読み込めません";
                default: return "AvaTakeで追加できませんでした";
            }
        }
    }
}
