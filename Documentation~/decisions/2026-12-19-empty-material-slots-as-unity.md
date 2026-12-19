# 空のマテリアルのスロットを Unity での見え方に合わせて書き出す

- 日付: 2026-12-19
- Issue: #967
- 対象: `Editor/UniVrmOneClickExporter.cs`（`ResolveEmptyMaterialSlots`）・`Editor/AvatarAnimatorCapture.cs`（`SetsSlot`・`SlotTargets`）・`Editor/ExportOptimizationBindings.cs`（`KeepSlots`）・`Editor/LilToonFullSnapshot.cs`（`Capture`）・`Editor/LilToonStructureCheck.Unity.cs`（`Check`）
- 置き換える記録: [2026-11-01-empty-material-slot-liltoon](2026-11-01-empty-material-slot-liltoon.md)

## 背景

`PreserveExtraMaterialSlots` は、サブメッシュより多いスロットの分を、最後のサブメッシュを重ねた面として書き出す。空のスロットも数えていたので、マテリアルの無い面ができていた。アプリはその面を標準のマテリアル（金属の質感）で描くため、元の面が隠れる。さらに、空のスロットを持つ表示物は lilToon の割り当てから外していたので、同じ表示物のほかの面も lilToon にならなかった。

## Unity での見え方

Unity 2022.3.22f1・Built-in RP で、サブメッシュ 2 つのメッシュを描いて画素の色を読んだ。`SkinnedMeshRenderer` と `MeshRenderer` で同じ結果になった。

| スロット | 見え方 |
|---|---|
| A, B, 空 | 空の分は何も描かない |
| A, B, 空, C | 空の分は何も描かず、C は最後のサブメッシュに重ねて描く |
| A, B, C | C は最後のサブメッシュに重ねて描く |
| A, 空 ／ 空, B | 空のサブメッシュをマゼンタで描く |
| 空, 空 ／ 空, 空, 空 | 全部マゼンタで描く |

## 決定

- `PreserveExtraMaterialSlots` の前に、書き出し用のコピーの空のスロットをなくす。
  - サブメッシュより後ろの空のスロットは省く。後ろに残るスロットの番号の対応は `KeepSlots` で FX の曲線と、VRM 表情のマテリアルの照合（`ExportOptimizationBindings`）に伝える。
  - そのうち FX がマテリアルを入れるスロットは、番号を残すために省かず、何も見えない lilToon（Cutout・アルファ 0）を入れる。`materialSlot` の `rest` と空に戻すキーはこれまでどおり -1 にする。アプリは -1 に戻るとき、読み込んだときのマテリアルを戻すので、見えない状態に戻る。
  - サブメッシュの空のスロットは、光の影響を受けないマゼンタの lilToon にし、書き出し結果にパーツの名前を出す。
- 空のスロットが無くなるので、`Capture` で表示物を lilToon の割り当てから外す分岐は消す。導入済みの lilToon の構造の検査（`LilToonStructureCheck`）も、空のスロットを持つ表示物を飛ばさないようにそろえる。
- 保存形式とアプリは変えない。直すには書き出し直しが要る。

## 欠点

- 面に使うスロットが空のパーツは、これまで標準のマテリアルの色で見えていたのが、Unity と同じマゼンタになる。
- 置き換えのマテリアルは最大 2 個増える。マテリアルがちょうど上限の 64 個のアバターで、面に使うスロットが空だと、上限を超えて lilToon の拡張が外れる。

## テスト

- `LilToonFullExportTests.AnEmptySlotPastTheSubmeshesWritesTheSameFileAsNoSlot`：余りの空のスロットがあっても、そのスロットが無いときと同じバイナリになる。重ね描きのスロットが後ろにあるときも同じ。
- `LilToonFullExportTests.AnEmptySlotOfASubmeshIsMagentaAndLilToonStaysBesideIt`・`ARendererWithOnlyEmptySlotsIsMagentaAsInUnity`：途中が空・全部空。以前は lilToon の割り当てから外れることを確かめていたテストを、新しい決まりに直した。
- `AvatarAnimatorCaptureTests.AnEmptyExtraSlotTheFxFillsIsInvisibleUntilThen`：FX が入れる空のスロット。
