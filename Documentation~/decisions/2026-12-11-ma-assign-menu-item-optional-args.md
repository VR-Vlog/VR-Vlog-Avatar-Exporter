# MAのAssignMenuItemParameterを引数の数に依らず呼ぶ

- 日付: 2026-12-11
- 対象: `Editor/MaAppearanceSnapshot.cs`・`Tests/Editor/AppearancePreparationTests.cs`
- Issue: #923

## 背景

表示の固定は、メニュー項目の自動のパラメーター名を書き出し用のコピーに合わせて付け替えるため、Modular Avatar（MA）の `ParameterAssignerPass.AssignMenuItemParameter` をリフレクションで呼んでいる。MAのシミュレーターと同じ `AssignMenuItemParameter(item, forceSimulation: true)` の呼び方で、今までは引数4つ（メニュー項目・`Dictionary<string, float>`・`IDictionary<string, ModularAvatarMenuItem>`・`bool?`）の形を型で探していた。

MA 1.19.5でこの関数に省略できる引数 `float? configuredBoolDefault` が足され、引数が5つになった。2.1.1もdevelopも型で探して見つからず（テストの呼び出しは名前で探して引数4つを渡していたので、引数の数が合わずに失敗した）、固定の途中で止まって「Modular Avatar 1.19.5では…固定できませんでした」と出していた。MAのメニュー項目と書き出しから除外するオブジェクトの両方があるアバターだけがこの呼び出しを通る。

## 決定

- 関数を名前で探し、1つ目の引数にメニュー項目、`forceSimulation` に `true` を渡し、ほかの引数はMAが決めた既定値（`ParameterInfo.DefaultValue`）で埋める。MA自身のシミュレーターも同じ2つだけを渡している。
- 既定値の無い引数が足されたとき、または `forceSimulation` が無くなったときは、今までどおり `MissingMethodException` で固定の途中で止める。
- テストも同じ関数（`MaAppearanceSnapshot.SimulatedMenuItemCondition`）を通して呼び、MAのバージョンごとの呼び方を1か所にまとめる。

## 残る危険

- MAが既存の引数の意味を変えたとき、または既定値で呼ぶと結果が変わる引数を足したときは止まらない。1.19.5の `configuredBoolDefault` は、既定値（`null`）のとき1.19.4と同じ値を返す。
