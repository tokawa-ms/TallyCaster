<#
.SYNOPSIS
    Builds the native media bridge (TallyCaster.MediaBridge.dll) into artifacts\native\win-x64.

.DESCRIPTION
    Uses the MSVC x64 toolchain and the CMake/Ninja that ship with Visual Studio. The FFmpeg runtime
    (headers and import libraries) must already exist; build it with eng\media\build.ps1.

.EXAMPLE
    pwsh -NoProfile -File eng\build-native.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'RelWithDebInfo', 'Debug')]
    [string] $Configuration = 'RelWithDebInfo'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'native\media_bridge'
$build = Join-Path $root "artifacts\obj\native\$Configuration"
$output = Join-Path $root 'artifacts\native\win-x64'
$runtime = Join-Path $root 'artifacts\media-runtime\win-x64'

if (-not (Test-Path (Join-Path $runtime 'lib\avcodec.lib'))) {
    throw "FFmpeg import libraries not found in $runtime. Run eng\media\build.ps1 first."
}

$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
$vs = & (Join-Path $installer 'vswhere.exe') -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with the C++ x64 tools was not found.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$cmakeDir = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$tools = "$installer;$(Join-Path $cmakeDir 'CMake\bin');$(Join-Path $cmakeDir 'Ninja')"

New-Item -ItemType Directory -Force -Path $build, $output | Out-Null
$configure = "cmake -S `"$source`" -B `"$build`" -G Ninja -DCMAKE_BUILD_TYPE=$Configuration -DMEDIA_RUNTIME_DIR=`"$runtime`""
$compile = "cmake --build `"$build`""
$cmd = "set `"PATH=%PATH%;$tools`" && call `"$vcvars`" >nul && $configure >nul && $compile"
& $env:ComSpec /c $cmd
if ($LASTEXITCODE -ne 0) { throw "Native build failed ($LASTEXITCODE)." }

foreach ($name in 'TallyCaster.MediaBridge.dll', 'TallyCaster.MediaBridge.pdb') {
    $file = Join-Path $build $name
    if (Test-Path $file) { Copy-Item $file $output -Force }
}
Write-Host "Built $(Join-Path $output 'TallyCaster.MediaBridge.dll')"
