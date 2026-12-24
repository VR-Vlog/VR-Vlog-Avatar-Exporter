> Stable **2.3.1** is the current release. Open the expression board or send an avatar to the app with **VR Vlog → アプリに転送（かんたん）｜Send to App (Quick)...** / **アプリに転送（通常）｜Send to App...**; the QR is scanned with the phone's camera. Select it in ALCOM without enabling **Show pre-release packages**. Uploads start only when you press the button. Previously published ZIPs remain unchanged.

# VR Vlog lilToon VRM Exporter

[日本語](README.md) · [English](README.en.md)

[![MIT License](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)
[![Validate](https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter/actions/workflows/validate.yml/badge.svg?branch=main)](https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter/actions/workflows/validate.yml)

Export your lilToon avatar to **VRM 1.0** for VR Vlog on iPhone. This Unity package saves a standard MToon fallback and a validated lilToon extension in the same file, using temporary copies to preserve the source avatar.

[Install](https://vrvlog.fun/exporter/) · [Latest stable release](https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter/releases/latest) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

## Features

- Export lilToon material settings and textures for VR Vlog's dedicated renderer, with a standard MToon fallback for other VRM viewers.
- Export lilToon's AudioLink settings. Only an app version that supports them plays the lights and movement; an earlier one shows the material with AudioLink off. Materials that use Audio Link As Local and lilToon Lite export with AudioLink off.
- Preserve supported expressions, blinking, tracking morphs and appearance prepared by Modular Avatar / NDMF.
- Export one-eye blinks. When only the both-eyes blink is known by name, the exporter looks on the same face mesh for two shapes that each close only the left or the right eye and together match the both-eyes blink, and uses them as the left and right blinks. When the two sides together match the both-eyes blink, the blink closes both of them at 100%; otherwise it keeps the both-eyes shape.
- Save the face and body shapes that the FX layer holds constant in its normal state, such as a mouth or eyes kept open by the idle FX, as the VRM's neutral. Shapes that change over time keep the export copy's values.
- Convert supported PhysBones to VRM SpringBones, with diagnostics for approximations and unsupported settings.
- Set a bone-type VRM 1.0 look-at from the midpoint of the eyes when both eye bones exist. Its range comes from the Avatar Descriptor's Eye Look poses when they can be measured; otherwise UniVRM's default range is used. A VRM 1.0 look-at already edited in the avatar's Vrm10Instance settings is kept.
- Inspect export failures and try supported recovery options on a fresh copy of the avatar.

The exporter does not reproduce every shader effect, Animator behavior or VRChat gimmick. See the [detailed scope and limitations in Japanese](README.md#対応範囲と制限).

Materials on shaders other than lilToon are replaced with official lilToon. For toon shaders with a lighting type (`_LightingMode`) and switchable sections, each section is mapped onto the lilToon item with the same role: shadows (border and blur per lighting type, shadow colors, a second shadow), the light limits, color adjustment (hue, saturation, brightness, gamma, gradation), two matcaps, rim light, outline, emission (including blinking), alpha mask and stencil. Sections official lilToon does not have (decals, dissolve, glitter, AudioLink and others) are not exported; the material and section names are listed before saving. Hue (when the source rotates it in OKLab), saturation and ramp-texture shadows are close approximations, not exact.

Materials on Silent's Cel Shading (Crosstone, Lightramp and their outline variants) carry the rendering mode (opaque, cutout, fade, transparent), the transparency settings, the tint and its HSV adjustment, the shading (Crosstone's first and second tone with their step and feather, Lightramp's ramp image), the outline, rim light, matcaps, emission and specular over to the lilToon items with the same role, approximating the original look. Back faces of double-sided materials are lit like their front, as in the original. Detail maps, hatching, AudioLink, subsurface scattering, the fur layers and similar effects are not exported and are listed before saving. Lightramp shading fits the ramp image to lilToon's shadow border and blur, so a ramp with three or more steps or a colored ramp does not match the original exactly. The hue shift, a rotation in YIQ, is approximated with lilToon's HSV, and the tint mask is not carried over.

Materials on Unity-chan Toon Shader (UTS2, UTS3), Arktoon and Xiexe XSToon also carry the shade colors and images, borders and blur, rim light, matcap and outline to the official lilToon properties with the same role. XSToon also carries its rendering mode, shade ramp and color adjustment, and Arktoon its Plan B shade, shadow cap and back face brightness.

Materials on official VRChat SDK shaders (Toon Standard, Mobile, Standard Lite, Sprites, UI, Video, Panosphere, Mirror and others) are mapped per shader onto the lilToon items with the same role: shadows, specular, matcap, rim light, detail, outline, and additive or multiply blending carry over, and hue and color masks are baked into the main texture. Projection (Panosphere), cubemaps and mirror reflections are not exported and are listed before saving. The Toon Standard ramp color is read as grey, baked images are at most 2048 px, and vertex colors are not applied.

Materials on Mochie Standard (Standard, Lite and Mobile) carry the blending mode (opaque, cutout, fade, transparent), a mask chosen as the alpha source, the normal map strength, emission (color, strength and mask), and metallic and roughness (separate maps and the channels of a packed map) over to the lilToon items with the same role, and bake the filtering (hue, saturation, contrast and brightness) into the main texture with Mochie's formula (except the Oklab hue). On Mobile the alpha source and the emission mask are not read, as in the shader. Emission and post filtering, parallax, detail, rain, triplanar mapping, wind, subsurface scattering, AudioLink and similar effects are not exported and are listed before saving. Shading is approximated with lilToon's shadow border and blur, so the light falloff does not match the original exactly.

Materials on orels Toon (the `orels1/Toon/` and `orels1/Toon/v2/` shaders) carry the rendering mode (Main, Cutout and Transparent in the shader name), the ramp shading, the hue, saturation and value adjustment (baked into the main texture with the shader's formula), the alpha scale and the separate alpha texture, the outline, emission, rim light, matcaps (up to two on v2), and metallic and smoothness over to the lilToon items with the same role. Rim shadow, specular, occlusion, detail normals, decals, AudioLink, LTCGI and similar effects are not exported and are listed before saving. The ramp is approximated with one shadow border and blur, so a ramp with several steps does not match the original exactly.

With **補助ギミックを自動除外** (auto-exclude helper gimmicks) on, which is the default, the export leaves out what does nothing in a VRM:

- VRChat-only gimmicks: an object with a Modular Avatar menu or animator merge that contains a camera, sound, particles, a light, a contact or a constraint, and whose meshes are not drawn like the avatar (lilToon, MToon or a shader shared with the body). It is removed as a whole, also when it is hidden, its own animations have a key that shows it, and it contains a camera (hidden props without a camera still export as toggles). Outfits bound to the body's bones and props drawn like the avatar stay. Gimmicks without VRChat-only parts are only listed for review.
- Objects that a Modular Avatar Platform Filter leaves out of the generic (VRM) platform. Objects whose filters both include and exclude platforms are only listed for review.
- Pose tools, found by what they do, not by name, because the app applies poses itself:
  - objects with pose animations that move the trunk or legs (animations of only the hands, fingers, head or face do not count). Outfits bound to the body's bones and the VRChat Avatar Descriptor stay;
  - objects that move the body's bones elsewhere in the build before export (a Modular Avatar World Fixed Object with a Bone Proxy on the hips). The VRM would lose the bones' parent-child order and the app could not pose it.
- Empty objects with no mesh and no bones, such as holders of VRChat menus or settings. The number left out is logged to the Console.

Removed and reviewed objects appear in the export result list. To keep one, choose **含める** (include) in the **VRChat用のギミック** (VRChat gimmicks) section on page 2 of the expression board, **除外するオブジェクト** (objects to leave out). Keeping a gimmick in the VRM does not reproduce how it works in VRChat. The choice is saved in the avatar's export settings. The expression board applies the choice to the preview when you leave the page. If you include a tool that moves the body's bones, the export stops and names the bones that left the humanoid order.

## Requirements

| Component | Supported version |
| --- | --- |
| Unity | 2022.3; use the version recommended by VCC / ALCOM for your VRChat project |
| lilToon | Any version from 1.0.0 and from 0.12.0-beta.4; the app draws it as lilToon 2.3.4, so 2.3.4 is recommended (earlier, 0.12.0-beta.1–beta.3 accept 2.0.0–2.3.4 and stable 0.11.15 supports 2.3.4 only); install it with your avatar before exporting, through VCC / ALCOM or from the unitypackage under `Assets` |
| UniVRM / UniGLTF | Not required; UniVRM 0.131.4 is bundled with renamed namespaces and shaders, so an installed UniVRM of any version does not conflict |
| VR Vlog | 0.1.1 (build 345) or later for basic lilToon import; newer features require a compatible app version |
| VRChat SDK | Optional; checked with 3.5.0 or later and below 3.11.0, including pre-releases below 3.11.0. Expression files with VRC Animator Play Audio need 3.5.2 or later and below 3.11.0 |
| NDMF | Optional; a stable release from 1.6.0 up to (but not including) 2.0.0 when the avatar uses Modular Avatar or another NDMF tool; the pre-releases 1.15.0-beta.1 and beta.2 also pass for Modular Avatar 1.19.0-alpha.2 |
| Avatar Optimizer | 1.7.0 or later. VCC and ALCOM install it (and NDMF) together with the Exporter. Avatar Optimizer 1.9 needs VRChat SDK 3.7.0 or later and below 3.11.0, so in an SDK 3.5 or 3.6 project, update the SDK to 3.7 or later first, or install an older Avatar Optimizer from its author's repository. In a project without the VRChat SDK, the VRChat SDK is installed along with Avatar Optimizer |
| Modular Avatar | Optional; 1.12.2 or later (pre-releases included, no upper bound) when the avatar uses Shape Changer, Object Toggle, Material Setter, Material Swap or Mesh Cutter. Other avatars export with any version |

Install Modular Avatar and its dependencies beforehand if your avatar uses them. The [dependency policy](Compatibility/dependencies.json) records supported versions; the exporter reports missing or unsupported packages without automatically changing them.

The installed lilToon version does not stop an export. 1.x, versions newer than 2.3.4 and pre-releases export too, and the export result notes that the app draws the materials as lilToon 2.3.4. The app always draws lilToon materials with 2.3.4, whatever version the project has, so use 2.3.4 if Unity should look the same as the app.

Before each export the exporter compares the lilToon shaders the avatar uses with 2.3.4 and lists the differences as warnings on the export screen, then continues: properties that 2.3.4 does not have are left out, a material that lacks a 2.3.4 property or has one with another type or texture kind is exported as an MToon approximation (shown as approximated in the export result), and passes are written as in 2.3.4. Only two cases stop: lilToon is not installed, or its bake shader `Hidden/ltsother_baker` differs from 2.3.4. Materials made in a version before 2.3.4 export with the look they have after updating lilToon to 2.3.4. See [supported lilToon versions](Compatibility/README.md#supported-liltoon-versions) for differences such as backlight alpha and the known differences with lilToon 2.4.x.

## Installation

1. Open the [installation page](https://vrvlog.fun/exporter/) and select **VCC / ALCOMに追加** (add to VCC / ALCOM).
2. Open your Unity project's package manager in VCC / ALCOM.
3. Install **VR Vlog lilToon VRM Exporter 2.3.1** from the stable versions. **Show pre-release packages** is not needed.

If the button does not open your package manager, add this repository URL manually:

```text
https://vrvlog.fun/exporter/index.json
```

Existing personal and organization repository registrations remain supported. Keep the current registration; no migration, second registration or reinstall is required. All listing endpoints are synchronized after approved publication.

To install from Unity without opening VCC / ALCOM, download `com.vrvlog.liltoon-vrm-exporter-installer-<version>.unitypackage` from [Releases](https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter/releases) and import it into the open project. After you confirm, it adds `https://vrvlog.fun/exporter/index.json` to the project and to the VCC / ALCOM repositories, installs the exporter into `Packages`, and removes its own files. It installs the newest version in the listing within the same series (1.x below 2.0.0 for a 1.0.0 installer, 0.12.x for a 0.12.0 installer); beta installers also accept betas. A version that was just released may not be in the listing yet; wait a moment and retry. To install a specific version, use the ZIP.

For manual installation, use **ZIPで導入** on the installation page. Download the exporter ZIP and extract it into a folder under the project's `Packages` directory, with its `package.json` directly inside that folder.

Back up your Unity project before updating. Re-export from the original avatar to apply exporter changes to an existing VRM.

Previous stable **0.11.14** fixes exports stopping during neutral expression sampling when FX and another Playable Layer, such as Locomotion, use the same blend shape. Affected expression groups retain their current settings on the export copy, with the targets and reasons reported as warnings. Independent neutral expressions are still evaluated; the original avatar and controllers are unchanged.

The export details and failure windows offer **Copy full text** and **Save text**. Both include every diagnostic and the complete retained exception, including inner exceptions and stack traces. Text files use UTF-8. Full text includes avatar names and paths; the separate **Copy shareable diagnostics** action keeps its redacted report.

Stable 1.0.0 and later include QR transfer through **アプリに転送**, as did stable 0.11.15. Previously published stable 0.11.14 remains export-only. QR transfer requires a compatible receiving app. Check the [Japanese release guidance](README.md#インストール) and [cloud transfer guide](Documentation~/CloudTransfer.md) for the supported app and platform before using it.

## Updating

When a new version is out, the exporter's windows, such as the expressions board and **アプリに転送**, show "New version v… is available" under the header. The check runs once each time Unity starts, and nothing is shown offline or during an export.

Select **×** to hide the notice for that version. The version at the top right then reads "vOld → vNew"; select it to bring the notice back.

### Installed with VCC or ALCOM

Select **Update** in the notice and confirm. The same applies to installs from the installer unitypackage. Unity pauses while the files are replaced and reloads scripts when it finishes. The update is done when "Updated to v…" appears after the reload.

You can also update from the package manager in VCC / ALCOM.

If the button reads **How to update**, update from the package manager in VCC / ALCOM. If the new version is not listed there, add `https://vrvlog.fun/exporter/index.json` as described in [Installation](#installation).

If "Update failed" appears, the version you had is kept. Select **Try again** or update from the package manager in VCC / ALCOM.

### Installed from a ZIP

The button cannot update a ZIP install.

1. Close Unity.
2. Delete the exporter's folder under `Packages`.
3. Download the new ZIP from **ZIPで導入** on the [installation page](https://vrvlog.fun/exporter/) and extract it as in [Installation](#installation).

To update with the button from then on, delete the ZIP folder and install again with VCC / ALCOM or the installer.

## Quick start

The steps below describe stable 2.3.1. Previously published ZIPs are unchanged. The UI follows the editor locale; the labels below match the Japanese guide.

1. Open your avatar in Unity. Enable the avatar, its parents and the outfit you want to export.
2. Select the avatar's root object in the Hierarchy and choose **VR Vlog → アプリに転送（通常）｜Send to App...** (also in the Hierarchy right-click menu, and for a prefab in the Project right-click menu). To only save a VRM file, press **VRMを保存** on the board's third page.
3. The expression board opens and runs **書き出しを準備** for the selected avatar. To switch avatars, press **変更** next to the **アバター** field on page 1.
4. Every expression found on the avatar starts in **その他の表情**, which is exported as VRM custom expressions. Drag a face onto one of the five VRM expression slots (happy, angry, sad, relaxed, surprised), or right-click it to move it. Move faces you do not want into **書き出さない表情**. Click a face to preview it. Drop more .anim files from Project onto **その他の表情**. Expressions are optional; model-only export is supported.
5. Slots filled from names are marked **自動**; confirm them all with **自動の候補○件を確定**. A slot's header menu also offers a BlendShape or **なし**, and × clears a slot. Unassigned slots stay empty.
6. The board has four pages: **1 表情の設定** (expressions), **2 視線の設定** (gaze), **3 除外するオブジェクト** (objects to leave out) and **4 VRMの保存と転送** (save and send the VRM). Add optional body poses and check blinking on page 1, then press **次へ：視線の設定**. On page 2, check and if needed change how far the eyes turn when they follow the camera in the app (up, down and sides), with previews of the face looking each way; left unchanged, the export is as before. Press **次へ：除外するオブジェクト**, review VRChat gimmicks and objects to leave out on page 3, then press **次へ：VRMの保存と転送**; changed exclusions are applied to the preview before page 4 opens. Page 4 has the name, author and **VRMの利用条件** (VRM terms of use) fields, with **VRMを保存** and **QRコードを作る** side by side. Set the author and the original license terms, then select **VRMを保存**. **戻る** goes back one page. Saving does not need the terms consent.

When the body poses exceed the app's limits (128 poses, 32,768 frames of moving poses in total, 16MB of moving pose data, 2MB of still pose data), the **アプリの上限を超えた項目** (items over the app's limits) window opens once during the export. By default it leaves out poses from the end of the list; choose the poses to keep and press **この内容で書き出す** (export with this). The choice is saved in the avatar's export settings and used by later exports, including **アプリに転送（かんたん）**. Poses left out are listed as **同梱ポーズ** (bundled poses) in the export result list. Within the limits the window does not open.

The author is a required VRM field. While it is empty or only spaces, **VRMを保存** stays disabled and the line under the field reads "VRMには作者名が必要です". The author used for a save is remembered per avatar in this PC's Unity Editor preferences and filled in the next time you choose the same avatar. For an avatar without a remembered author, the field keeps what you typed. Only the author name is stored, and nothing is written to the avatar, the project or the VRM. Avatars in an unsaved scene are not remembered.

See the [VRM export guide](Documentation~/ExperimentalExpressionCapture.md) for file support and capture ranges. To send the VRM to the phone, press **QRコードを作る** on page 3 (or use **アプリに転送（かんたん）**), then **QRを表示**, and scan the QR with the phone's camera. See the [cloud transfer guide](Documentation~/CloudTransfer.md) for requirements and transfer limits. Consent persists between sessions; opening the transfer window never uploads automatically. Android receiving remains disabled.

Right-click the avatar root in the Hierarchy and choose one of two entries under **VR Vlog**. The **VR Vlog** menu in the menu bar has the same entries and transfers the avatar selected in the Hierarchy. Both are greyed out unless exactly one avatar root is selected. Both menus list **アプリに転送（かんたん）｜Send to App (Quick)...** and **アプリに転送（通常）｜Send to App...**. To only save a VRM file, press **VRMを保存** on the third page of **アプリに転送（通常）**.

- **アプリに転送（かんたん）** (quick): confirm the name, author and terms consent, then press **QRコードを作る**. The name and author start from the last transfer of this avatar. It exports exactly what the normal flow exports when nothing on the expression board is changed (the expressions last assigned on the board for this avatar, automatic where none, and the objects excluded earlier); the only difference is that the export result list is not shown. Problems that stop an export still stop it with the reason. **表情とオブジェクトを選ぶ** switches to the normal flow.
- **アプリに転送（通常）** (normal): the expression board opens and prepares the avatar. Assign expressions, check the gaze range after **次へ：視線の設定**, press **次へ：除外するオブジェクト** and add objects to leave out, then press **次へ：VRMの保存と転送** (the exclusions are applied to the preview first). The transfer form appears on the board's fourth page, 「4 VRMの保存と転送」; press **QRコードを作る** there (it is the blue button; **VRMを保存** to its left saves the same VRM). **戻る** at the left of the buttons returns to the third page. While uploading or showing the QR, **戻る** first asks "このQRコードは使えなくなります" (this QR code will stop working): **中止して移動** cancels the transfer and leaves, **転送を続ける** stays. Closing the board cancels the transfer in progress without asking.

Required input is the name, the author, consent to the terms (every time) and the privacy policy (first time only). The license is optional: open **VRMの利用条件** to change it, otherwise the last settings or the defaults are used.

The transfer window goes from export to upload and a QR code in one window. Scan that QR with the phone's own camera; it needs a version of VR Vlog that imports from the OS camera. The quick transfer exports what the normal flow exports from an untouched expression board (see above). The expression board, and so the quick transfer, fill empty neutral from VRChat menu expression names (Japanese names included) or whole-face BlendShape names in English, fill empty gaze presets only from names that move both eyes (such as `lookUp` or the Perfect Sync pair `eyeLookUpLeft` + `eyeLookUpRight`), and list each preset filled from a name, mouth shapes included, as a warning. The VRM look-at still uses the eye bones, so most apps do not drive the gaze presets on their own. See the [cloud transfer guide](Documentation~/CloudTransfer.md#アプリに転送).

Textures retain their aspect ratio and are reduced to fit within 1024 × 1024. Smaller textures are not enlarged. The outline width mask of a lilToon material with **Delete Mesh** on keeps its imported size in the lilToon data, up to 2048 × 2048. The original avatar and textures remain unchanged.

To import on iPhone, save the `.vrm` in Files, enable **lilToon専用表示** in VR Vlog settings, then choose **モデルを変更 → 端末のVRMを選ぶ**. Reload the model after changing the rendering setting.

### App preview

This window shows a saved VRM as the VR Vlog app loads it. 1.0.0 and later have no button or menu entry that opens it. In the window, **VRM ファイルを開く** opens another `.vrm`. The window shows whether the materials render with lilToon or which ones fall back to MToon, and can switch to standard MToon only. It also applies each VRM expression, plays expression animations, blinks (a test signal for this window only) and sways the avatar to move its spring bones. lilToon is drawn with the official Built-in shaders, so small details can differ from the app's URP shaders. The preview works only when the VR Vlog app's reader package (`com.vrvlog.avatar-runtime`) is installed in the project. That package is not distributed publicly. Without it exporting works as before. Only `Editor/AppPreview/AvatarRuntimeBackend.cs` (the `VRVlog.LilToonExporter.AppPreview` assembly) references the package; the window uses only the `IAppPreviewBackend` interface in `Editor/AppPreviewEntry.cs` that this file registers. If the package moves or is renamed, that file and its assembly definition are the only ones to change.

## Documentation

Most detailed user guides are currently in Japanese. The compatibility guide and schema files provide additional development references.

| Topic | Reference |
| --- | --- |
| Full user guide and troubleshooting | [Japanese README](README.md) |
| Avatar appearance and SpringBones | [Avatar preservation](Compatibility/AvatarPreservation.md), [PhysBone conversion](Compatibility/PhysBone.md) |
| Body and finger poses | [Humanoid poses](Documentation~/HumanoidPoses.md), [animations](Documentation~/HumanoidAnimations.md) |
| Dependency maintenance and Unity testing | [Compatibility guide](Compatibility/README.md) |
| VRM extension formats | [Schema directory](Schema/) |
| Source layout and local checks | [Contributing guide](CONTRIBUTING.md) |

## Help and contributions

Report vulnerabilities using the [private reporting instructions](SECURITY.md). Keep vulnerability reproduction details and exploit conditions out of public issues and pull requests.

When the exporter cannot run, the **アプリに転送** window shows **VR Vlog 動作環境**, which lists missing or unsupported package versions. Export details explain unsupported items and possible next steps.

[Report a bug or propose an improvement](https://github.com/VR-Vlog/VR-Vlog-Avatar-Exporter/issues/new/choose) with the relevant versions, reproduction steps and a short sanitized error excerpt. Please keep private avatar assets, credentials and full logs out of public reports. Documentation fixes and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

Exporter code is available under the [MIT License](LICENSE). Third-party notices cover [lilToon-derived shader code](ThirdPartyNotices/lilToon.md), [UniVRM / UniGLTF](ThirdPartyNotices/UniVRM.md), [Unio](ThirdPartyNotices/Unio-LICENSE.txt) (ported code inside UniVRM), [VPMPackageAutoInstaller](ThirdPartyNotices/VPMPackageAutoInstaller.txt) in the installer, [ZXing.Net for transfer](ThirdPartyNotices/LanTransfer.md), and the [explicit Avatar Optimizer correction patch](Documentation~/DependencyPatches/README.md) with its [license](Documentation~/DependencyPatches/AAO-LICENSE.txt). Stable 0.11.15 and 1.0.0 or later include the pinned transfer dependencies.

Avatar assets and published images retain their owners' terms. See the [image sources and credits](Website/assets/README.md).
