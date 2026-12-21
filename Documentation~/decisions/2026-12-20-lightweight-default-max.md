# 軽量化の既定を「最大」にする

- 日付: 2026-12-20
- 対象: `Editor/ExportSettings.cs`（`LightweightLevels.Default`）・`Editor/ExportSettingsStore.cs`・`Editor/AppTransferExport.cs`・`Editor/ExperimentalExpressionCaptureWindow.cs`・`Editor/LightweightChoice.cs`・`Tests/Editor/ExportSettingsTests.cs`・`Tests/Editor/LightweightChoiceTests.cs`・`Tests/Editor/QuickTransferMatchesDefaultNormalTests.cs`

## 背景

軽量化の既定は 2026-11-26 から「標準」だった（`2026-11-23-lightweight-levels.md`）。その後、Avatar Optimizer（AAO）が Exporter の依存になり、AAO の部品が無いアバターでも「最大」でメッシュをまとめられるようになった（`2026-12-02-aao-dependency.md`）。何も選ばない人にもアプリでの表示が速くなる書き出しを届けるため、既定を「最大」にする。

## 決定

- 既定の段を `LightweightLevels.Default`（最大）の 1 か所に置き、新しいアバター・表情ボードを別のアバターに替えたとき・アプリに転送（かんたん）は、すべてここから始める。かんたんと通常は今までどおり同じ既定を通る。
- 保存した設定に「最大を既定にした後に保存した」印（`LightweightDefaultMax`）を足す。印の無いエントリの「標準」は、既定が標準だった頃に、ほかの設定や転送の名前と一緒に書かれただけのことが多く、選んだものと見分けられないため、既定（最大）として読む。印のあるエントリの「標準」は選んだものとしてそのまま読む。「なし」と「最大」は印の有無に関わらずそのまま読む。
- 保存の形式のバージョンは上げない。前のバージョンは印を読まずに `Lightweight` をそのまま読む。
- 「VRMを保存」でも、結合だけは失敗したら外して書き出し直す（`ExportStageGuard.MayLeaveOut`）。保存は失敗した段階で止めて対策の画面を出す決まりだが、結合は書き出しが自分で足すもので、外せば標準と同じファイルになる。既定にした以上、標準なら保存できたアバターを結合の失敗で止めない。結合を外しても失敗するときは、今までどおりその失敗で止める。ほかの段階の扱いは変えない。

## 影響

- 前のバージョンで標準のまま書き出していたアバターは、更新後に最大で書き出す。
- Avatar Optimizerが入っていて、まとめられるメッシュが2つ以上あるアバターは、NDMFの部品が1つも無くてもNDMFの処理を通る。そのぶん書き出しの時間が少し延びる。結合と関係の無い後の失敗でも、まず結合を外した書き出しが1回増える。外したことは結果の一覧に出る。
- AAO の入っていない環境では、最大は標準と同じ中身を書き出す。
- 「最大」はまとめた部分を他の VRM アプリで個別に切り替えられない。必要な人は表情ボードかかんたんの「軽量化」で標準を選ぶ。
- 前のバージョンに戻して設定を保存すると、すべてのアバターの印が消える。もう一度新しいバージョンにすると、選んだ標準は最大として読まれる。なしと最大は変わらない。
- 既定を戻す条件は `2026-11-17-aao-auto-mesh-merge.md` の「既定を変える条件」のまま。

## 確認

- `ExportSettingsTests`: 前のバージョンのエントリの読み替えと、読み替えた後に選んだ標準がほかの設定を保存しても残ること。
- `QuickTransferMatchesDefaultNormalTests`・`LightweightChoiceTests`: 既定が最大で始まり、かんたんと通常が同じVRMを書き出すこと。Avatar Optimizerの有る環境と無い環境の両方で同じ期待値になる。
- `ExportStageGuardTests.AStrictExportLeavesOutAStageThatOnlyAddsData`・`InstalledAaoMeshMergeExportTests.AFailureAfterTheMergeLeavesOutOnlyTheMerge`: 保存と同じ厳しい設定でも、結合だけを外して書き出せること。
- 検証用のアバター11体を標準と最大で書き出し、アプリと同じ読み込み・シェーダー・ライトで描いて比べた。レンダラーは149から92、描画の単位（プリミティブ）は176から141に減り、頂点・三角形・マテリアル・テクスチャ・シェイプの数は同じ。形・欠け・色の違いは無く、違いは2体の髪の輪郭線の一部の濃さだけだった（重なった半透明の輪郭線を描く順が変わるため）。iOSの実機では測っていない。
