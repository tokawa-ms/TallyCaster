# Generates the probe clips for TEST-002..004 into artifacts\probe\clips.
# Uses the developer's ffmpeg (GPL builds are fine here: the clips are test inputs and are not shipped).
#
# A.mp4 / B.mp4: 1280x720 30 fps H.264 High with B-frames (3) and AAC (priming), so both tracks carry an
# edit list. The top 64 px hold a barcode of 20 blocks, 64 px each: bits 0-15 are the frame number and
# bit 16 is the clip (A=0, B=1). Each second starts with a 50 ms tone (A 1 kHz, B 2 kHz) on the frame
# whose number is a multiple of 30, for the lip-sync check in analyze_cut.py.
[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\..\artifacts\probe\clips'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

function Invoke-Ffmpeg([string[]]$Arguments) {
    & ffmpeg -hide_banner -loglevel error -y @Arguments
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed: $($Arguments -join ' ')" }
}

function New-Clip([string]$Name, [scriptblock]$Make) {
    $path = Join-Path $OutDir $Name
    if ((Test-Path $path) -and -not $Force) { Write-Host "keep  $Name"; return }
    Write-Host "make  $Name"
    & $Make $path
}

function New-CodedClip([string]$Path, [int]$Seconds, [int]$ClipBit, [int]$Tone) {
    $offset = $ClipBit * 65536
    $strip = "nullsrc=size=1280x64:rate=30:duration=$Seconds,format=gray," +
        "geq=lum='if(bitand(floor((N+$offset)/pow(2\,floor(X/64)))\,1)\,235\,16)'"
    $beep = "aevalsrc='0.5*sin(2*PI*$Tone*t)*lt(mod(t\,1)\,0.05)':s=48000:c=stereo:d=$Seconds"
    Invoke-Ffmpeg @(
        '-f', 'lavfi', '-i', "testsrc2=size=1280x720:rate=30:duration=$Seconds",
        '-f', 'lavfi', '-i', $strip,
        '-f', 'lavfi', '-i', $beep,
        '-filter_complex', '[1:v]format=yuv420p[s];[0:v][s]overlay=0:0,format=yuv420p[v]',
        '-map', '[v]', '-map', '2:a',
        '-c:v', 'libx264', '-preset', 'veryfast', '-profile:v', 'high', '-bf', '3', '-g', '60', '-keyint_min', '60',
        '-sc_threshold', '0', '-b:v', '3M', '-c:a', 'aac', '-b:a', '128k', '-movflags', '+faststart', $Path)
}

New-Clip 'A.mp4' { param($p) New-CodedClip $p 60 0 1000 }
New-Clip 'B.mp4' { param($p) New-CodedClip $p 170 1 2000 }

$x264 = @('-c:v', 'libx264', '-preset', 'veryfast', '-bf', '3', '-g', '60')
$aac = @('-c:a', 'aac', '-b:a', '128k')
$tone = "sine=frequency=440:sample_rate=48000"

# High motion: a fast camera-like pan (up to about 55 px per frame) across an animated 4K test pattern.
New-Clip 'high-motion-30s.mp4' {
    param($p)
    $pan = "testsrc2=size=3840x2160:rate=30:duration=30," +
        "crop=1280:720:x='1280*(1+sin(t*1.3))':y='720*(1+cos(t*0.9))',noise=alls=6:allf=t"
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', $pan,
        '-f', 'lavfi', '-i', "$tone`:duration=30", '-pix_fmt', 'yuv420p') + $x264 + @('-b:v', '20M') + $aac + @($p))
}
# Low motion: a slow drift (about 1 px per frame) with light film grain, like a static camera shot.
New-Clip 'low-motion-30s.mp4' {
    param($p)
    $drift = "testsrc2=size=1600x900:rate=30:duration=30," +
        "crop=1280:720:x='160*(1+sin(t*0.2))':y='90*(1+sin(t*0.15))',noise=alls=4:allf=t"
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', $drift,
        '-f', 'lavfi', '-i', "$tone`:duration=30", '-pix_fmt', 'yuv420p') + $x264 + @('-b:v', '8M') + $aac + @($p))
}
# Extreme case, recorded but not judged: strong per-frame noise that no encoder can compress to the target.
New-Clip 'noise-30s.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'testsrc2=size=1280x720:rate=30:duration=30,noise=alls=60:allf=t+u',
        '-f', 'lavfi', '-i', "$tone`:duration=30", '-pix_fmt', 'yuv420p') + $x264 + @('-b:v', '8M') + $aac + @($p))
}
# A still picture: TEST-008 expects the output to fall far below the setting without a warning.
New-Clip 'still-30s.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'smptehdbars=size=1280x720:rate=30:duration=30',
        '-f', 'lavfi', '-i', "$tone`:duration=30", '-pix_fmt', 'yuv420p') + $x264 + $aac + @($p))
}
New-Clip '1080p.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'testsrc2=size=1920x1080:rate=30:duration=10',
        '-f', 'lavfi', '-i', "$tone`:duration=10", '-pix_fmt', 'yuv420p') + $x264 + $aac + @($p))
}
New-Clip 'vertical.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'testsrc2=size=720x1280:rate=30:duration=10',
        '-f', 'lavfi', '-i', "$tone`:duration=10", '-pix_fmt', 'yuv420p') + $x264 + $aac + @($p))
}
New-Clip 'rotated90.mp4' {
    param($p)
    $source = Join-Path $OutDir '1080p.mp4'
    Invoke-Ffmpeg @('-display_rotation', '90', '-i', $source, '-c', 'copy', $p)
}
New-Clip 'vfr.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', "testsrc2=size=1280x720:rate=30:duration=10,select='not(eq(mod(n\,7)\,3))'",
        '-f', 'lavfi', '-i', "$tone`:duration=10", '-fps_mode', 'passthrough', '-pix_fmt', 'yuv420p') + $x264 + $aac + @($p))
}
New-Clip 'mono.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'testsrc2=size=1280x720:rate=30:duration=10',
        '-f', 'lavfi', '-i', "$tone`:duration=10", '-pix_fmt', 'yuv420p', '-ac', '1') + $x264 + $aac + @($p))
}
New-Clip 'silent.mp4' {
    param($p)
    Invoke-Ffmpeg (@('-f', 'lavfi', '-i', 'testsrc2=size=1280x720:rate=30:duration=10', '-pix_fmt', 'yuv420p') + $x264 + @('-an', $p))
}
New-Clip 'hevc.mp4' {
    param($p)
    Invoke-Ffmpeg @('-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=30:duration=2', '-c:v', 'libx265', '-pix_fmt', 'yuv420p', '-tag:v', 'hvc1', $p)
}

Get-ChildItem $OutDir -Filter *.mp4 | Select-Object Name, Length | Format-Table -AutoSize
