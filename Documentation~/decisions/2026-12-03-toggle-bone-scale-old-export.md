# トグルで骨を縮めて隠す動きは、2.0.0 以降で書き出し直して届ける

- 日付: 2026-12-03
- 対象: `Documentation~/decisions/2026-12-03-toggle-bone-scale-old-export.md`、`Documentation~/Verification/toggle-bone-scale-diagram.svg`（コードの変更なし）

## 背景

Studio でフェイストラッキング入りのアバターの帽子をオンにすると、帽子の上に髪の一部が出ているという報告があった。元のアバターの帽子のトグルのクリップは、帽子のメッシュを表示するのと一緒に、髪の骨を `m_LocalScale` 0.01 に縮めて位置と角度も動かし、帽子からはみ出す髪を隠している。

報告の VRM を読むと、2026-11-15 の 01 時台に、`d070c184`（2026-11-15 21:10「Transform のカーブを translation・rotation・scale の対象として拡張に書く」、v2.0.0 で入った）より前の書き出しで作られていた。

- `VRVLOG_avatar_animator` は `schemaVersion` 1 で、`omitted` の `transform` が 417 だった。Transform のカーブはどれも書かれていない
- 帽子をオンにするクリップのトラックは、帽子のメッシュとそれに付く小物の `active` だけで、髪の骨の対象が無い
- `VRVLOG_object_toggle_transforms` も無い（2026-11-17 の `28deb513` で入った）

このため受け手は帽子だけを出し、髪の骨は大きさ 1 のまま残る。仕組みは [模式図](../Verification/toggle-bone-scale-diagram.svg) のとおり。

## 決めたこと

- exporter のコードは変えない。2.0.0 からは、トグルで骨を縮めて隠す動きを特定の骨の名前に頼らずに書いている。`VRVLOG_avatar_animator` の translation・rotation・scale の対象と、`VRVLOG_object_toggle_transforms` のトグルの値ごとの骨の形の 2 か所で、テストもある（`ObjectToggleCaptureTests.ExportWritesTheTogglesAndTheMeshesThatAreOffByDefault` の帽子が縮める髪の骨、`AvatarAnimatorCaptureTests` の Transform のカーブ）
- 2.0.0 より前に書き出した VRM は、2.0.0 以降で書き出し直して直す。古い VRM には骨の動きが入っていないので、受け手を新しくしても直らない
- 受け手は、骨の動きを当てられるバージョンにする。アプリは 1.2.9 以降（`AvatarFormatVersions` が animator の `schemaVersion` 2 と `VRVLOG_object_toggle_transforms` に 1.2.9 を求める）。Studio は 2026-11-27 以降の公開ビルド

## 採らなかった案

- 書き出しで、骨を縮める動きを表示の切り替えに直す: 縮めるのは骨で、オブジェクトではない。髪の骨はスキンのメッシュの一部を動かすだけなので、表示の切り替えでは一部だけを消せない。同じクリップで耳の骨を 0.5 にする例もあり、途中の大きさも表示では表せない
- 受け手で、骨の名前から帽子に隠れる骨を決める: アバターごとの特例になる。古い VRM には動かす値（0.01 や位置と角度）が無いので、名前が分かっても正しく再現できない
- 受け手で、古い書き出しの VRM に書き出し直しを勧める表示を出す: 書き出しのバージョンは `asset.extras` に残るようになったので作れる。ただし、この不具合を直すのに要るのは書き出し直しで、表示を出すのは別の変更として扱う

## 確かめたこと

- 報告の VRM を作ったのと同じアバターを、2.1.1（`f63fd0a3`）の「アプリに転送（かんたん）」で書き出し直した。帽子をオンにするクリップに、髪の骨の scale 0.01（3 軸）と、位置と角度のトラックが入った。帽子をオフにするクリップでは scale 1 に戻る。`omitted` から `transform` が無くなり（417 から 0）、メッシュは 24 個、モーフは 223 個、表情は 132 個で書き出し直す前と同じだった
- Studio（2026-12-03 の公開ビルド）で、報告と同じ記録と配置で撮った。帽子をオンにすると、書き出し直す前の VRM では髪が帽子の上に出て、書き出し直した VRM では出なかった。差を測ると、髪の範囲で 17.9% の画素が変わった。帽子をオフにすると、どちらも髪が出て、頭の範囲の差は 0.0005%（目で分かる差なし）だった
- フェイストラッキング: `AvatarAnimatorEvaluator` に `JawOpen`・`EyeLidLeft`・`EyeLidRight`・`SmileFrownLeft`・`MouthX`・`TongueOut`・`BrowExpressionLeft` などの 10 通りの値を入れた。書き出し直す前と後で、モーフの重みは同じだった（違うのは髪の骨の scale だけ）。Studio に VRCFT の値（口を開く）を送って撮った顔も、前と後で同じだった（顔の範囲の差 0.0%）。アニメーターのパラメーターは、書き出し直す前の 59 個がすべて残っている

## 残したこと

- アプリの実機では確かめていない（アプリ 1.2.9 の評価器と同じソースで確かめた）
