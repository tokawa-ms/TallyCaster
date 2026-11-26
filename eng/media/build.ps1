<#
.SYNOPSIS
  Builds the codec-free LGPL FFmpeg runtime (TASK-001, CON-005) and records it in runtime-lock.json.

.DESCRIPTION
  FFmpeg is cross-compiled in WSL with mingw-w64 (bootstrap-toolchain.sh, build-ffmpeg.sh).
  The DLLs, headers and MSVC import libraries are written to artifacts\media-runtime\win-x64.
  eng\media\runtime-lock.json records the source commit, configure flags, toolchain,
  DLL imports and SHA-256 of every shipped DLL.

  Run with pwsh:  pwsh -NoProfile -File eng\media\build.ps1 [-Verify]
  -Verify only checks the existing DLLs against runtime-lock.json (CI). It does not stop a
  user from swapping in a compatible DLL at run time.
#>
[CmdletBinding()]
param(
    [switch] $Verify,
    [string] $Distro = 'Ubuntu'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$FFmpegTag = 'n8.1.3'
$FFmpegCommit = '1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7'
$FFmpegRepository = 'https://github.com/FFmpeg/FFmpeg.git'

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$OutDir = Join-Path $RepoRoot 'artifacts\media-runtime\win-x64'
$LockPath = Join-Path $PSScriptRoot 'runtime-lock.json'

function ConvertTo-WslPath([string] $WindowsPath) {
    $full = [IO.Path]::GetFullPath($WindowsPath)
    $drive = $full.Substring(0, 1).ToLowerInvariant()
    return "/mnt/$drive" + $full.Substring(2).Replace('\', '/')
}

function Invoke-Wsl([string] $Script, [string[]] $Arguments) {
    $scriptPath = ConvertTo-WslPath (Join-Path $PSScriptRoot $Script)
    & wsl.exe -d $Distro -- bash $scriptPath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Script failed with exit code $LASTEXITCODE" }
}

function Get-VsDevCmd {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw 'Visual Studio with the C++ x64 tools was not found.' }
    return Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
}

function New-ImportLibraries {
    $vcvars = Get-VsDevCmd
    # vcvars64.bat looks up vswhere.exe on PATH; without it the build works but prints noise.
    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    $lib = Join-Path $OutDir 'lib'
    foreach ($def in Get-ChildItem $lib -Filter *.def) {
        # avcodec-62.def -> avcodec.lib, which is what MSVC projects link against.
        $name = ($def.BaseName -replace '-\d+$', '') + '.lib'
        $dll = $def.BaseName + '.dll'
        $cmd = "set `"PATH=%PATH%;$installer`" && call `"$vcvars`" >nul && lib /nologo /machine:x64 /def:`"$($def.FullName)`" /name:$dll /out:`"$(Join-Path $lib $name)`""
        & $env:ComSpec /c $cmd
        if ($LASTEXITCODE -ne 0) { throw "lib.exe failed for $($def.Name)" }
    }
    Get-ChildItem $lib -Filter *.exp | Remove-Item
}

function Get-RuntimeFiles {
    $imports = @{}
    foreach ($line in Get-Content (Join-Path $OutDir 'build\imports.txt')) {
        $name, $deps = $line -split ':', 2
        $imports[$name] = @($deps.Trim() -split '\s+' | Where-Object { $_ })
    }
    foreach ($dll in Get-ChildItem (Join-Path $OutDir 'bin') -Filter *.dll | Sort-Object Name) {
        [ordered]@{
            path    = "bin/$($dll.Name)"
            sha256  = (Get-FileHash $dll.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            size    = $dll.Length
            imports = $imports[$dll.Name]
        }
    }
}

function Build-MediaRuntime {
    Invoke-Wsl 'bootstrap-toolchain.sh' @()
    $source = (& wsl.exe -d $Distro -- bash (ConvertTo-WslPath (Join-Path $PSScriptRoot 'fetch-ffmpeg.sh')) $FFmpegTag $FFmpegCommit | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0) { throw 'fetch-ffmpeg.sh failed' }
    Invoke-Wsl 'build-ffmpeg.sh' @($source, (ConvertTo-WslPath $OutDir))
    New-ImportLibraries

    $lock = [ordered]@{
        ffmpeg    = [ordered]@{
            version    = $FFmpegTag
            commit     = $FFmpegCommit
            repository = $FFmpegRepository
            license    = 'LGPL-2.1-or-later'
            patches    = @()
        }
        configure = @(Get-Content (Join-Path $OutDir 'build\configure.txt'))
        toolchain = @(Get-Content (Join-Path $OutDir 'build\toolchain.txt') | Where-Object { $_ })
        files     = @(Get-RuntimeFiles)
    }
    $lock | ConvertTo-Json -Depth 5 | Set-Content $LockPath -Encoding utf8NoBOM
    Write-Host "Media runtime: $OutDir"
    Write-Host "Lock file:     $LockPath"
}

function Test-MediaRuntime {
    $lock = Get-Content $LockPath -Raw | ConvertFrom-Json
    $failures = @()
    foreach ($file in $lock.files) {
        $path = Join-Path $OutDir $file.path
        if (-not (Test-Path $path)) { $failures += "missing $($file.path)"; continue }
        $hash = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $file.sha256) { $failures += "hash mismatch $($file.path)" }
    }
    $extra = Get-ChildItem (Join-Path $OutDir 'bin') -Filter *.dll | Where-Object { "bin/$($_.Name)" -notin $lock.files.path }
    foreach ($dll in $extra) { $failures += "unexpected $($dll.Name)" }
    if ($failures) { throw ("Media runtime does not match runtime-lock.json:`n" + ($failures -join "`n")) }
    Write-Host "Media runtime matches runtime-lock.json ($($lock.files.Count) files, FFmpeg $($lock.ffmpeg.version))."
}

if ($Verify) { Test-MediaRuntime } else { Build-MediaRuntime }
