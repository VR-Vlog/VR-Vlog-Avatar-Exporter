# 読み手が分かっている必要がある機能を、別の拡張 VRVLOG_requirements に書く

- 日付: 2026-12-21
- 対象: `Formats/Runtime/AvatarRequirements.cs`、`Formats/Runtime/AvatarFormatVersions.cs`、`Schema/VRVLOG_requirements.1.schema.json`、`Editor/AvatarAnimatorCapture.cs`、`Editor/AvatarAnimatorPacking.cs`、`Formats/README.md`
- ブランチ: 試作ブランチ `prototype/reference-behavior` だけに入れる。2026-12-24に、試験版の `alpha/3.0.0` にも入れた（[3.0.0-alpha.1の決定記録](2026-12-24-release-3.0.0-alpha.1.md)）。2026-12-27に、安定版の3.0.0として `main` に入れた（[3.0.0の決定記録](2026-12-27-release-3.0.0.md)）

## 背景

参照の実装どおりに FX を書いたファイルを、その読み方を知らないバージョンのアプリで開くと、ファイルは開けても FX が書いたとおりに動かない。目印`VRVLOG_avatar_animator_semantics`（`2026-12-17-avatar-animator-semantics-mark.md`）は「FX をどう読むか」を伝えるが、目印を知らないアプリは目印を読まないので、利用者に「アプリを更新してください」と伝える手がかりにならない。ファイルが読み手に求める機能を、拡張ごとの目印とは別に、一般的な形で書いておく。

## 決定

- 新しいルート拡張`VRVLOG_requirements`を足し、`{"schemaVersion": 1, "features": ["avatar_fx_reference"]}`を書く。`extensionsUsed`には入れ、`extensionsRequired`には入れない
- `features`は、ファイルを書いたとおりに見せるために読み手が分かっている必要がある機能の名前の並び。1〜64個、重なり無し、1つは1〜64文字で、使える文字は ASCII の`a`〜`z`・`0`〜`9`・`_`・`.`だけ。キーは`schemaVersion`と`features`のちょうど2つ。外れたら`AvatarRequirements.Read`は拡張ごと退ける
- 読み手（`AvatarRequirements.Read`）は知らない名前も捨てずに返す。後の書き出しが機能を足すため。アプリは返った名前のうち自分が知らないものがあれば「アプリを更新してください」と伝え、ファイルはそのまま読み込む
- `schemaVersion`が 1 より新しい宣言は、それ自体を読み手が知らない要件として扱う。更新を案内する読み手（アプリ）は、`AvatarRequirements.Read`が形の違いで退けても`schemaVersion`を見て、`VRVLOG_requirements/<バージョン>`という名前の知らない要件として案内する。新しい形の宣言を黙って読み飛ばし、更新の案内が出なくなるのを避けるため
- `avatar_fx_reference`は「`VRVLOG_avatar_animator`の FX を参照の実装が再生するとおりに再生する前提で書いた」という意味。今は目印`reference`を書くときだけ、同じ所（`AvatarAnimatorCapture.Inject`）で書く。`VRVLOG_avatar_animator`を外すとき（`AvatarAnimatorPacking.Remove`）は、この機能を`features`から外し、残りが無ければ拡張と`extensionsUsed`の項目も外す。FX の拡張が無いのに、その FX のための要件だけが残るファイルを作らない
- `VRVLOG_requiredAppVersions`には schema 1 に`1.4.1`（仮）を書く。`extensionsUsed`の`VRVLOG_`拡張にはすべて値が要るため。値はアプリの読み手が入るバージョンが決まったら直す

## 目印と分けた理由

目印は「この拡張をどう読むか」で、拡張ごとに意味が決まる。要件は「読み手がどの機能を分かっている必要があるか」で、拡張をまたいで使う。1つにまとめると、目印を知らない読み手は要件も読めず、更新を促せない。

## バージョンでなく機能の名前にした理由

「アプリのバージョンがこれ以上なら読める」と書く案は採らなかった。開発用や検証用のビルドのアプリのバージョンは、機能の有無と前後が一致しないので、バージョンの比較では読めるかどうかを決められない。書き出しのバージョン（`asset.extras.VRVLOG_exporterVersion`）で読み方を変える案も、書き出しのバージョンが読み方を選ばない方針なので採らない。機能の名前なら、読み手は自分が実装した名前と突き合わせるだけで決められる。

## 古いアプリとの関係

この拡張を知らないアプリは、知らない`VRVLOG_`拡張として無視し、ファイルをこれまでどおり読み込む。`extensionsRequired`に入れないのはそのため。

## 確かめたこと

- PR の説明に書く（`AvatarRequirements`の読み書きの境界、`VRVLOG_avatar_animator`と一緒に書かれて外れること、必要なアプリのバージョンが書けること）
