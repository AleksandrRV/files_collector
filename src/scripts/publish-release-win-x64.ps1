[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Version = ""
)

# Kept for compatibility with older instructions.
# Preferred way: build-portable.bat in the project root (all architectures).
# This script builds only the win-x64 package via portable.proj.
# Result: artifacts\portable\FilesCollector-<version>-win-x64.zip (+ .sha256)

$ErrorActionPreference = "Stop"
$projectFile = Join-Path $PSScriptRoot "portable.proj"

$arguments = @(
    "msbuild", $projectFile,
    "-nologo",
    "-verbosity:minimal",
    "-property:Runtimes=win-x64",
    "-property:Configuration=$Configuration"
)

if ($Version) {
    $arguments += "-property:ReleaseVersion=$Version"
}

& dotnet @arguments
if ($LASTEXITCODE -ne 0) {
    throw "Packaging failed with exit code $LASTEXITCODE."
}
