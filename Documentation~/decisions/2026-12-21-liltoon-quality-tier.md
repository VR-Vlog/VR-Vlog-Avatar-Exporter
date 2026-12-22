# モデルの品質の段（軽量・高品質）を 1 つの VRM に入れる

- 日付: 2026-12-21
- 対象: `Editor/LilToonFullSnapshot.cs`・`Editor/TexelDensity.cs`・`Editor/UniVrmOneClickExporter.cs`・`Editor/ExperimentalExpressionCaptureSession.cs`・`Editor/ExperimentalExpressionCaptureWindow.cs`・`Editor/LightweightChoice.cs`・`Editor/ExportSettings.cs`・`Editor/ExportSettingsStore.cs`・`Editor/AvatarFormatRequirements.cs`・`Editor/VertexDataLightweight.cs`・`Editor/FallbackImageLightweight.cs`・`Editor/Locales/*`・`Formats/Runtime/LilToonQualityContract.cs`・`Formats/Runtime/AvatarFormatVersions.cs`・`Schema/VRVLOG_materials_liltoon_quality.1.schema.json`・`Tests/Editor/LilToonQualityTierTests.cs`・`Tests/Editor/ExportSettingsTests.cs`

## 背景

アプリで、書き出したアバターを何も選ばなければ軽い状態で表示し、見た目が気になる人だけが高品質に変えられるようにする（VR-Vlog/VR-Vlog#5786）。軽量化の標準と最大はテクスチャを長辺 1024 までに縮めるので、寄ったときに粗く見えるアバターがある。アプリで切り替えるたびに書き出し直さなくて済むように、1 つの VRM に 2 つの段を入れる。

## 決定

- 軽量化が標準か最大のとき、`VRVLOG_materials_liltoon`のマテリアルが参照するテクスチャを「軽量」の段にする。今の標準・最大に「元の長辺が 1024 以下の画像も半分にする」を足したもの。
  - 高品質の段の大きさ（長辺の上限 2048 と細かさの目標で決めたもの）を半分にする。短辺が 64 以上の 2D の画像のうち、長辺が 1024 を超えるものは形式によらず、1024 以下のものは 1 成分 8 ビットで書く画像（rgba32。元がブロック圧縮でも同じ。HDR と 8 ビットを超える画像は除く）で点サンプリングでないものだけ（`LilToonFullSnapshot.LightMaximum`）。そのあと今と同じ細かさの目標（1m あたり 2400 画素、`TexelDensity`）で縮める。初めは細かさの目標を当てる前の大きさを半分にし、元の画像が圧縮されていないものだけを 1024 以下で半分にしていたが、評価（VR-Vlog/VR-Vlog#5785）で決めた軽量は「高品質の段の画像を半分」で、条件の「圧縮なし」は書き出す形式についてだったので直した（`2026-12-22-light-tier-check.md`）。
  - 長辺は 1024 を超えない。短辺が 64 未満の細長い画像や Cubemap で、軽量化なしより大きくならないようにするため。
  - Delete Mesh の輪郭線のマスクは今までどおり縮めない。
- 「高品質」の段は、軽量からテクスチャの縮小だけを外したもの。長辺の上限を 2048 にし、細かさの目標は今と同じ 2400 のまま。メッシュ・使わないデータの省略・メッシュの結合は 2 段で共通。
- 高品質の版が軽量より大きくなる 2D の画像だけを、新しい任意の拡張`VRVLOG_materials_liltoon_quality`に足す。同じ大きさになる画像（縮めていない画像）は 2 回入れない。細かさの目標で縮む画像は 2 段で同じ大きさになるので、足すのは目標が縮めなかった画像の、軽量の段が半分にした分になる。
  - 形は`{schemaMajor: 1, schemaMinor: 0, high: [{texture, width, height, mips, chunks}]}`。`texture`は`VRVLOG_materials_liltoon`の`textures`の番号。形式・色空間・法線・フィルター・ラップ・異方性・ミップのずらしは元の`texture`の値を使い、ここには書かない。`chunks`の並びと中身は`VRVLOG_materials_liltoon`と同じ（mip 0 から順に、その mip の画素を deflate で縮めたもの）。
  - chunk は拡張の中に書き、`VRVLOG_materials_liltoon`の`chunks`には足さない。古いアプリの容量の検査に入れないため。bufferView はほかの何からも参照しない専用のもの。
  - 8 ビットの法線を rgba32 にした画像は、高品質の版も同じ量子化で rgba32 にする。後のマテリアルが強さを上げて Half に戻したときは、高品質の版も Half で作り直す。
- 「高品質の段を入れる」設定をアバターごとに足す。既定はオン。表情ボードの軽量化の下の「アプリで高品質を選べるようにする」で切り替える。軽量化が「なし」のときは段を作らないので、灰色にする。かんたんの転送も同じ保存済みの設定を読むので、「VRMを保存」と「アプリに転送」（かんたん・通常）は今までどおり同じファイルを書き出す。
- 保存する設定は`HighQualityTier`（真偽値）を足すだけにし、軽量化の段（`Lightweight`）の読み替えは変えない。前のバージョンのエントリには無いので、既定のオンとして読む。既定のままなら設定のファイルにエントリを書かない。
- `VRVLOG_requiredAppVersions`には、この拡張の schemaMajor 1 に 1.4.3 を書く。アプリの読み手（VR-Vlog/VR-Vlog#5787）は 1.4.2 に入らず、その後のリリースで入るため、次の版にする。1.4.3 が読み手を含まずに出たときは直す。
- 書き出しの後の処理（頂点データと MToon の画像の軽量化）が知っている拡張の一覧に足す。この拡張は`VRVLOG_materials_liltoon`の`textures`を番号で指し、自分専用の bufferView を指すだけなので、その処理は bufferView の番号を付け直すだけでよい。
- `LilToonQualityContract.Validate`で上の決まりを確かめる。書き出しは拡張を書いたあとに必ず通す。

## 古いアプリ・ほかの VRM アプリとの関係

- `VRVLOG_materials_liltoon`の版と中身は変えない。この拡張を知らないアプリは軽量の段を読む。
- 2 段入りのファイルからこの拡張とその bufferView を除くと、段を入れない書き出しと同じになる（`AReaderWithoutTheQualityExtensionReadsTheLightTierAlone`）。
- 軽量の段は今の標準・最大より画像が小さくなることがある（1024 以下の 8 ビットの画像が半分になる）。高品質の段を入れない設定でも同じ。

## まだしていないこと

- 戻す条件と書き出し結果の一覧の容量は`2026-12-22-light-tier-check.md`で足した。
- かんたんの転送の画面には切り替えを出していない。表情ボードで変えた設定を使う。
- 評価用のアバターの容量の測り直しは VR-Vlog/VR-Vlog#5786 に書いた。

## 採らなかった案

- `VRVLOG_materials_liltoon`の`textures`に高品質の版を足す案: 配布済みのアプリが知らないプロパティを断り、容量の検査にも入る。
- 段ごとに別のファイルを書き出す案: 共通の部分が 2 回入り、転送とリンクの仕組みを変える必要がある（Epic の方式の比較）。
- 軽量化の行に「高品質」を足して 4 つにする案: 保存済みの段の読み替えが変わり、利用者が段の中身を選ぶことになる。

## 確認

- `LilToonQualityTierTests`: 2 段入りで拡張が上の形になり、高品質の画像が長辺の上限 2048・細かさの目標 2400 で用意した画像（縮めない元の画像の各 mip）と一致すること。目標で縮む画像は足さないこと。段を入れない設定で拡張が出ないこと。拡張を読まない読み方で 2 段入りが軽量だけの書き出しと同じになること。`Validate`が決まりに反するものを断ること。半分にする条件。
- `ExportSettingsTests.TheHighQualityTierIsOnUnlessSavedOff`: 既定がオンで、オフを保存して読み戻せること。前のバージョンのエントリはオンとして読み、軽量化の段は今までどおり読むこと。
- `TexelDensityTests`は変えずに通る。
