# Avatar OptimizerをExporterの依存にし、AAOの部品が無いアバターもメッシュをまとめる

- 日付: 2026-12-02
- 対象: `package.json`、`source.json`、`Editor/ExportMeshMerge.cs`、`Editor/NdmfExportPreparation.cs`、`Editor/UniVrmOneClickExporter.cs`、`Editor/AppTransferExport.cs`、`Editor/ExperimentalExpressionCaptureWindow.cs`、`Editor/LightweightChoice.cs`、`Editor/Locales/`、`Tools/check-listing.py`、`Tools/prepare-exporter-publication.py`、`Tools/sync-vpm-mirrors.py`、`Tools/sync-legacy-listing.py`、`Tools/validate.py` と各テスト

## 背景

軽量化の「最大」は、Avatar Optimizer（AAO）のMerge Skinned Meshを書き出しの中で足してメッシュをまとめる（`2026-11-17-aao-auto-mesh-merge.md`）。これまではAAOの部品（`AvatarTagComponent`）を持つアバターだけが対象で、多くのアバターでは「最大」が「標準」と同じだった。

AAOの部品が無いアバターで、判定を変えた複製を使ってアプリの開発ビルドで測った。Android端末1台・3体を混ぜた配置・各5回で、fpsの中央値は標準より4人で+7.6%、8人で+9.0%、12人で+7.9%上がり、5回とも標準を上回った。描画の回数は1〜2割減り、見た目・表情・衣装の切り替えに差は見つからなかった。

## 決定

- `package.json`の`vpmDependencies`に`com.anatawa12.avatar-optimizer`を`>=1.7.0`で足す。Exporterが対応する範囲の下限だけを書き、上限は書かない（新しいAAOへ作者が自由に上げられるように）。NDMFはAAOの依存として入るので書かない。
- AAOとNDMFは作者のリポジトリを登録していないVCC・ALCOMでも解決できるよう、`source.json`の`packages`に作者のGitHubリリースのZIPを載せる（AAO 1.9.25・NDMF 1.15.1）。ZIPは作者のものをそのまま参照し、こちらで再配布しない。作者のリポジトリを登録している人は、そちらの新しいバージョンも選べる。
- 一覧の検査（`check-listing.py`）は、Exporterの依存を一覧の中で解く。依存のZIPは`DEPENDENCY_REPOSITORIES`に書いた作者のリポジトリのものだけを認め、`com.vrchat.*`はVRChatの公式の一覧に任せる。発行・ミラーの同期の検査も、依存のZIPは作者のURLのまま受け入れる。
- 結合の判定を「アバターがAAOを使うか」から「AAOが入っているか」（`ExportMeshMerge.Available`）に変える。
  - `ExportMeshMerge.Apply`はアバターの部品を見ない。
  - 書き出しは、最大で結合の候補が2つ以上あるとき（`ExportMeshMerge.MayApply`）、アバターにNDMFで処理する物が無くてもNDMFの処理を回す（`NdmfExportPreparation.Prepare`の`processAnyway`）。回さないと足した結合の部品が処理されず、空の`VRVlog Merged`が残る。
  - VRChatのアバターの設定（`VRCAvatarDescriptor`）が無いアバターは、NDMFが汎用のプラットフォームで処理し、AAO 1.9より前はそこで動かない。そのためAAOが1.9より前で設定が無いときは結合しない。
  - `NeedsProcessing`は変えない。最大以外の書き出しと、結合を外して書き出し直すときの動きは今までと同じ。
- 「最大」の注記は、AAOが入っていないときだけ「Avatar Optimizerが入っていないため標準と同じです」と出す。ZIPやunitypackageの中身だけを手で置いたときは依存が入らないので、この注記を残す。

## 検討した代替案と不採用理由

- 依存にせず、最大を選んだときにAAOの導入を案内する: 多くの人は案内を読まずに「最大」を選ぶので、効果がほとんど出ない。
- AAOとNDMFのZIPをこのリポジトリのリリースに置き直す: 作者の配布物を再配布することになり、版を上げるたびにこちらの作業が増える。
- 作者のリポジトリの追加を案内するだけにする: 追加していない人は依存が見つからず、Exporterを入れられなくなる（vrc-get 1.9.2とvpm CLI 0.1.28で確かめた）。
- アバターごとの判定（`UsesAvatarOptimizer`）を残し、AAOの部品を書き出しのコピーに足す: 部品を足すとTrace and Optimizeなど別の処理が走り、見た目が変わる余地が増える。結合だけが要るので、結合の部品だけを足してNDMFを回す方を選んだ。

## 影響

- AAO 1.9.25は`com.vrchat.avatars`の`>=3.7.0 <3.11.0`を求める。VRChat SDK 3.5・3.6のプロジェクトで、AAOがまだ入っていないと、VCC・ALCOMでの導入が依存の解決で止まる。先にAAOの古いバージョン（1.8系はSDK 3.5以上）を作者のリポジトリから入れるか、SDKを3.7以上にする。
- VRChat SDKの入っていないプロジェクトでは、AAOの依存としてVRChat SDKも入る。
- 一覧のAAO・NDMFのバージョンは自動では上がらない。新しいバージョンを載せるときは`source.json`の`releases`にURLを書き足し（ミラーの同期は前に載せたバージョンが消えると止まるので、置き換えない）、`Tools/check-listing.py`を通す。
- 最大を選んだ書き出しは、AAOの部品が無いアバターでもNDMFの処理を通るので、書き出しの時間が少し延びる。NDMFの処理が失敗したときは、今までと同じく結合を外して書き出し直す。
