# Modular Avatar 1.10.4 to 1.20.2 with the appearance freeze

The exporter freezes the current appearance of Modular Avatar Shape Changer,
Object Toggle, Material Setter, Material Swap and Mesh Cutter on the export copy.
When these runs were made the accepted range was `modularAvatarMinimum`
(1.12.2) to below 1.19.0, stable releases only. Since 2026-11-27 there is no
upper bound (see [the compatibility notes](../../README.md)). Avatars without
these components are exported with any Modular Avatar version.

The Unity projects were made with `Tools/create-liltoon-version-projects.py`.
The package versions come from the public VPM listings, and each downloaded zip
was checked against the listed SHA-256. Each project uses Unity 2022.3.22f1,
Built-in RP, Windows, in batch mode with graphics, on two Windows PCs (PC 1 and
PC 2). These are Unity Editor results, not device results. `results.json` has
every run with its exporter commit.

## Sets

Every set uses VRChat SDK 3.10.5 and lilToon 2.3.4, without AAO. The focused
filter is `AppearancePreparationTests`, `MaReactiveExpressionExportTests`,
`MaDeletionExportTests`, `NdmfPreparationTests` and
`ExperimentalExpressionCaptureTests` (244 cases). Cells are
passed/failed/skipped.

| Set | Modular Avatar | NDMF | UniGLTF/VRM | PC | Commit | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture | Verdict |
|---|---|---|---|---|---|---|---|---|---|---|---|
| L1 | 1.10.4 | 1.8.3 | 0.131.3 | 1 | a0c37f9 | 10/0/2 | 6/6/3 | 3/0/3 | 48/1/0 | 156/6/0 | Outside: menu expressions do not import |
| L9 | 1.11.2 | 1.8.3 | 0.131.3 | 1 | ddbee33 | 10/0/2 | 6/6/3 | 3/0/3 | 48/1/0 | 156/6/0 | Outside: menu expressions do not import |
| M0 | 1.11.7 | 1.8.3 | 0.131.3 | 1 | ddbee33 | 10/0/2 | 6/6/3 | 3/0/3 | 48/1/0 | 156/6/0 | Outside: menu expressions do not import |
| M1 | 1.12.0 | 1.8.3 | 0.131.3 | 1 | ddbee33 | - | - | - | - | - | Outside: MA does not compile |
| M4 | 1.12.1 | 1.8.3 | 0.131.3 | 1 | ddbee33 | - | - | - | - | - | Outside: MA does not compile |
| M5 | 1.12.2 | 1.8.3 | 0.131.2 | 2 | ddbee33 | 10/0/2 | 15/0/0 | 3/0/3 | 48/1/0 | 154/8/0 | In range (lowest) |
| M2 | 1.12.3 | 1.8.3 | 0.131.2 | 2 | ddbee33 | 10/0/2 | 15/0/0 | 3/0/3 | 48/1/0 | 154/8/0 | In range |
| M3 | 1.12.4 | 1.8.3 | 0.131.2 | 2 | ddbee33 | 10/0/2 | 15/0/0 | 3/0/3 | 48/1/0 | 154/8/0 | In range |
| L2 | 1.12.5 | 1.8.3 | 0.131.3 | 1 | ddbee33 | 10/0/2 | 15/0/0 | 3/0/3 | 48/1/0 | 156/6/0 | In range |
| L3 | 1.13.0 | 1.8.3 | 0.131.3 | 1 | ddbee33 | 10/0/2 | 15/0/0 | 3/0/3 | 49/0/0 | 156/6/0 | In range |
| L4 | 1.14.0 | 1.9.0 | 0.131.2 | 2 | ddbee33 | 12/0/0 | 11/4/0 | 6/0/0 | 49/0/0 | 154/8/0 | In range; MA logs its own menu type error |
| L8 | 1.14.2 | 1.9.1 | 0.131.3 | 1 | ddbee33 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 156/6/0 | In range |
| L5 | 1.17.1 | 1.11.0 | 0.131.2 | 2 | ddbee33 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 153/9/0 | In range |
| L6 | 1.18.0 | 1.11.0 | 0.131.2 | 2 | ddbee33 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 153/9/0 | In range |
| L7 | 1.18.7 | 1.14.8 | 0.131.2 | 2 | ddbee33 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 156/6/0 | In range |

The sets below 1.12.2 ran on commits whose range still included them
(a0c37f9 started at 1.10.4, ddbee33 at 1.11.2), so the freeze and the export
ran instead of stopping at the range check. ddbee33 and the range commit
97d1ae7 differ only in the lower bound, its tests and documents, and test code
for MA before 1.12.

L3, L8, M5 and L7 were run again on 97d1ae7 with the same projects. Every
count matched the ddbee33 run of the same set:

| Set | Modular Avatar | PC | Commit | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|---|
| M5 | 1.12.2 | 2 | 97d1ae7 | 10/0/2 | 15/0/0 | 3/0/3 | 48/1/0 | 154/8/0 |
| L3 | 1.13.0 | 1 | 97d1ae7 | 10/0/2 | 15/0/0 | 3/0/3 | 49/0/0 | 156/6/0 |
| L8 | 1.14.2 | 1 | 97d1ae7 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 156/6/0 |
| L7 | 1.18.7 | 2 | 97d1ae7 | 12/0/0 | 15/0/0 | 6/0/0 | 49/0/0 | 156/6/0 |

Skips: before 1.14.0 there is no Mesh Cutter, so 2 cases of
`AppearancePreparationTests` and 3 of `MaDeletionExportTests` skip; the Shape
Changer Delete cases run. Before 1.12.0, 3 cases of
`MergeMotionActivationKeepsNonMenuReactionThroughCanonicalBuild` also skip,
because Merge Blend Tree only takes a BlendTree there.

## Below 1.12.2

On 1.10.4, 1.11.2 and 1.11.7 the freeze, the deletion cases and the other
reactive cases pass, but the 6 cases of
`MenuReactiveShapeSurvivesCanonicalBuildAndVrmReload` fail. The case switches a
Shape Changer from a menu item and imports the expression from the FX that MA's
own build makes.

- Bool menu: Unity rejects the merged FX:
  `Controller 'FX (merged)': Transition '' in state '<default>' uses parameter 'Menu' which is not compatible with condition type.`
- Int and Float menus: the import reports that the transition to the
  expression changes something other than BlendShapes, so 0 expressions are
  imported instead of 1. On 1.11.2 and 1.11.7 that is `m_IsActive` of
  the menu item's GameObject. On 1.10.4 it is a `deletedShape.Smile` curve on
  MA's `Reactive Component Defaults`.

1.12.0 and 1.12.1 with NDMF 1.8.3, the exporter's NDMF floor, do not compile.
Unity reports compile errors in MA's own
`Runtime/ModularAvatarMergeBlendTree.cs`: the namespace `API` and the type
`IVirtualizeMotion` are not found. No test ran.

## 1.14.0

On L4, 4 cases of `MenuReactiveShapeSurvivesCanonicalBuildAndVrmReload` (Int
and Bool, each with and without permanent deletion) fail on an error that NDMF
logs during MA's build, which the test runner counts as a failure:
`Parameter Menu changed type from Int to Float in-place. This is not supported and will become an error in future versions. …`
(`from Bool to Float` for Bool). The Float cases and the rest of the fixture
pass. 1.14.2 (L8) passes all 15; its changelog lists the fix for adjusting
parameter types to Float (#1765). 1.14.1 was not run.

1.15.x and 1.16.x did not run either. MA's `RemoveVerticesFromMesh.cs`, which
the freeze calls on 1.14.0 to 1.17.1, is the same file in 1.14.0 and 1.17.1, so
those versions rely on the 1.14.2 and 1.17.1 runs and that comparison.

## 1.19.1 with NDMF 1.15.1

N1 (Modular Avatar 1.18.7, NDMF 1.14.8) and N2 (Modular Avatar 1.19.1, NDMF
1.15.1) ran on commit af3b74a on a third Windows PC (PC 3), with VRChat SDK
3.10.1, lilToon 2.3.4, no project UniVRM and no AAO. MA 1.19.1 needs NDMF
1.15.0-beta.1 or later, so the two packages were changed together. The test
fixtures have changed since the sets above, so the case counts differ.
`ExperimentalExpressionCaptureTests` ran in the signed-in desktop session; the
other four fixtures ran in a service session.

| Set | Modular Avatar | NDMF | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|
| N1 | 1.18.7 | 1.14.8 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 193/2/4 |
| N2 | 1.19.1 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 193/2/4 |

The same cases fail and skip on both sets: the two simulated IMGUI drags and the
four pose library cases listed below.

MA 1.19.0 rebuilt Reactive Components on blend trees (#2095). The freeze reads
the same `ReactiveObjectAnalyzer` members and action types as on 1.19.0-alpha.2,
so it runs unchanged. Twelve test avatars in an existing project were also
exported through the expression board with each set. All twelve exported, and
the screenshots of the body, the face and every expression were the same pixels
on both sets. The meshes, materials, spring bones, expressions and menus in the
VRM files were the same; only the FX controller of the two avatars that use
Reactive Components changed, to MA's new `MA/RC Base` and `MA/RC Apply` layers,
and the exporter's comparison of that controller against Unity found no
mismatch on either set. A later run with 1.19.1 (below) found 3 mismatches on
one of the two avatars, from the evaluator; why this run did not find them was
not looked into. `results.json` holds the test counts (focused runs, and
`"run": "all"` for every EditMode test); the export comparison was run with `Tools/compare-exports.py` and is not recorded
there, because the avatars cannot be published.

## 1.19.2-beta.0

Modular Avatar 1.19.1 and 1.19.2-beta.0, both with NDMF 1.15.1, ran on commit
67dcca7 in a copy of another project with twelve test avatars, with Unity
2022.3.22f1 in batch mode with graphics. Each zip was checked against the
SHA-256 of its GitHub release. All twelve avatars exported through the
expression board with each version, and 1.19.1 was exported twice to find what
changes between runs (mesh, image and node names, and PhysBone GUIDs in the
warnings). Apart from those, the screenshots (467) were the same pixels, and the
meshes, materials, bones, spring bones, expressions, menus and parameters in
the VRM files were the same. Only the FX controller of the two avatars that use
Reactive Components changed: 1.19.2-beta.0 goes back to one `MA/RC Effect`
layer per toggle (#2236).

On 1.19.1 the exporter's comparison against Unity found 3 of 18 menu items
mismatched on one of the two avatars, which the 1.19.1 run above had not found:
turning off a toggle that is on by default gives its `MA/RC Apply` tree all its
weight on empty clips, and the evaluator set the object to its rest while Unity
keeps `MA/RC Base`'s value. The evaluator was fixed for this (see
[the decision](../../../Documentation~/decisions/2026-11-30-avatar-animator-zero-weight.md));
1.19.2-beta.0 has no such tree and had no mismatch. The focused fixtures were
not run for this beta, and `results.json` is unchanged.

## 1.19.3

P1 (Modular Avatar 1.19.1) and P2 (Modular Avatar 1.19.3), both with NDMF
1.15.1, VRChat SDK 3.10.5, lilToon 2.3.4, no project UniVRM and no AAO, ran
on commit bf9c43b on a fourth Windows PC (PC 4). Each zip was checked against
the SHA-256 of its GitHub release. As for N1 and N2,
`ExperimentalExpressionCaptureTests` ran in the signed-in desktop session and
the other four fixtures in a service session.

| Set | Modular Avatar | NDMF | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|
| P1 | 1.19.1 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 193/2/4 |
| P2 | 1.19.3 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 193/2/4 |

The failures and skips are the same cases as on N1 and N2. In the service
session the same fixture failed 41 cases on both sets, all from the session
having no desktop (`SUCCEEDED(hr)` assertions from window creation and the
cases that follow them); those runs are not recorded.

Twelve test avatars in a copy of another project, five of them with Object
Toggles, were exported through the expression board with each version, twice,
with Unity 2022.3.22f1 in batch mode. All exports succeeded. The two runs of
1.19.1 differ only in mesh and node names, which change between runs. Between
the versions the screenshots (512) were the same pixels, and apart from those
names the BIN chunk and everything in the VRM files outside
`VRVLOG_avatar_animator` were the same. In the FX of the five avatars with
Object Toggles, MA's `MA/RC Apply` layer of 1.19.1 became one `MA/RC Effect`
layer per toggle (#2236 in 1.19.2; both keep `MA/RC Base`), and
the exporter's comparison of that controller against Unity found no mismatch on
either version. On one of the five, 1.19.1 also gave the warning that the
FX's initial state of seven BlendShapes could not be fixed and the export
copy's values were kept; 1.19.3 does not, and the exported meshes and
screenshots are the same.

## 1.19.4

Q1 (Modular Avatar 1.19.4 with NDMF 1.15.1, VRChat SDK 3.10.5, lilToon 2.3.4,
no project UniVRM and no AAO) ran on commit 7a191d9 on a fifth Windows PC
(PC 5), in the signed-in desktop session. Each zip was checked against the
SHA-256 of the VPM listing. The only change from 1.19.3 is a condition in
`ParameterAssignerPass.Execute` (#2257: menu items that all use manual values no
longer change the default in `MA Parameters`); the
`ParameterAssignerPass.AssignMenuItemParameter` method the exporter calls is
unchanged.

| Set | Modular Avatar | NDMF | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|
| Q1 | 1.19.4 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 195/0/4 |

The skips are the same cases as on the other sets. The two drag cases that
failed on P1 and P2 pass on PC 5. A first run made while two
other test runs were using the same PC failed 15 cases of
`ExperimentalExpressionCaptureTests`, all in the timing of rebuilding the
source; the fixture alone and a second run of all five passed them, and that
run is the one recorded.

The twelve test avatars of the 1.19.3 runs were exported again with 1.19.4,
twice, with the same exporter (the 2.1.1 release) and on the same PC as those
1.19.3 exports, not PC 5. All 24 exports succeeded. Against the 1.19.3 exports
the screenshots (512) were the same pixels, and apart
from the GUIDs in names that change between runs, the BIN chunk, the glTF
counts, the material names, every VRM extension including
`VRVLOG_avatar_animator`, and the warnings were the same.

## 1.19.5

R1 (Modular Avatar 1.19.5 with NDMF 1.15.1, VRChat SDK 3.10.5, lilToon 2.3.4,
no project UniVRM and no AAO) and Q1 again ran on commit 60b8ab5 on PC 5, in
the signed-in desktop session, in the same project with only the Modular Avatar
package swapped. Each zip was
checked against the SHA-256 of the VPM listing. 1.19.5 adds the optional
argument `configuredBoolDefault` to
`ParameterAssignerPass.AssignMenuItemParameter`, so the exporter before be6ae74
(2.1.1 included) did not find the method and stopped the freeze for avatars with MA menu items
and excluded objects (#923). With `configuredBoolDefault` left at its default
the method returns the same values as on 1.19.4.

| Set | Modular Avatar | NDMF | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|
| Q1 | 1.19.4 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 195/0/4 |
| R1 | 1.19.5 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 195/0/4 |

The skips are the same cases as on the other sets.

The twelve test avatars of the 1.19.4 runs were exported twice with 1.19.4 and
twice with 1.19.5, with the exporter of commit be6ae74 (60b8ab5, the commit of
the focused runs, differs from it only in looking the method up once), in the
signed-in desktop session of the same PC as the 1.19.4 exports. All 48 exports
succeeded, including the ten exports of the five avatars that have MA menu items
and excluded objects and that stopped on 1.19.5 with 2.1.1. 1.19.5 against 1.19.4, and 1.19.4 against the 1.19.4 exports made
with 2.1.1: the screenshots (512) were the same pixels, and apart from the
GUIDs in names that change between runs, the BIN chunk, the glTF counts, the
material names, every VRM extension and the warnings were the same. 1.19.5
also changes how the default of a menu item with an automatic value is chosen
when its parameter is declared as a Bool in another `MA Parameters` or in the
Expression Parameters, including in the preview the freeze reads; none of the
twelve exports changed, but whether any of the twelve has such a menu item was
not checked, and no test covers it.

## 1.20.0-rc.0 and NDMF 1.15.3

S1 (Modular Avatar 1.19.5 with NDMF 1.15.1), S2 (1.20.0-rc.0 with 1.15.1), S3
(1.19.5 with 1.15.3) and S4 (1.20.0-rc.0 with 1.15.3), each with VRChat SDK
3.10.5, lilToon 2.3.4, no project UniVRM and no AAO, ran on commit 747b002f on
a sixth Windows PC (PC 6), the PC of the earlier twelve-avatar exports, in
batch mode from the signed-in desktop session. Each zip was checked against
the SHA-256 of the VPM listing. 1.20.0-rc.0 is a pre-release; like every MA
pre-release it is accepted as 1.20.0, and the verified version stays 1.19.5.
The members the freeze reads are unchanged in 1.20.0-rc.0
(`ParameterAssignerPass.AssignMenuItemParameter` has the same parameters), and
NDMF 1.15.2 and 1.15.3 do not change the build API the exporter calls.

| Set | Modular Avatar | NDMF | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport | NdmfPreparation | ExperimentalExpressionCapture |
|---|---|---|---|---|---|---|---|
| S1 | 1.19.5 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 180/15/4 |
| S2 | 1.20.0-rc.0 | 1.15.1 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 180/15/4 |
| S3 | 1.19.5 | 1.15.3 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 180/15/4 |
| S4 | 1.20.0-rc.0 | 1.15.3 | 12/0/0 | 6/0/0 | 6/0/0 | 92/0/0 | 180/15/4 |

The same 15 cases fail on all four sets, including S1, which has the packages
of R1; they are listed under the failures below. The skips are the same cases
as on the other sets.

The twelve test avatars were exported twice with each set, with the exporter
of commit 747b002f, in one project with only the MA and NDMF packages swapped.
All 96 exports succeeded. S2, S3 and S4 against S1: the screenshots (512 in each
comparison) were
the same pixels, and apart from the GUIDs in names that change between runs
(the same names differ between the two runs of one set), the BIN chunk, the
glTF counts, the material names, every VRM extension and the warnings were the
same. Not covered by these avatars: the features new in 1.20.0-rc.0 that need
VRChat SDK 3.11 (smaller Int menu parameters, the removal of Sync Parameter
Sequence), and NDMF 1.15.3's fix for `AnimatorOverrideController`, because
none of the twelve uses one.

## NDMF 1.15.4

T1 (Modular Avatar 1.19.5 with NDMF 1.15.3) and T2 (1.19.5 with 1.15.4), each
with VRChat SDK 3.10.5, lilToon 2.3.4, no project UniVRM and no AAO, ran on
commit 8204723b on a Windows PC (PC 7), in batch mode. Each zip was checked
against the SHA-256 of the VPM listing. The only code change in NDMF 1.15.4 is
in the scene view preview (`TargetSet` drops empty render groups before
sorting them); the build API the exporter calls, the preview type the export reads
(`ComputeContext`) and the preview types the tests read (`NDMFPreview`,
`NDMFPreviewPrefs`, `PreviewPrefs`) are unchanged.

Every EditMode test of the exporter (5313 cases) ran on both sets:

| Set | Modular Avatar | NDMF | Passed | Failed | Skipped |
|---|---|---|---|---|---|
| T1 | 1.19.5 | 1.15.3 | 5128 | 2 | 183 |
| T2 | 1.19.5 | 1.15.4 | 5129 | 1 | 183 |

The skips are the same cases on both sets. The failures are in
`CloudTransferTests` and change between runs; see the failures below. The
twelve test avatars were not exported for this release, because the PC that
holds them was not available.

## 1.20.1

T3 (Modular Avatar 1.20.1 with NDMF 1.15.3, VRChat SDK 3.10.5, lilToon 2.3.4,
no project UniVRM and no AAO) ran every EditMode test of the exporter on commit
8204723b on PC 7, the PC of T1, in batch mode. Each zip was checked against the
SHA-256 of the VPM listing. 1.20.1 includes 1.20.0. The types and members the
freeze reads (`ReactiveObjectAnalyzer`, `ROSimulator`,
`ParameterAssignerPass.AssignMenuItemParameter` with the same five parameters,
`RemoveVerticesFromMesh`, `AvatarObjectReference.Get` and `Set`,
`ModularAvatarMenuItem.GetGameObjectStateProperty`, the typed targets and
actions) are present with the same signatures. 1.20.0 rewrites how the default
value of a menu item with an automatic value is chosen
(`MenuItemParameterAllocator`) and adds features that need VRChat SDK 3.11.

| Set | Modular Avatar | NDMF | Passed | Failed | Skipped |
|---|---|---|---|---|---|
| T1 | 1.19.5 | 1.15.3 | 5128 | 2 | 183 |
| T3 | 1.20.1 | 1.15.3 | 5130 | 0 | 183 |

The skips are the same cases on both sets. The two failures of T1 are the
`CloudTransferTests` cases that change between runs.

The twelve test avatars were exported twice with 1.19.5 and twice with 1.20.1,
with the exporter of commit 8204723b, on PC 7, in one copy of the test avatar
project (VRChat SDK 3.10.1, NDMF 1.15.3, AAO installed) with only the MA package
swapped. All 48 exports succeeded. 1.20.1 against 1.19.5: apart from the GUIDs
in names that change between launches, the whole glTF JSON (including every VRM
extension), the BIN chunk and the warnings were the same for all 24 pairs. The
exported files were also drawn with the app's loader, shaders and lights; the
images of 1.20.1 and 1.19.5 differ no more than two draws of the same file.
Not covered by these avatars: the features of 1.20.0 that need VRChat SDK 3.11
(smaller Int menu parameters, the removal of Sync Parameter Sequence) and
`MA Native Facial Tracking`.

## 1.20.2

U1 (Modular Avatar 1.20.1) and U2 (1.20.2), each with NDMF 1.15.4, VRChat SDK
3.10.7, lilToon 2.3.4, AAO 1.8.15 and no project UniVRM, ran every EditMode test
of the exporter on commit 6abc14ab on an eighth Windows PC (PC 8), in batch mode
with graphics, in two halves split by class name. Each Modular Avatar zip was
checked against the SHA-256 of the VPM listing. The only code change in 1.20.2 is
in the Editor's armature lock (`ArmatureLockOperator`, `UpdateLoopController` and
the placeholder in `Util`), which was slow when `MA Merge Armature` was added or
removed. The exporter does not read those types, and the types and members the
freeze reads are in files that did not change.

| Set | Modular Avatar | NDMF | Passed | Failed | Skipped |
|---|---|---|---|---|---|
| U1 | 1.20.1 | 1.15.4 | 5271 | 0 | 163 |
| U2 | 1.20.2 | 1.15.4 | 5271 | 0 | 163 |

The skips are the same cases on both sets.

The twelve test avatars were exported twice with 1.20.1 and twice with 1.20.2,
with the exporter of commit 6abc14ab, on PC 7, in two copies of the test avatar
project (VRChat SDK 3.10.1, NDMF 1.15.4, lilToon 2.3.4, AAO 1.8.16) that differ
only in the MA package. All 48 exports succeeded. 1.20.2 against 1.20.1: apart
from the GUIDs in names and warnings that change between exports, the whole glTF
JSON (including every VRM extension), the BIN chunk and the warnings were the
same for all 24 pairs. `Tools/compare-exports.py` masks only some of these GUIDs,
so it reports 18 of the 24 pairs, and 9 of the 12 pairs of two runs of one
version; every GUID was masked in a separate comparison. The exported files were
also drawn with the app's loader, shaders and lights, counting the pixels that
differ by more than 8 of 255. Seven avatars gave the same pixels in every draw. The other
five also differ between two files of the same version: four by about as much as
between the versions, and one by less in the first draws (7 pixels against 84
from the front). That one was drawn twelve more times with the versions
alternating, and the largest difference was 138 pixels within a version and 126
between them from the front, and 176 and 169 on the face, so the differences come
from drawing and not from the MA version.

## Failures outside the range

| Cases | Sets | Cause |
|---|---|---|
| `RegisteredAndManualBodyPosesSurviveWithOrWithoutRecordedFaces` ×4 | every set | The fixture needs an optional pose library package that is not installed. |
| `InstalledNdmfReportRemainsSafeAfterItsOwnedCopyIsDestroyed` ×2 | every set with NDMF before 1.14.8 | NDMF 1.8.3 to 1.11.0 resolve the report to the source object with the same name instead of the export copy, so selecting an NDMF error shown during export selects the source. It passes on NDMF 1.14.8 (L7). The exported file is the same. |
| `InstalledModularAvatarMergesSleeveRigAndPreservesSourceAndExpression` ×1 | MA before 1.13.0 | The fixture uses NDMF's `NDMFAvatarRoot`, a non-VRChat avatar root used only by the test. MA runs on non-VRChat roots from 1.13.0 ("Enabled support for non-VRC platforms" in its changelog, `[RunsOnAllPlatforms]` on its plugin), so older MA does not merge the sleeve and it does not move. Avatars with a VRChat avatar descriptor are not affected. |
| `OneExplicitClipCanBeDroppedAndPreviewed`, `FourExplicitClipsCanBeDroppedAndRecorded` | every set on PC 2 | The simulated IMGUI drag does not reach the window in batch mode on PC 2. Both pass on PC 1. |
| `LeavingTheObjectsPageAppliesItsEditsFirst` ×1 | L5 | Failed once; passes on every other run in the tables above, including the other sets on PC 2. |
| `SavedExcludedObjectsThatLeaveNoPreviewWaitInTheList` ×1 | L6 | Failed once (the list was empty); passes on every other run in the tables above. |
| 15 cases of `ExperimentalExpressionCaptureTests` (rebuilding the copy after an edit of the source, the two simulated IMGUI drags, and others) | S1 to S4 on PC 6 | Fail on every set on PC 6, also when the fixture runs alone (S1 and S4). Apart from version strings, the exporter code is the same as on 60b8ab5, where Q1 and R1 pass them on PC 5. The cause on PC 6 was not looked into. |
| `PublishedQrKeepsOnlyTheKeyAndReleasesItsUploadedCiphertextFile`, `CancellationDuringEncryptionClosesInputAndDeletesPartialCiphertext` (`CloudTransferTests`) | T1 and T2 on PC 7 | Timing: the first failed on both sets and the second on T1 in the full run. Run again as a fixture, T2 passed all 251 cases and T1 failed only the first. `Tools/run-compatibility-tests.ps1` passed (437 assertions, 97 lilToon structure checks). Not related to NDMF. |

## Earlier runs

When the range started at 1.18.0 (commit a37c0d2), these sets ran
`AppearancePreparationTests`, `MaReactiveExpressionExportTests`,
`MaDeletionExportTests` and `ExperimentalExpressionCaptureTests` (153 cases):

| Set | Modular Avatar | NDMF | UniGLTF/VRM | AAO | AppearancePreparation | MaReactiveExpressionExport | MaDeletionExport |
|---|---|---|---|---|---|---|---|
| E2 | 1.13.4 | 1.8.3 | 0.131.3 | 1.8.15 | 2 passed, 8 stopped, 2 skipped | 15 stopped | 6 skipped |
| E4 | 1.18.0 | 1.11.0 | 0.131.3 | not installed | 12 passed | 15 passed | 6 passed |
| U2 | 1.18.7 | 1.14.8 | 0.131.2 | 1.9.20 | 12 passed | 15 passed | 6 passed |

"Stopped" means the case failed with the range message before the freeze
touched the copy, because 1.13.4 was outside the range at that commit. 1.13.x is
now inside the range; L3 covers it. The `ExperimentalExpressionCaptureTests`
failures on E2, E4 and U2 are the pose library and NDMF report cases above, and
on E2 also 2 cases stopped by the range message.

E4 also ran `Tools/run-unity-compatibility.py --profile exporter-integration`
on d02a6e8, before the range gate: 2131 cases, 2122 passed, 0 failed, 9
skipped. The skips are 7 cases that need AAO (not installed in E4) and 2 cases
that need an optional mesh deletion package (not installed). The runner exits
non-zero only because some required AAO cases are skipped.
