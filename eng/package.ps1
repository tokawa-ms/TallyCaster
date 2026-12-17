<#
.SYNOPSIS
    Packages the staged self-contained Windows x64 release as a ZIP and an upgradeable MSI.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -Raw (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$publish = Join-Path $root "artifacts\release\TallyCaster-$version-win-x64"
foreach ($file in 'TallyCaster.exe', 'TallyCaster.dll', 'TallyCaster.Media.dll', 'TallyCaster.Core.dll', 'en\TallyCaster.resources.dll') {
    if ((Get-Item (Join-Path $publish $file)).VersionInfo.FileVersion -ne "$version.0") {
        throw "Wrong version of $file in $publish."
    }
}
foreach ($file in 'TallyCaster.MediaBridge.dll', 'coreclr.dll', 'PresentationFramework.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md',
                  'licenses\FFmpeg\COPYING.LGPLv2.1', 'eng\media\runtime-lock.json', 'README.txt') {
    if (!(Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) { throw "Missing $file in $publish." }
}
$lock = Get-Content -Raw (Join-Path $publish 'eng\media\runtime-lock.json') | ConvertFrom-Json
if (!(Test-Path -LiteralPath (Join-Path $publish "sources\FFmpeg-$($lock.ffmpeg.version).tar.gz"))) {
    throw 'Missing corresponding FFmpeg source archive.'
}
foreach ($file in $lock.files) {
    $dll = Join-Path $publish ([IO.Path]::GetFileName($file.path))
    if ((Get-FileHash -LiteralPath $dll).Hash -ne $file.sha256) { throw "Runtime hash mismatch: $dll" }
}

Push-Location $root
try {
    dotnet tool run wix -- build 'eng\TallyCaster.wxs' -arch x64 -d "Version=$version" -d "PublishDir=$publish" `
        -pdbtype none -out "$publish.msi"
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed ($LASTEXITCODE)." }

    $temp = "$publish.zip.tmp"
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $temp)
    [IO.File]::Move($temp, "$publish.zip", $true)
    foreach ($path in "$publish.msi", "$publish.zip") {
        $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $([IO.Path]::GetFileName($path))" | Set-Content -LiteralPath "$path.sha256" -Encoding ascii
        Write-Host "Built $path"
    }
}
finally {
    Pop-Location
}
