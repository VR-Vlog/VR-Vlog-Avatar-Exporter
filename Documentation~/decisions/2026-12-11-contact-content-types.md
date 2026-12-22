# ContactのContent Typesを書き出す（`VRVLOG_avatar_contacts` schema 2）

- 日付: 2026-12-11
- 対象: `Editor/AvatarContactsExport.cs`、`Formats/Runtime/AvatarContactsData.cs`、`Formats/Runtime/AvatarFormatVersions.cs`、`Schema/VRVLOG_avatar_contacts.2.schema.json`、`Formats/README.md`、`Tests/Editor/AvatarContactsExportTests.cs`、`CHANGELOG.md`

## 背景

VRChat SDK 3.10.1では、アバターに付けたContact Sender・ReceiverのInspectorにもContent Types（反応する相手の種類）が出る。`VRVLOG_avatar_contacts`の表は、形・大きさ・タグ・パラメーターなどを書いていたが、Content Typesは書いていなかった。

VRChatの[Contactsのドキュメント](https://creators.vrchat.com/common-components/contacts/)では、SenderのContent Typesは「そのSenderがワールド・アバター・アイテムのどのReceiverに反応させるか」、ReceiverのContent Typesは「どのSenderに反応するか」を決める設定と書かれている。送り手と受け手の両方に設定があるので、どちらか一方が相手の種類を選んでいなければ当たらない。

最初の案（#930の最初のコミット）は、Avatarを含まないContactを書き出しから外していた。これには次の問題がある。

- 「AvatarとWorldの両方」と「Avatarだけ」が書き出した後で区別できない。「Worldだけ」の受け手は消える
- アプリに後からワールドやアイテムのContactを足すと、VRChatと同じ判定ができない。直すには全員がアバターを書き出し直す必要がある

## 決めたこと

- Contactごとに、Content Typesで選ばれている種類を`contentTypes`（`avatar`・`world`の並び。Everythingは両方、Nothingは空）として書く。Contactを書き出しから外すことはしない
- 表のContactはすべてアバターに付いたものなので、Contact自身の種類は書かず、アバターの種類と決める
- キーが増えるので`schemaVersion`を2に上げ、`Schema/VRVLOG_avatar_contacts.2.schema.json`を足す。共有の読み手は1と2の両方を読み、1の表は全Contactが両方の種類に反応するものとして読む（Content Types以前のExporterの書き出しと同じ動き）
- すべてのContactが両方の種類に反応する表（既定のまま・古いSDKのContact）は、意味が同じなので`contentTypes`を書かずschema 1で書く。schema 2で書くのは、どれかのContactがAvatarかWorldを外しているときだけにする。schema 1しか読めないリリース済みのアプリ（Contactはオンで出している）で、多くのアバターのContactが動かなくなるのを避けるため
- Content Typesのフィールドが無い古いSDKのContactは、両方の種類（Everything）として書く
- Content Typesの値は、フィールドの列挙の名前（Avatar・World）で読み、数値を決め打ちしない。知らない種類が増えても書かない。列挙にAvatarもWorldも無いときは、フィールドが無いときと同じく両方として書く
- 当たり判定（両方が相手の種類を選んでいるときだけ当たる）はアプリが1か所で行う
- schema 2を読むアプリのバージョンは1.4.3とする（`AvatarFormatVersions`）。アプリの読み手は1.4.2に入らず、その後のリリースで入るため、次の版にする（1.4.2まではschema 1だけを読む）。1.4.3が読み手を含まずに出たときは直す

## 古い出力・古いアプリとの関係

- すべてのContactが両方の種類に反応するアバターは、今までどおりschema 1で書くので、古いアプリでもContactが動く
- schema 2の表（どれかのContactがAvatarかWorldを外しているアバター）は、schema 1しか読めない古いアプリではContactの表ごと読めず、FXのパラメーターは既定値のままになる（読み手は警告を出して飛ばし、ほかの表には影響しない）
- schema 1の表は新しいアプリで今までどおり動く

## 採らなかった案

- Avatarを含まないContactを書き出しから外す（#930の最初の案）: 背景の2つの問題があるため
- schemaVersionを1のままにして、`contentTypes`を任意のキーにする: 今の読み手はキーの過不足で表ごと拒むので、古いアプリでは結局読めない。ほかの表と同じくschemaVersionを上げる方が、どのアプリのバージョンから読めるかがはっきりする
