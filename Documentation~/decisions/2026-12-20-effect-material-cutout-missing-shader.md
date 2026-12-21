# パーティクルの切り抜きのマテリアルを透過で書き、シェーダーの無いマテリアルを保存された値から読む

- 日付: 2026-12-20
- 対象: `Editor/AvatarEffectsExport.cs`、`Editor/UnsupportedShaderSubstitution.cs`、`Schema/VRVLOG_avatar_effects.1.schema.json`、`Tests/Editor/AvatarEffectsExportTests.cs`

## 背景

アプリで、アバターのパーティクルの粒が画像の形でなく四角く出ることがあった。アプリは書き出されたパーティクルのマテリアルを、色・`blend`（alpha・additive・opaque）・主画像だけで描く。`opaque`は画像のアルファを使わないので、粒の板がそのまま四角に見え、主画像が無いと粒の色の四角になる。

書き出しは次の2つで、本来は形の出るマテリアルを四角にしていた。

- 切り抜き（lilToonのCutout、StandardとParticles/Standard UnlitのCutoutの描画モード）は合成をしないので`_DstBlend`がZeroで、`blend`を`opaque`と書いていた。元のマテリアルはアルファが閾値を超える所だけを描くので、形が出る
- シェーダーがプロジェクトに無いマテリアルはエラーのシェーダーとして読まれ、`_Color`・`_MainTex`・`_DstBlend`を持たないので、白・画像なし・キューで決めた`blend`になっていた

## 決めたこと

- マテリアルの値は、非対応のシェーダーの置き換え（`UnsupportedShaderSubstitution`）と同じ`SourceValues`で読む。シェーダーのあるマテリアルはシェーダーが宣言する値、無いマテリアルは保存された値になる
- 色は旧Particlesの`_TintColor`の2倍、無ければ`_Color`、`_BaseColor`、シェーダーが主の色として示すもの、`_MainColor`、どれも無ければ白。シェーダーのあるマテリアルでは`_TintColor`・`_Color`・`_BaseColor`の順は今までどおり。これらが無いシェーダーは、今までの白でなく主の色を書く。シェーダーの無いマテリアルの保存された値には前のシェーダーの値も残るので、旧Particlesにしか無い`_TintColor`は最後に見る
- 主画像は、シェーダーが主の画像として示すものを先に、置き換えと同じ名前の一覧（`_MainTex`・`_BaseMap`など）から最初の画像を取る。シェーダーのあるマテリアルのレンダーテクスチャは今までどおり書き、読めなければ`effectTexture`に数える
- `blend`は今までどおり`_DstBlend`のOneをadditive、OneMinusSrcAlpha・OneMinusSrcColorをalphaにし、`_DstBlend`が無いか上の値でないマテリアルは、シェーダー名の`Additive`をadditive、キューが3000以上をalphaにする。それ以外（`_DstBlend`がZeroなど）は、置き換えの`Create`と同じ道で描画モードを決める`RenderMode`（lilToonとその派生は`_TransparentMode`、近似の表のあるシェーダーはその近似、VRChat SDKのシェーダーはその行、ほかは`GenericMode`）を使い、不透明ならopaque、切り抜き・半透明ならalphaにする
- 乗算のマテリアルは`GenericMode`が半透明とするのでalphaになる。今までのopaqueと同じく元の見た目とは違うが、四角よりは近い
- シェーダーの無いマテリアルの保存された値に前のシェーダーの値が残っていると、近似の表がその値で選ばれることがある。置き換えの`Create`と同じ動きなので、合わせておく
- 切り抜きをalphaで書くのは、記録の形を変えずに今のアプリのまま形が出るようにするため。閾値で切るのでなく同じアルファで混ぜるので、半透明の縁がうっすら残ることがあるが、四角より元に近い

## 採らなかったもの

- `blend`に`cutout`を足してアプリで閾値を切る: 拡張のバージョンとアプリの更新が要り、今のアプリでは読めない値になる。alphaで近い見た目が出るので見送った
