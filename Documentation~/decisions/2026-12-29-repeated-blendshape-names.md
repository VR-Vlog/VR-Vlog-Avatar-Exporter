# 同じ名前のBlendShapeが複数あるメッシュで、調整済みの形の保存を止めない

- 日付: 2026-12-29
- 対象: `Editor/AvatarBaseShape.cs`・`Tests/Editor/RepeatedBlendShapeNameTests.cs`・`Tools/run-behavior-tests.ps1`・`CHANGELOG.md`
- Issue: ISSUE_NUMBER

## 背景

1つのメッシュに同じ名前のBlendShapeが2つ以上あり（区切り用の空のBlendShapeが全部同じ名前、など）、そのレンダラーのBlendShapeを0以外に調整しているアバターは、書き出しが `Blend shape frame weight must be greater than previous frame weight` で止まっていた。バージョンに関係なく起きる。BlendShapeを全部0のままにしているレンダラーは書き出せていた。

調整済みのBlendShapeを基本の顔・体形として保存する処理（`AvatarBaseShape.Rebase`）は、メッシュのコピーのBlendShapeを消し、元の名前で1つずつ足し直す。Unityの `Mesh.AddBlendShapeFrame` は、足す先のBlendShapeを名前で決める。同じ名前が続くと2つ目は「1つ目へのフレームの追加」になり、重みが増えていないので例外になる。離れた位置にあると `Blend shape name already exists` になる。読み込んだモデルのメッシュは同じ名前を複数持てるが、APIで作り直すメッシュは持てない。

Exporterのコードで、元のメッシュの名前を使ってBlendShapeを全部足し直すのはここだけ。ほかの処理（瞬き・表情・メニュー・トラッキング用の形）は、メッシュのコピーに、重ならないように作った名前のBlendShapeを足すだけで、同じ名前を持つメッシュでも動く。

## 決定

- 作り直すメッシュでの名前を1か所（`AvatarBaseShape.RebuiltShapeNames`）で決める。ある名前の最初のBlendShapeはその名前のまま。2つ目以降は `_2`・`_3`…を付け、元のメッシュにある名前は飛ばす。番号の付け方は、生成する名前で使っている `DeterministicNames.Unique` と同じ。
- 最初の1つに名前を残すのは、Unity（アニメーションの `blendShape.<名前>`・`GetBlendShapeIndex`）もExporterの処理も、名前から最初の1つを引くため。作り直した後も、名前での参照は元のメッシュと同じBlendShapeに届く。
- BlendShapeの数・並びは変えないので、番号での参照（レンダラーの値・VRMの表情）はそのまま。値と変形の計算は変えていない。
- 同じ名前を持たないメッシュでは、名前は元のままで、書き出しは変わらない。
- 元のメッシュ・元のアセットは変えない（今までどおり、コピーを作り直す）。
- 2つ目以降を消す・1つにまとめる、はしない。番号がずれて、番号で指している値と表情が別のBlendShapeに当たる。
- 書き出しの最初に全部のメッシュの名前を付け替える、はしない。BlendShapeを調整していないメッシュは今も書き出せていて、作り直すとフレームの構成などを変えずに通している経路に手が入る。書き出したVRMに同じ名前が残っても、読み込み側（UniVRM）が2つ目以降を別の名前にして読むので、読み込みは止まらない。

## 書き出したVRMで変わること

- 直す前に止まっていたアバターが書き出せる。
- 付け替えた2つ目以降の名前がVRMに残るのは、そのBlendShapeを表情が番号で使っているときと、使われないBlendShapeを省く最後の工程がファイルをそのままにしたときだけ。どこからも使われないBlendShapeは、今までどおり最後の工程で省く。
- 作り直したメッシュでは、付け替えた2つ目以降の名前（`JawOpen_2` など）は、アプリが名前で動かす名前の決まりに当たらない。そのBlendShapeは、ほかに使われていなければ省く。最初の1つは名前のままなので、アプリが名前で動かす。
- BlendShapeを調整していないメッシュは、この変更の前と同じVRMになる。同じ名前の2つ目以降もVRMに残り、読み込み側が別の名前にする。アプリがそれをどう扱うかは、この変更では変えていない。

## 確かめたこと

- `RepeatedBlendShapeNameTests`（6件）。同じ名前が隣り合う・離れている・付けようとした名前が元からある、のそれぞれで、数・番号・基本の形・それぞれの変形・元のメッシュが変わらないこと。フレームをそのまま写すBlendShape（評価できないフレーム構成）が同じ名前でも、フレームが1つ目に混ざらないこと。書き出しから読み込みまでを、BlendShapeを調整したとき・全部0のときの両方で通し、読み込んだ形が元のアバターと同じこと、表情が番号で指すBlendShapeが変わらないこと、`JawOpen` の名前で引けるのが最初の1つであること。作り直しを通る4件（`Rebase` の2件・`Preserve`・BlendShapeを調整した書き出し）は、直す前のコードでは上の例外で失敗する。
- Unityを使わない挙動テスト（`Tools/run-behavior-tests.ps1`）は `Editor/AvatarBaseShape.cs` を単体でコンパイルするので、ソースの一覧に `Editor/DeterministicNames.cs` を足した。
