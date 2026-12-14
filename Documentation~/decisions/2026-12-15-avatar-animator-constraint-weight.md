# コンストレイントの重みの対象を、形式に足す

- 日付: 2026-12-15
- 対象: `Formats/Runtime/AvatarAnimatorData.cs`、`Schema/VRVLOG_avatar_animator.1.schema.json`、`Schema/VRVLOG_avatar_animator.2.schema.json`、`Tests/Editor/AvatarAnimatorDataTests.cs`、`Formats/README.md`
- 関連: #917、VR-Vlog/VR-Vlog#4981

## 背景

ゴーグルなどを、Parent Constraint の取り付け先の重みをメニューで切り替えて動かすギミックが、アプリで動かない。書き出しは重みの曲線を `other` として捨て、アプリのソルバーは読込み時の表の重みで解く。位置を前もって計算して書き出す案（#918）は、Unity と同じ動きかの判定で反例が続いたので保留にした。代わりに、重みの曲線を対象のトラックとして書き、アプリが再生中にその値でソルバーを解く。その最初の段として、形式に重みの対象を足す。

## 決めたこと

- `Properties` に `constraintWeight` を足した。対象は `node`・`property`・`index`・`source`・`rest` をちょうど持つ。`index` は `VRVLOG_avatar_constraints` の `constraints` の番号（`Target.Index`）、`source` はその項目の取り付け先の番号で、-1 はコンストレイント自身の重み（`Target.Source`）。`rest` は表の重み
- 重なりは `(index, source)` で確かめる。同じ項目の同じ重みを2つの対象が動かすことはない。`node` は今のコンストレイントの `enabled` の対象と同じく、アプリが表の項目のノードと突き合わせるために持つ
- `index` は `MaximumConstraintEntries`（4096、`AvatarConstraintsData.MaximumConstraints` と同じ）未満、`source` は -1 以上、`MaximumConstraintSources`（1024、`AvatarConstraintsData.MaximumSources` と同じ）未満。`AvatarAnimatorData.cs` は `ExpressionAnimationData.cs` のほかに頼らずに写せるよう、定数を持つ
- 値の範囲は決めない（表の重みと同じ）。値でどう解くかは読み手が決める
- 評価器は変えない。重みはほかの float と同じく混ぜ、マスクは Transform と muscle だけに効く
- 書き出し（Editor）はまだこの対象を書かない。書き出しの結果は変わらない
- `schemaVersion` は 2 のまま。古い読み手は知らない `property` を `Target.Known` が偽の対象として読み、どこにも書かない

## 採らなかった案

- `property` を `weight` にし、`component` を `constraint` にする: `component` で種類を分けるのは今 `enabled` だけで、知らない `component` を Known が偽とする決まりもそこにしかない。重みにも広げると読み書きとスキーマの分岐が増える
- `schemaVersion` を上げる: 今の読み手は 2 と一致しない拡張を丸ごと捨てるので、古いアプリで FX 全体が動かなくなる

## 確かめたこと

- PR の説明に書く（EditMode の試験、古い読み手での読込み、固定の検証）
