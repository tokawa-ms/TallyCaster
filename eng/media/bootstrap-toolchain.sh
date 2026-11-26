#!/usr/bin/env bash
# Installs the mingw-w64 cross toolchain and nasm used by build-ffmpeg.sh into a
# user-owned directory. Root is not required: packages are fetched with
# `apt-get download` and unpacked with `dpkg -x`. When root is available,
# `sudo apt-get install mingw-w64 nasm` gives an equivalent toolchain.
set -euo pipefail

ROOT="${TALLYCASTER_TOOLCHAIN:-$HOME/.local/share/tallycaster/toolchain}"
PACKAGES=(
  binutils-mingw-w64-x86-64
  gcc-mingw-w64-base
  gcc-mingw-w64-x86-64-win32
  gcc-mingw-w64-x86-64-win32-runtime
  mingw-w64-common
  mingw-w64-x86-64-dev
  nasm
)

if [[ -x "$ROOT/bin/x86_64-w64-mingw32-gcc" && -x "$ROOT/bin/nasm" ]]; then
  echo "toolchain: $ROOT (already installed)"
  cat "$ROOT/packages.txt"
  exit 0
fi

rm -rf "$ROOT"
mkdir -p "$ROOT/debs" "$ROOT/root" "$ROOT/bin"
cd "$ROOT/debs"
apt-get download "${PACKAGES[@]}"
for deb in ./*.deb; do
  dpkg -x "$deb" "$ROOT/root"
  dpkg-deb -f "$deb" Package Version | paste -sd' '
done > "$ROOT/packages.txt"

usr="$ROOT/root/usr"
for tool in "$usr"/bin/x86_64-w64-mingw32-*; do
  ln -sf "$tool" "$ROOT/bin/$(basename "$tool")"
done
# Debian selects gcc/g++ through update-alternatives, which dpkg -x does not run.
for tool in gcc g++ cpp gcc-ar gcc-nm gcc-ranlib; do
  if [[ -e "$usr/bin/x86_64-w64-mingw32-$tool-win32" ]]; then
    ln -sf "$usr/bin/x86_64-w64-mingw32-$tool-win32" "$ROOT/bin/x86_64-w64-mingw32-$tool"
  fi
done
ln -sf "$usr/bin/nasm" "$ROOT/bin/nasm"

echo "toolchain: $ROOT"
cat "$ROOT/packages.txt"
