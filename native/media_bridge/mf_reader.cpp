// Media Foundation Source Reader: probing, seeking with frame-accurate in-points, and producing program
// frames (1280x720 NV12, letterboxed) and 48 kHz stereo PCM. See "Media Foundation による読み取り" and
// "時刻の補正" in the design.
#include "media_bridge.h"

#include <windows.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <propvarutil.h>
#include <wrl/client.h>

#include <algorithm>
#include <cstring>
#include <deque>
#include <initializer_list>
#include <new>
#include <utility>
#include <vector>

extern "C" {
#include <libavutil/audio_fifo.h>
#include <libavutil/channel_layout.h>
#include <libavutil/samplefmt.h>
#include <libswresample/swresample.h>
#include <libswscale/swscale.h>
}

using Microsoft::WRL::ComPtr;

namespace {

constexpr DWORD kVideo = static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM);
constexpr DWORD kAudio = static_cast<DWORD>(MF_SOURCE_READER_FIRST_AUDIO_STREAM);
constexpr int kOutW = TCM_PROGRAM_WIDTH;
constexpr int kOutH = TCM_PROGRAM_HEIGHT;
constexpr size_t kFrameBytes = static_cast<size_t>(kOutW) * kOutH * 3 / 2;
constexpr int64_t kTicksPerSecond = 10'000'000;
// A frame shown at t is used for a program position p when t <= p + kPullTolerance (timestamps are rounded
// to 100 ns, so a 30 fps source can land a tick after the program position).
constexpr int64_t kPullTolerance = 10'000;
// The in-point frame is the first one with t >= in - kSeekTolerance.
constexpr int64_t kSeekTolerance = 5'000;
constexpr int kPrerollFrames = 3;

int32_t map_hr(HRESULT hr, int32_t fallback)
{
    if (hr == HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) || hr == HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND) ||
        hr == HRESULT_FROM_WIN32(ERROR_BAD_NETPATH) || hr == HRESULT_FROM_WIN32(ERROR_INVALID_NAME)) {
        return TCM_E_FILE_NOT_FOUND;
    }
    if (hr == E_ACCESSDENIED || hr == HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION) ||
        hr == HRESULT_FROM_WIN32(ERROR_LOCK_VIOLATION)) {
        return TCM_E_ACCESS_DENIED;
    }
    if (hr == MF_E_UNSUPPORTED_BYTESTREAM_TYPE || hr == MF_E_INVALID_FILE_FORMAT || hr == MF_E_UNSUPPORTED_FORMAT ||
        hr == MF_E_UNSUPPORTED_SCHEME) {
        return TCM_E_UNSUPPORTED_CONTAINER;
    }
    if (hr == MF_E_DRM_UNSUPPORTED || hr == MF_E_CONTENT_PROTECTION_SYSTEM_NOT_ENABLED) {
        return TCM_E_PROTECTED;
    }
    if (hr == MF_E_PLATFORM_NOT_INITIALIZED || hr == CO_E_NOTINITIALIZED) {
        return TCM_E_MF_UNAVAILABLE;
    }
    if (hr == E_OUTOFMEMORY) {
        return TCM_E_OUTOFMEMORY;
    }
    return fallback;
}

void set_native(int32_t *native, HRESULT hr)
{
    if (native) {
        *native = static_cast<int32_t>(hr);
    }
}

struct VideoFormat {
    UINT32 coded_w = 0;
    UINT32 coded_h = 0;
    LONG default_stride = 0;
    int crop_x = 0;
    int crop_y = 0;
    int crop_w = 0;
    int crop_h = 0;
    UINT32 par_n = 1;
    UINT32 par_d = 1;
};

HRESULT read_video_format(IMFSourceReader *reader, VideoFormat &f)
{
    ComPtr<IMFMediaType> type;
    HRESULT hr = reader->GetCurrentMediaType(kVideo, &type);
    if (FAILED(hr)) {
        return hr;
    }
    GUID subtype{};
    hr = type->GetGUID(MF_MT_SUBTYPE, &subtype);
    if (FAILED(hr) || subtype != MFVideoFormat_NV12) {
        return MF_E_INVALIDMEDIATYPE;
    }
    hr = MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &f.coded_w, &f.coded_h);
    if (FAILED(hr) || f.coded_w < 2 || f.coded_h < 2) {
        return MF_E_INVALIDMEDIATYPE;
    }
    UINT32 stride = 0;
    f.default_stride = SUCCEEDED(type->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride)) ? static_cast<LONG>(stride)
                                                                                 : static_cast<LONG>(f.coded_w);
    MFVideoArea area{};
    if (SUCCEEDED(type->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, reinterpret_cast<UINT8 *>(&area), sizeof(area), nullptr)) ||
        SUCCEEDED(type->GetBlob(MF_MT_GEOMETRIC_APERTURE, reinterpret_cast<UINT8 *>(&area), sizeof(area), nullptr))) {
        f.crop_x = std::max<int>(0, area.OffsetX.value);
        f.crop_y = std::max<int>(0, area.OffsetY.value);
        f.crop_w = static_cast<int>(area.Area.cx);
        f.crop_h = static_cast<int>(area.Area.cy);
    } else {
        f.crop_x = f.crop_y = 0;
        f.crop_w = static_cast<int>(f.coded_w);
        f.crop_h = static_cast<int>(f.coded_h);
    }
    f.crop_x &= ~1;
    f.crop_y &= ~1;
    f.crop_w = std::min<int>(f.crop_w, static_cast<int>(f.coded_w) - f.crop_x) & ~1;
    f.crop_h = std::min<int>(f.crop_h, static_cast<int>(f.coded_h) - f.crop_y) & ~1;
    if (f.crop_w < 2 || f.crop_h < 2) {
        return MF_E_INVALIDMEDIATYPE;
    }
    if (FAILED(MFGetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, &f.par_n, &f.par_d)) || f.par_n == 0 ||
        f.par_d == 0) {
        f.par_n = f.par_d = 1;
    }
    return S_OK;
}

struct AudioFormat {
    UINT32 rate = 0;
    UINT32 channels = 0;
    AVSampleFormat fmt = AV_SAMPLE_FMT_NONE;
    UINT32 block_align = 0;
};

HRESULT read_audio_format(IMFSourceReader *reader, AudioFormat &f)
{
    ComPtr<IMFMediaType> type;
    HRESULT hr = reader->GetCurrentMediaType(kAudio, &type);
    if (FAILED(hr)) {
        return hr;
    }
    GUID subtype{};
    UINT32 bits = 0;
    type->GetGUID(MF_MT_SUBTYPE, &subtype);
    type->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &f.rate);
    type->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &f.channels);
    type->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, &bits);
    if (subtype == MFAudioFormat_PCM && bits == 16) {
        f.fmt = AV_SAMPLE_FMT_S16;
    } else if (subtype == MFAudioFormat_Float && bits == 32) {
        f.fmt = AV_SAMPLE_FMT_FLT;
    } else {
        return MF_E_INVALIDMEDIATYPE;
    }
    if (f.rate == 0 || f.channels == 0 || f.channels > 8) {
        return MF_E_INVALIDMEDIATYPE;
    }
    f.block_align = f.channels * bits / 8;
    return S_OK;
}

HRESULT create_reader(const wchar_t *path, ComPtr<IMFSourceReader> &reader)
{
    ComPtr<IMFAttributes> attrs;
    HRESULT hr = MFCreateAttributes(&attrs, 1);
    if (FAILED(hr)) {
        return hr;
    }
    // Converters stay enabled so the decoders' output can be delivered as NV12 and 16-bit PCM.
    attrs->SetUINT32(MF_READWRITE_DISABLE_CONVERTERS, FALSE);
    return MFCreateSourceReaderFromURL(path, attrs.Get(), &reader);
}

bool has_stream(IMFSourceReader *reader, DWORD stream, ComPtr<IMFMediaType> &native)
{
    return SUCCEEDED(reader->GetNativeMediaType(stream, 0, &native));
}

HRESULT configure_outputs(IMFSourceReader *reader, bool audio, int32_t &status)
{
    reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE);
    reader->SetStreamSelection(kVideo, TRUE);

    ComPtr<IMFMediaType> video;
    HRESULT hr = MFCreateMediaType(&video);
    if (FAILED(hr)) {
        status = TCM_E_OUTOFMEMORY;
        return hr;
    }
    video->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    video->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    hr = reader->SetCurrentMediaType(kVideo, nullptr, video.Get());
    if (FAILED(hr)) {
        status = TCM_E_UNSUPPORTED_VIDEO_FORMAT;
        return hr;
    }

    if (audio) {
        reader->SetStreamSelection(kAudio, TRUE);
        ComPtr<IMFMediaType> pcm;
        hr = MFCreateMediaType(&pcm);
        if (FAILED(hr)) {
            status = TCM_E_OUTOFMEMORY;
            return hr;
        }
        pcm->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        pcm->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
        pcm->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        hr = reader->SetCurrentMediaType(kAudio, nullptr, pcm.Get());
        if (FAILED(hr)) {
            pcm->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_Float);
            pcm->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 32);
            hr = reader->SetCurrentMediaType(kAudio, nullptr, pcm.Get());
        }
        if (FAILED(hr)) {
            status = TCM_E_UNSUPPORTED_AUDIO_CODEC;
            return hr;
        }
    }
    status = TCM_OK;
    return S_OK;
}

// Rotates an NV12 image clockwise by 90, 180 or 270 degrees.
void rotate_nv12(const uint8_t *y, int y_pitch, const uint8_t *uv, int uv_pitch, int w, int h, int degrees,
                 std::vector<uint8_t> &out, int &out_w, int &out_h)
{
    out_w = (degrees == 180) ? w : h;
    out_h = (degrees == 180) ? h : w;
    out.resize(static_cast<size_t>(out_w) * out_h * 3 / 2);
    uint8_t *oy = out.data();
    uint8_t *ouv = out.data() + static_cast<size_t>(out_w) * out_h;
    for (int r = 0; r < h; ++r) {
        const uint8_t *row = y + static_cast<ptrdiff_t>(r) * y_pitch;
        for (int c = 0; c < w; ++c) {
            int dr, dc;
            if (degrees == 90) { dr = c; dc = h - 1 - r; }
            else if (degrees == 180) { dr = h - 1 - r; dc = w - 1 - c; }
            else { dr = w - 1 - c; dc = r; }
            oy[static_cast<size_t>(dr) * out_w + dc] = row[c];
        }
    }
    const int cw = w / 2, ch = h / 2, ocw = out_w / 2;
    for (int r = 0; r < ch; ++r) {
        const uint8_t *row = uv + static_cast<ptrdiff_t>(r) * uv_pitch;
        for (int c = 0; c < cw; ++c) {
            int dr, dc;
            if (degrees == 90) { dr = c; dc = ch - 1 - r; }
            else if (degrees == 180) { dr = ch - 1 - r; dc = cw - 1 - c; }
            else { dr = cw - 1 - c; dc = r; }
            uint8_t *d = ouv + (static_cast<size_t>(dr) * ocw + dc) * 2;
            d[0] = row[c * 2];
            d[1] = row[c * 2 + 1];
        }
    }
}

struct Frame {
    int64_t time = 0;
    int64_t duration = 0;
    std::vector<uint8_t> data;
};

} // namespace

struct tcm_reader {
    ComPtr<IMFSourceReader> reader;
    tcm_timing timing{};
    bool with_audio = false;
    bool has_audio = false;
    int rotation = 0;
    int64_t nominal_frame = kTicksPerSecond / 30;

    VideoFormat vf;
    SwsContext *sws = nullptr;
    int sws_src_w = 0, sws_src_h = 0;
    int box_x = 0, box_y = 0, box_w = 0, box_h = 0;
    int box_stride = 0;
    std::vector<uint8_t> rotated;
    std::vector<uint8_t> scaled;

    std::deque<Frame> queue;
    std::vector<std::vector<uint8_t>> pool;
    Frame current;
    bool has_current = false;
    bool video_eof = false;

    AudioFormat af;
    SwrContext *swr = nullptr;
    int swr_out_channels = 0;
    AVAudioFifo *fifo = nullptr;
    std::vector<int16_t> convert_buffer;
    bool audio_eof = false;
    bool audio_started = false;
    int64_t audio_anchor = 0;      // clip time of the first sample in the FIFO stream
    int64_t audio_written = 0;     // samples appended since the anchor

    ~tcm_reader()
    {
        sws_freeContext(sws);
        swr_free(&swr);
        if (fifo) {
            av_audio_fifo_free(fifo);
        }
    }

    std::vector<uint8_t> take_buffer()
    {
        if (!pool.empty()) {
            auto b = std::move(pool.back());
            pool.pop_back();
            return b;
        }
        return std::vector<uint8_t>(kFrameBytes);
    }

    void recycle(Frame &f)
    {
        if (f.data.size() == kFrameBytes && pool.size() < 8) {
            pool.push_back(std::move(f.data));
        }
        f.data = {};
    }

    void clear_video()
    {
        while (!queue.empty()) {
            recycle(queue.front());
            queue.pop_front();
        }
        if (has_current) {
            recycle(current);
            has_current = false;
        }
        video_eof = false;
    }

    int64_t video_clip_time(LONGLONG ts) const { return ts - timing.video_offset - timing.first_video_time; }
    int64_t audio_clip_time(LONGLONG ts) const { return ts - timing.audio_offset - timing.first_video_time; }

    bool update_box()
    {
        int w = vf.crop_w, h = vf.crop_h;
        if (rotation == 90 || rotation == 270) {
            std::swap(w, h);
        }
        // Display aspect from the pixel aspect ratio, which applies to the stored (unrotated) axes.
        double dw = vf.crop_w * static_cast<double>(vf.par_n) / vf.par_d;
        double dh = vf.crop_h;
        if (rotation == 90 || rotation == 270) {
            std::swap(dw, dh);
        }
        const double scale = std::min(kOutW / dw, kOutH / dh);
        int tw = static_cast<int>(dw * scale + 0.5) & ~1;
        int th = static_cast<int>(dh * scale + 0.5) & ~1;
        tw = std::clamp(tw, 2, kOutW);
        th = std::clamp(th, 2, kOutH);
        if (!sws || sws_src_w != w || sws_src_h != h || box_w != tw || box_h != th) {
            sws_freeContext(sws);
            sws = sws_getContext(w, h, AV_PIX_FMT_NV12, tw, th, AV_PIX_FMT_NV12, SWS_BICUBIC, nullptr, nullptr, nullptr);
            if (!sws) {
                return false;
            }
            sws_src_w = w;
            sws_src_h = h;
        }
        box_w = tw;
        box_h = th;
        box_x = ((kOutW - tw) / 2) & ~1;
        box_y = ((kOutH - th) / 2) & ~1;
        // swscale's SIMD paths write whole blocks past dstW, so scale into a padded buffer
        // and copy only the box; scaling in place would leave stray pixels in the pillarbox.
        box_stride = (tw + 63) & ~63;
        scaled.resize(static_cast<size_t>(box_stride) * (th + th / 2) + 64);
        return true;
    }

    HRESULT convert(IMFSample *sample, uint8_t *out)
    {
        ComPtr<IMFMediaBuffer> buffer;
        HRESULT hr = sample->ConvertToContiguousBuffer(&buffer);
        if (FAILED(hr)) {
            return hr;
        }
        BYTE *base = nullptr;
        LONG pitch = 0;
        ComPtr<IMF2DBuffer> buffer2d;
        DWORD length = 0;
        const bool locked2d = SUCCEEDED(buffer.As(&buffer2d)) && SUCCEEDED(buffer2d->Lock2D(&base, &pitch));
        if (!locked2d) {
            hr = buffer->Lock(&base, nullptr, &length);
            if (FAILED(hr)) {
                return hr;
            }
            pitch = vf.default_stride;
            if (pitch <= 0 || static_cast<DWORD>(pitch) * vf.coded_h * 3 / 2 > length) {
                buffer->Unlock();
                return MF_E_INVALIDMEDIATYPE;
            }
        }

        // The chroma plane follows coded_h rows of luma (1088 for 1080p H.264), not the display height.
        const uint8_t *y = base + static_cast<ptrdiff_t>(pitch) * vf.crop_y + vf.crop_x;
        const uint8_t *uv = base + static_cast<ptrdiff_t>(pitch) * vf.coded_h +
                            static_cast<ptrdiff_t>(pitch) * (vf.crop_y / 2) + vf.crop_x;
        int src_w = vf.crop_w, src_h = vf.crop_h, y_pitch = pitch, uv_pitch = pitch;
        if (rotation != 0) {
            rotate_nv12(y, pitch, uv, pitch, vf.crop_w, vf.crop_h, rotation, rotated, src_w, src_h);
            y = rotated.data();
            uv = rotated.data() + static_cast<size_t>(src_w) * src_h;
            y_pitch = uv_pitch = src_w;
        }

        const uint8_t *src[4] = {y, uv, nullptr, nullptr};
        const int src_stride[4] = {y_pitch, uv_pitch, 0, 0};
        uint8_t *scaled_y = scaled.data();
        uint8_t *scaled_uv = scaled.data() + static_cast<size_t>(box_stride) * box_h;
        uint8_t *dst[4] = {scaled_y, scaled_uv, nullptr, nullptr};
        const int dst_stride[4] = {box_stride, box_stride, 0, 0};
        const int rows = sws_scale(sws, src, src_stride, 0, src_h, dst, dst_stride);

        if (locked2d) {
            buffer2d->Unlock2D();
        } else {
            buffer->Unlock();
        }
        if (rows <= 0) {
            return E_FAIL;
        }

        std::memset(out, 16, static_cast<size_t>(kOutW) * kOutH);
        std::memset(out + static_cast<size_t>(kOutW) * kOutH, 128, static_cast<size_t>(kOutW) * kOutH / 2);
        for (int row = 0; row < box_h; ++row) {
            std::memcpy(out + static_cast<size_t>(box_y + row) * kOutW + box_x,
                        scaled_y + static_cast<size_t>(row) * box_stride, static_cast<size_t>(box_w));
        }
        uint8_t *out_uv = out + static_cast<size_t>(kOutW) * kOutH;
        for (int row = 0; row < box_h / 2; ++row) {
            std::memcpy(out_uv + static_cast<size_t>(box_y / 2 + row) * kOutW + box_x,
                        scaled_uv + static_cast<size_t>(row) * box_stride, static_cast<size_t>(box_w));
        }
        return S_OK;
    }

    // Reads the next video sample. Frames earlier than convert_from are queued without pixel data.
    int32_t decode_video(int64_t convert_from, int32_t *native)
    {
        for (;;) {
            DWORD index = 0, flags = 0;
            LONGLONG ts = 0;
            ComPtr<IMFSample> sample;
            HRESULT hr = reader->ReadSample(kVideo, 0, &index, &flags, &ts, &sample);
            if (FAILED(hr)) {
                set_native(native, hr);
                return map_hr(hr, TCM_E_DECODE_FAILED);
            }
            if (flags & MF_SOURCE_READERF_ERROR) {
                set_native(native, E_FAIL);
                return TCM_E_READ_FAILED;
            }
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) {
                hr = read_video_format(reader.Get(), vf);
                if (FAILED(hr)) {
                    set_native(native, hr);
                    return TCM_E_UNSUPPORTED_VIDEO_FORMAT;
                }
                if (!update_box()) {
                    return TCM_E_OUTOFMEMORY;
                }
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
                video_eof = true;
                return TCM_EOF;
            }
            if (!sample) {
                continue;
            }
            Frame f;
            f.time = video_clip_time(ts);
            LONGLONG duration = 0;
            f.duration = SUCCEEDED(sample->GetSampleDuration(&duration)) && duration > 0 ? duration : nominal_frame;
            if (f.time >= convert_from) {
                if (!sws && !update_box()) {
                    return TCM_E_OUTOFMEMORY;
                }
                f.data = take_buffer();
                hr = convert(sample.Get(), f.data.data());
                if (FAILED(hr)) {
                    set_native(native, hr);
                    return TCM_E_DECODE_FAILED;
                }
            }
            queue.push_back(std::move(f));
            return TCM_OK;
        }
    }

    bool reset_resampler()
    {
        swr_free(&swr);
        AVChannelLayout in_layout{}, out_layout{};
        av_channel_layout_default(&in_layout, static_cast<int>(af.channels));
        swr_out_channels = af.channels == 1 ? 1 : 2;
        av_channel_layout_default(&out_layout, swr_out_channels);
        const int rc = swr_alloc_set_opts2(&swr, &out_layout, AV_SAMPLE_FMT_S16, TCM_SAMPLE_RATE, &in_layout, af.fmt,
                                           static_cast<int>(af.rate), 0, nullptr);
        av_channel_layout_uninit(&in_layout);
        av_channel_layout_uninit(&out_layout);
        return rc >= 0 && swr_init(swr) >= 0;
    }

    void push_silence(int64_t count)
    {
        static const int16_t zeros[2 * 1024] = {};
        while (count > 0) {
            const int n = static_cast<int>(std::min<int64_t>(count, 1024));
            void *planes[1] = {const_cast<int16_t *>(zeros)};
            av_audio_fifo_write(fifo, planes, n);
            audio_written += n;
            count -= n;
        }
    }

    // Appends converted stereo samples whose first sample is at `start` (in 48 kHz samples from the anchor).
    void push_samples(const int16_t *stereo, int count, int64_t start)
    {
        const int64_t tolerance = TCM_SAMPLE_RATE * 40 / 1000;
        int skip = 0;
        if (!audio_started) {
            // Align the first chunk after a seek exactly: drop audio before the in-point, pad if it starts late.
            if (start < 0) {
                skip = static_cast<int>(std::min<int64_t>(-start, count));
            } else if (start > 0) {
                push_silence(std::min<int64_t>(start, TCM_SAMPLE_RATE));
            }
            if (skip >= count) {
                return;
            }
            audio_started = true;
        } else if (start > audio_written + tolerance) {
            push_silence(std::min<int64_t>(start - audio_written, TCM_SAMPLE_RATE));
        } else if (start < audio_written - tolerance) {
            skip = static_cast<int>(std::min<int64_t>(audio_written - start, count));
            if (skip >= count) {
                return;
            }
        }
        void *planes[1] = {const_cast<int16_t *>(stereo + static_cast<size_t>(skip) * 2)};
        av_audio_fifo_write(fifo, planes, count - skip);
        audio_written += count - skip;
    }

    int32_t decode_audio(int32_t *native)
    {
        for (;;) {
            DWORD index = 0, flags = 0;
            LONGLONG ts = 0;
            ComPtr<IMFSample> sample;
            HRESULT hr = reader->ReadSample(kAudio, 0, &index, &flags, &ts, &sample);
            if (FAILED(hr)) {
                set_native(native, hr);
                return map_hr(hr, TCM_E_DECODE_FAILED);
            }
            if (flags & MF_SOURCE_READERF_ERROR) {
                set_native(native, E_FAIL);
                return TCM_E_READ_FAILED;
            }
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) {
                hr = read_audio_format(reader.Get(), af);
                if (FAILED(hr) || !reset_resampler()) {
                    set_native(native, hr);
                    return TCM_E_UNSUPPORTED_AUDIO_CODEC;
                }
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
                audio_eof = true;
                return TCM_EOF;
            }
            if (!sample) {
                continue;
            }
            ComPtr<IMFMediaBuffer> buffer;
            hr = sample->ConvertToContiguousBuffer(&buffer);
            if (FAILED(hr)) {
                set_native(native, hr);
                return TCM_E_DECODE_FAILED;
            }
            BYTE *data = nullptr;
            DWORD length = 0;
            hr = buffer->Lock(&data, nullptr, &length);
            if (FAILED(hr)) {
                set_native(native, hr);
                return TCM_E_DECODE_FAILED;
            }
            const int in_count = static_cast<int>(length / af.block_align);
            const int out_capacity = swr_get_out_samples(swr, in_count);
            convert_buffer.resize(static_cast<size_t>(std::max(out_capacity, 1)) * 2);
            uint8_t *out_planes[1] = {reinterpret_cast<uint8_t *>(convert_buffer.data())};
            const uint8_t *in_planes[1] = {data};
            const int out_count = swr_convert(swr, out_planes, out_capacity, in_planes, in_count);
            buffer->Unlock();
            if (out_count < 0) {
                set_native(native, out_count);
                return TCM_E_DECODE_FAILED;
            }
            if (swr_out_channels == 1) {
                // Mono goes to both channels at full level (design: モノは左右へ).
                for (int i = out_count - 1; i >= 0; --i) {
                    const int16_t s = convert_buffer[static_cast<size_t>(i)];
                    convert_buffer[static_cast<size_t>(i) * 2] = s;
                    convert_buffer[static_cast<size_t>(i) * 2 + 1] = s;
                }
            }
            const int64_t clip = audio_clip_time(ts);
            const int64_t start = (clip - audio_anchor) * TCM_SAMPLE_RATE / kTicksPerSecond;
            push_samples(convert_buffer.data(), out_count, start);
            return TCM_OK;
        }
    }
};

extern "C" {

TCM_API int32_t tcm_mf_startup(int32_t *native)
{
    static CO_MTA_USAGE_COOKIE cookie = nullptr;
    static bool started = false;
    static SRWLOCK lock = SRWLOCK_INIT;
    AcquireSRWLockExclusive(&lock);
    HRESULT hr = S_OK;
    if (!started) {
        // Keeps an MTA alive so readers can be used from any worker thread without CoInitializeEx.
        hr = CoIncrementMTAUsage(&cookie);
        if (SUCCEEDED(hr)) {
            hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
        }
        started = SUCCEEDED(hr);
    }
    ReleaseSRWLockExclusive(&lock);
    if (FAILED(hr)) {
        set_native(native, hr);
        return TCM_E_MF_UNAVAILABLE;
    }

    const MFT_REGISTER_TYPE_INFO h264{MFMediaType_Video, MFVideoFormat_H264};
    const MFT_REGISTER_TYPE_INFO aac{MFMediaType_Audio, MFAudioFormat_AAC};
    const UINT32 flags = MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_LOCALMFT |
                         MFT_ENUM_FLAG_SORTANDFILTER;
    for (const auto &[category, info] : {std::pair{MFT_CATEGORY_VIDEO_DECODER, h264},
                                         std::pair{MFT_CATEGORY_AUDIO_DECODER, aac}}) {
        IMFActivate **activates = nullptr;
        UINT32 count = 0;
        hr = MFTEnumEx(category, flags, &info, nullptr, &activates, &count);
        for (UINT32 i = 0; i < count; ++i) {
            activates[i]->Release();
        }
        CoTaskMemFree(activates);
        if (FAILED(hr) || count == 0) {
            set_native(native, FAILED(hr) ? hr : MF_E_TOPO_CODEC_NOT_FOUND);
            return TCM_E_MF_UNAVAILABLE;
        }
    }
    return TCM_OK;
}

TCM_API int32_t tcm_probe(const wchar_t *path, tcm_probe_info *info, int32_t *native)
{
    if (!path || !info) {
        return TCM_E_INVALIDARG;
    }
    *info = {};
    info->first_audio_time = -1;

    ComPtr<IMFSourceReader> reader;
    HRESULT hr = create_reader(path, reader);
    if (FAILED(hr)) {
        set_native(native, hr);
        return map_hr(hr, TCM_E_UNSUPPORTED_CONTAINER);
    }

    PROPVARIANT var;
    PropVariantInit(&var);
    if (SUCCEEDED(reader->GetPresentationAttribute(static_cast<DWORD>(MF_SOURCE_READER_MEDIASOURCE), MF_PD_DURATION, &var))) {
        info->duration = static_cast<int64_t>(var.uhVal.QuadPart);
    }
    PropVariantClear(&var);
    if (SUCCEEDED(reader->GetPresentationAttribute(static_cast<DWORD>(MF_SOURCE_READER_MEDIASOURCE),
                                                   MF_SOURCE_READER_MEDIASOURCE_CHARACTERISTICS, &var))) {
        info->seekable = (var.ulVal & MFMEDIASOURCE_CAN_SEEK) ? 1 : 0;
    }
    PropVariantClear(&var);

    ComPtr<IMFMediaType> video_native;
    if (!has_stream(reader.Get(), kVideo, video_native)) {
        return TCM_E_NO_VIDEO;
    }
    GUID subtype{};
    video_native->GetGUID(MF_MT_SUBTYPE, &subtype);
    if (subtype != MFVideoFormat_H264 && subtype != MFVideoFormat_H264_ES) {
        return TCM_E_UNSUPPORTED_VIDEO_CODEC;
    }
    UINT32 value = 0;
    if (SUCCEEDED(video_native->GetUINT32(MF_MT_MPEG2_PROFILE, &value))) {
        info->h264_profile = static_cast<int32_t>(value);
    }
    // High 10, High 4:2:2 and High 4:4:4 are outside 8-bit 4:2:0.
    if (info->h264_profile == 110 || info->h264_profile == 122 || info->h264_profile == 244 ||
        info->h264_profile == 44) {
        return TCM_E_UNSUPPORTED_VIDEO_FORMAT;
    }
    if (SUCCEEDED(video_native->GetUINT32(MF_MT_TRANSFER_FUNCTION, &value)) &&
        (value == MFVideoTransFunc_2084 || value == MFVideoTransFunc_HLG)) {
        return TCM_E_HDR;
    }
    if (SUCCEEDED(video_native->GetUINT32(MF_MT_VIDEO_ROTATION, &value))) {
        info->rotation = static_cast<int32_t>(value % 360);
    }
    UINT32 num = 0, den = 0;
    if (SUCCEEDED(MFGetAttributeRatio(video_native.Get(), MF_MT_FRAME_RATE, &num, &den)) && num && den) {
        info->frame_rate_num = static_cast<int32_t>(num);
        info->frame_rate_den = static_cast<int32_t>(den);
    }

    ComPtr<IMFMediaType> audio_native;
    if (has_stream(reader.Get(), kAudio, audio_native)) {
        audio_native->GetGUID(MF_MT_SUBTYPE, &subtype);
        if (subtype != MFAudioFormat_AAC) {
            return TCM_E_UNSUPPORTED_AUDIO_CODEC;
        }
        info->has_audio = 1;
        audio_native->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &value);
        info->audio_sample_rate = static_cast<int32_t>(value);
        audio_native->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &value);
        info->audio_channels = static_cast<int32_t>(value);
    }

    int32_t status = TCM_OK;
    hr = configure_outputs(reader.Get(), info->has_audio != 0, status);
    if (FAILED(hr)) {
        set_native(native, hr);
        return status;
    }
    VideoFormat vf;
    hr = read_video_format(reader.Get(), vf);
    if (FAILED(hr)) {
        set_native(native, hr);
        return TCM_E_UNSUPPORTED_VIDEO_FORMAT;
    }
    info->coded_width = static_cast<int32_t>(vf.coded_w);
    info->coded_height = static_cast<int32_t>(vf.coded_h);
    info->width = vf.crop_w;
    info->height = vf.crop_h;
    info->pixel_aspect_num = static_cast<int32_t>(vf.par_n);
    info->pixel_aspect_den = static_cast<int32_t>(vf.par_d);

    // Decode the first frame and audio sample from position 0 to verify decoding and to read the raw start times.
    bool got_video = false;
    for (int guard = 0; guard < 1000 && !got_video; ++guard) {
        DWORD index = 0, flags = 0;
        LONGLONG ts = 0;
        ComPtr<IMFSample> sample;
        hr = reader->ReadSample(kVideo, 0, &index, &flags, &ts, &sample);
        if (FAILED(hr) || (flags & MF_SOURCE_READERF_ERROR)) {
            set_native(native, FAILED(hr) ? hr : E_FAIL);
            return map_hr(hr, TCM_E_DECODE_FAILED);
        }
        if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) {
            hr = read_video_format(reader.Get(), vf);
            if (FAILED(hr)) {
                set_native(native, hr);
                return TCM_E_UNSUPPORTED_VIDEO_FORMAT;
            }
            info->coded_width = static_cast<int32_t>(vf.coded_w);
            info->coded_height = static_cast<int32_t>(vf.coded_h);
            info->width = vf.crop_w;
            info->height = vf.crop_h;
        }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
            return TCM_E_DECODE_FAILED;
        }
        if (sample) {
            info->first_video_time = ts;
            got_video = true;
        }
    }
    if (!got_video) {
        return TCM_E_DECODE_FAILED;
    }
    if (info->has_audio) {
        for (int guard = 0; guard < 1000; ++guard) {
            DWORD index = 0, flags = 0;
            LONGLONG ts = 0;
            ComPtr<IMFSample> sample;
            hr = reader->ReadSample(kAudio, 0, &index, &flags, &ts, &sample);
            if (FAILED(hr) || (flags & MF_SOURCE_READERF_ERROR)) {
                set_native(native, FAILED(hr) ? hr : E_FAIL);
                return TCM_E_DECODE_FAILED;
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) {
                break;
            }
            if (sample) {
                info->first_audio_time = ts;
                break;
            }
        }
    }
    return TCM_OK;
}

TCM_API int32_t tcm_reader_open(const wchar_t *path, const tcm_timing *timing, int32_t with_audio,
                                tcm_reader **out, int32_t *native)
{
    if (!path || !timing || !out) {
        return TCM_E_INVALIDARG;
    }
    *out = nullptr;
    auto *r = new (std::nothrow) tcm_reader();
    if (!r) {
        return TCM_E_OUTOFMEMORY;
    }
    r->timing = *timing;
    HRESULT hr = create_reader(path, r->reader);
    if (FAILED(hr)) {
        set_native(native, hr);
        delete r;
        return map_hr(hr, TCM_E_UNSUPPORTED_CONTAINER);
    }
    ComPtr<IMFMediaType> video_native, audio_native;
    if (!has_stream(r->reader.Get(), kVideo, video_native)) {
        delete r;
        return TCM_E_NO_VIDEO;
    }
    UINT32 value = 0;
    if (SUCCEEDED(video_native->GetUINT32(MF_MT_VIDEO_ROTATION, &value))) {
        r->rotation = static_cast<int>(value % 360);
    }
    UINT32 num = 0, den = 0;
    if (SUCCEEDED(MFGetAttributeRatio(video_native.Get(), MF_MT_FRAME_RATE, &num, &den)) && num && den) {
        r->nominal_frame = static_cast<int64_t>(den) * kTicksPerSecond / num;
    }
    r->has_audio = has_stream(r->reader.Get(), kAudio, audio_native);
    r->with_audio = with_audio != 0;
    int32_t status = TCM_OK;
    hr = configure_outputs(r->reader.Get(), r->with_audio && r->has_audio, status);
    if (FAILED(hr)) {
        set_native(native, hr);
        delete r;
        return status;
    }
    hr = read_video_format(r->reader.Get(), r->vf);
    if (FAILED(hr) || !r->update_box()) {
        set_native(native, hr);
        delete r;
        return TCM_E_UNSUPPORTED_VIDEO_FORMAT;
    }
    if (r->with_audio && r->has_audio) {
        hr = read_audio_format(r->reader.Get(), r->af);
        if (FAILED(hr) || !r->reset_resampler()) {
            set_native(native, hr);
            delete r;
            return TCM_E_UNSUPPORTED_AUDIO_CODEC;
        }
    }
    if (r->with_audio) {
        r->fifo = av_audio_fifo_alloc(AV_SAMPLE_FMT_S16, TCM_CHANNELS, TCM_SAMPLE_RATE);
        if (!r->fifo) {
            delete r;
            return TCM_E_OUTOFMEMORY;
        }
    }
    *out = r;
    return TCM_OK;
}

TCM_API int32_t tcm_reader_seek(tcm_reader *r, int64_t clip_time, int64_t *effective_time, int32_t *native)
{
    if (!r || clip_time < 0) {
        return TCM_E_INVALIDARG;
    }
    const bool audio = r->with_audio && r->has_audio;
    // Start early enough for both streams: their reader times differ by the edit-list offsets.
    int64_t offset = r->timing.video_offset;
    if (audio) {
        offset = std::min(offset, r->timing.audio_offset);
    }
    const int64_t raw = std::max<int64_t>(0, clip_time + r->timing.first_video_time + offset - kTicksPerSecond / 10);
    PROPVARIANT var;
    HRESULT hr = InitPropVariantFromInt64(raw, &var);
    if (SUCCEEDED(hr)) {
        hr = r->reader->SetCurrentPosition(GUID_NULL, var);
        PropVariantClear(&var);
    }
    if (FAILED(hr)) {
        set_native(native, hr);
        return TCM_E_NOT_SEEKABLE;
    }

    r->clear_video();
    const int64_t threshold = clip_time - kSeekTolerance;
    for (;;) {
        const int32_t rc = r->decode_video(threshold, native);
        if (rc == TCM_EOF) {
            return TCM_E_NO_FRAME_AFTER_IN;
        }
        if (rc < 0) {
            return rc;
        }
        if (r->queue.back().time >= threshold) {
            break;
        }
        r->recycle(r->queue.back());
        r->queue.pop_back();
    }
    const int64_t effective = r->queue.front().time;
    for (int i = 1; i < kPrerollFrames && !r->video_eof; ++i) {
        const int32_t rc = r->decode_video(threshold, native);
        if (rc < 0) {
            return rc;
        }
    }

    if (r->with_audio) {
        av_audio_fifo_reset(r->fifo);
        r->audio_anchor = effective;
        r->audio_written = 0;
        r->audio_started = false;
        r->audio_eof = !audio;
        if (audio) {
            r->reset_resampler();
            while (!r->audio_eof && av_audio_fifo_size(r->fifo) < kPrerollFrames * TCM_SAMPLES_PER_FRAME) {
                const int32_t rc = r->decode_audio(native);
                if (rc < 0) {
                    return rc;
                }
            }
        }
    }
    if (effective_time) {
        *effective_time = effective;
    }
    return TCM_OK;
}

TCM_API int32_t tcm_reader_pull(tcm_reader *r, int64_t clip_position, uint8_t *nv12, int16_t *pcm, int32_t samples,
                                int64_t *frame_time, int32_t *native)
{
    if (!r || !nv12 || samples < 0) {
        return TCM_E_INVALIDARG;
    }
    while (!r->video_eof && (r->queue.empty() || r->queue.back().time <= clip_position + kPullTolerance)) {
        const int32_t rc = r->decode_video(INT64_MIN, native);
        if (rc < 0) {
            return rc;
        }
    }
    while (!r->queue.empty() && (!r->has_current || r->queue.front().time <= clip_position + kPullTolerance)) {
        if (r->has_current) {
            r->recycle(r->current);
        }
        r->current = std::move(r->queue.front());
        r->queue.pop_front();
        r->has_current = true;
    }
    if (!r->has_current ||
        (r->video_eof && r->queue.empty() && clip_position >= r->current.time + r->current.duration - kPullTolerance)) {
        return TCM_EOF;
    }
    if (r->current.data.size() != kFrameBytes) {
        return TCM_E_DECODE_FAILED;
    }
    std::memcpy(nv12, r->current.data.data(), kFrameBytes);
    if (frame_time) {
        *frame_time = r->current.time;
    }

    if (pcm && samples > 0) {
        int got = 0;
        if (r->fifo) {
            while (!r->audio_eof && av_audio_fifo_size(r->fifo) < samples) {
                const int32_t rc = r->decode_audio(native);
                if (rc < 0) {
                    return rc;
                }
            }
            void *planes[1] = {pcm};
            got = std::max(0, av_audio_fifo_read(r->fifo, planes, samples));
        }
        if (got < samples) {
            std::memset(pcm + static_cast<size_t>(got) * 2, 0, static_cast<size_t>(samples - got) * 2 * sizeof(int16_t));
        }
    }
    return TCM_OK;
}

TCM_API void tcm_reader_close(tcm_reader *r)
{
    delete r;
}

} // extern "C"
