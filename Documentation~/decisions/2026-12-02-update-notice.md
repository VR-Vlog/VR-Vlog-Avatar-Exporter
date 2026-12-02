# 新しいバージョンの案内をヘッダーの下の帯に出し、VPMで入れた場合はボタンで更新する

- 日付: 2026-12-02
- 対象: `Editor/Compatibility/ExporterUpdateNotice.cs`、`Editor/Compatibility/ExporterWindowHeader.cs`、`Editor/VpmUpdate/`、`Editor/LanTransfer/AppTransferPanel.cs`・`AppTransferWindow.uxml`・`AppTransferWindow.uss`、帯を出す画面（表情ボード・アプリでの見え方・書き出しの結果・動作環境）、`Editor/Locales/`、`Tests/Compatibility/ExporterUpdateNoticeTests.cs`、`README.md`、`README.en.md`、`CHANGELOG.md`

## 背景

新しいバージョンを出しても、利用者がVCC・ALCOMを開かない限り気づかない。直した不具合が古いバージョンで報告され続ける。

## 決定

- 案内はヘッダーの下に高さ32pxの帯で出す（3案から選んだ）。文言・リンク・ボタン（幅110px固定）・×を1行に並べ、更新できた・できなかったの結果も同じ帯に出す。帯の高さとボタンの幅は文言の長さで変わらず、入らない文言は「…」で切って全文をツールチップに出す。文言はリンクの文字の左端まで使い、「新しいバージョン v… があります」が入らない幅では「v… があります」にする（英語は幅420pxで入らない）。
- 新しいバージョンは、VPMの一覧（`https://vrvlog.fun/exporter/index.json`）をUnityの起動ごとに1回だけ読んで決める。プレリリースは出さない。読めないとき（オフライン）は何も出さない。結果は`SessionState`に置き、ドメインの再読み込みをまたいで全画面で共有する。
- ×で閉じたバージョンは`EditorPrefs`にプロジェクトごとに覚え、ヘッダー右端のバージョンの表示を「v旧 → v新」のリンクにする。押すと帯が戻る。さらに新しいバージョンが出ればまた帯を出す。
- ボタンで更新するのは、`Packages/vpm-manifest.json`の`locked`にこのパッケージがあり、vpm-resolverがそのバージョンを取得できるときだけにした。VCC・ALCOM・インストーラーで入れた場合がこれに当たる。ZIPで入れた場合と、VCCに一覧が登録されていない場合は「更新方法を見る」でREADMEの該当の節を開く。
- 更新はvpm-resolverの`UnityProject.UpdateVPMPackage`で行う。VRChat SDKのVPMパッケージの画面と同じ手段で、独自にZIPを展開しない。vpm-resolverを参照するのは`Editor/VpmUpdate/`のアセンブリだけにし、vpm-resolverが無いプロジェクトではこのアセンブリがコンパイルされず、ボタンは出ない。
- 更新の前に、パッケージのフォルダと`Packages/vpm-manifest.json`をプロジェクトの`Temp`にコピーし、更新先のバージョンにならなかったら戻す。vpm-resolverは古いバージョンのファイルとvpm-manifest.jsonの記載を消してからダウンロードするので、ダウンロードに失敗するとExporterがプロジェクトから消える。一覧のZIPを外して更新を押す試験で、フォルダが空になりvpm-manifest.jsonからも消えることを確かめた。戻すときはvpm-manifest.jsonとフォルダを別々に戻し、フォルダは名前の変更で入れ替えるので、途中で失敗しても古いフォルダかコピーのどちらかが残る。戻せなかったときはコピーを、Unityを閉じても消えない`Library/VRVlogExporterUpdate`に移し、手で戻す手順をコンソールに出す。
- 成否は例外でなく、ディスクの`package.json`と`vpm-manifest.json`の`locked`のバージョンで決める。vpm-resolverは`Packages/.gitignore`の準備などでファイルを入れ替えた後に例外を出すことがある。完了は再読み込みの後、読み込まれたバージョンが更新先と同じことを確かめてから出す。
- 更新の前に確認を1回出す。vpm-resolverは進み具合を返さないので、Unityの進捗バーは0.5のまま「v… に更新しています」と出す。更新は同時に1つだけ。
- 帯を出すのは主な画面（表情ボード・アプリに転送・アプリでの見え方・書き出しの結果・動作環境）だけにした。書き出し中に開く小さな画面と、スマホに送る画面には出さない。表情ボードとアプリに転送は送信中に出さない。プレイモード中は出さない。
- 処理は`VRVlog.LilToonExporter.Compatibility`アセンブリに置いた。依存が壊れてExporter本体がコンパイルできないときも、動作環境の画面から更新できる。そのためJSONの読み取りは本体の`JsonDom`を使わず、小さな読み取りを持つ。

## 検討した代替案と不採用理由

- 帯ではなくヘッダーのバージョンの表示だけを変える・ダイアログを出す: 前者は気づかれにくく、後者は作業を止める。3案を並べて帯を選んだ。
- 一覧のZIPを自前でダウンロードして`Packages`を書き換える: VPMの依存の解決とロックファイルの更新を自前で持つことになり、VCC・ALCOMと食い違う。
- 例外で成否を決める: ファイルが入れ替わっていても失敗と出る。
- 失敗したときの戻しをvpm-resolverに任せる: vpm-resolverにも戻す処理はあるが、上の試験では古いバージョンが戻らなかった。
- 起動のたびではなく一定時間ごとに確認する: 開いている間に出ても更新は次の起動まで待つことが多く、通信を増やすだけになる。

## 影響

- Unityを起動するたびに一覧を1回読む（バッチモードでは読まない）。
- vpm-resolverの公開されていない仕様（`Repos`・`UnityProject`）に頼る。0.1.x以外では`Editor/VpmUpdate/`がコンパイルされず、ボタンは「更新方法を見る」になる。
