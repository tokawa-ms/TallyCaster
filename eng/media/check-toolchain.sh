#!/usr/bin/env bash
# Smoke test for the cross toolchain: compiles a Media Foundation program.
set -euo pipefail
ROOT="${TALLYCASTER_TOOLCHAIN:-$HOME/.local/share/tallycaster/toolchain}"
export PATH="$ROOT/bin:$PATH"
tmp="$(mktemp -d)"
cat > "$tmp/probe.c" <<'EOF'
#include <stdio.h>
#include <mfapi.h>
#include <mftransform.h>
#define SECURITY_WIN32
#include <security.h>
int main(void) { puts("toolchain ok"); return 0; }
EOF
x86_64-w64-mingw32-gcc "$tmp/probe.c" -o "$tmp/probe.exe" -lmfplat -lmfuuid -lsecur32
x86_64-w64-mingw32-gcc --version | head -1
nasm -v
ls -la "$tmp/probe.exe"
rm -rf "$tmp"
