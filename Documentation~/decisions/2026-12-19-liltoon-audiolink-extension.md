# lilToonのAudioLinkの設定を`VRVLOG_materials_liltoon_audiolink`に書く

- 日付: 2026-12-19
- 対象: `Editor/LilToonAudioLink.cs`、`Editor/LilToonFullSnapshot.cs`、`Editor/UniVrmOneClickExporter.cs`、`Editor/VertexDataLightweight.cs`、`Editor/FallbackImageLightweight.cs`、`Formats/Runtime/LilToonFullContract.cs`、`Formats/Runtime/AvatarFormatVersions.cs`、`Schema/VRVLOG_materials_liltoon_audiolink.1.schema.json`、`Tests/Editor/LilToonAudioLinkExportTests.cs`

## 背景

書き出しは、複製したアバターのAudioLinkをすべて切ってから`VRVLOG_materials_liltoon`に記録していた。設定が残らないので、アプリは音に反応させられなかった。`VRVLOG_materials_liltoon`の読み手（`LilToonFullContract.Validate`）は知らないプロパティのある記録を拒むので、記録の中には足せない。

## 決めたこと

- `VRVLOG_materials_liltoon`と`VRVLOG_materials_liltoon_unbound`の記録は、今までどおりAudioLinkを切った状態で書く。AudioLinkの設定は任意の拡張`VRVLOG_materials_liltoon_audiolink`（`{schemaVersion: 1, materials: [{materialIndex, values, mask}]}`）に、glTFのマテリアルの番号ごとに書く。対象のマテリアルが無ければ拡張ごと書かない
- 載せるのは、公式のlilToonの記録があり、`_UseAudioLink`がオンで`_AudioLinkAsLocal`がオフのマテリアルだけ。lilToonMultiはAudioLinkのキーワード（`_MAPPING_6_FRAMES_LAYOUT`）が有効なことも条件にする。lilToon Liteはシェーダーが値を読まないので載せない。`_AudioLinkAsLocal`のマテリアルは音でなく自分の画像で動くので、今までどおり止めたままにする
- `values`はカタログのAudioLinkのプロパティのうち、テクスチャとローカル用を除く18個。形は`VRVLOG_materials_liltoon`の`values`と同じ
- マスクの画像は`VRVLOG_materials_liltoon`の`textures`の後ろに足すので、今ある画像の番号は変わらない。`Validate`はどの記録も指さない画像を拒まない。書くのはシェーダーがマスクを読む設定（`_AudioLinkUVMode`が3か4、または`_AudioLinkVertexUVMode`が3）のときだけで、それ以外は-1
- マスクの各成分は遅れ・帯域・強さの値なので、線形のデータ（`srgb: false`）として書く。sRGBとして読み込んだ画像は、プロジェクトでシェーダーが読む値に直して書く。同じ画像を色にも使うときは、色の分とは別に1枚足す
- ビルド処理（NDMF）の前には、拡張に載せるマテリアルのAudioLinkを切らない。先に切ると、最適化がマスクを使わない画像とみなして外す。ビルド処理の後に全部切り、切る前のマテリアルから設定を読む
- 2nd・3rdレイヤーは、`VRVLOG_materials_liltoon`の記録に今までも焼き込まずにレイヤーのまま入っている。AudioLinkを読まないアプリでは常に出る（AudioLinkの値が1のときと同じ）。標準のMToonには今までどおり焼き込む
- FXのアニメーションだけが差し替えるマテリアルは、AudioLinkがオンだと記録を読めず外していた。AudioLinkを切った複製から記録を読んで`VRVLOG_materials_liltoon_unbound`に足し、設定をこの拡張に書く
- 設定を読めないマテリアル（マスクが動的な画像、非有限の値）は、その設定だけを書かずにConsoleへ出す。マテリアルと書き出しは残す
- `requiredAppVersions`に1.4.1を書く。アプリの読み手は1.4.0のリリースの後に入るため、次の版にする

## 古いアプリとの関係

- `VRVLOG_materials_liltoon_audiolink`を知らないアプリは読まない。今までどおりAudioLinkを切った見た目で表示する。マスクの画像の分だけ読み込む画像が増える

## 制約

- 最適化がAudioLinkを見るようになったので、AudioLinkを使うアバターでは、最適化がまとめる画像とUVの結果が今までと変わることがある
- AudioLinkのテーマカラーと、`_AudioLinkLocalMap`による動きは書かない

## 採らなかった案

- `VRVLOG_materials_liltoon`の記録の`values`に足す案: 今のアプリがそのマテリアルを拒む
- 音に反応するレイヤーだけを`VRVLOG_materials_liltoon`に残す特別な処理: もともと焼き込んでいないので要らない
