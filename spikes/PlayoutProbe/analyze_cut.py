"""Checks a program recording made by PlayoutProbe (TEST-002..004).

    python analyze_cut.py <recording.flv> [--log takes.jsonl] [--target-kbps 2000] [--audio-kbps 128]

The recording is the local FLV written by the probe or the file saved by the loopback receiver
(ffmpeg -listen 1 ... -c copy). The A/B clips from make-clips.ps1 carry a frame-number barcode and a
tone at the start of every second, which this script decodes with the developer's ffmpeg/ffprobe.
Exit code 0 when every check passes.
"""

from __future__ import annotations

import argparse
import json
import math
import subprocess
import sys
from array import array
from dataclasses import dataclass

FPS = 30
BITS = 20
SAMPLE_RATE = 48000


@dataclass
class Check:
    name: str
    ok: bool
    detail: str


def run(args: list[str]) -> bytes:
    return subprocess.run(args, check=True, capture_output=True).stdout


def probe_json(path: str, *entries: str) -> dict:
    out = run(["ffprobe", "-v", "error", "-of", "json", *entries, path])
    return json.loads(out)


def read_barcodes(path: str) -> list[tuple[int, int] | None]:
    """Returns (clip, frame number) per decoded video frame, or None when the strip is unreadable."""
    raw = run([
        "ffmpeg", "-v", "error", "-i", path, "-map", "0:v:0", "-fps_mode", "passthrough",
        "-vf", f"crop=1280:64:0:0,scale={BITS}:1:flags=area,format=gray", "-f", "rawvideo", "-",
    ])
    codes: list[tuple[int, int] | None] = []
    for offset in range(0, len(raw) - BITS + 1, BITS):
        cells = raw[offset:offset + BITS]
        if any(48 < c < 200 for c in cells):
            codes.append(None)
            continue
        value = sum(1 << i for i, c in enumerate(cells) if c >= 128)
        codes.append(((value >> 16) & 0xF, value & 0xFFFF))
    return codes


def read_tone_onsets(path: str, start: float) -> list[tuple[float, int]]:
    """Returns (time, Hz rounded to 1000s) for each 50 ms tone."""
    raw = run(["ffmpeg", "-v", "error", "-i", path, "-map", "0:a:0", "-ac", "1", "-ar", str(SAMPLE_RATE),
               "-f", "s16le", "-"])
    samples = array("h")
    samples.frombytes(raw)
    window = SAMPLE_RATE // 1000
    onsets: list[tuple[float, int]] = []
    quiet = 0
    for w in range(0, len(samples) - window, window):
        block = samples[w:w + window]
        rms = math.sqrt(sum(s * s for s in block) / window)
        if rms > 2000 and quiet >= 300:
            seg = samples[w:w + SAMPLE_RATE * 40 // 1000]
            crossings = sum(1 for a, b in zip(seg, seg[1:]) if (a < 0) != (b < 0))
            hz = crossings / 2 / (len(seg) / SAMPLE_RATE)
            # Refine the onset to the first sample above a tenth of full tone level.
            first = next((i for i, s in enumerate(samples[max(0, w - window):w + window]) if abs(s) > 1600), window)
            onsets.append((start + (max(0, w - window) + first) / SAMPLE_RATE, int(round(hz / 1000.0)) * 1000))
            quiet = 0
        quiet = quiet + 1 if rms < 200 else (0 if rms > 2000 else quiet)
    return onsets


def read_sample_frames(path: str, every: int = FPS) -> list[bytes]:
    """Returns every Nth decoded frame as 1280x720 rgb24."""
    raw = run(["ffmpeg", "-v", "error", "-i", path, "-map", "0:v:0", "-vf", f"select=not(mod(n\\,{every}))",
               "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"])
    size = 1280 * 720 * 3
    return [raw[o:o + size] for o in range(0, len(raw) - size + 1, size)]


def pillarbox_check(frames: list[bytes], content_width: int) -> Check:
    """Columns outside the centred picture must stay black. Two columns next to the picture are skipped
    because the encoder blurs the hard edge."""
    left = ((1280 - content_width) // 2) & ~1
    right = left + content_width
    worst = (0, -1)
    for frame in frames:
        for y in range(0, 720, 8):
            row = frame[y * 1280 * 3:(y + 1) * 1280 * 3]
            for x in list(range(0, left - 2)) + list(range(right + 2, 1280)):
                level = max(row[x * 3:x * 3 + 3])
                if level > worst[0]:
                    worst = (level, x)
    return Check(f"pillarbox outside {content_width} px is black", worst[0] <= 40,
                 f"brightest {worst[0]} at x={worst[1]}, picture x={left}..{right - 1}, {len(frames)} frames")


def bottom_band_check(frames: list[bytes]) -> Check:
    """The last rows must look like the rows above them (no band from coded padding such as 1080 -> 1088)."""
    def mean_rows(frame: bytes, first: int, count: int) -> list[float]:
        stride = 1280 * 3
        return [sum(frame[(first + r) * stride + i] for r in range(count)) / count for i in range(stride)]
    worst = 0.0
    for frame in frames:
        bottom = mean_rows(frame, 716, 4)
        above = mean_rows(frame, 704, 8)
        worst = max(worst, sum(abs(b - a) for b, a in zip(bottom, above)) / len(bottom))
    return Check("no band at the bottom edge", worst < 12, f"mean difference {worst:.1f} levels, {len(frames)} frames")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("recording")
    parser.add_argument("--log", help="takes.jsonl written by PlayoutProbe --log")
    parser.add_argument("--target-kbps", type=int, default=2000)
    parser.add_argument("--audio-kbps", type=int, default=128)
    parser.add_argument("--no-barcode", action="store_true", help="the source has no barcode (TEST-004 clips)")
    parser.add_argument("--bitrate-from", type=float, default=0.0, help="ignore packets before this time")
    parser.add_argument("--content-width", type=int, help="expected picture width inside a pillarbox (portrait sources)")
    parser.add_argument("--no-bottom-band", action="store_true", help="check the bottom rows (1080p sources)")
    args = parser.parse_args()
    checks: list[Check] = []

    info = probe_json(args.recording, "-show_streams", "-show_format")
    video = [s for s in info["streams"] if s["codec_type"] == "video"]
    audio = [s for s in info["streams"] if s["codec_type"] == "audio"]
    checks.append(Check("streams", len(video) == 1 and len(audio) == 1, f"video {len(video)}, audio {len(audio)}"))
    v, a = video[0], audio[0]
    fmt_ok = (v["codec_name"] == "h264" and v.get("profile") == "Main" and v["width"] == 1280 and v["height"] == 720
              and v.get("sample_aspect_ratio") == "1:1" and v.get("r_frame_rate") == "30/1")
    checks.append(Check("video format", fmt_ok,
                        f"{v['codec_name']} {v.get('profile')} {v['width']}x{v['height']} SAR {v.get('sample_aspect_ratio')} "
                        f"{v.get('r_frame_rate')} {v.get('color_primaries')}/{v.get('color_transfer')}/{v.get('color_space')}"))
    aud_ok = a["codec_name"] == "aac" and a.get("profile") == "LC" and a["sample_rate"] == "48000" and a["channels"] == 2
    checks.append(Check("audio format", aud_ok, f"{a['codec_name']} {a.get('profile')} {a['sample_rate']} Hz {a['channels']} ch"))

    packets = probe_json(args.recording, "-show_entries", "packet=stream_index,pts_time,dts_time,flags,size")["packets"]
    vi, ai = v["index"], a["index"]
    vpk = [p for p in packets if p["stream_index"] == vi]
    apk = [p for p in packets if p["stream_index"] == ai]
    vd = [float(p["dts_time"]) for p in vpk]
    ad = [float(p["dts_time"]) for p in apk]
    checks.append(Check("video dts increasing", all(b > x for x, b in zip(vd, vd[1:])), f"{len(vd)} packets"))
    checks.append(Check("audio dts increasing", all(b > x for x, b in zip(ad, ad[1:])), f"{len(ad)} packets"))
    gap = max((b - x for x, b in zip(vd, vd[1:])), default=0)
    checks.append(Check("max video packet interval <= 67 ms", gap <= 0.067, f"{gap * 1000:.1f} ms"))
    keys = [i for i, p in enumerate(vpk) if "K" in p["flags"]]
    gop = max((b - x for x, b in zip(keys, keys[1:])), default=len(vpk))
    checks.append(Check("max GOP <= 60", gop <= 60 and keys[:1] == [0], f"{gop} frames, {len(keys)} keyframes"))
    # FLV timestamps are whole milliseconds, so a 1/30 s step appears as 33 or 34 ms.
    vpts = sorted(float(p["pts_time"]) for p in vpk)
    steps = sorted({round((b - x) * 1000) for x, b in zip(vpts, vpts[1:])})
    drift = abs((vpts[-1] - vpts[0]) - (len(vpts) - 1) / FPS) if vpts else 0
    checks.append(Check("program clock 1/30 s steps", set(steps) <= {33, 34} and drift < 0.002,
                        f"steps {steps[:5]} ms, drift {drift * 1000:.1f} ms"))

    duration = vd[-1] - vd[0] if vd else 0
    span = [p for p in vpk if float(p["dts_time"]) >= args.bitrate_from]
    if len(span) > FPS:
        seconds = (float(span[-1]["dts_time"]) - float(span[0]["dts_time"])) + 1 / FPS
        kbps = sum(int(p["size"]) for p in span) * 8 / seconds / 1000
        checks.append(Check(f"video bitrate within 15% of {args.target_kbps}", abs(kbps - args.target_kbps) <= args.target_kbps * 0.15,
                            f"{kbps:.0f} kbps over {seconds:.1f} s (info: not a pass condition for <=1000 kbps high-motion)"))
        t0 = float(vpk[0]["dts_time"])
        first = sum(int(p["size"]) for p in vpk if float(p["dts_time"]) - t0 < 1.0) * 8 / 1000
        steady = [p for p in vpk if float(p["dts_time"]) - t0 >= 2.0]
        if len(steady) > FPS:
            steady_seconds = float(steady[-1]["dts_time"]) - float(steady[0]["dts_time"]) + 1 / FPS
            steady_kbps = sum(int(p["size"]) for p in steady) * 8 / steady_seconds / 1000
            print(f"info  video first second {first:.0f} kbit, from 2 s on {steady_kbps:.0f} kbps")
    if len(apk) > 10:
        aseconds = float(apk[-1]["dts_time"]) - float(apk[0]["dts_time"]) + 1024 / SAMPLE_RATE
        akbps = sum(int(p["size"]) for p in apk) * 8 / aseconds / 1000
        checks.append(Check(f"audio bitrate within 2% of {args.audio_kbps}", abs(akbps - args.audio_kbps) <= args.audio_kbps * 0.02,
                            f"{akbps:.1f} kbps"))
    audio_span = (ad[-1] - ad[0]) if ad else 0
    checks.append(Check("audio continuous", audio_span >= duration - 0.2, f"audio {audio_span:.2f} s, video {duration:.2f} s"))

    if args.content_width or args.no_bottom_band:
        samples = read_sample_frames(args.recording)
        if args.content_width:
            checks.append(pillarbox_check(samples, args.content_width))
        if args.no_bottom_band:
            checks.append(bottom_band_check(samples))

    if not args.no_barcode:
        frames = probe_json(args.recording, "-select_streams", "v:0", "-show_entries", "frame=pts_time,key_frame")["frames"]
        codes = read_barcodes(args.recording)
        n = min(len(frames), len(codes))
        unreadable = sum(1 for c in codes[:n] if c is None)
        checks.append(Check("barcode readable", unreadable == 0, f"{n} frames, {unreadable} unreadable"))
        segments: list[tuple[int, int, int]] = []  # (first decoded index, clip, first number)
        for i in range(n):
            c = codes[i]
            if c is None:
                continue
            prev = codes[i - 1] if i > 0 else None
            if prev is None or prev[0] != c[0] or c[1] != prev[1] + 1:
                if not (prev is not None and prev[0] == c[0] and c[1] == prev[1]):
                    segments.append((i, c[0], c[1]))
        print("segments (decoded index, clip, first frame, time, key):")
        for i, clip, number in segments:
            print(f"  {i:6d}  {'AB'[clip] if clip < 2 else clip}  {number:6d}  {float(frames[i]['pts_time']):8.3f}  {frames[i]['key_frame']}")
        repeats = sum(1 for i in range(1, n) if codes[i] and codes[i - 1] and codes[i] == codes[i - 1])
        checks.append(Check("no repeated source frames", repeats == 0, f"{repeats} repeats (VFR or slow source)"))
        if args.log:
            takes = [json.loads(line) for line in open(args.log, encoding="utf-8") if line.strip()]
            ok = len(takes) == len(segments)
            details = [f"takes {len(takes)}, segments {len(segments)}"]
            for take, (i, clip, number) in zip(takes, segments):
                expect_clip = 0 if take["clip"].upper().startswith("A") else 1
                good = clip == expect_clip and number == take["frame"] and frames[i]["key_frame"] == 1
                ok &= good
                if not good:
                    details.append(f"gen {take['generation']}: expected {'AB'[expect_clip]}#{take['frame']} key, got "
                                   f"{'AB'[clip] if clip < 2 else clip}#{number} key={frames[i]['key_frame']}")
            checks.append(Check("cuts start at the requested frame on a keyframe", ok, "; ".join(details)))
            latency = max(t["latencyMs"] for t in takes[1:]) if len(takes) > 1 else 0
            checks.append(Check("take latency <= 250 ms", latency <= 250, f"max {latency:.1f} ms"))

        start = float(a.get("start_time", 0))
        onsets = read_tone_onsets(args.recording, start)
        offsets = []
        for i in range(n):
            c = codes[i]
            if c is None or c[1] % FPS != 0:
                continue
            t = float(frames[i]["pts_time"])
            hz = 1000 if c[0] == 0 else 2000
            near = [o for o, f in onsets if f == hz and abs(o - t) < 0.5]
            if near:
                offsets.append(min(near, key=lambda o: abs(o - t)) - t)
        if offsets:
            worst = max(offsets, key=abs)
            checks.append(Check("A/V marker offset <= 50 ms", abs(worst) <= 0.050,
                                f"{len(offsets)} markers, worst {worst * 1000:+.1f} ms, mean {sum(offsets) / len(offsets) * 1000:+.1f} ms"))
        else:
            checks.append(Check("A/V marker offset <= 50 ms", False, "no markers matched"))

    width = max(len(c.name) for c in checks)
    for c in checks:
        print(f"{'PASS' if c.ok else 'FAIL'}  {c.name.ljust(width)}  {c.detail}")
    return 0 if all(c.ok for c in checks) else 1


if __name__ == "__main__":
    sys.exit(main())
