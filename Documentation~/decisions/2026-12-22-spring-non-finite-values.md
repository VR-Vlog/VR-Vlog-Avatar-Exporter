# 数値でない値の入ったPhysBoneで、書き出し全体を止めない

- 日付: 2026-12-22
- 対象: `Editor/PhysBoneSpringExport.cs`・`Editor/ExportFallbackConfirmation.cs`・`Editor/Locales`
- Issue: #987

## 背景

PhysBoneのMax Stretchに数値でない値（NaN・無限大）が入ったアバターは、「VRMを保存」が揺れ物の変換で止まり、「アプリに転送」は揺れ物の工程ごと省くので、ほかのPhysBoneも全部揺れなくなっていた。Max Stretch・Max Squish・Stretch MotionはVRMに書かない値で、「伸縮は保存しない」という注意を出すかどうかを決めるためだけに読んでいた。[2026-10-13の決定](2026-10-13-plane-collider.md)は、数値でない値を壊れたデータとして止めたままにしていたが、この記録で改める。

## 決定

- VRMに書かない値（Max Stretch・Max Squish・Stretch Motionと、ImmobileがWorldのときのImmobile）が数値でないときは、名前と値を警告に出し、0として続ける。アプリ向けのPhysBoneの表が前からそう読んでいるのに合わせる。
- 揺れに効く値とカーブ、ボーンの位置が数値でないときは、そのPhysBoneだけを揺らさずに書き出す。値を推測で埋めると、元に無い揺れを作ることになる。名前と値を警告に、対象を書き出し結果の一覧に出す。外したPhysBoneのボーンは、ほかのPhysBoneに渡さない（ほかの揺れ物の出力を変えないため）。ただしEndpoint Positionとボーンの位置は、どのボーンを動かすかが決まらないので、無効なPhysBoneと同じに扱う。
- 使わない値では止めない。角度の制限がなしのときの角度、球のコライダーの回転、平面のコライダーの半径は読まない。
- コライダーの値が数値でないときは、そのコライダーだけを当たり判定から外す。変換できない種類のコライダーと同じ扱い。
- 値は、ジョイントやコライダーを作る前に全部読む。途中で外すPhysBoneの作りかけを残さないため。
- Root Transformがアバターの外を指す、Multi-Child TypeやLimit Typeが範囲の外、のような壊れた参照と設定は、前と同じく止める。

## 確かめたこと

`PhysBoneSpringExportTests` に、値ごとの結果と、並べたもう1つのPhysBoneの出力が変わらないことのテストを足した。`QuickTransferMatchesDefaultNormalTests` で、「アプリに転送」の2つの経路と「VRMを保存」が最後まで通り、残った揺れ物が書かれることを確かめる。Endpoint Positionの値で止まることを求めていた `MalformedPhysBoneDataStillStopsConversion` の1件は、上の決定に合わせて、そのPhysBoneだけを外すことのテストに移した。
