# 軽量化の既定を「最大」にする

- 日付: 2026-12-20
- 対象: `Editor/ExportSettings.cs`（`LightweightLevels.Default`）・`Editor/ExportSettingsStore.cs`・`Editor/AppTransferExport.cs`・`Editor/ExperimentalExpressionCaptureWindow.cs`・`Editor/LightweightChoice.cs`・`Tests/Editor/ExportSettingsTests.cs`・`Tests/Editor/LightweightChoiceTests.cs`・`Tests/Editor/QuickTransferMatchesDefaultNormalTests.cs`

## 背景

軽量化の既定は 2026-11-26 から「標準」だった（`2026-11-23-lightweight-levels.md`）。その後、Avatar Optimizer（AAO）が Exporter の依存になり、AAO の部品が無いアバターでも「最大」でメッシュをまとめられるようになった（`2026-12-02-aao-dependency.md`）。何も選ばない人にもアプリでの表示が速くなる書き出しを届けるため、既定を「最大」にする。

## 決定

- 既定の段を `LightweightLevels.Default`（最大）の 1 か所に置き、新しいアバター・表情ボードを別のアバターに替えたとき・アプリに転送（かんたん）は、すべてここから始める。かんたんと通常は今までどおり同じ既定を通る。
- 保存した設定に「最大を既定にした後に保存した」印（`LightweightDefaultMax`）を足す。印の無いエントリの「標準」は、既定が標準だった頃に、ほかの設定や転送の名前と一緒に書かれただけのことが多く、選んだものと見分けられないため、既定（最大）として読む。印のあるエントリの「標準」は選んだものとしてそのまま読む。「なし」と「最大」は印の有無に関わらずそのまま読む。
- 保存の形式のバージョンは上げない。前のバージョンは印を読まずに `Lightweight` をそのまま読む。

## 影響

- 前のバージョンで標準のまま書き出していたアバターは、更新後に最大で書き出す。結合に失敗したときは、今までどおり結合を外して書き出し直す（`2026-10-30-retry-without-optimizer-on-later-failure.md`）。
- AAO の入っていない環境では、最大は標準と同じ中身を書き出す。
- 「最大」はまとめた部分を他の VRM アプリで個別に切り替えられない。必要な人は表情ボードかかんたんの「軽量化」で標準を選ぶ。
