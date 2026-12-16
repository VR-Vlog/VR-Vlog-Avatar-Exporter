#Requires -Version 7.0
# Exports the avatars of a job list with the exporter package installed in a Unity
# project, through the detailed transfer board, so that two package versions can be
# compared with Tools/compare-exports.py.
#
#   pwsh -File Tools/run-export-regression.ps1 -Unity <Unity.exe> -Project <project dir>
#        -Jobs <jobs.txt> -Out <results dir> [-Label <text>] [-Shots first|all|none] [-ShotsOnly]
#        [-Transforms on|off]
#
# Jobs: UTF-8, one job per line "ID|prefab path|runs" (runs defaults to 2; see the
# header of ExportRegressionRunner.cs). Results, progress.txt and unity.log go to -Out.
# -Shots chooses which runs also get screenshots of the exported VRM (body from the
# front and the back, face, every expression); -ShotsOnly redoes only the screenshots
# of run 1 for the VRM files already in -Out. The screenshots are off by default: they
# are drawn with the package's UniVRM copy and a plain light, not as the app draws
# (rim light, outline and shading differ), so they only show whether two exports draw
# the same pixels and are not used to judge how an export looks. -Transforms writes or leaves out the bones
# and visibility of expressions for the whole run (ExpressionTransformCurves.Enabled),
# so one package compares both; without it the package's own value is used.
#
# The runner is not part of the package. This script copies it into a temporary
# Assets folder of the project together with an asmdef whose versionDefines define
# VRVLOG_EXPORT_REGRESSION_RUNNER while the exporter package is installed and that
# references the UniVRM assemblies vendored in the package (the screenshots load the
# exported VRM with them), runs Unity in batch mode (with graphics: the board renders
# previews), waits for it and removes the folder and its .meta again. The project must
# not be open in another Editor.
# Exit code: Unity's exit code (0 when every job ran), 2 for bad arguments.
param(
    [Parameter(Mandatory)][string]$Unity,
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Jobs,
    [Parameter(Mandatory)][string]$Out,
    [string]$Label = 'x',
    [ValidateSet('first', 'all', 'none')][string]$Shots = 'none',
    [switch]$ShotsOnly,
    [ValidateSet('on', 'off')][string]$Transforms
)
$ErrorActionPreference = 'Stop'
$folderName = '_VRVlogExportRegression'
$entry = 'VRVlog.LilToonExporter.ExportRegression.ExportRegressionRunner.Main'

if (-not (Test-Path -LiteralPath $Unity -PathType Leaf)) { Write-Error "Unity not found: $Unity" -ErrorAction Continue; exit 2 }
if (-not (Test-Path -LiteralPath (Join-Path $Project 'Assets') -PathType Container)) { Write-Error "Not a Unity project: $Project" -ErrorAction Continue; exit 2 }
if (-not (Test-Path -LiteralPath $Jobs -PathType Leaf)) { Write-Error "Job list not found: $Jobs" -ErrorAction Continue; exit 2 }
$Project = (Resolve-Path -LiteralPath $Project).Path
$Jobs = (Resolve-Path -LiteralPath $Jobs).Path
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path -LiteralPath $Out).Path
if (Test-Path -LiteralPath (Join-Path $Out 'progress.txt')) {
    Write-Host "Resuming in $Out : jobs that progress.txt shows as started are skipped. Use a new -Out for a new run."
}

$temp = Join-Path $Project "Assets/$folderName"
$asmdef = @'
{
  "name": "VRVlog.LilToonExporter.ExportRegression",
  "references": [
    "VRVlog.LilToonExporter.Vendor.VRM10",
    "VRVlog.LilToonExporter.Vendor.UniGLTF",
    "VRVlog.LilToonExporter.Vendor.UniGLTF.Utils",
    "VRVlog.LilToonExporter.Vendor.UniHumanoid"
  ],
  "includePlatforms": [ "Editor" ],
  "excludePlatforms": [],
  "allowUnsafeCode": false,
  "overrideReferences": false,
  "precompiledReferences": [],
  "autoReferenced": false,
  "defineConstraints": [],
  "versionDefines": [
    { "name": "com.vrvlog.liltoon-vrm-exporter", "expression": "0.0.0", "define": "VRVLOG_EXPORT_REGRESSION_RUNNER" }
  ],
  "noEngineReferences": false
}
'@

function Remove-RunnerFolder {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
    if (Test-Path -LiteralPath "$temp.meta") { Remove-Item -LiteralPath "$temp.meta" -Force }
}

$process = $null
$code = 1
try {
    # A folder left by an interrupted run has the same fixed name; replace it.
    Remove-RunnerFolder
    $editorDir = Join-Path $temp 'Editor'
    New-Item -ItemType Directory -Force -Path $editorDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ExportRegressionRunner.cs') -Destination $editorDir
    Set-Content -LiteralPath (Join-Path $editorDir 'VRVlog.LilToonExporter.ExportRegression.asmdef') -Value $asmdef -Encoding ascii

    $start = [System.Diagnostics.ProcessStartInfo]::new($Unity)
    $start.UseShellExecute = $false
    $arguments = @('-batchmode', '-projectPath', $Project, '-executeMethod', $entry,
        '-regressionOut', $Out, '-regressionJobs', $Jobs, '-regressionLabel', $Label,
        '-regressionShots', $Shots, '-logFile', (Join-Path $Out 'unity.log'))
    if ($ShotsOnly) { $arguments += @('-regressionShotsOnly', '1') }
    if ($Transforms) { $arguments += @('-regressionTransforms', $Transforms) }
    foreach ($argument in $arguments) {
        $start.ArgumentList.Add($argument)
    }
    $started = Get-Date
    $process = [System.Diagnostics.Process]::Start($start)
    Write-Host "Unity PID $($process.Id); log $(Join-Path $Out 'unity.log')"
    $process.WaitForExit()
    $code = $process.ExitCode
    Write-Host "Unity exited with $code after $([int]((Get-Date) - $started).TotalSeconds) s"
}
finally {
    # Stop only the Unity this script started (by its process object), for example after Ctrl+C.
    if ($null -ne $process -and -not $process.HasExited) {
        $process.Kill($true)
        $process.WaitForExit()
    }
    Remove-RunnerFolder
}
exit $code
