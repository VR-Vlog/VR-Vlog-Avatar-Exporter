using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.Text;
using VRVlog.LilToonExporter.Compatibility;

namespace VRVlog.LilToonExporter.LanTransfer
{
    // "アプリに転送": opened from the VR Vlog menu, in the menu bar or the Hierarchy context
    // menu of an avatar (ExporterMenu lays both out). The window shows AppTransferPanel, which
    // takes the name and the consent, exports, uploads the encrypted VRM and shows the QR of the
    // vrvlog://import#... link. The quick transfer exports with the remembered settings. The
    // detailed one is the third page of the expression board, which shows the same panel; this
    // window opens for it only when the exporter cannot run, to say why.
    public sealed class AppTransferWindow : EditorWindow, IHasCustomMenu
    {
        internal const string QuickMenu = "アプリに転送（かんたん）｜Send to App (Quick)...", DetailedMenu = "アプリに転送（通常）｜Send to App...";
        internal const string QuickMenuPath = ExporterMenu.Hierarchy + QuickMenu, DetailedMenuPath = ExporterMenu.Hierarchy + DetailedMenu;
        internal const string QuickMenuBarPath = ExporterMenu.MenuBar + QuickMenu, DetailedMenuBarPath = ExporterMenu.MenuBar + DetailedMenu;
        internal const string QuickAssetsPath = ExporterMenu.Assets + QuickMenu, DetailedAssetsPath = ExporterMenu.Assets + DetailedMenu;
        // The quick entry first, then the detailed one, in both menus.
        internal const int QuickMenuPriority = ExporterMenu.HierarchyPriority + ExporterMenu.QuickTransferOrder,
            DetailedMenuPriority = ExporterMenu.HierarchyPriority + ExporterMenu.DetailedTransferOrder;
        internal const int QuickMenuBarPriority = ExporterMenu.MenuBarPriority + ExporterMenu.QuickTransferOrder,
            DetailedMenuBarPriority = ExporterMenu.MenuBarPriority + ExporterMenu.DetailedTransferOrder;
        internal const int QuickAssetsPriority = ExporterMenu.AssetsPriority + ExporterMenu.QuickTransferOrder,
            DetailedAssetsPriority = ExporterMenu.AssetsPriority + ExporterMenu.DetailedTransferOrder;
        // "QRができたら音を鳴らす" on the QR screen, kept for every project on this PC.
        internal const string QrReadySoundPreference = "VRVlog.AppTransfer.QrReadySound";
        internal static bool QrReadySound
        {
            get => EditorPrefs.GetBool(QrReadySoundPreference, AppTransferFlow.QrReadySoundByDefault);
            set => EditorPrefs.SetBool(QrReadySoundPreference, value);
        }

        // The prototype layout of the quick window (AppTransferPanel.PreviewFirst.cs), off until chosen in
        // the window's menu.
        internal const string PreviewFirstPreference = "VRVlog.AppTransfer.PreviewFirst";
        internal static bool PreviewFirst
        {
            get => EditorPrefs.GetBool(PreviewFirstPreference, false);
            set => EditorPrefs.SetBool(PreviewFirstPreference, value);
        }

        internal static void AddPreviewFirstItem(GenericMenu menu) =>
            menu.AddItem(new GUIContent(ExporterLocalization.T(PreviewFirstText.Switch)), PreviewFirst, () =>
            {
                PreviewFirst = !PreviewFirst;
                foreach (var live in AppTransferPanel.Live.ToArray()) { live.Refresh(); live.FitPreviewFirst(); }
            });

        public void AddItemsToMenu(GenericMenu menu) { if (!Panel.Detailed) AddPreviewFirstItem(menu); }

        // The avatar, the name and whether it is detailed survive a domain reload with the window.
        [SerializeField] private AppTransferPanel panel = new AppTransferPanel();

        private AppTransferPanel Panel => panel ?? (panel = new AppTransferPanel());

        [MenuItem(QuickMenuPath, false, QuickMenuPriority)]
        [MenuItem(QuickMenuBarPath, false, QuickMenuBarPriority)]
        [MenuItem(QuickAssetsPath, false, QuickAssetsPriority)]
        private static void OpenFromMenu(MenuCommand command)
        {
            var selected = command.context as GameObject ?? Selection.activeGameObject;
            if (selected != null) Open(selected);
        }

        // Listed only in versions that transfer, and for one avatar root: the one right-clicked
        // in the Hierarchy or the Project window, or in the menu bar the one selected. Otherwise
        // the entry is grey.
        [MenuItem(QuickMenuPath, true)]
        [MenuItem(QuickMenuBarPath, true)]
        [MenuItem(QuickAssetsPath, true)]
        private static bool CanOpenFromMenu() => CloudTransferAvailability.Enabled && ExporterMenu.OneAvatarRootSelected();

        // The detailed transfer starts on the expression board. When the exporter cannot
        // run, this window opens in its detailed form and says why.
        [MenuItem(DetailedMenuPath, false, DetailedMenuPriority)]
        [MenuItem(DetailedMenuBarPath, false, DetailedMenuBarPriority)]
        [MenuItem(DetailedAssetsPath, false, DetailedAssetsPriority)]
        private static void OpenDetailedFromMenu(MenuCommand command)
        {
            var selected = command.context as GameObject ?? Selection.activeGameObject;
            if (selected == null) return;
            if (DependencyDiagnostics.Error(DependencyDiagnostics.Installed()) == null) new AppTransferExport().EditDetails(selected);
            // Without the exporter the detailed window says why, under the item the user chose.
            else OpenDetailed(selected);
        }

        [MenuItem(DetailedMenuPath, true)]
        [MenuItem(DetailedMenuBarPath, true)]
        [MenuItem(DetailedAssetsPath, true)]
        private static bool CanOpenDetailedFromMenu() => CanOpenFromMenu();

        public static void Open(GameObject target) => Open(target, false);

        // The detailed transfer in a window of its own, for the avatar on the expression board.
        public static void OpenDetailed(GameObject target) => Open(target, true);

        private static void Open(GameObject target, bool detailedExport)
        {
            if (!MayOpen(target, detailedExport, same => same ? AppTransferPanel.ConfirmRedoingTransfer() : AppTransferPanel.ConfirmEndingTransfer())) return;
            var window = GetWindow<AppTransferWindow>(false);
            var panel = window.Panel;
            // Back to the same form, the name, consent and terms typed there stay.
            if (target != null && panel.Avatar == target && panel.Detailed == detailedExport && panel.AtForm)
            {
                window.Focus();
                return;
            }
            panel.Detailed = detailedExport;
            panel.Select(target, true);
            window.minSize = panel.FormSize;
            window.Show();
            panel.FitPreviewFirst();
        }

        // Before the window shows the target: a panel uploading or showing its QR, the board's third
        // page too, is stopped when the user goes on. confirm gets whether it is the same avatar
        // ("作り直す") or another one ("変更する"). False when that transfer stays, its window in front.
        internal static bool MayOpen(GameObject target, bool detailedExport, Func<bool, bool> confirm)
        {
            foreach (var running in AppTransferPanel.Live.ToArray())
            {
                if (!running.Transferring) continue;
                // The same quick transfer keeps its QR; only the window comes forward. A switch
                // between quick and detailed leaves that QR out of date, so it asks.
                var same = running.Avatar == target;
                if (same && !detailedExport && !running.Detailed || !confirm(same)) { running.Host?.Focus(); return false; }
                running.StopTransfer();
            }
            return true;
        }

        private void OnEnable()
        {
            Panel.Window = this;
            Panel.Enable();
        }

        // Closing cancels the transfer and deletes the exported copy.
        private void OnDisable() => Panel.Disable();

        private void CreateGUI() => Panel.Build(rootVisualElement);

        // Unity 2022.3's editor text remembers, per character, which fallback font drew it, without the
        // weight: once any editor UI Toolkit panel has drawn a Japanese character in bold, that character
        // comes from the bold Japanese font in normal-weight text too, so a few kana of a line look bold.
        // The panel draws its text from its own font asset instead, made from the OS font the editor
        // uses for Japanese on Windows, so no other text shares its lookup. Korean and the Chinese
        // characters Yu Gothic lacks come from its own fallbacks, made from the OS fonts the editor
        // falls back to: through the editor's fallbacks, bold text in the panel would leak the same way.
        // Elsewhere it keeps the editor's font.
        private const string TextFontName = "VR Vlog App Transfer Text";
        private static readonly string[] TextFallbackFamilies = { "Malgun Gothic", "Microsoft JhengHei" };
        private static FontAsset textFont;
        private static bool textFontTried;

        internal static FontAsset TextFont()
        {
            // Without the font the lookup would log once per window opening; try once per domain.
            if (TextFontIsWhole() || textFontTried || Application.platform != RuntimePlatform.WindowsEditor) return textFont;
            textFont = OsFont(TextFontName, "Yu Gothic UI", "Semilight");
            textFontTried = textFont == null;
            if (textFont != null)
            {
                textFont.fallbackFontAssetTable = TextFallbackFamilies
                    .Select(family => OsFont(TextFontName + " " + family, family, "Regular"))
                    .Where(f => f != null).ToList();
            }
            return textFont;
        }

        private static bool TextFontIsWhole() =>
            textFont != null && IsWhole(textFont)
            && (textFont.fallbackFontAssetTable ?? new List<FontAsset>()).All(f => f != null && IsWhole(f));

        // The font outlives a domain reload; reuse it rather than make one more each time. Opening a
        // scene unloads the assets no scene uses, and the font's material and atlas textures are objects
        // of their own: they carry the font's DontSave so the unload leaves them with the font. A font that
        // lost them anyway, such as one an older version made, is ours to destroy and make again.
        private static FontAsset OsFont(string name, string family, string style)
        {
            var named = Resources.FindObjectsOfTypeAll<FontAsset>().Where(f => f.name == name).ToList();
            var font = named.FirstOrDefault(IsWhole);
            foreach (var broken in named.Where(f => f != font)) UnityEngine.Object.DestroyImmediate(broken);
            if (font == null)
            {
                font = FontAsset.CreateFontAsset(family, style, 90);
                if (font == null) return null;
                font.name = name;
            }
            KeepWithFont(font);
            return font;
        }

        private static bool IsWhole(FontAsset font) =>
            font.material != null && font.atlasTextures != null
            && font.atlasTextures.Take(font.atlasTextureCount).All(t => t != null);

        private static void KeepWithFont(FontAsset font)
        {
            font.hideFlags = HideFlags.DontSave;
            font.material.hideFlags = HideFlags.DontSave;
            foreach (var atlas in font.atlasTextures.Take(font.atlasTextureCount)) atlas.hideFlags = HideFlags.DontSave;
        }

        // The font adds an atlas texture when a new character no longer fits, which happens while the panel
        // draws. Unity 2022.3 leaves the added texture without the font's hideFlags (later versions copy
        // them), so the next scene opening would destroy it. The font announces each added texture
        // through an internal editor callback, the one the editor uses to store it in a font saved as an
        // asset; this passes DontSave on there, for the panel's fonts only. Later versions that copy the
        // flags themselves still raise the callback, so this only repeats what they already did.
        [InitializeOnLoadMethod]
        private static void KeepAddedAtlasTextures()
        {
            var field = typeof(FontAsset).GetField("OnFontAssetTextureChanged", BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(Action<Texture, FontAsset>)) return;
            Action<Texture, FontAsset> keep = (texture, font) =>
            {
                if (texture != null && font != null && font.name.StartsWith(TextFontName, StringComparison.Ordinal))
                    texture.hideFlags = HideFlags.DontSave;
            };
            field.SetValue(null, Delegate.Combine((Delegate)field.GetValue(null), keep));
        }
    }
}
