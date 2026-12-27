# FX をどう読むかの目印を、別の拡張 VRVLOG_avatar_animator_semantics に書く

- 日付: 2026-12-17
- 対象: `Formats/Runtime/AvatarAnimatorSemantics.cs`、`Formats/Runtime/AvatarFormatVersions.cs`、`Schema/VRVLOG_avatar_animator_semantics.1.schema.json`、`Editor/AvatarAnimatorCapture.cs`、`Editor/AvatarAnimatorPacking.cs`、`Formats/README.md`
- ブランチ: 試作ブランチ `prototype/reference-behavior` だけに入れる。2026-12-24に、試験版の `alpha/3.0.0` にも入れた（[3.0.0-alpha.1の決定記録](2026-12-24-release-3.0.0-alpha.1.md)）。2026-12-27に、安定版の3.0.0として `main` に入れた（[3.0.0の決定記録](2026-12-27-release-3.0.0.md)）

## 背景

試作ブランチでは、FX を参照の実装と同じ動きで再生できるように、書き出しの中身を変えていく。アプリ側は、この新しい読み方を機能フラグの後ろに置く。ただし、フラグをオンにしても、これまでの書き出しで作ったファイルまで新しい読み方で再生すると、そのファイルの FX が今と違う動きになり、壊れて見えることがある。アプリには、ファイルごとに「新しい読み方の前提で書いたか」を見分ける手がかりが要る。

## 決定

- `VRVLOG_avatar_animator` を書くファイルには、別のルート拡張 `VRVLOG_avatar_animator_semantics` を足し、`{"schemaVersion": 1, "semantics": ["reference"]}` を書く。`extensionsUsed` には入れ、`extensionsRequired` には入れない
- `reference` は「このファイルの FX は、参照の実装が再生するとおりに再生する前提で書いた」という意味。アプリは、機能フラグがオンで、かつファイルにこの目印があるときだけ新しい読み方で再生する。目印の無いファイルは、フラグによらずこれまでどおりに読む
- 目印は `VRVLOG_avatar_animator` と同じ段で書く（`AvatarAnimatorCapture.Inject` の `AvatarAnimatorPacking.Place` の直後）。`VRVLOG_avatar_animator` を外すとき（`AvatarAnimatorCapture.Remove` から呼ぶ `AvatarAnimatorPacking.Remove`）は、目印と、その `extensionsUsed` の項目も一緒に外す。FX の拡張が無いのに目印だけが残るファイルを作らない
- `semantics` は目印の名前の並び。この書き出しは `reference` の1つだけを書く。読む側（`AvatarAnimatorSemantics.Read`）は、知らない名前を捨てずに残す。後の書き出しが別の目印を足しても、今の読み手がファイルごと退けないようにするため。形は厳しく確かめる: キーは `schemaVersion` と `semantics` のちょうど2つ、`schemaVersion` は 1、`semantics` は空でない64文字までの文字列が1〜64個で、重なりは無い。外れたら他の読み手と同じく例外を投げる
- `VRVLOG_requiredAppVersions` の値は、`VRVLOG_avatar_animator` schema 2 と同じ `1.2.9`（仮）にする。目印を知らないアプリは拡張を無視して FX をこれまでどおりに再生するので、FX の拡張そのものより新しいアプリは要らない

## 書き出しのバージョンでなく目印にした理由

`asset.extras.VRVLOG_exporterVersion` の値で「この版より後なら新しい読み方」と決める案は採らなかった。試作ブランチから作るパッケージの版と、公開している版の並びは、確実には前後を決められない。並びを取り違えると、新しい読み方の前提で書いていない古いファイルを新しい読み方で再生してしまい、FX が壊れることがある。目印なら、新しい読み方の前提で書いたファイルにだけ付くので、取り違えが起きない。

## 別の拡張にした理由

公開済みのアプリの `AvatarAnimatorData.Read` は、`VRVLOG_avatar_animator` の中に知らないキーがあると拡張ごと退ける。目印をその中のキーとして足すと、今のアプリで FX 全体が動かなくなる。アプリは知らない `VRVLOG_` 拡張を読まずに無視するので、別の省略できる拡張なら、今のアプリでは目印だけが読まれず、FX はこれまでどおり動く。`extensionsRequired` に入れないのも、目印を知らない読み手でファイルを開けるようにするため。

## 採らなかった案

- `VRVLOG_avatar_animator` の `schemaVersion` を上げる: 今の読み手は知らない schema の拡張を丸ごと捨てるので、今のアプリで FX 全体が動かなくなる
- 目印を真偽値1つにする: 後で別の読み方の違いを足すたびに拡張の形を変えることになる。名前の並びにして、知らない名前を残す決まりにした

## 確かめたこと

- PR の説明に書く（`AvatarAnimatorSemantics` の読み書きの境界、目印が FX の拡張と一緒に書かれて外れること、必要なアプリの版が書けること）
