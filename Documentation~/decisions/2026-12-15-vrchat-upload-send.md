# VRChat SDKでアップロードが成功したら、同じアバターをVR Vlogにも送る（案A）

- 日付: 2026-12-15
- 対象: `Editor/UploadSend/`（新しいアセンブリ2つ）・`Tests/UploadSend/`・`Editor/Locales/`
- Issue: #935

## 背景

VRChatへアバターを上げる人が、同じアバターをVR Vlogでも使うには、毎回 **アプリに転送** で送り直す要がある。本人は、VRChat SDKのアップロードが成功したら同じアバターを自動でVR Vlogへ送る形（案A）の実装とPRの作成を認めた（2026-12-15）。

## 決定

- VRChat SDKの公開API（`VRCSdkControlPanel.OnSdkPanelEnable`、`VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>`、`OnSdkBuildStart`・`OnSdkBuildFinish`・`OnSdkUploadStart`・`OnSdkUploadProgress`・`OnSdkUploadSuccess`・`OnSdkUploadError`・`OnSdkUploadFinish`、`SelectedAvatar`、`BuildState`・`UploadState`）だけを使う。SDKの改変、SDKの内部の型のリフレクション、VRChatのログイン情報・アバターID（blueprint ID）の利用・送信はしない。
- SDKに触れるのは `Editor/UploadSend/Sdk/` の1ファイルだけで、`com.vrchat.avatars` 3.10.x のときだけコンパイルする（`versionDefines`。ソースで確かめたのは3.10.5だけ）。SDKが無い・対応外の版では、この機能だけが無くなり、書き出しと **アプリに転送** はそのまま動く。
- SDKの知らせの中では、どのアバターが上がったかを記録して戻るだけにする。書き出しは、SDKのビルドとアップロード、スクリプトのコンパイル、アセットの読み込み、Playモードがどれも20秒止まってから始める。複数のプラットフォームを続けて上げる時（プラットフォームごとに成功が来て、間で切り替えとドメインの再読み込みが入る）も、最後のあとに1回にまとめる。成功のあとにビルドの対象（`EditorUserBuildSettings.activeBuildTarget`）が変わったら、続きのプラットフォームを上げている途中とみなし、次の成功が来るまで待つ（3分止まったら待つのをやめる）。待っているアバターは `SessionState` に置き、再読み込みをまたぐ。
- 書き出すVRMは **アプリに転送（かんたん）** と同じ（`AppTransferExport.Export`）。名前はかんたんで前に送った名前、無ければオブジェクト名。書き出しに失敗したときの対策画面も同じで、対策画面から保存すると、かんたんと同じく送信へ進む。
- アバターごとに最初の1回だけ「このアバターは送らない／今回だけ送る／毎回送る」を聞く。答えはプロジェクトの `UserSettings/VRVlogLilToonExporter/UploadSend.json` にアバターごとに残す（**今回だけ送る** は残さず、次も聞く）。送るには作者名と利用規約への同意が要る。**毎回送る** のアバターでも、作者名の記録が無ければ聞き直す。答えていないアバターと **送らない** のアバターは、書き出しも送信もしない。保存できないシーンのアバター（一度も保存していないシーン）は答えを残せないので、毎回聞く。
- **今回だけ送る** は、残した答えを変えない。
- 画面は聞く・送信中（書き出し中／送信中の進み）・失敗（理由と **もう一度**）・送った、の1つのウィンドウで出す。ウィンドウを閉じると送信を止め、あとで対策画面から保存しても送らない。
- 送り先は `IUploadSendDestination`（`UploadSendDestination.Current`）。下のとおり送り先がまだ無いので、何も登録しない。登録が無い間は、知らせを受けても何も記録せず、画面も出さない。

## 送り先が無いこと（送信の手前まで）

共通アカウントの窓口（VR-Vlog/VR-Vlog `workers/account/`）の登録製品は、AvaTake（`avatake-desktop`）・ActStock・アカウントのページ・友達紹介だけで、Exporterは無い。アバターを預かる保存先のAPIも無い（`workers/transfer` は一時の転送と、AvaTake用の一時預かりだけ）。送り先を作るには次が要る。

1. 窓口へExporterを製品として登録する（PCの製品。戻り先はループバック）。ExporterにログインとログアウトのUIを足す。
2. アカウントに結び付けてアバターを預かるAPIと保存先（アバターごとに最新の1つ、預けた人だけが取り出せる）。
3. アプリでアカウントに預けたアバターを一覧し、取り出す機能。
4. 利用規約・プライバシーポリシーの見直し（アカウントへの保存）。配備・費用・本番の設定の変更は本人の承認を得る。

## 残る危険

- 公開APIだけでは、複数のプラットフォームの最後を見分けられない。切り替えのあと3分を超えてSDKが次のビルドを始めない時は、続きのビルドの前に書き出しが始まり、その間SDKの続きが待たされうる。切り替えずに続けて別のプラットフォームを上げる流れがあれば、20秒で始まりうる。
- `OnSdkBuildStart` のアバターが再読み込みで失われた時は `SelectedAvatar` を使う。その間にSDKの画面で別のアバターを選び直すと、違うアバターを聞くことがある（聞くだけで、答えるまで送らない）。
- Android・iOSの設定のまま書き出した時に、PCの設定の時と同じVRMになるかは確かめていない。
