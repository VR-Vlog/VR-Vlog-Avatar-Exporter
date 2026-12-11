# Content TypesでAvatarを含まないContactを表から外す

- 日付: 2026-12-11
- 対象: `Editor/AvatarContactsExport.cs`、`Formats/Runtime/AvatarContactsData.cs`、`Schema/VRVLOG_avatar_contacts.1.schema.json`、`Formats/README.md`、`Tests/Editor/AvatarContactsExportTests.cs`、`CHANGELOG.md`

## 背景

VRChat SDKのContact Sender・Receiverには、`VRVLOG_avatar_contacts`に書いていない設定がContent Types（`contentTypes`、`DynamicsUsageFlags`の`Avatar`・`World`）だけ残っていた（SDK 3.10.1の`ContactBase`・`ContactReceiver`・`ContactSender`のシリアライズされるフィールドをリフレクションで並べて確かめた）。Content Typesは「どの種類のコンテンツのContactを検出するか」を決める。Avatarを含まないContactは、アバターのContactと重なっても反応しない。アプリにはアバターしかいないので、こうしたContactを表に書くと、VRChatでは動かない仕掛けがアプリでだけ動く。

## 決めたこと

- Content TypesにAvatarを含まないContact（WorldだけかNothing）は表に書かず、`omitted`に新しい`kind`の`notForAvatars`で数える。知らない形のContactと同じく、Receiverの64個の枠もFXの`enabled`の番号も取らない
- 書き出しの結果の警告は出さない。アプリで動くはずのものは何も減らないため
- Content Typesのフィールドが無い古いSDKのContactは、Everything（今までどおり書く）とする

## 古い出力との関係

- 表のキーは変えないので`schemaVersion`は1のまま。古い読み手は`omitted`の末尾の知らない`kind`を残して読む（`SharedReaderKeepsTheOmittedKindsANewerExporterAdds`）
- Content TypesにAvatarを含むContact（既定のEverythingを含む）だけのアバターの出力は変わらない

## 採らなかった案

- `contentTypes`のキーを足して書く: 今の読み手はキーの過不足で表ごと拒むので、`schemaVersion`を2に上げることになる。アプリにはWorldのContactが無く、値の使い道が「当たらない」の判断だけなので、書き出す側で外せば足りる

## 確かめたこと

- EditModeテスト`ContactsThatDetectNoAvatarAreLeftOut`（新規）と`AvatarContactsExportTests`の既存のテスト
