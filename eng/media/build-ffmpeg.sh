#!/usr/bin/env bash
# Builds the codec-free LGPL FFmpeg runtime (CON-005) with the mingw-w64 cross
# toolchain. Called by eng/media/build.ps1 (Build-MediaRuntime).
#
#   build-ffmpeg.sh <source-dir> <output-dir>
#
# The output directory receives bin/*.dll, lib/*.def, include/ and the exact
# configure command line in build/configure.txt.
set -euo pipefail

SRC="${1:?source dir}"
OUT="${2:?output dir}"
ROOT="${TALLYCASTER_TOOLCHAIN:-$HOME/.local/share/tallycaster/toolchain}"
WORK="${TALLYCASTER_MEDIA_WORK:-$HOME/.cache/tallycaster/media}"
export PATH="$ROOT/bin:$PATH"

BUILD="$WORK/build-$(basename "$SRC")"
STAGE="$WORK/stage-$(basename "$SRC")"
rm -rf "$BUILD" "$STAGE"
mkdir -p "$BUILD" "$STAGE"

CONFIGURE_FLAGS=(
  --prefix="$STAGE"
  --target-os=mingw32
  --arch=x86_64
  --cross-prefix=x86_64-w64-mingw32-
  --pkg-config=false
  --extra-version=tallycaster
  --extra-ldflags=-Wl,--no-insert-timestamp
  --enable-shared
  --disable-static
  --disable-programs
  --disable-doc
  --disable-debug
  --disable-autodetect
  --enable-w32threads
  --enable-mediafoundation
  # mfenc.c in FFmpeg 8.x references D3D11 types unconditionally; this only adds
  # the D3D11 hwcontext to libavutil, not any decoder or hwaccel.
  --enable-d3d11va
  --enable-schannel
  --enable-network
  --disable-everything
  --disable-avdevice
  --disable-avfilter
  --enable-encoder=h264_mf,aac_mf
  --enable-bsf=h264_metadata
  --enable-muxer=flv
  --enable-protocol=file,tcp,tls,rtmp,rtmps
)

cd "$BUILD"
"$SRC/configure" "${CONFIGURE_FLAGS[@]}" > configure.log 2>&1 || { tail -40 configure.log; tail -60 ffbuild/config.log; exit 1; }

# Refuse anything other than the intended LGPL, codec-free configuration.
grep -q '^#define CONFIG_GPL 0' config.h
grep -q '^#define CONFIG_NONFREE 0' config.h
grep -q '^#define CONFIG_VERSION3 0' config.h
grep -q '^#define CONFIG_H264_MF_ENCODER 1' config_components.h
grep -q '^#define CONFIG_AAC_MF_ENCODER 1' config_components.h
grep -q '^#define CONFIG_SCHANNEL 1' config.h
if grep -E '^#define CONFIG_[A-Z0-9_]+_HWACCEL 1' config_components.h; then
  echo "hwaccels are enabled" >&2
  exit 1
fi
if grep -E '^#define CONFIG_[A-Z0-9_]+_(DECODER|PARSER|DEMUXER) 1' config_components.h; then
  echo "decoders, parsers or demuxers are enabled" >&2
  exit 1
fi

make -j"$(nproc)" > make.log 2>&1 || { tail -60 make.log; exit 1; }
make install > install.log 2>&1 || { tail -40 install.log; exit 1; }

rm -rf "$OUT"
mkdir -p "$OUT/bin" "$OUT/lib" "$OUT/build"
cp "$STAGE"/bin/*.dll "$OUT/bin/"
cp "$STAGE"/lib/*.def "$OUT/lib/"
cp -r "$STAGE/include" "$OUT/include"
x86_64-w64-mingw32-strip --strip-unneeded "$OUT"/bin/*.dll
printf '%s\n' "${CONFIGURE_FLAGS[@]}" | grep -v '^--prefix=' > "$OUT/build/configure.txt"
cp config.h config_components.h "$OUT/build/"

for dll in "$OUT"/bin/*.dll; do
  printf '%s:' "$(basename "$dll")"
  x86_64-w64-mingw32-objdump -p "$dll" | awk '/DLL Name:/ { printf " %s", $3 } END { print "" }'
done > "$OUT/build/imports.txt"
x86_64-w64-mingw32-gcc --version | head -1 > "$OUT/build/toolchain.txt"
cat "$ROOT/packages.txt" >> "$OUT/build/toolchain.txt"
echo "built: $OUT"
cat "$OUT/build/imports.txt"
