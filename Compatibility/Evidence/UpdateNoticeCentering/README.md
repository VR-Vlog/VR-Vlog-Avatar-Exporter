# Update notice: text centred in the band's boxes

Captured from Unity 2022.3.22f1 on Windows in an isolated project that holds only vpm-resolver 0.1.29 and this branch installed as 2.0.1, with a local listing serving 2.0.2. The windows contain no user avatar.

![Before and after, 3x](before-after.png)

The right half of the band in a 620 px window at 100% Editor UI scale, enlarged 3x without smoothing. Red outlines mark the button and the close mark. From the top: before and after with 2.0.2 available (Japanese), before and after a failed update (English). The Japanese after panel is the environment window, whose background is a shade lighter; the others are the quick transfer window.

Before, the blue button's colour was drawn 1 px lower at the top and 2 px lower at the bottom than the rect its text is centred in. The button copied the skin's `overflow` (top -1, bottom +2), which fits the skin's own image with a shadow below; with a plain colour it only moved the box down. The × was the "×" of a font, and that glyph sits below the middle of its line.

Gaps between the box and the ink of its text, in capture pixels (top / bottom):

| Element | Before 100% | After 100% | Before 150% | After 150% |
| --- | --- | --- | --- | --- |
| Blue button (Update) | 5 / 7 | 6 / 5 to 7 / 6 | 6 / 13 | 8 / 9 to 10 / 10 |
| × | 15 / 11 | 12 / 12 | 21 / 17 | 18 / 18 to 18 / 19 |
| Grey button (Try again) | 7 / 6 | 7 / 6 | 9 / 10 | 9 / 10 |
| Message, link | within 1 | within 1 | within 1 | within 1 |

After the change every element is within 1 px in both states (available, failed), both languages, the 620 px transfer window and the 420 px environment window, at 100% and 150%. For English, the rows of descenders (g, p, y) are left out of the ink, so "Try again" is measured on its body.

The × is now two anti-aliased lines in the band's text colour, crossing at the middle of the band. An Editor icon tinted with `GUI.color` came out darker than the text, near black on the light skin. On the light skin at 100% the × is 12 / 12 and the buttons 7 / 6 and 6 / 6.

## Width of the ×'s lines

![Before and after at 150% and 300%](line-width.png)

The right end of the band in the environment window (dark skin), cropped from captures at 150% (zoomed 4x) and 300% (zoomed 2x). The red outline marks the ×.

The width passed to `Handles.DrawAAPolyLine` was multiplied by `EditorGUIUtility.pixelsPerPoint`, but Handles already scales it by the Editor's UI scale, so in pixels the lines grew with the square of the scale (in points, as in the table below, they grew in proportion to it) and the × became a blurred blob at 300%. The width is now passed in points.

The table gives the width of the lines in points. Around the ×, each capture pixel counts as ink in proportion to how far its colour is from the band's, with the strongest pixel as 1. The sum is divided by the length of the two lines and by the scale. The anti-aliased edge makes it read below the nominal 2:

| Scale | Before | After |
| --- | --- | --- |
| 100% | 1.00 | 1.00 (captures identical pixel for pixel) |
| 150% | 1.22 | 0.88 |
| 300% | 2.16 | 0.82 |

The × stays centred: at 300% its gaps to the band are 36 / 36 (Japanese) and 36 / 37 (English) capture pixels.
