/*
 * TallyCaster media bridge: a small C ABI between the C# app and
 *   - Media Foundation (Source Reader) for reading and decoding local clips (mf_reader.cpp), and
 *   - the codec-free LGPL FFmpeg runtime for scaling, resampling, h264_mf/aac_mf, FLV and RTMP(S) (bridge.c).
 *
 * Every program frame has the fixed program format: 1280x720 NV12 (Y plane then interleaved UV, no padding),
 * 30 fps, and 1,600 samples per channel of 48 kHz stereo signed 16-bit PCM.
 * Times are in 100 ns units. Strings are UTF-16 for paths and UTF-8 for URLs.
 * No function logs or returns raw strings that could contain a URL or stream key (SEC-001).
 */
#pragma once

#include <stdint.h>
#include <wchar.h>

#ifdef __cplusplus
extern "C" {
#endif

#ifdef TCM_BUILDING
#define TCM_API __declspec(dllexport)
#else
#define TCM_API __declspec(dllimport)
#endif

#define TCM_ABI_VERSION 1

#define TCM_PROGRAM_WIDTH 1280
#define TCM_PROGRAM_HEIGHT 720
#define TCM_PROGRAM_FPS 30
#define TCM_SAMPLE_RATE 48000
#define TCM_CHANNELS 2
#define TCM_SAMPLES_PER_FRAME 1600

enum tcm_status {
    TCM_OK = 0,
    TCM_EOF = 1,

    TCM_E_INVALIDARG = -1,
    TCM_E_OUTOFMEMORY = -2,

    TCM_E_MF_UNAVAILABLE = -10,
    TCM_E_FILE_NOT_FOUND = -11,
    TCM_E_ACCESS_DENIED = -12,
    TCM_E_UNSUPPORTED_CONTAINER = -13,
    TCM_E_NO_VIDEO = -14,
    TCM_E_UNSUPPORTED_VIDEO_CODEC = -15,
    TCM_E_UNSUPPORTED_VIDEO_FORMAT = -16,
    TCM_E_UNSUPPORTED_AUDIO_CODEC = -17,
    TCM_E_HDR = -18,
    TCM_E_PROTECTED = -19,
    TCM_E_NOT_SEEKABLE = -20,
    TCM_E_NO_FRAME_AFTER_IN = -21,
    TCM_E_DECODE_FAILED = -22,
    TCM_E_READ_FAILED = -23,

    TCM_E_RUNTIME = -40,
    TCM_E_ENCODER_UNAVAILABLE = -41,
    TCM_E_ENCODER_FAILED = -42,
    TCM_E_AUDIO_CONFIG = -43,
    TCM_E_HOST_NOT_FOUND = -44,
    TCM_E_CONNECT = -45,
    TCM_E_TLS = -46,
    TCM_E_PUBLISH_REJECTED = -47,
    TCM_E_TIMEOUT = -48,
    TCM_E_WRITE = -49,
    TCM_E_CANCELLED = -50,

    TCM_E_UNKNOWN = -99,
};

enum tcm_stage {
    TCM_STAGE_NONE = 0,
    TCM_STAGE_ENCODER = 1,
    TCM_STAGE_RESOLVE = 2,
    TCM_STAGE_CONNECT = 3,
    TCM_STAGE_HEADER = 4,
    TCM_STAGE_WRITE = 5,
    TCM_STAGE_CLOSE = 6,
};

/* Failure details. native is an HRESULT or an AVERROR code; neither carries text. */
typedef struct tcm_error {
    int32_t status;
    int32_t stage;
    int32_t native;
} tcm_error;

TCM_API int32_t tcm_abi_version(void);

/* ---- Media Foundation (mf_reader.cpp) ---- */

/* Starts Media Foundation for the process and checks that the H.264 and AAC decoders exist. */
TCM_API int32_t tcm_mf_startup(int32_t *native);

typedef struct tcm_probe_info {
    int64_t duration;
    int32_t width;            /* display aperture, before rotation */
    int32_t height;
    int32_t coded_width;
    int32_t coded_height;
    int32_t frame_rate_num;
    int32_t frame_rate_den;
    int32_t pixel_aspect_num;
    int32_t pixel_aspect_den;
    int32_t rotation;         /* degrees clockwise: 0, 90, 180, 270 */
    int32_t h264_profile;     /* 66, 77, 100, ... or 0 when unknown */
    int32_t has_audio;
    int32_t audio_sample_rate;
    int32_t audio_channels;
    int32_t seekable;
    int32_t reserved;
    int64_t first_video_time; /* reader time of the first decoded frame from position 0 */
    int64_t first_audio_time; /* reader time of the first decoded audio from position 0, or -1 */
} tcm_probe_info;

/* Opens the clip, checks the streams and decodes the first video frame and audio sample. */
TCM_API int32_t tcm_probe(const wchar_t *path, tcm_probe_info *info, int32_t *native);

/* Offsets that map reader time to clip time: clip = reader - stream offset - first_video_time. */
typedef struct tcm_timing {
    int64_t video_offset;
    int64_t audio_offset;
    int64_t first_video_time;
} tcm_timing;

typedef struct tcm_reader tcm_reader;

/* Opens a reader that produces program frames (and audio when with_audio is non-zero). */
TCM_API int32_t tcm_reader_open(const wchar_t *path, const tcm_timing *timing, int32_t with_audio,
                                tcm_reader **reader, int32_t *native);

/* Seeks to the first frame at or after clip_time and pre-rolls three frames and their audio.
 * effective_time receives the clip time of that frame. */
TCM_API int32_t tcm_reader_seek(tcm_reader *reader, int64_t clip_time, int64_t *effective_time, int32_t *native);

/* Produces the program frame for clip_position: the latest frame shown at or before it.
 * nv12 receives TCM_PROGRAM_WIDTH x TCM_PROGRAM_HEIGHT x 3 / 2 bytes. pcm (may be NULL) receives
 * `samples` interleaved stereo samples that continue the previous call. frame_time receives the clip
 * time of the frame. Returns TCM_EOF without writing when the clip has ended. */
TCM_API int32_t tcm_reader_pull(tcm_reader *reader, int64_t clip_position, uint8_t *nv12, int16_t *pcm,
                                int32_t samples, int64_t *frame_time, int32_t *native);

TCM_API void tcm_reader_close(tcm_reader *reader);

/* ---- FFmpeg runtime (bridge.c) ---- */

/* Writes a newline-separated description of the linked runtime into buffer (see TEST-001):
 * "version <v>", "license <library> <text>", "configuration <c>", then one line per component:
 * "encoder <name>", "decoder <name>", "parser <codec>", "muxer <name>", "demuxer <name>",
 * "protocol-in <name>", "protocol-out <name>", "bsf <name>".
 * Returns the number of bytes needed including the terminator. */
TCM_API int32_t tcm_runtime_describe(char *buffer, int32_t capacity);

typedef struct tcm_scaler tcm_scaler;

/* Converts program NV12 frames to BGRA for the monitors. */
TCM_API int32_t tcm_scaler_create(int32_t dst_width, int32_t dst_height, tcm_scaler **scaler);
TCM_API int32_t tcm_scaler_to_bgra(tcm_scaler *scaler, const uint8_t *nv12, uint8_t *bgra, int32_t dst_stride);
TCM_API void tcm_scaler_free(tcm_scaler *scaler);

typedef struct tcm_pub_config {
    const char *url;           /* rtmp(s)://host[:port]/app or a local .flv path */
    const char *rtmp_app;      /* NULL for local files */
    const char *rtmp_playpath;
    const char *rtmp_tcurl;
    int32_t video_kbps;
    int32_t audio_kbps;
    int32_t connect_timeout_ms;
    int32_t write_timeout_ms;  /* abort a write that makes no progress for this long */
} tcm_pub_config;

typedef struct tcm_write_stats {
    int64_t video_bytes;
    int32_t video_packets;
    int32_t audio_packets;
} tcm_write_stats;

typedef struct tcm_pub tcm_pub;

/* Copies the configuration. No I/O. */
TCM_API int32_t tcm_pub_create(const tcm_pub_config *config, tcm_pub **pub);

/* Opens the encoders, checks the AudioSpecificConfig, connects, publishes and writes the FLV header. */
TCM_API int32_t tcm_pub_connect(tcm_pub *pub, tcm_error *error);

/* Encodes one program frame and its audio. frame_index is the program frame number n (PTS n/30). */
TCM_API int32_t tcm_pub_write(tcm_pub *pub, const uint8_t *nv12, const int16_t *pcm, int32_t samples,
                              int64_t frame_index, int32_t force_keyframe, tcm_write_stats *stats,
                              tcm_error *error);

/* Makes the current and later blocking calls on pub fail quickly. Safe from any thread. */
TCM_API void tcm_pub_cancel(tcm_pub *pub);

/* Flushes the encoders and writes the trailer when flush is non-zero, then closes the connection. */
TCM_API int32_t tcm_pub_close(tcm_pub *pub, int32_t flush, tcm_error *error);

TCM_API void tcm_pub_free(tcm_pub *pub);

#ifdef __cplusplus
}
#endif
