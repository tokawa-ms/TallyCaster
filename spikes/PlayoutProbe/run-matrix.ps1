# TEST-004 matrix: sends the make-clips.ps1 variants through the production media path to local FLV
# files, checks each with analyze_cut.py and saves one frame per variant for a visual check.
#
#   pwsh -NoProfile -File spikes\PlayoutProbe\run-matrix.ps1 [-Configuration Debug] [-Only vertical,rotated90]
#
# Results go to artifacts\probe\matrix (summary.txt, <name>.flv, <name>.txt, <name>.png).
param([string]$Configuration = 'Debug', [string[]]$Only)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$exe = Join-Path $root "spikes\PlayoutProbe\bin\$Configuration\net10.0-windows\PlayoutProbe.exe"
$clips = Join-Path $root 'artifacts\probe\clips'
$out = Join-Path $root 'artifacts\probe\matrix'
$analyze = Join-Path $PSScriptRoot 'analyze_cut.py'
New-Item -ItemType Directory -Force $out | Out-Null

# Name, clip, video kbps, audio kbps, seconds, whether the video bitrate is a pass condition, extra analyzer flags.
# TEST-004 judges the video rate on high motion at 1,500-3,000 kbps and on low motion at 1,000 kbps and below.
$runs = @(
    @('high-3000', 'high-motion-30s.mp4', 3000, 192, 29, $true, @()),
    @('high-2500', 'high-motion-30s.mp4', 2500, 160, 29, $true, @()),
    @('high-2000', 'high-motion-30s.mp4', 2000, 128, 29, $true, @()),
    @('high-1500', 'high-motion-30s.mp4', 1500, 96, 29, $true, @()),
    @('high-1000', 'high-motion-30s.mp4', 1000, 128, 29, $false, @()),
    @('high-500', 'high-motion-30s.mp4', 500, 128, 29, $false, @()),
    @('low-1000', 'low-motion-30s.mp4', 1000, 128, 29, $true, @()),
    @('low-500', 'low-motion-30s.mp4', 500, 128, 29, $true, @()),
    @('noise-2000', 'noise-30s.mp4', 2000, 128, 29, $false, @()),
    @('still-2000', 'still-30s.mp4', 2000, 128, 29, $false, @()),
    @('1080p', '1080p.mp4', 2000, 128, 8, $false, @('--no-bottom-band')),
    @('vertical', 'vertical.mp4', 2000, 128, 8, $false, @('--content-width', '404')),
    @('rotated90', 'rotated90.mp4', 2000, 128, 8, $false, @('--content-width', '404')),
    @('vfr', 'vfr.mp4', 2000, 128, 8, $false, @()),
    @('mono', 'mono.mp4', 2000, 128, 8, $false, @()),
    @('silent', 'silent.mp4', 2000, 128, 8, $false, @())
)
if ($Only) { $runs = @($runs | Where-Object { $Only -contains $_[0] }) }

$summary = [System.Collections.Generic.List[string]]::new()
foreach ($run in $runs) {
    $name, $clip, $video, $audio, $seconds, $strict, $extra = $run
    $flv = Join-Path $out "$name.flv"
    Remove-Item $flv -ErrorAction SilentlyContinue
    & $exe send $flv (Join-Path $clips $clip) $seconds --video $video --audio $audio | Out-Null
    if ($LASTEXITCODE -ne 0) { $summary.Add("FAIL  $name  send exit $LASTEXITCODE"); continue }
    $report = & python $analyze $flv --no-barcode --target-kbps $video --audio-kbps $audio @extra 2>&1
    $report | Set-Content (Join-Path $out "$name.txt")
    $failed = @($report | Where-Object { $_ -like 'FAIL*' })
    if (-not $strict) { $failed = @($failed | Where-Object { $_ -notlike '*video bitrate*' }) }
    $rate = ($report | Where-Object { $_ -like '*video bitrate*' }) -replace '^\S+\s+video bitrate within 15% of \d+\s+', '' -replace '\s+\(info.*$', ''
    $steady = ($report | Where-Object { $_ -like 'info  video first second*' }) -replace '^info  video ', ''
    $abr = ($report | Where-Object { $_ -like '*audio bitrate*' }) -replace '^.*\s(\S+ kbps)$', '$1'
    $state = if ($failed.Count -eq 0) { 'PASS' } else { 'FAIL' }
    $note = if ($strict) { '' } else { ' (video rate recorded only)' }
    $summary.Add(("{0}  {1,-10} {2,5}/{3,3} kbps  video {4}  audio {5}{6}" -f $state, $name, $video, $audio, $rate, $abr, $note))
    $summary.Add("        $steady")
    foreach ($f in $failed) { $summary.Add("        $f") }
    & ffmpeg -v error -ss 3 -i $flv -frames:v 1 -y (Join-Path $out "$name.png")
}
$summary | Set-Content (Join-Path $out ($Only ? 'summary-partial.txt' : 'summary.txt'))
$summary
