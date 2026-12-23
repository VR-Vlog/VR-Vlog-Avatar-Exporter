# lilToon

- 出典：[lilToon 2.3.4](https://github.com/lilxyzw/lilToon/tree/2.3.4)
- Copyright (c) 2020-2024 lilxyzw
- ライセンス：MIT — [ライセンス全文](lilToon-LICENSE.txt)

`AlphaMaskBaker.shader`・`LayerAlphaBakerSource.cs`（シェーダー `Hidden/VRVlog/LayerAlphaBaker` のソース）・`EmissionMaskBaker.shader`・`MatcapApproximation.shader` はlilToon 2.3.4の処理を改変して使用しています。出典は [ltspass_baker.shader](https://github.com/lilxyzw/lilToon/blob/2.3.4/Assets/lilToon/Shader/ltspass_baker.shader)、[lil_common_frag.hlsl](https://github.com/lilxyzw/lilToon/blob/2.3.4/Assets/lilToon/Shader/Includes/lil_common_frag.hlsl) と [lil_common_functions.hlsl](https://github.com/lilxyzw/lilToon/blob/2.3.4/Assets/lilToon/Shader/Includes/lil_common_functions.hlsl) です。

`Formats/Runtime/LilToon234Catalogue.cs` は、lilToon 2.3.4のシェーダーの宣言（シェーダーとプロパティの名前・型・既定値）から生成した一覧です。

lilToon本体（2.0.0〜2.3.4）は別途導入が必要です。上の改変は2.3.4の処理を元にしており、導入済みの版によって変わりません。
