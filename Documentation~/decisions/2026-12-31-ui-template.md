# 画面の見た目を部品にまとめ、画面ごとに書かない

- 日付: 2026-12-31
- 対象: `Editor/Compatibility/ExporterUi.cs`・`ExporterColors.cs`（`Editor/ExporterColors.cs` から移動）・各画面（`ExportResultWindow`・`PoseLimitWindow`・`CloudVrmTransferWindow`・`ExperimentalExpressionCaptureWindow`・`AppPreviewWindow`・`ExporterUpdateNotice` ほか）、`Tools/check-ui-template.py`・`Tools/test-ui-template.py`・`Tools/ui-template-allowed.json`、`Documentation~/UiTemplate.md`

## 背景

IMGUIの画面が、文字のスタイル・色・ボタンの高さ・ページの余白をそれぞれ書いていた。

- 書き出し結果とポーズの上限が、同じ6種類のスタイル（見出し・太字・本文・補助・右寄せ・右寄せの補助）と、補助色・線の色を別々に作っていた。
- 青く塗った主のボタンが、表情ボード・新しい版の帯・ポーズの上限の3か所で別の作りだった（前の2つは同じ色の写し、最後は背景色の重ね塗り）。
- 「…」で文を切る処理が、表情ボード・新しい版の帯・軽量化の選び・表情名の変更の4か所にあった。
- 同じ役割の色（赤・橙・青・緑・補助の灰）が、画面ごとに少しずつ違う値で書かれていた。
- ボタンの高さが 24・26・28・30・32・34・36 のどれかで、同じ種類のボタンが画面ごとに違った。
- ページの余白（左右16・上下12）が3つの画面に写してあった。

## 決定

- `ExporterUi`（スタイル・ボタンの大きさ・ページの余白・「…」で切る処理）と `ExporterColors`（色の役割）を Compatibility のアセンブリに置き、どの画面もここから取る。部品の一覧と使い方は `Documentation~/UiTemplate.md`。
- 種類ごとに部品を1つに決める。ボタンの高さは `Compact` 24・`Action` 28・`Primary` 32、青いボタンは `AccentButton` 1つ。
- Unity標準の見た目（入力欄・トグル・フォールドアウト・`EditorStyles` の物）は部品にしない。
- 画面に残す直書きは `Tools/ui-template-allowed.json` に理由つきで書き、`Tools/check-ui-template.py` が行数の一致まで確かめる。
- 色は同じ役割の値を1つに寄せた。値が変わった所は次のとおり。いずれも役割と色相は同じで、明るさが少し動く。
  - 赤: ポーズの上限（上限超え・書き出せない種類）を `Error` に（ダーク 0.94/0.42/0.36 → e0675f、ライト 0.70/0.14/0.10 → b3261e）。
  - 橙: 書き出し結果の「外した」・ポーズの上限の変えた行・アプリの見え方の注意を `Warning` に。
  - 青: 書き出し結果の「近似」を `Accent` に。
  - 緑: ポーズの上限の収まった値を `Success` に（ダーク 0.50/0.78/0.45 → 80c773、ライト 0.16/0.48/0.16 → 297a29）。
  - 灰: 表情ボードの補助の灰を `Muted` に（ダーク 9a → 9e、ライト 5a → 61）。画面の頭の版の文字は、アプリに転送の頭と同じ値のまま `Subtle` にした。
  - アプリの見え方の画面の左の区切り線を、両スキン共通の黒 .25 から `Hairline`（ダーク .35・ライト .15）に。
  - ポーズの上限の「この内容で書き出す」を、背景色の重ね塗りから、青く塗ったボタン（表情ボードの「次へ」と同じ）に。表情ボードの「次へ」は、新しい版の帯のボタンと同じ太字で、スキンの overflow と上下の余白を持たない作りに（塗りと文字が枠の中央にそろう。1〜2px 動く）。
  - ボタンの高さを3つに寄せた（`UiTemplate.md` の表。縦に並べて幅いっぱいに置く大きなボタンは 32、矩形に自分で置く主のボタンと通常のボタンは 28）。スマホに送る画面は、ページの余白を上下12にそろえたので、窓の高さの見込みを8減らした。
- 操作・機能・文言は変えない。
- アプリに転送（UI Toolkit）の色と `style.` は、同じファイルを触る別の変更が済んでから、同じ値の変数にまとめる。

## 確かめたこと

- `Tools/check-ui-template.py` と `Tools/test-ui-template.py`、`Tools/test-package.py`。
- Unity 2022.3 で、Compatibility と Editor のテストと、窓を開いた前後の画面の見比べ。結果は PR 本文に書く。
