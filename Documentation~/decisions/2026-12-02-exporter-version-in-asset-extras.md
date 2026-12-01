# 書き出したExporterのバージョンをすべてのVRMのasset.extrasに残す

- 日付: 2026-12-02
- 対象: `Editor/AvatarFormatRequirements.cs`、`Tests/Editor/JsonAccessTests.cs`、`Tests/Editor/ExpressionAnimationV2WriterTests.cs`、`Tests/Editor/AppTransferQuickExportTests.cs`、`Tests/Editor/ObjectToggleCaptureTests.cs`、`Documentation~/README.md`、`CHANGELOG.md`

## 背景

書き出したVRMを後から見たときに、どのバージョンのExporterで書いたかを確かめたい。今までExporterのバージョンが入るのは`VRVLOG_materials_liltoon`の`exporterVersion`だけで、lilToonのマテリアルが無いアバターや、lilToon拡張を書けなかった書き出しには残らなかった。`asset.generator`はUniVRMが書く値（`UniVRM-0.131.4`）で、Exporterのバージョンは入らない。

## 決定

- glTFの`asset.extras.VRVLOG_exporterVersion`に、Exporterのパッケージのバージョンを文字列で書く（例: `"2.0.2"`）。値は`ExportEntry.PackageVersion()`から取る。Unityが読み込んだpackage.jsonのバージョンで、書き出しの結果の画面とlilToon拡張の`exporterVersion`と同じ値になる。
- 書くのは`AvatarFormatRequirements.Write`の1か所にした。どの書き出しの経路（表情ボードの保存、アプリに転送の通常とかんたん、VRMを保存、書き出しの再試行、ポーズの書き出し）も最後にこれを通り、この後にJSONを書き換える処理は無い。lilToonの有無、拡張の有無にかかわらず書く。
- `Write`は、`VRVLOG_requiredAppVersions`とこのキーの両方が書く値と同じときだけ、受け取ったバイト列をそのまま返す。2回目の呼び出しでファイルが変わらないことは今までどおり。
- `asset.generator`・ほかの`asset.extras`のキー・各拡張の中身は変えない。`extensionsUsed`・`extensionsRequired`には足さず、`VRVLOG_requiredAppVersions`（アプリの必要バージョン）も変わらない。
- キーの定数はExporterの中（`AvatarFormatRequirements.ExporterVersionKey`）に置き、アプリと共有する`Formats/Runtime`は変えない。アプリはこの値を読まない。

## 検討した代替案と不採用理由

- `asset.generator`に書き足す: UniVRMが書く値で書式が決まっていない。機械で読むのに向かず、ほかのツールが見る値を変えることになる（2026-10-14-liltoon-installed-version.mdと同じ理由）。
- `VRVLOG_materials_liltoon`の`exporterVersion`を使う: lilToonのマテリアルがあるときだけ入る。アプリの契約は拡張のキーを完全一致で検査するので、ほかの拡張に同じキーを足すこともできない。
- 新しい`VRVLOG_`拡張にする: `extensionsUsed`に入り、`VRVLOG_requiredAppVersions`の表に載せる必要が出る。
- `Write`とは別の関数を同じ場所で呼ぶ: 呼び出しが3か所に増え、新しい経路で足し忘れる余地ができる。

## 影響

- glTF 2.0は`asset`を含むすべてのオブジェクトに任意のJSONの`extras`を許す。VRM 1.0（`VRMC_vrm`）は`asset.extras`を使わない。ほかのVRMの読み込みには影響しない。
- アプリは`asset.extras`をキーを指定して読むだけで（`HumanoidLimitData`・`LilToonFullContract`）、知らないキーがあっても読み込みは変わらない。
- UniVRMで読み込んで書き出し直すと、`asset`が作り直されるのでこのキーは消える。そのときは`asset.generator`もUniVRMの値になり、Exporterが書いたファイルではなくなるので困らない。
- パッケージとして登録されていないコピー（`Assets`の下に置いたものなど）からの書き出しでは、`PackageVersion()`のソースに書いた固定値になる。lilToon拡張の`exporterVersion`も同じ値で、今までと同じ。
- `Tools/compare-exports.py`は`asset.extras`を含むJSONを比べる。このキーを書く前と後のパッケージを比べると、すべての書き出しがこのキーの分だけ違う。この変更では`--diff-paths`で違うパスがこのキーだけであることを確かめ、比べ方は変えなかった。このキーを書くパッケージ同士の比較では、バージョンの数字が同じなら違いは出ない。数字が違うパッケージ同士では、このキーとlilToon拡張の`exporterVersion`が違う。
