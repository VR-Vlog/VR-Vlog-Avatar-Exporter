# VR Vlog 転送準備

Windows x64 の試験用ツールです。ALCOM または VCC に登録した、信頼できるアバタープロジェクトを使います。Unity Hub の標準フォルダーにプロジェクトと同じ Unity 2022.3 のエディターが必要です。

1. Unity で使うシーンを1つだけ開き、有効なアバターを1体にして保存します。そのプロジェクトの Unity を閉じます。
2. ツールでプロジェクトを選び、表示された保存場所を確認して「転送準備を始める」を1回押します。同じ名前が複数ある場合は一覧からフルパスを選びます。
3. 変更が必要なときだけ、プロジェクトの隣の `VR Vlog Backups` に Assets、Packages、ProjectSettings、UserSettings をバックアップします。バックアップには非公開の制作データが含まれます。共有しないでください。
4. 同梱した Exporter と、必要に応じて lilToon、Avatar Optimizer、NDMF を導入します。依存パッケージは指定版のキャッシュまたは配布元のアーカイブを照合します。SDK の更新やダウングレードはしません。導入中に失敗した場合は復元を試みます。Unity のプロセスが起動した後は自動で巻き戻しません。
5. Unity が転送画面を開きます。利用条件・権利を確認し、同意する場合のみご自身でチェックして「QRコードを作る」を押してください。QRコードとリンクは第三者に見せないでください。

同梱版より新しい版、互換性を判定できない依存関係、重複導入などでは停止します。他のパッケージ管理ツールとの同時操作は避けてください。Unity が既に開いている場合は対象を選んで「VR Vlog」→「転送準備をチェック（Muse用）」を使えます。

## 結果の読み取り

起動引数 `-vrvlogTransferReview=` の値は実行ごとに生成する32桁の確認IDです。Unity は通常の起動時には準備を始めません。手動メニューと明示的な起動ではそれぞれ `manual` と `startup` を `Library/VRVlogTransfer.json` の `source` に記録します。名前、作者名、規約本文、QRコードは結果に含みません。

専用ツールの結果は `%LOCALAPPDATA%\VR Vlog\Transfer\result.json` にあります。今回の確認IDと `run` が一致し、`schema=1`、`state=ready_for_review` の場合だけ、未同意の確認画面を準備できています。既定の12項目との一致は、素材の使用許可を保証しません。別の実行や古い結果は使用しないでください。ユーザーが途中で操作した場合は画面を再確認してください。

## ビルドとテスト

Windows x64、.NET Framework 4.8、.NET SDK、Python 3.12、Unity Hub の標準フォルダーに Unity 2022.3 がある環境で、リポジトリのルートから実行します。テストは出力先に一時プロジェクトを作ります。必要なキャッシュがない場合は依存パッケージの取得にネット接続を使います。

```powershell
python Tools/build-package.py --output work/Exporter.zip
python Tools/TransferLauncher/build.py work/Exporter.zip Tools/TransferLauncher/vr_vlog_wordmark.png work/VR-Vlog-Transfer.exe
python Tools/TransferLauncher/build.py work/Exporter.zip Tools/TransferLauncher/vr_vlog_wordmark.png work/LauncherTests.exe --tests
./work/LauncherTests.exe work
```

Windows 用の実行ファイルは VPM パッケージに含まれません。Unity の確認処理は EditMode の `TransferReviewTests` で検証します。
