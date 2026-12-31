using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter
{
    // Every colour the exporter's IMGUI windows draw with, for the dark and the light skin, in one place.
    // A window names the role (Muted, Warning, ...) and never writes a colour of its own; Tools/check-ui-template.py
    // finds the ones that still do. The colours of アプリに転送 are written in AppTransferWindow.uss, with the accent as its variable --accent.
    // The two reds differ on purpose: TransferError is the one that window has always shown.
    public static class ExporterColors
    {
        // Links, drop targets, the selected state and the fill of the main button (AccentFill).
        public static Color Accent => Skin(Hex(0x7fa6c9), Hex(0x3a72b0));
        public static Color Error => Skin(Hex(0xe0675f), Hex(0xb3261e));
        // The red of the transfer window's own warnings (AppTransferWindow.uss).
        public static Color TransferError => Skin(new Color32(245, 107, 102, 255), new Color32(184, 36, 31, 255));
        // Something left out or to look at: why a part cannot be changed, an omitted line, a changed row.
        public static Color Warning => Skin(Hex(0xe0a845), Hex(0x8a5a00));
        // Something that fits or went well.
        public static Color Success => Skin(Hex(0x80c773), Hex(0x297a29));
        // Text of the board and the lists; secondary text and the captions under them.
        public static Color Text => Skin(Hex(0xd2d2d2), Hex(0x1e1e1e));
        public static Color Muted => Skin(new Color(0.62f, 0.62f, 0.62f), new Color(0.38f, 0.38f, 0.38f));
        // The version in the header, as in the header of アプリに転送.
        public static Color Subtle => Skin(new Color32(153, 153, 153, 255), new Color32(110, 110, 110, 255));
        // The thin rule between the parts of a window (the header's, the update notice's).
        public static Color Divider => Skin(new Color(1f, 1f, 1f, .14f), new Color(0f, 0f, 0f, .18f));
        // The rule and the frame inside the lists of the result and pose limit windows.
        public static Color Hairline => Skin(new Color(0f, 0f, 0f, 0.35f), new Color(0f, 0f, 0f, 0.15f));
        // Rows of a list: every other row, a group's heading, the row that is open.
        public static Color RowStripe => Skin(new Color(1f, 1f, 1f, 0.03f), new Color(0f, 0f, 0f, 0.03f));
        public static Color Surface => Skin(new Color(1f, 1f, 1f, 0.04f), new Color(0f, 0f, 0f, 0.05f));
        public static Color SurfaceOpen => Skin(new Color(1f, 1f, 1f, 0.07f), new Color(0f, 0f, 0f, 0.07f));
        // The empty part of a bar that fills up.
        public static Color Track => new Color(0f, 0f, 0f, 0.35f);
        public static Color Selection => Skin(new Color(0.17f, 0.36f, 0.53f), new Color(0.68f, 0.80f, 0.93f));
        // The expressions board: its panels, cards, the rules around them and the dashed drop frames.
        public static Color Panel => Skin(Hex(0x2e2e2e), Hex(0xd6d6d6));
        public static Color Card => Skin(Hex(0x383838), Hex(0xe4e4e4));
        public static Color CardBorder => Skin(Hex(0x585858), Hex(0x9a9a9a));
        public static Color Line => Skin(Hex(0x242424), Hex(0x999999));
        public static Color Dash => Skin(Hex(0x9a9a9a), Hex(0x6a6a6a));
        public static Color ThumbEmpty => Skin(Hex(0x333333), Hex(0xcfcfcf));
        public static Color TextDisabled => Hex(0x6e6e6e);
        // The badge on a face's thumbnail is dark with light text on both skins.
        public static Color Badge => new Color(.13f, .13f, .13f, .85f);
        public static Color BadgeText => Hex(0xd2d2d2);
        // The filled main button in its three states; the text on it is white on both skins.
        public static Color AccentFill => Hex(0x2c5d87);
        public static Color AccentFillHover => Hex(0x3569a0);
        public static Color AccentFillActive => Hex(0x24507a);

        public static Color Skin(Color dark, Color light) => EditorGUIUtility.isProSkin ? dark : light;
        public static Color Hex(int value) => new Color32((byte)(value >> 16), (byte)(value >> 8), (byte)value, 255);
    }
}
