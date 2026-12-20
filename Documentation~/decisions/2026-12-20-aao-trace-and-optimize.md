# 軽量化「最大」で、Trace and Optimize の無い VRChat アバターに、使われないボーンとオブジェクトの削除だけを足す

- 日付: 2026-12-20
- 対象: `Editor/ExportTraceAndOptimize.cs`、`Editor/AvatarOptimizer/ExportOptimizationMarkerInformation.cs`、`Editor/AvatarOptimizer/VRVlog.LilToonExporter.AvatarOptimizer.asmdef`、`Runtime/ExportOptimizationMarker.cs`、`Editor/ExportOptimizationBindings.cs`、`Editor/UniVrmOneClickExporter.cs`、`Editor/ExportStageGuard.cs`、`Editor/ExportSettings.cs`、`Editor/Locales/*.json` と各テスト
- Issue: #974

## 背景

軽量化の「最大」は、Avatar Optimizer（AAO）の Merge Skinned Mesh を書き出しのコピーに足してメッシュをまとめる（`2026-11-17-aao-auto-mesh-merge.md`・`2026-12-02-aao-dependency.md`）。AAO の効き方をコードで追うと、書き出しで AAO の最適化が効かない場合が次のとおりあった。

1. アバターに AAO の Trace and Optimize が無いと、足すのは結合だけで、AAO の使われないオブジェクト・ボーンの削除は走らない。多くのアバターはこれに当たる。`2026-12-02-aao-dependency.md` では、Trace and Optimize を足すと見た目が変わる余地が増えるとして足さなかった。
2. VRChat の Avatar Descriptor が無いアバターは NDMF の汎用プラットフォームで処理され、AAO 1.9 より前はそこで動かない。
3. NDMF で処理する物が無く、結合の候補が 2 つ未満のアバターでは、NDMF の処理を回さない（`processAnyway`）。足した AAO の部品は処理されない。
4. 結合を足した書き出しが後で失敗すると、結合、次に Optimizing を外して書き出し直す。Optimizing を外すと AAO の処理がすべて無くなる。
5. AAO の削除は、どのメッシュもウェイトを付けていないヒューマノイドのボーン（試したアバターでは腕と脚）も消す。Exporter は書き出し前に「ヒューマノイドに必要なボーンが失われた」として止め、Optimizing を外して書き出し直す。アバターが自分で Trace and Optimize を置いていても同じで、AAO の処理がすべて無くなる。
6. Exporter が表情・瞬き・リップシンク・トラッキング・FX のために AAO へ渡す保護（`ProtectRebasedNeutral`・`CollectMutations`・経路を持つレンダラー）は、AAO にそのシェイプや枠を動かすものとして扱わせる。AAO がそこを最適化しないのは、表情を守るための意図した動きである。

## 決定

### Trace and Optimize を足す

最大で、VRChat の Avatar Descriptor があり、ルートに Trace and Optimize が無いアバターだけ、書き出しのコピーのルートに Trace and Optimize を 1 つ足す（`ExportTraceAndOptimize`）。結合と同じく、NDMF の Transforming の後、Optimizing の前に足す。アバター自身の Trace and Optimize は、その設定のまま使い、触らない。

Trace and Optimize には設定を変える公開 API が無いので、AAO のアダプター（`ExportAvatarOptimizerAdapter`）が保存される項目を名前で設定する。まずすべてのスイッチをオフにし、次の 3 つだけをオンにする。知らないスイッチは、新しい機能でもオフのまま残る。

| 項目 | 設定 | 理由 |
|---|---|---|
| 使われないオブジェクトの削除（`removeUnusedObjects`） | オン | 何にも使われないオブジェクト・コンポーネントを消し、動かないボーンを親にまとめる。VRChat での見た目と動きを変えないように作られている |
| 末端のボーンを残す（`preserveEndBone`） | オン | 揺れ物の先の空のボーンを残し、揺れ物の長さを変えない |
| MMD ワールド互換（`mmdWorldCompatibility`） | オン | Trace and Optimize が無いときの AAO と同じ値。結合が FX を読むときの扱いを変えない |
| BlendShape の最適化（`optimizeBlendShape`） | オフ | アプリは顔のシェイプを名前で動かす。使われないシェイプは Exporter が自分で消す |
| PhysBone の最適化（`optimizePhysBone`） | オフ | PhysBone は Exporter が揺れ物に書き換える |
| Animator の最適化（`optimizeAnimator`） | オフ | FX はファイルに写してアプリが再生する |
| メッシュの自動結合（`mergeSkinnedMesh`） | オフ | 結合は Exporter の結合（切り替える物と顔を分ける）だけにする |
| テクスチャの最適化（`optimizeTexture`） | オフ | テクスチャと UV を変える。テクスチャの軽量化は Exporter が自分でする |
| マテリアル枠の並べ替え（`allowShuffleMaterialSlots`） | オフ | 半透明の描く順を変えない |
| 面積の無いポリゴンの削除（`removeZeroSizedPolygons`） | オフ | AAO の既定もオフ |

使われないオブジェクトの削除に含まれる処理のうち、次の 3 つは AAO 自身のスキップ（`debugOptions`）で止める。

- 有効化アニメーションの追加（`noActivenessAnimation`）: FX にカーブを足す。FX はファイルに写すので変えない。
- マテリアルの使われないプロパティの削除（`skipRemoveMaterialUnusedProperties`）: Exporter は Optimizing の後にマテリアルを読んで lilToon の拡張を書く。シェーダーが無いマテリアルでは保存された値がすべて消える。
- マテリアルの使われないテクスチャの削除（`skipRemoveMaterialUnusedTextures`、AAO 1.9 だけ）: 上と同じ理由。使われないテクスチャは Exporter の軽量化が自分で外す。

同じマテリアルの続いた枠を 1 つにまとめる処理（1.9 の `MergeMaterialSlots`）は残す。並べ替えはせず、アニメーションや Exporter の経路が変える枠はまとめない。

設定の名前は AAO 1.8.16 と 1.9.25 のソースで確かめた。アダプターは AAO 1.8 以上 1.10 未満（`VRVLOG_AAO_TRACE`）でだけ Trace and Optimize を足す。1.7 は確かめられるソースが手元に無く、1.10 以降は新しい処理が削除に入るかもしれないため。項目が 1 つでも見つからなければ足さない。

### Avatar Descriptor の無いアバター

足さない。汎用プラットフォームでは、ルートの Animator はコントローラーが無いと AAO に使われていない物として扱われ、削除で消える（`PhysBoneSpringExportTests` の 1.9 の場合と同じ）。足すと書き出しが必ず失敗し、外して書き出し直すだけになる。AAO 1.9 より前で Descriptor が無いときに AAO が動かないこと（上の 2）は、AAO の仕組みなので変えない。Exporter の一覧は AAO 1.9.25 を載せているので、新しく入れる人は 1.9 になる。

### ヒューマノイドのボーンを守る

書き出しの保護（`ExportOptimizationMarker`）が、ルートの Animator のヒューマノイドのボーンをすべて使う物として AAO に渡す。VRM はどのヒューマノイドのボーンも要るため。これで上の 5 は起きず、アバター自身の Trace and Optimize でも、ウェイトの無いヒューマノイドのボーンを残したまま AAO の処理が効く。ルートの Animator そのものは守らない（Descriptor の無いアバターの扱いは変えない）。

### NDMF を回す・失敗したとき

- 足せるとき（`ExportTraceAndOptimize.MayApply`）は、アバターに NDMF で処理する物が無くても NDMF の処理を回す（上の 3）。
- 段階 `TraceAndOptimize`（結果一覧では「骨格: 使われないボーンとオブジェクトの削除」）を足す。Trace and Optimize を足した書き出しが失敗したら、まずそれだけを外して書き出し直し、通らなければ結合、次に Optimizing を外す（上の 4）。結合と同じく、失敗が Trace and Optimize のせいかを見分けないので、関係の無い失敗では書き出しが 1 回増える。
- 標準・なしの書き出しは変えない。

## 検討した代替案と不採用理由

- Trace and Optimize を既定の設定のまま足す: BlendShape の固定・統合でアプリが名前で動かすシェイプが変わり、Animator の最適化で写す FX が変わる。PhysBone とテクスチャの最適化は、Exporter が後で読む物を変える。
- `removeUnusedObjects` も切り、何もしない Trace and Optimize にする: 足す意味が無い。
- Trace and Optimize の代わりに、使われないボーンを Exporter が自分で消す: AAO の削除は FX・PhysBone・Contact・Constraint などの参照を見て決めており、同じものを作り直すことになる。
- Descriptor の無いアバターにも足し、ルートの Animator も守る: 汎用プラットフォームで AAO が消す物を Exporter が決めることになり、AAO の版ごとの違いを追うことになる。今は書き出しを止めて知らせる動き（`PhysBoneSpringExportTests`）を変えない。
- AAO の依存を 1.9 以上に上げて、Descriptor の無いアバターでも結合する: 依存の範囲は `2026-12-02-aao-dependency.md` で決めたもので、この変更の範囲を越える。

## 確認

Unity 2022.3.22f1・AAO 1.9.25・NDMF 1.15.1・Modular Avatar 1.19.5・VRChat SDK 3.10.6・lilToon 2.3.4 の検証用のプロジェクトで確かめた。

- `InstalledAaoMeshMergeExportTests.TraceAndOptimizeRemovesOnlyWhatNothingUses`: Trace and Optimize の無い VRChat アバター（腕と脚にはウェイトが無い）を最大で書き出し、Trace and Optimize だけを外した書き出しと比べる。動かないボーンだけが親にまとめられてファイルから消え（ウェイトの無い空のボーンは、以前から Exporter が自分で消している）、ヒューマノイドのボーン・レンダラー・頂点・シェイプの名前・マテリアル・テクスチャ・瞬きの動き・FX の対象の数は同じ。元のアバターには何も足されない。
- `InstalledAaoMeshMergeExportTests.AFailureAfterTraceAndOptimizeLeavesOutOnlyIt`: 変換で 1 回失敗させると、外れるのは Trace and Optimize だけで、結合は残る。
- `InstalledAaoMeshMergeExportTests.AnAvatarWithoutAaoComponentsIsMergedToo`: 以前の結合の確認に、Trace and Optimize が足されても何も外れないことが加わった（変更前のコードでは、腕と脚のボーンが消えて Trace and Optimize が外れる）。
- `ExportMeshMergeTests.TraceAndOptimizeIsAddedOnlyToAVrchatAvatarWithoutItsOwn`・`TheAddedTraceAndOptimizeOnlyRemovesUnusedObjectsAndBones`: 足す条件と、オンのスイッチが上の 3 つとスキップ 3 つだけであること。
- `ExportStageGuardTests` の段階ごとのテストに `TraceAndOptimize` が加わる。Trace and Optimize は Descriptor のあるアバターにだけ足すので、このテストのアバターにはこの段階でだけ Descriptor を付ける。

## 影響

- 最大の書き出しは、Trace and Optimize の無い VRChat アバターでも NDMF と AAO の削除を通るので、書き出しの時間が少し延びる。
- 見た目や動きに関わる処理はオフにしたが、削除そのものは AAO の判断に任せている。AAO が使われていないと判断した物が、アプリでは要る場合（アプリだけが動かすボーンなど）は、テストでは見つけられない。困ったという報告があったら、まず軽量化を標準にして書き出し直してもらう。
- 確かめていない AAO の版（1.7・1.10 以降）では足さない。新しい版を確かめたら、`VRVLOG_AAO_TRACE` の範囲とこの記録を更新する。
