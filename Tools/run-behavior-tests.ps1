param([string]$LocalVrm = '')
$ErrorActionPreference = 'Stop'
$taskRepo = Split-Path -Parent $PSScriptRoot
$taskSources = @(
    (Join-Path $taskRepo 'Editor/JsonDom.cs'),
    (Join-Path $taskRepo 'Formats/Runtime/JsonAccess.cs'),
    (Join-Path $taskRepo 'Formats/Runtime/LilToonFullContract.cs'),
    (Join-Path $taskRepo 'Formats/Runtime/LilToon234Catalogue.cs'),
    (Join-Path $taskRepo 'Editor/GlbDocument.cs'),
    (Join-Path $taskRepo 'Editor/GlbBinaryOptimizer.cs'),
    (Join-Path $taskRepo 'Editor/DeflatePayload.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/GlbBinaryFixture.cs'),
    (Join-Path $taskRepo 'Editor/ExportSkinRoots.cs'),
    (Join-Path $taskRepo 'Editor/TextureResizePolicy.cs'),
    (Join-Path $taskRepo 'Editor/PngWriter.cs'),
    (Join-Path $taskRepo 'Editor/MobileTextureEncoder.cs'),
    (Join-Path $taskRepo 'Editor/Compatibility/ExportNoteText.cs'),
    (Join-Path $taskRepo 'Editor/BlinkShapeNames.cs'),
    (Join-Path $taskRepo 'Editor/ExpressionPresetGroups.cs'),
    (Join-Path $taskRepo 'Editor/ExpressionNameInference.cs'),
    (Join-Path $taskRepo 'Editor/ExpressionShapeNames.cs'),
    (Join-Path $taskRepo 'Editor/VrmExpressionBindings.cs'),
    (Join-Path $taskRepo 'Editor/UnifiedExpressionRegistry.cs'),
    (Join-Path $taskRepo 'Editor/VrmUnifiedExpressions.cs'),
    (Join-Path $taskRepo 'Editor/TrackingExpressionNames.cs'),
    (Join-Path $taskRepo 'Editor/LocalFrame.cs'),
    (Join-Path $taskRepo 'Editor/VrmMenuExpressions.cs'),
    (Join-Path $taskRepo 'Editor/ClipFaceTime.Curves.cs'),
    (Join-Path $taskRepo 'Editor/ExpressionNameAffix.cs'),
    (Join-Path $taskRepo 'Formats/Runtime/ExpressionAnimationData.cs'),
    (Join-Path $taskRepo 'Editor/LilToonEmissionPolicy.cs'),
    (Join-Path $taskRepo 'Editor/NumericChecks.cs'),
    (Join-Path $taskRepo 'Editor/LilToonMaterialReader.cs'),
    (Join-Path $taskRepo 'Editor/LilToonLightingProfile.cs'),
    (Join-Path $taskRepo 'Editor/LilToonExtensionModel.cs'),
    (Join-Path $taskRepo 'Editor/LilToonMobileProfile.cs'),
    (Join-Path $taskRepo 'Editor/ExportRendererSelection.cs'),
    (Join-Path $taskRepo 'Editor/DeterministicNames.cs'),
    (Join-Path $taskRepo 'Editor/AvatarBaseShape.cs'),
    (Join-Path $taskRepo 'Editor/MobileMaterialMath.cs'),
    (Join-Path $taskRepo 'Editor/MobileMaterialMath.Properties.cs'),
    (Join-Path $taskRepo 'Editor/LilToonGlbExtension.cs'),
    (Join-Path $taskRepo 'Editor/LilToonExtensionValidator.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/MaterialBindingFixture.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/BaseShapeFixture.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/SkinRootFixture.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/MenuExpressionFixture.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/AnimatedExpressionFixture.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/UnifiedExpressionFixture.cs'),
    (Join-Path $taskRepo 'Editor/UnusedMorphTargets.cs'),
    (Join-Path $taskRepo 'Tests/Editor/Fixtures/UnusedMorphTargetsFixture.cs'),
    (Join-Path $PSScriptRoot 'MeshTestShim.cs'),
    (Join-Path $PSScriptRoot 'MaterialTestShim.cs'),
    (Join-Path $PSScriptRoot 'LightingBehaviorTests.cs'),
    (Join-Path $PSScriptRoot 'TextureResizeBehaviorTests.cs'),
    (Join-Path $PSScriptRoot 'SkinRootBehaviorTests.cs'),
    (Join-Path $PSScriptRoot 'BehaviorTests.cs')
)
Add-Type -Path $taskSources -CompilerOptions '/define:EXPORTER_BEHAVIOR_TESTS'
[ExporterBehaviorTests]::Run()
[ExporterLightingBehaviorTests]::Run()
[ExporterTextureResizeBehaviorTests]::Run()
[ExporterSkinRootBehaviorTests]::Run()
[VRVlog.LilToonExporter.Tests.GlbBinaryFixture]::Run({ param($condition, $message) if (-not $condition) { throw $message } })
[VRVlog.LilToonExporter.Tests.UnusedMorphTargetsFixture]::Run({ param($condition, $message) if (-not $condition) { throw $message } })
if ($LocalVrm) { [ExporterBehaviorTests]::VerifyLocalVrm($LocalVrm) }
