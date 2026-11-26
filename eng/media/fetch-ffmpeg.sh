#!/usr/bin/env bash
# Fetches the pinned FFmpeg source into the WSL work directory.
set -euo pipefail
WORK="${TALLYCASTER_MEDIA_WORK:-$HOME/.cache/tallycaster/media}"
TAG="${1:?tag}"
COMMIT="${2:?commit}"
SRC="$WORK/ffmpeg-$TAG"
mkdir -p "$WORK"
if [[ ! -d "$SRC/.git" ]]; then
  git clone --quiet --depth 1 --branch "$TAG" https://github.com/FFmpeg/FFmpeg.git "$SRC"
fi
actual="$(git -C "$SRC" rev-parse HEAD)"
if [[ "$actual" != "$COMMIT" ]]; then
  echo "FFmpeg commit mismatch: expected $COMMIT, got $actual" >&2
  exit 1
fi
git -C "$SRC" status --porcelain | { if read -r _; then echo "FFmpeg source tree is modified" >&2; exit 1; fi; }
echo "$SRC"
