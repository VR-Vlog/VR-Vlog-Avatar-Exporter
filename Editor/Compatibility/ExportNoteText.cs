namespace VRVlog.LilToonExporter
{
    // Notes the export writes and the page after a transfer reads back by kind (TransferNotes).
    // Both use these texts, so a changed sentence is still recognised there.
    public static class ExportNoteText
    {
        // {0} the installed lilToon version, {1} the one the app draws with.
        public const string LilToonRendered = "アプリではlilToon {1}として描画します（導入済みのバージョンは{0}）";
        // {0} the number of expressions.
        public const string ExpressionsAdded = "VRChatから{0}個の表情を登録しました。選択中は顔の形を保つため瞬き・口・視線の自動変形を止めます。";
        public const string ExpressionsNone = "VRChatから追加できた表情は0件です。選択用の表情がVRMにない場合、アプリの表情ボタンは表示されません。";

        // {0} texture name, {1}×{2} before, {3}×{4} after.
        public const string LilToonTextureResized = "lilToon画像「{0}」を{1}×{2}から{3}×{4}に縮小しました（読み込み時のメモリ使用量を軽減）。";
        public const string OutputTextureResized = "{0}: 出力用画像を {1}×{2} から {3}×{4} へ縮小しました。元の画像は変更していません。";
        // {0} material name, {1}×{2} after.
        public const string MainTextureResized = "{0}: メインカラーの焼き込み画像をモバイル向けに {1}×{2} へ縮小しました。";
        // {0} the number of textures 自動で軽量化する made smaller, {1} the megabytes of texture memory saved.
        public const string TexturesLightened = "テクスチャ{0}枚を小さくしてメモリ使用量を{1}MB減らしました";
        // {0} the megabytes the VRM file lost to 自動で軽量化する's vertex data step.
        public const string VertexDataLightened = "メッシュの頂点データを詰めてVRMを{0}MB小さくしました";
        // {0} the number of images only other VRM apps show that 自動で軽量化する made smaller, {1} the megabytes the VRM file lost.
        public const string FallbackImagesLightened = "他のVRMアプリ向けの画像{0}枚を小さくしてVRMを{1}MB小さくしました";
        // {0} the number of textures the light tier of モデルの品質 keeps at the 最大 size, since their halving shows.
        public const string LightTierKept = "小さくすると見た目が変わるテクスチャ{0}枚はそのままの大きさにしました";
        // {0} the megabytes of the VRM without the high quality textures of モデルの品質, {1} with them.
        public const string QualityTierSizes = "高品質の画像を入れてVRMが{0}MBから{1}MBになりました";
        // {0} the number of textures 自動で軽量化する left out because only switched-off lilToon features use them, {1} their megabytes of texture memory.
        public const string InactiveTexturesOmitted = "オフの機能だけが使うテクスチャ{0}枚を書き出さずメモリ使用量を{1}MB減らしました";
        public const string AlphaMaskResized = "{0}: アルファマスクを含む画像を {1}×{2} へ縮小しました。";

        // PhysBone notes, each written as "<PhysBone name>: <sentence>". The first and the last are
        // written for every PhysBone; the others by its settings.
        public const string SpringForces = "揺れの力・減衰・重力はVRM向けの近似です。VRChatと同一の物理演算ではありません。";
        public const string SpringAdvanced = "Advanced積分のPull・Spring・Stiffnessは硬さと減衰に換算しました。";
        public const string SpringImmobileAllMotion = "Immobile（All Motion）は割合に応じて硬さを上げて近似しました。";
        public const string SpringImmobileWorld = "Immobile（World）はアプリの安定化（揺れの基準をモデルのルートにする）に委ねました。";
        public const string SpringGravityFalloff = "Gravity Falloffは書き出し時の角度と揺れの大きさから重力と硬さに換算しました。";
        public const string SpringStretch = "伸縮は保存せず、元のボーン長を保持しました。";
        public const string SpringAnimated = "Is Animatedは出力時の姿勢を基準とします。";
        public const string SpringLimit = "角度制限はUniVRMの制限へ近似しました。PolarのZ角度は0〜90度に制限します。";
        public const string SpringNotConverted = "Grab・Pose・外部衝突・PhysBoneパラメーターの連動は変換対象外です。";

        public static readonly string[] SpringSentences =
        {
            SpringForces, SpringAdvanced, SpringImmobileAllMotion, SpringImmobileWorld, SpringGravityFalloff,
            SpringStretch, SpringAnimated, SpringLimit, SpringNotConverted,
        };

        public static string Spring(string name, string sentence) => name + ": " + sentence;
    }
}
