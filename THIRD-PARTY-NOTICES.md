# Third-party notices

TallyCaster's own code is licensed under the MIT License (see `LICENSE`). TallyCaster ships with the components listed below. Each is distributed under its own license, which is not changed by the MIT License.

## FFmpeg

TallyCaster uses the following FFmpeg libraries as separate shared DLLs:

| File | Library |
|---|---|
| `avcodec-62.dll` | libavcodec |
| `avformat-62.dll` | libavformat |
| `avutil-60.dll` | libavutil |
| `swresample-6.dll` | libswresample |
| `swscale-9.dll` | libswscale |

- Version: FFmpeg n8.1.3 (`n8.1.3-tallycaster`), commit `1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`
- Source: <https://github.com/FFmpeg/FFmpeg/tree/n8.1.3>. The build uses the unmodified source at that commit; no patches are applied.
- Copyright (c) 2000-2026 the FFmpeg developers
- License: GNU Lesser General Public License, version 2.1 or later. The full text is in `licenses/FFmpeg/COPYING.LGPLv2.1`, and FFmpeg's own summary is in `licenses/FFmpeg/LICENSE.md`.

The libraries are built without GPL, nonfree or version 3 components and contain no FFmpeg decoders, parsers, demuxers, hardware accelerations or software encoders. The only encoders are `h264_mf` and `aac_mf`, which call the H.264 and AAC encoders that come with Windows (Media Foundation). The exact configure options, toolchain versions, SHA-256 hashes and imported DLLs of each file are recorded in `eng/media/runtime-lock.json`.

To rebuild the libraries, run `pwsh -NoProfile -File eng/media/build.ps1`. The script fetches the source above, cross-compiles it with mingw-w64 in WSL, stops if the configuration would include any of the components excluded above, and records the result in the lock file. `-Verify` checks existing DLLs against the lock file. The native bridge (`TallyCaster.MediaBridge.dll`) is compiled against FFmpeg's public headers and links to the DLLs dynamically, so they can be replaced with another build of the same major versions.

The v0.3.3 ZIP and MSI distributions include the corresponding FFmpeg source in `sources/FFmpeg-n8.1.3.tar.gz`, the build scripts and configuration in `eng/media/`, and the license texts in `licenses/FFmpeg/`, relative to the application directory. These files are included in both downloads on the [v0.3.3 release page](https://github.com/tokawa-ms/TallyCaster/releases/tag/v0.3.3). GitHub's automatically generated TallyCaster source archives are not a substitute for the FFmpeg source archive.

## mingw-w64 runtime and GCC support library

The FFmpeg DLLs are linked by the mingw-w64 GCC 13 toolchain from Ubuntu (`gcc-mingw-w64-x86-64-win32` 13.2.0, `mingw-w64-x86-64-dev` 11.0.1) and contain small parts of its runtime:

- mingw-w64 runtime. The DLL startup code is in the public domain. Other runtime functions are under the Zope Public License 2.1, and the floating-point conversion code is under the Lucent and David M. Gay licenses. These notices are reproduced in `licenses/mingw-w64/copyright`. Copyright (c) 2009-2016 the mingw-w64 project.
- libgcc. Licensed under the GPL version 3 with the GCC Runtime Library Exception, which allows the compiled code to be distributed under any terms.

## Windows components

Video decoding and H.264/AAC encoding use Media Foundation, which is part of Windows. TallyCaster does not include any Microsoft codec DLLs.

## Documentation viewer

The `docs/vendor/docsify-5.1.0/` directory contains the documentation viewer and its plugins. These scripts are distributed with the guide, not linked into the TallyCaster application.

| Component | Used by | License and notices |
|---|---|---|
| Docsify 5.1.0 | Documentation viewer and plugins | [MIT](docs/vendor/docsify-5.1.0/LICENSE) |
| Marked | `docsify.min.js`, `search.min.js` | [MIT and upstream Markdown notice](docs/vendor/docsify-5.1.0/THIRD-PARTY-NOTICES.md#marked) |
| Prism | `docsify.min.js` | [MIT](docs/vendor/docsify-5.1.0/THIRD-PARTY-NOTICES.md#prism) |
| medium-zoom 1.1.0 | `zoom-image.min.js` | [MIT](docs/vendor/docsify-5.1.0/THIRD-PARTY-NOTICES.md#medium-zoom) |

Keep the viewer's license and bundled dependency notices with the scripts when copying or publishing the guide.

## Patents

The licenses above cover copyright only and grant no patent rights for H.264 or AAC.
