# 画面の部品（UIテンプレート）

Exporterの画面は、文字の見た目・ボタンの大きさ・余白・色を、次の部品から取ります。画面ごとに書かないので、画面を足しても、同じ種類の物が同じ見た目になります。値を変えるときは、部品の1か所だけを直します。

- IMGUIの画面（書き出し結果・ポーズの上限・失敗・比較・瞬き・表情ボードなど）: `Editor/Compatibility/ExporterUi.cs`（スタイルとボタンと余白）と `ExporterColors.cs`（色）。どちらも Compatibility のアセンブリにあり、どのアセンブリからも使えます。
- 画面の頭: `ExporterWindowHeader`（ロゴ・画面名・版・下の線）。
- 新しい版の帯: `ExporterUpdateNotice`。
- アプリに転送（UI Toolkit）: `Editor/LanTransfer/AppTransferWindow.uss` のクラス（下の表）。

Unity標準のEditorの見た目に沿う物（入力欄・トグル・フォールドアウト・スクロール・`EditorStyles.helpBox`・`boldLabel`・`wordWrappedLabel`）は部品にせず、`EditorGUILayout` の物をそのまま使います。

## 文字のスタイル（ExporterUi）

| 部品 | 使う所 |
|---|---|
| `Title` | 画面の中の見出し（書き出し結果・ポーズの上限） |
| `Section` | 一覧のグループの見出し・太い行 |
| `Body` | 一覧の1行（端で切れる） |
| `Wrapped` | 折り返す文 |
| `Right` / `Center` | 右・中央に揃える1行 |
| `Muted` / `MutedRight` | 補助の文字（列の見出し・パス・件数） |
| `Caption` / `CaptionMuted` / `CaptionMutedCenter` | 入力欄などの下の小さな1行 |
| `Heading` | 短い画面の大きな見出し（スマホに送る） |
| `Card` | 数行をまとめる枠 |
| `Link` | ページを開くリンク |
| `Page` / `PageScope()` | ヘッダーの下の余白（左右16・上下12） |
| `AccentButton` | 青く塗った主のボタン（次へ・確定・更新する） |
| `BandButton` | 自分で置く矩形の中の標準のボタン |
| `Tint(基にするスタイル, 色)` | 同じスタイルを色だけ変えて使う（一覧の行から呼んでよい） |
| `Line(基にするスタイル, 色, 位置)` | 端で切れて余白の無い1行（表情ボードのカード） |
| `Fit(文, スタイル, 幅)` | 幅に入らない文を「…」で切る（全文はツールチップ） |

## ボタンの大きさ（ExporterUi.ButtonSize）

| 大きさ | 高さ | 使う所 |
|---|---|---|
| `Compact` | 24 | 一覧・フッターに自分で置くボタン |
| `Action` | 28 | 画面の通常のボタン（コピー・閉じる・やめる）と、矩形に自分で置く主のボタン（`AccentButton`） |
| `Primary` | 32 | 縦に並べて幅いっぱいに置く、その画面の大きなボタン（適用・保存・書き出し直す・中止） |

`ExporterUi.Button("文", ButtonSize.Primary)` で呼びます。高さを数字で書きません。同じ行に並ぶボタンは、同じ大きさにそろえます。

## 色の役割（ExporterColors）

色はダークとライトの両方を持ちます。画面は役割の名前で呼びます。

| 役割 | 使う所 |
|---|---|
| `Accent` | リンク・ドロップの枠・選択・「近似」の行 |
| `Error` / `TransferError` | 失敗・足りない物（`TransferError` は転送の画面の赤） |
| `Warning` | 外した行・変えた行・変えられない理由 |
| `Success` | 収まっている値 |
| `Text` / `Muted` / `TextDisabled` | 本文・補助・使えない文字 |
| `Divider` / `Hairline` | 画面の区切りの線・一覧の線と枠 |
| `RowStripe` / `Surface` / `SurfaceOpen` / `Selection` / `Track` | 一覧の1行おき・グループ・開いた行・選んだ行・バーの溝 |
| `Panel` / `Card` / `CardBorder` / `Line` / `Dash` / `ThumbEmpty` / `Badge` / `BadgeText` | 表情ボードの面・カード・枠・点線・サムネイル |
| `AccentFill` / `AccentFillHover` / `AccentFillActive` | 青いボタンの3つの状態 |

## アプリに転送（UI Toolkit）のクラス

`.header` `.header-icon` `.heading` `.version`（画面の頭）、`.hairline`（線）、`.box` `.section`（まとまり）、`.row` `.label-col` `.field`（設定の行）、`.primary` `.action`（ボタン）、`.warning` `.reason`（注意）、`.link` `.mini` `.bold`。ダークとライトは `.app-transfer--dark` と `.app-transfer--light` で分けます。色は `AppTransferWindow.uss` の先頭の変数 `--accent` と、そのほかは `ExporterColors` に近い値を直接書いた色です。

## 新しい画面を足すとき

1. 文字は上の表のスタイルを選びます。合う物が無ければ、画面に書かず `ExporterUi` に足してから使います。
2. 色は `ExporterColors` の役割で呼びます。合う役割が無ければ `ExporterColors` に足します。`new Color(...)` や `isProSkin` を画面に書きません。
3. ボタンは `ExporterUi.Button` か `AccentButton` を使い、高さを数字で書きません。
4. 画面の頭は `ExporterWindowHeader.Layout` を呼び、そのあとを `using (ExporterUi.PageScope()) { ... }` に入れます。
5. 長い文は `ExporterUi.Fit` で切り、全文をツールチップにします。

## 検査

`Tools/check-ui-template.py` が、UIを描くC#ファイルの中の次の行を見つけます。

- `new GUIStyle(`（スタイルを画面で作っている）
- `new Color(` `new Color32(` `Color.red` などの名前つきの色・`isProSkin`（色を画面で決めている）
- `GUILayout.Button(..., GUILayout.Height(数字))`（ボタンの高さを数字で書いている）

画面に残す理由がある行は `Tools/ui-template-allowed.json` にファイル・種類・行数・理由を書きます。行数がちょうど合わないと失敗するので、新しい直書きは見つかり、直した所の記載は消すことになります。`Tools/run-validation.py` の検査に入っています。部品は `Tests/Compatibility/ExporterUpdateNoticeTests.cs` が青いボタンのスタイルを確かめています。

## 今は部品にしていない所

- `Editor/LanTransfer/*.uss` の色は、IMGUIの `ExporterColors` に近い値を別に書いています（橙・灰の値は少し違います）。`AppTransferPanel*.cs` の `style.` の指定は余白・高さ・伸び方です。UI Toolkit側の色の変数化は、同じファイルを触る別の変更（アプリに転送の画面の変更）が済んでからにします。
- `ExportFailureWindow` `ExportRecoveryComparisonWindow` `BlinkPreviewWindow` `DependencyDiagnostics` の本文は `PageScope` を使わず、`EditorGUILayout` の標準の余白のままです。縦の間隔（`Space`）の値は部品にしていません。
- 表情ボードの「次へ」は、枠の高さ（28）を矩形で決めています。
- `Editor/AppPreviewWindow.cs` のフォールドアウトとラジオボタンのスタイルは、Unity標準の見た目に端を切る指定を足した物です。
