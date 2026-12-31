using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // The parts of the exporter's IMGUI windows: text styles, button sizes, the filled main button, the
    // padding of a page and the "…" cut of a long text. A window takes its parts from here instead of
    // building a GUIStyle or writing a size of its own, so a window added later looks like the rest, and
    // a change is made once. The colours are ExporterColors. Documentation~/UiTemplate.md lists the parts
    // and where they are used; Tools/check-ui-template.py finds what a window still writes itself.
    // Only the exporter's own looks are here: the parts of Unity's standard Editor look (fields, toggles,
    // foldouts, scroll views) stay EditorGUILayout's.
    public static class ExporterUi
    {
        // The padding of a page under the header, on every side.
        public const float PageX = 16f, PageY = 12f;
        // Heights of a button: in a list or a toolbar, the usual button of a window, and the one a window is for.
        public const float CompactHeight = 24f, ActionHeight = 28f, PrimaryHeight = 32f;

        public enum ButtonSize { Compact, Action, Primary }

        public static float Height(ButtonSize size) =>
            size == ButtonSize.Primary ? PrimaryHeight : size == ButtonSize.Action ? ActionHeight : CompactHeight;

        // The window's title line and the heading of a group in a list.
        public static GUIStyle Title { get { Ensure(); return title; } }
        public static GUIStyle Section { get { Ensure(); return section; } }
        // One line of text; it is cut at the edge, so a long name does not push the rows below it.
        public static GUIStyle Body { get { Ensure(); return body; } }
        public static GUIStyle Wrapped { get { Ensure(); return wrapped; } }
        public static GUIStyle Right { get { Ensure(); return right; } }
        public static GUIStyle Center { get { Ensure(); return center; } }
        public static GUIStyle Muted { get { Ensure(); return muted; } }
        public static GUIStyle MutedRight { get { Ensure(); return mutedRight; } }
        // The small line under a control: what it does, what is wrong with it.
        public static GUIStyle Caption { get { Ensure(); return caption; } }
        public static GUIStyle CaptionMuted { get { Ensure(); return captionMuted; } }
        public static GUIStyle CaptionMutedCenter { get { Ensure(); return captionMutedCenter; } }
        // The large heading of a short window, the box that groups a few lines, and a link that opens a page.
        public static GUIStyle Heading { get { Ensure(); return heading; } }
        public static GUIStyle Card { get { Ensure(); return card; } }
        public static GUIStyle Link { get { Ensure(); return link; } }
        public static GUIStyle Page { get { Ensure(); return page; } }
        // The filled blue button: the step that moves on, the one that confirms.
        public static GUIStyle AccentButton { get { Ensure(); return accentButton; } }
        // The usual button for a rect a window places itself: no margin, no fixed height.
        public static GUIStyle BandButton { get { Ensure(); return bandButton; } }

        // The padded column a window lays its page out in: `using (ExporterUi.PageScope()) { ... }`.
        public static EditorGUILayout.VerticalScope PageScope() => new EditorGUILayout.VerticalScope(Page);

        // basis in a colour, in every state (a link or a button changes its text colour on hover otherwise).
        // The same basis and colour give the same style, so a list can ask for it on every row.
        public static GUIStyle Tint(GUIStyle basis, Color color)
        {
            Ensure();
            if (tinted.TryGetValue((basis, color), out var style)) return style;
            style = new GUIStyle(basis);
            style.normal.textColor = style.hover.textColor = style.active.textColor = style.focused.textColor = color;
            if (tinted.Count > 256) tinted.Clear();
            return tinted[(basis, color)] = style;
        }

        // A one-line label of the board's cards: cut at the edge, no padding, aligned, in a colour.
        public static GUIStyle Line(GUIStyle basis, Color color, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            var style = new GUIStyle(basis)
            {
                alignment = anchor, clipping = TextClipping.Clip, wordWrap = false,
                padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0),
            };
            style.normal.textColor = style.hover.textColor = style.active.textColor = style.focused.textColor = color;
            return style;
        }

        // GUILayout.Button at the height of its size.
        public static bool Button(string text, ButtonSize size = ButtonSize.Action) =>
            GUILayout.Button(text, GUILayout.Height(Height(size)));

        // The text cut with "…" to fit the width; the full text is for the tooltip. "" when there is no room.
        public static string Fit(string text, GUIStyle style, float width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0) return "";
            var key = (text, style, Mathf.FloorToInt(width));
            if (fitted.TryGetValue(key, out var value)) return value;
            if (style.CalcSize(new GUIContent(text)).x <= width) value = text;
            else
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (style.CalcSize(new GUIContent(text.Substring(0, middle) + "…")).x <= width) low = middle; else high = middle - 1;
                }
                value = text.Substring(0, low).TrimEnd() + "…";
            }
            if (fitted.Count > 4096) fitted.Clear();
            return fitted[key] = value;
        }

        static GUIStyle title, section, body, wrapped, right, center, muted, mutedRight, caption, captionMuted, captionMutedCenter, heading, card, link, page, accentButton, bandButton;
        static Texture2D fillNormal, fillHover, fillActive;
        static bool builtForProSkin;
        static readonly Dictionary<(GUIStyle, Color), GUIStyle> tinted = new Dictionary<(GUIStyle, Color), GUIStyle>();
        static readonly Dictionary<(string, GUIStyle, int), string> fitted = new Dictionary<(string, GUIStyle, int), string>();

        // Built on first use and again when the editor's skin changes, so the colours follow it.
        static void Ensure()
        {
            if (body != null && fillNormal != null && builtForProSkin == EditorGUIUtility.isProSkin) return;
            builtForProSkin = EditorGUIUtility.isProSkin;
            tinted.Clear();
            fitted.Clear();
            title = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, clipping = TextClipping.Clip };
            section = new GUIStyle(EditorStyles.boldLabel) { clipping = TextClipping.Clip };
            body = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
            wrapped = new GUIStyle(EditorStyles.label) { wordWrap = true };
            right = new GUIStyle(body) { alignment = TextAnchor.MiddleRight };
            center = new GUIStyle(body) { alignment = TextAnchor.MiddleCenter };
            muted = Colored(body, ExporterColors.Muted);
            mutedRight = new GUIStyle(muted) { alignment = TextAnchor.MiddleRight };
            caption = new GUIStyle(EditorStyles.miniLabel) { wordWrap = false, clipping = TextClipping.Clip };
            captionMuted = Colored(caption, ExporterColors.Muted);
            captionMutedCenter = new GUIStyle(captionMuted) { alignment = TextAnchor.MiddleCenter };
            heading = new GUIStyle(EditorStyles.boldLabel) { fontSize = 18, wordWrap = true };
            card = new GUIStyle(EditorStyles.helpBox) { padding = new RectOffset(12, 12, 10, 10) };
            link = new GUIStyle(EditorStyles.linkLabel) { wordWrap = true, alignment = TextAnchor.MiddleLeft };
            page = new GUIStyle { padding = new RectOffset((int)PageX, (int)PageX, (int)PageY, (int)PageY) };
            bandButton = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, fixedHeight = 0f, margin = new RectOffset() };
            foreach (var texture in new[] { fillNormal, fillHover, fillActive }) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            fillNormal = Solid(ExporterColors.AccentFill); fillHover = Solid(ExporterColors.AccentFillHover); fillActive = Solid(ExporterColors.AccentFillActive);
            // The skin's overflow (1 in at the top, 2 out at the bottom) fits its own image with a shadow below. With the
            // plain colour it would draw the box lower than the rect the text is centred in, so the text looked high.
            // No padding above or below either, so the text is centred in the box whatever the skin's padding is.
            var skinPadding = GUI.skin.button.padding;
            accentButton = new GUIStyle(GUI.skin.button)
            {
                border = new RectOffset(), overflow = new RectOffset(), margin = new RectOffset(),
                padding = new RectOffset(skinPadding.left, skinPadding.right, 0, 0),
                alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, fixedHeight = 0f, fontStyle = FontStyle.Bold,
            };
            State(accentButton.normal, fillNormal); State(accentButton.hover, fillHover); State(accentButton.active, fillActive); State(accentButton.focused, fillNormal);
        }

        static GUIStyle Colored(GUIStyle basis, Color color)
        {
            var style = new GUIStyle(basis);
            style.normal.textColor = color;
            return style;
        }

        static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color); texture.Apply();
            return texture;
        }

        static void State(GUIStyleState state, Texture2D background)
        {
            state.background = background; state.scaledBackgrounds = Array.Empty<Texture2D>(); state.textColor = Color.white;
        }
    }
}
