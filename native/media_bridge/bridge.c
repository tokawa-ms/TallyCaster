/*
 * FFmpeg side of the media bridge: h264_mf/aac_mf encoders, h264_metadata, FLV over RTMP(S) or a local file,
 * NV12 to BGRA conversion for the monitors, and a description of the linked runtime.
 *
 * Nothing here formats or forwards FFmpeg log text: messages can contain the URL or stream key (SEC-001).
 * The log callback only records which protocol layer reported an error, to classify connection failures.
 */
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <stdlib.h>
#include <string.h>

#include "media_bridge.h"

#include <libavcodec/avcodec.h>
#include <libavcodec/bsf.h>
#include <libavformat/avformat.h>
#include <libavformat/avio.h>
#include <libavutil/audio_fifo.h>
#include <libavutil/channel_layout.h>
#include <libavutil/opt.h>
#include <libavutil/time.h>
#include <libswresample/swresample.h>
#include <libswscale/swscale.h>

#define FRAME_BYTES ((size_t)TCM_PROGRAM_WIDTH * TCM_PROGRAM_HEIGHT * 3 / 2)

enum {
    LOG_TLS = 1,
    LOG_TCP = 2,
    LOG_RTMP = 4,
    LOG_OTHER = 8,
};

static __declspec(thread) int t_log_flags;

static void log_callback(void *avcl, int level, const char *fmt, va_list vl)
{
    (void)fmt;
    (void)vl;
    if (level > AV_LOG_ERROR) {
        return;
    }
    const char *name = NULL;
    const AVClass *cls = avcl ? *(const AVClass **)avcl : NULL;
    if (cls) {
        name = cls->class_name;
        /* Protocols log through their URLContext, whose item name is the protocol name. */
        if (name && strcmp(name, "URLContext") == 0 && cls->item_name) {
            name = cls->item_name(avcl);
        }
    }
    if (!name) {
        t_log_flags |= LOG_OTHER;
    } else if (strcmp(name, "tls") == 0) {
        t_log_flags |= LOG_TLS;
    } else if (strcmp(name, "tcp") == 0) {
        t_log_flags |= LOG_TCP;
    } else if (strncmp(name, "rtmp", 4) == 0) {
        t_log_flags |= LOG_RTMP;
    } else {
        t_log_flags |= LOG_OTHER;
    }
}

static INIT_ONCE g_init_once = INIT_ONCE_STATIC_INIT;
static int g_init_status;

static BOOL CALLBACK init_runtime(PINIT_ONCE once, PVOID param, PVOID *context)
{
    (void)once;
    (void)param;
    (void)context;
    av_log_set_callback(log_callback);
    g_init_status = avformat_network_init() < 0 ? TCM_E_RUNTIME : TCM_OK;
    return TRUE;
}

static int ensure_runtime(void)
{
    InitOnceExecuteOnce(&g_init_once, init_runtime, NULL, NULL);
    return g_init_status;
}

static void set_error(tcm_error *error, int32_t status, int32_t stage, int32_t native)
{
    if (error) {
        error->status = status;
        error->stage = stage;
        error->native = native;
    }
}

TCM_API int32_t tcm_abi_version(void)
{
    return TCM_ABI_VERSION;
}

/* ---- Runtime description ---- */

typedef struct text_out {
    char *buffer;
    int32_t capacity;
    int32_t length;
} text_out;

static void put_text(text_out *out, const char *text)
{
    for (const char *c = text ? text : ""; *c; ++c) {
        if (out->length + 1 < out->capacity) {
            out->buffer[out->length] = (*c == '\n' || *c == '\r') ? ' ' : *c;
        }
        out->length++;
    }
}

/* Writes "kind a[ b]\n"; line breaks inside the values become spaces. */
static void put_line(text_out *out, const char *kind, const char *a, const char *b)
{
    put_text(out, kind);
    put_text(out, " ");
    put_text(out, a);
    if (b) {
        put_text(out, " ");
        put_text(out, b);
    }
    if (out->length + 1 < out->capacity) {
        out->buffer[out->length] = '\n';
    }
    out->length++;
}

TCM_API int32_t tcm_runtime_describe(char *buffer, int32_t capacity)
{
    text_out out = {buffer, buffer ? capacity : 0, 0};
    put_line(&out, "version", av_version_info(), NULL);
    put_line(&out, "license", "avutil", avutil_license());
    put_line(&out, "license", "avcodec", avcodec_license());
    put_line(&out, "license", "avformat", avformat_license());
    put_line(&out, "license", "swscale", swscale_license());
    put_line(&out, "license", "swresample", swresample_license());
    put_line(&out, "configuration", avformat_configuration(), NULL);

    void *it = NULL;
    const AVCodec *codec;
    while ((codec = av_codec_iterate(&it))) {
        put_line(&out, av_codec_is_encoder(codec) ? "encoder" : "decoder", codec->name, NULL);
    }
    it = NULL;
    const AVCodecParser *parser;
    while ((parser = av_parser_iterate(&it))) {
        put_line(&out, "parser", parser->codec_ids[0] != AV_CODEC_ID_NONE ? avcodec_get_name(parser->codec_ids[0]) : "?",
                 NULL);
    }
    it = NULL;
    const AVOutputFormat *muxer;
    while ((muxer = av_muxer_iterate(&it))) {
        put_line(&out, "muxer", muxer->name, NULL);
    }
    it = NULL;
    const AVInputFormat *demuxer;
    while ((demuxer = av_demuxer_iterate(&it))) {
        put_line(&out, "demuxer", demuxer->name, NULL);
    }
    for (int output = 0; output <= 1; ++output) {
        it = NULL;
        const char *name;
        while ((name = avio_enum_protocols(&it, output))) {
            put_line(&out, output ? "protocol-out" : "protocol-in", name, NULL);
        }
    }
    it = NULL;
    const AVBitStreamFilter *bsf;
    while ((bsf = av_bsf_iterate(&it))) {
        put_line(&out, "bsf", bsf->name, NULL);
    }
    if (out.buffer && out.capacity > 0) {
        out.buffer[out.length < out.capacity ? out.length : out.capacity - 1] = '\0';
    }
    return out.length + 1;
}

/* ---- Monitor scaler ---- */

struct tcm_scaler {
    struct SwsContext *sws;
    int32_t width;
    int32_t height;
};

TCM_API int32_t tcm_scaler_create(int32_t dst_width, int32_t dst_height, tcm_scaler **scaler)
{
    if (!scaler || dst_width <= 0 || dst_height <= 0 || dst_width > 4096 || dst_height > 4096) {
        return TCM_E_INVALIDARG;
    }
    *scaler = NULL;
    tcm_scaler *s = calloc(1, sizeof(*s));
    if (!s) {
        return TCM_E_OUTOFMEMORY;
    }
    s->sws = sws_getContext(TCM_PROGRAM_WIDTH, TCM_PROGRAM_HEIGHT, AV_PIX_FMT_NV12, dst_width, dst_height,
                            AV_PIX_FMT_BGRA, SWS_BILINEAR, NULL, NULL, NULL);
    if (!s->sws) {
        free(s);
        return TCM_E_RUNTIME;
    }
    /* Program frames carry BT.709 limited-range video (tagged so by h264_metadata). */
    sws_setColorspaceDetails(s->sws, sws_getCoefficients(SWS_CS_ITU709), 0, sws_getCoefficients(SWS_CS_DEFAULT), 1, 0,
                             1 << 16, 1 << 16);
    s->width = dst_width;
    s->height = dst_height;
    *scaler = s;
    return TCM_OK;
}

TCM_API int32_t tcm_scaler_to_bgra(tcm_scaler *scaler, const uint8_t *nv12, uint8_t *bgra, int32_t dst_stride)
{
    if (!scaler || !nv12 || !bgra || dst_stride < scaler->width * 4) {
        return TCM_E_INVALIDARG;
    }
    const uint8_t *src[4] = {nv12, nv12 + (size_t)TCM_PROGRAM_WIDTH * TCM_PROGRAM_HEIGHT, NULL, NULL};
    const int src_stride[4] = {TCM_PROGRAM_WIDTH, TCM_PROGRAM_WIDTH, 0, 0};
    uint8_t *dst[4] = {bgra, NULL, NULL, NULL};
    const int dst_strides[4] = {dst_stride, 0, 0, 0};
    return sws_scale(scaler->sws, src, src_stride, 0, TCM_PROGRAM_HEIGHT, dst, dst_strides) == scaler->height
               ? TCM_OK
               : TCM_E_RUNTIME;
}

TCM_API void tcm_scaler_free(tcm_scaler *scaler)
{
    if (scaler) {
        sws_freeContext(scaler->sws);
        free(scaler);
    }
}

/* ---- Publisher ---- */

struct tcm_pub {
    char *url;
    char *rtmp_app;
    char *rtmp_playpath;
    char *rtmp_tcurl;
    int32_t video_kbps;
    int32_t audio_kbps;
    int32_t connect_timeout_ms;
    int32_t write_timeout_ms;
    int network;
    int secure;

    volatile LONG cancelled;
    int64_t deadline;
    int timed_out;

    AVCodecContext *venc;
    AVCodecContext *aenc;
    AVBSFContext *bsf;
    AVFormatContext *oc;
    AVStream *vst;
    AVStream *ast;
    AVFrame *vframe;
    AVFrame *aframe;
    AVPacket *pkt;
    AVAudioFifo *fifo;
    int audio_frame_size;
    int64_t audio_pts;
    int audio_started;
    int header_written;
    int closed;
};

static int interrupt_cb(void *opaque)
{
    tcm_pub *p = opaque;
    if (InterlockedCompareExchange(&p->cancelled, 0, 0)) {
        return 1;
    }
    if (p->deadline && av_gettime_relative() > p->deadline) {
        p->timed_out = 1;
        return 1;
    }
    return 0;
}

static void begin_operation(tcm_pub *p, int32_t timeout_ms)
{
    t_log_flags = 0;
    p->timed_out = 0;
    p->deadline = timeout_ms > 0 ? av_gettime_relative() + (int64_t)timeout_ms * 1000 : 0;
}

static void end_operation(tcm_pub *p)
{
    p->deadline = 0;
}

static int32_t classify(tcm_pub *p, int ret, int32_t stage)
{
    if (InterlockedCompareExchange(&p->cancelled, 0, 0)) {
        return TCM_E_CANCELLED;
    }
    if (p->timed_out || ret == AVERROR(ETIMEDOUT)) {
        return TCM_E_TIMEOUT;
    }
    if (stage != TCM_STAGE_CONNECT) {
        return TCM_E_WRITE;
    }
    if (ret == AVERROR(ECONNREFUSED) || ret == AVERROR(ENETUNREACH) || ret == AVERROR(EHOSTUNREACH) ||
        ret == AVERROR(ECONNRESET) || ret == AVERROR(ECONNABORTED)) {
        return TCM_E_CONNECT;
    }
    /* rtmp also reports "Cannot open connection" after a TCP or TLS failure, so the lower layers win. */
    if (t_log_flags & LOG_TLS) {
        return TCM_E_TLS;
    }
    if (t_log_flags & LOG_TCP) {
        return TCM_E_CONNECT;
    }
    if (t_log_flags & LOG_RTMP) {
        return TCM_E_PUBLISH_REJECTED;
    }
    return TCM_E_CONNECT;
}

static char *copy_string(const char *s)
{
    return s ? _strdup(s) : NULL;
}

TCM_API int32_t tcm_pub_create(const tcm_pub_config *config, tcm_pub **pub)
{
    if (!config || !pub || !config->url || !config->url[0] || config->video_kbps <= 0 || config->audio_kbps <= 0) {
        return TCM_E_INVALIDARG;
    }
    *pub = NULL;
    tcm_pub *p = calloc(1, sizeof(*p));
    if (!p) {
        return TCM_E_OUTOFMEMORY;
    }
    p->url = copy_string(config->url);
    p->rtmp_app = copy_string(config->rtmp_app);
    p->rtmp_playpath = copy_string(config->rtmp_playpath);
    p->rtmp_tcurl = copy_string(config->rtmp_tcurl);
    p->video_kbps = config->video_kbps;
    p->audio_kbps = config->audio_kbps;
    p->connect_timeout_ms = config->connect_timeout_ms > 0 ? config->connect_timeout_ms : 10000;
    p->write_timeout_ms = config->write_timeout_ms > 0 ? config->write_timeout_ms : 5000;
    p->secure = _strnicmp(p->url, "rtmps://", 8) == 0;
    p->network = p->secure || _strnicmp(p->url, "rtmp://", 7) == 0;
    if (!p->url || (config->rtmp_app && !p->rtmp_app) || (config->rtmp_playpath && !p->rtmp_playpath) ||
        (config->rtmp_tcurl && !p->rtmp_tcurl)) {
        tcm_pub_free(p);
        return TCM_E_OUTOFMEMORY;
    }
    *pub = p;
    return TCM_OK;
}

static int32_t open_encoders(tcm_pub *p, tcm_error *error)
{
    const AVCodec *vcodec = avcodec_find_encoder_by_name("h264_mf");
    const AVCodec *acodec = avcodec_find_encoder_by_name("aac_mf");
    if (!vcodec || !acodec) {
        set_error(error, TCM_E_ENCODER_UNAVAILABLE, TCM_STAGE_ENCODER, 0);
        return TCM_E_ENCODER_UNAVAILABLE;
    }

    p->venc = avcodec_alloc_context3(vcodec);
    p->aenc = avcodec_alloc_context3(acodec);
    p->vframe = av_frame_alloc();
    p->aframe = av_frame_alloc();
    p->pkt = av_packet_alloc();
    if (!p->venc || !p->aenc || !p->vframe || !p->aframe || !p->pkt) {
        set_error(error, TCM_E_OUTOFMEMORY, TCM_STAGE_ENCODER, 0);
        return TCM_E_OUTOFMEMORY;
    }

    AVCodecContext *v = p->venc;
    v->width = TCM_PROGRAM_WIDTH;
    v->height = TCM_PROGRAM_HEIGHT;
    v->pix_fmt = AV_PIX_FMT_NV12;
    v->time_base = (AVRational){1, TCM_PROGRAM_FPS};
    v->framerate = (AVRational){TCM_PROGRAM_FPS, 1};
    v->sample_aspect_ratio = (AVRational){1, 1};
    v->bit_rate = (int64_t)p->video_kbps * 1000;
    v->gop_size = 2 * TCM_PROGRAM_FPS;
    v->max_b_frames = 0;
    v->profile = AV_PROFILE_H264_MAIN;
    v->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
    av_opt_set(v->priv_data, "rate_control", "cbr", 0);
    int ret = avcodec_open2(v, vcodec, NULL);
    if (ret < 0) {
        set_error(error, TCM_E_ENCODER_FAILED, TCM_STAGE_ENCODER, ret);
        return TCM_E_ENCODER_FAILED;
    }
    if (v->extradata_size <= 0) {
        set_error(error, TCM_E_ENCODER_FAILED, TCM_STAGE_ENCODER, 0);
        return TCM_E_ENCODER_FAILED;
    }

    AVCodecContext *a = p->aenc;
    a->sample_fmt = AV_SAMPLE_FMT_S16;
    a->sample_rate = TCM_SAMPLE_RATE;
    a->time_base = (AVRational){1, TCM_SAMPLE_RATE};
    a->bit_rate = (int64_t)p->audio_kbps * 1000;
    a->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
    av_channel_layout_default(&a->ch_layout, TCM_CHANNELS);
    ret = avcodec_open2(a, acodec, NULL);
    if (ret < 0) {
        set_error(error, TCM_E_ENCODER_FAILED, TCM_STAGE_ENCODER, ret);
        return TCM_E_ENCODER_FAILED;
    }
    /* AudioSpecificConfig: object type 2 (AAC-LC), frequency index 3 (48 kHz), channel configuration 2. */
    const uint8_t *asc = a->extradata;
    if (a->extradata_size < 2 || (asc[0] >> 3) != 2 || (((asc[0] & 7) << 1) | (asc[1] >> 7)) != 3 ||
        ((asc[1] >> 3) & 0xF) != 2) {
        set_error(error, TCM_E_AUDIO_CONFIG, TCM_STAGE_ENCODER, a->extradata_size);
        return TCM_E_AUDIO_CONFIG;
    }
    p->audio_frame_size = a->frame_size > 0 ? a->frame_size : 1024;
    p->fifo = av_audio_fifo_alloc(AV_SAMPLE_FMT_S16, TCM_CHANNELS, TCM_SAMPLE_RATE);
    if (!p->fifo) {
        set_error(error, TCM_E_OUTOFMEMORY, TCM_STAGE_ENCODER, 0);
        return TCM_E_OUTOFMEMORY;
    }
    p->aframe->format = AV_SAMPLE_FMT_S16;
    p->aframe->sample_rate = TCM_SAMPLE_RATE;
    p->aframe->nb_samples = p->audio_frame_size;
    av_channel_layout_default(&p->aframe->ch_layout, TCM_CHANNELS);
    ret = av_frame_get_buffer(p->aframe, 0);
    if (ret < 0) {
        set_error(error, TCM_E_OUTOFMEMORY, TCM_STAGE_ENCODER, ret);
        return TCM_E_OUTOFMEMORY;
    }

    /* The software MFT leaves the VUI aspect ratio unset; write square pixels and BT.709 explicitly. */
    const AVBitStreamFilter *filter = av_bsf_get_by_name("h264_metadata");
    if (!filter) {
        set_error(error, TCM_E_ENCODER_UNAVAILABLE, TCM_STAGE_ENCODER, 0);
        return TCM_E_ENCODER_UNAVAILABLE;
    }
    ret = av_bsf_alloc(filter, &p->bsf);
    if (ret >= 0) {
        ret = avcodec_parameters_from_context(p->bsf->par_in, v);
    }
    if (ret >= 0) {
        p->bsf->time_base_in = v->time_base;
        av_opt_set(p->bsf->priv_data, "sample_aspect_ratio", "1/1", 0);
        av_opt_set_int(p->bsf->priv_data, "video_full_range_flag", 0, 0);
        av_opt_set_int(p->bsf->priv_data, "colour_primaries", 1, 0);
        av_opt_set_int(p->bsf->priv_data, "transfer_characteristics", 1, 0);
        av_opt_set_int(p->bsf->priv_data, "matrix_coefficients", 1, 0);
        ret = av_bsf_init(p->bsf);
    }
    if (ret < 0) {
        set_error(error, TCM_E_ENCODER_FAILED, TCM_STAGE_ENCODER, ret);
        return TCM_E_ENCODER_FAILED;
    }
    return TCM_OK;
}

static int32_t create_output(tcm_pub *p, tcm_error *error)
{
    int ret = avformat_alloc_output_context2(&p->oc, NULL, "flv", NULL);
    if (ret < 0 || !p->oc) {
        set_error(error, TCM_E_RUNTIME, TCM_STAGE_HEADER, ret);
        return TCM_E_RUNTIME;
    }
    p->oc->interrupt_callback.callback = interrupt_cb;
    p->oc->interrupt_callback.opaque = p;
    p->vst = avformat_new_stream(p->oc, NULL);
    p->ast = avformat_new_stream(p->oc, NULL);
    if (!p->vst || !p->ast) {
        set_error(error, TCM_E_OUTOFMEMORY, TCM_STAGE_HEADER, 0);
        return TCM_E_OUTOFMEMORY;
    }
    ret = avcodec_parameters_copy(p->vst->codecpar, p->bsf->par_out);
    if (ret >= 0) {
        ret = avcodec_parameters_from_context(p->ast->codecpar, p->aenc);
    }
    if (ret < 0) {
        set_error(error, TCM_E_OUTOFMEMORY, TCM_STAGE_HEADER, ret);
        return TCM_E_OUTOFMEMORY;
    }
    p->vst->codecpar->codec_tag = 0;
    p->ast->codecpar->codec_tag = 0;
    p->vst->time_base = (AVRational){1, 1000};
    p->ast->time_base = (AVRational){1, 1000};
    p->vst->avg_frame_rate = (AVRational){TCM_PROGRAM_FPS, 1};
    return TCM_OK;
}

static int32_t resolve_host(tcm_pub *p, tcm_error *error)
{
    char host[256] = {0};
    int port = -1;
    av_url_split(NULL, 0, NULL, 0, host, sizeof(host), &port, NULL, 0, p->url);
    if (!host[0]) {
        set_error(error, TCM_E_HOST_NOT_FOUND, TCM_STAGE_RESOLVE, 0);
        return TCM_E_HOST_NOT_FOUND;
    }
    struct addrinfo hints = {0};
    struct addrinfo *result = NULL;
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    const int rc = getaddrinfo(host, NULL, &hints, &result);
    if (result) {
        freeaddrinfo(result);
    }
    if (rc != 0) {
        set_error(error, TCM_E_HOST_NOT_FOUND, TCM_STAGE_RESOLVE, rc);
        return TCM_E_HOST_NOT_FOUND;
    }
    return TCM_OK;
}

TCM_API int32_t tcm_pub_connect(tcm_pub *p, tcm_error *error)
{
    set_error(error, TCM_OK, TCM_STAGE_NONE, 0);
    if (!p || p->venc || p->closed) {
        return TCM_E_INVALIDARG;
    }
    if (ensure_runtime() != TCM_OK) {
        set_error(error, TCM_E_RUNTIME, TCM_STAGE_ENCODER, 0);
        return TCM_E_RUNTIME;
    }
    int32_t status = open_encoders(p, error);
    if (status != TCM_OK) {
        return status;
    }
    status = create_output(p, error);
    if (status != TCM_OK) {
        return status;
    }
    if (InterlockedCompareExchange(&p->cancelled, 0, 0)) {
        set_error(error, TCM_E_CANCELLED, TCM_STAGE_RESOLVE, 0);
        return TCM_E_CANCELLED;
    }
    if (p->network) {
        status = resolve_host(p, error);
        if (status != TCM_OK) {
            return status;
        }
    }

    AVDictionary *opts = NULL;
    if (p->network) {
        if (p->rtmp_app) {
            av_dict_set(&opts, "rtmp_app", p->rtmp_app, 0);
        }
        if (p->rtmp_playpath) {
            av_dict_set(&opts, "rtmp_playpath", p->rtmp_playpath, 0);
        }
        if (p->rtmp_tcurl) {
            av_dict_set(&opts, "rtmp_tcurl", p->rtmp_tcurl, 0);
        }
        if (p->secure) {
            /* FFmpeg 8 does not verify certificates by default; Schannel checks the chain and host name. */
            av_dict_set(&opts, "tls_verify", "1", 0);
        }
    }
    begin_operation(p, p->connect_timeout_ms);
    int ret = avio_open2(&p->oc->pb, p->url, AVIO_FLAG_WRITE, &p->oc->interrupt_callback, &opts);
    av_dict_free(&opts);
    if (ret < 0) {
        status = classify(p, ret, TCM_STAGE_CONNECT);
        end_operation(p);
        set_error(error, status, TCM_STAGE_CONNECT, ret);
        return status;
    }
    end_operation(p);

    AVDictionary *mux_opts = NULL;
    av_dict_set(&mux_opts, "flvflags", "no_duration_filesize", 0);
    begin_operation(p, p->write_timeout_ms);
    ret = avformat_write_header(p->oc, &mux_opts);
    av_dict_free(&mux_opts);
    if (ret < 0) {
        status = classify(p, ret, TCM_STAGE_HEADER);
        end_operation(p);
        set_error(error, status, TCM_STAGE_HEADER, ret);
        return status;
    }
    end_operation(p);
    p->header_written = 1;
    return TCM_OK;
}

static int write_packet(tcm_pub *p, AVPacket *pkt, AVStream *st, AVRational tb, tcm_write_stats *stats)
{
    pkt->stream_index = st->index;
    av_packet_rescale_ts(pkt, tb, st->time_base);
    if (stats) {
        if (st == p->vst) {
            stats->video_bytes += pkt->size;
            stats->video_packets++;
        } else {
            stats->audio_packets++;
        }
    }
    return av_interleaved_write_frame(p->oc, pkt);
}

static int drain_video(tcm_pub *p, int flush_bsf, tcm_write_stats *stats)
{
    int ret;
    for (;;) {
        ret = avcodec_receive_packet(p->venc, p->pkt);
        if (ret == AVERROR(EAGAIN)) {
            break;
        }
        if (ret == AVERROR_EOF) {
            if (!flush_bsf) {
                break;
            }
            ret = av_bsf_send_packet(p->bsf, NULL);
            flush_bsf = 0;
        } else if (ret < 0) {
            return ret;
        } else {
            ret = av_bsf_send_packet(p->bsf, p->pkt);
        }
        if (ret < 0) {
            av_packet_unref(p->pkt);
            return ret;
        }
        while ((ret = av_bsf_receive_packet(p->bsf, p->pkt)) >= 0) {
            ret = write_packet(p, p->pkt, p->vst, p->bsf->time_base_out, stats);
            if (ret < 0) {
                return ret;
            }
        }
        if (ret != AVERROR(EAGAIN) && ret != AVERROR_EOF) {
            return ret;
        }
    }
    return 0;
}

static int drain_audio(tcm_pub *p, tcm_write_stats *stats)
{
    int ret;
    while ((ret = avcodec_receive_packet(p->aenc, p->pkt)) >= 0) {
        ret = write_packet(p, p->pkt, p->ast, p->aenc->time_base, stats);
        if (ret < 0) {
            return ret;
        }
    }
    return ret == AVERROR(EAGAIN) || ret == AVERROR_EOF ? 0 : ret;
}

static int send_audio_frames(tcm_pub *p, int final, tcm_write_stats *stats)
{
    while (av_audio_fifo_size(p->fifo) >= p->audio_frame_size || (final && av_audio_fifo_size(p->fifo) > 0)) {
        int ret = av_frame_make_writable(p->aframe);
        if (ret < 0) {
            return ret;
        }
        const int count = FFMIN(av_audio_fifo_size(p->fifo), p->audio_frame_size);
        if (count < p->audio_frame_size) {
            memset(p->aframe->data[0], 0, (size_t)p->audio_frame_size * TCM_CHANNELS * sizeof(int16_t));
        }
        if (av_audio_fifo_read(p->fifo, (void **)p->aframe->data, count) != count) {
            return AVERROR(EIO);
        }
        p->aframe->pts = p->audio_pts;
        p->audio_pts += p->audio_frame_size;
        for (;;) {
            ret = avcodec_send_frame(p->aenc, p->aframe);
            if (ret != AVERROR(EAGAIN)) {
                break;
            }
            ret = drain_audio(p, stats);
            if (ret < 0) {
                return ret;
            }
        }
        if (ret < 0) {
            return ret;
        }
        ret = drain_audio(p, stats);
        if (ret < 0) {
            return ret;
        }
    }
    return 0;
}

TCM_API int32_t tcm_pub_write(tcm_pub *p, const uint8_t *nv12, const int16_t *pcm, int32_t samples,
                              int64_t frame_index, int32_t force_keyframe, tcm_write_stats *stats, tcm_error *error)
{
    set_error(error, TCM_OK, TCM_STAGE_NONE, 0);
    if (stats) {
        memset(stats, 0, sizeof(*stats));
    }
    if (!p || !nv12 || frame_index < 0 || samples < 0 || (samples > 0 && !pcm) || !p->header_written || p->closed) {
        return TCM_E_INVALIDARG;
    }
    if (InterlockedCompareExchange(&p->cancelled, 0, 0)) {
        set_error(error, TCM_E_CANCELLED, TCM_STAGE_WRITE, 0);
        return TCM_E_CANCELLED;
    }
    begin_operation(p, p->write_timeout_ms);

    AVFrame *f = p->vframe;
    f->format = AV_PIX_FMT_NV12;
    f->width = TCM_PROGRAM_WIDTH;
    f->height = TCM_PROGRAM_HEIGHT;
    f->data[0] = (uint8_t *)nv12;
    f->data[1] = (uint8_t *)nv12 + (size_t)TCM_PROGRAM_WIDTH * TCM_PROGRAM_HEIGHT;
    f->linesize[0] = TCM_PROGRAM_WIDTH;
    f->linesize[1] = TCM_PROGRAM_WIDTH;
    f->pts = frame_index;
    f->pict_type = force_keyframe ? AV_PICTURE_TYPE_I : AV_PICTURE_TYPE_NONE;
    f->sample_aspect_ratio = (AVRational){1, 1};
    int ret;
    for (;;) {
        /* The frame is not reference counted, so the encoder copies it. */
        ret = avcodec_send_frame(p->venc, f);
        if (ret != AVERROR(EAGAIN)) {
            break;
        }
        ret = drain_video(p, 0, stats);
        if (ret < 0) {
            break;
        }
    }
    f->data[0] = f->data[1] = NULL;
    int32_t stage = TCM_STAGE_ENCODER;
    if (ret >= 0) {
        stage = TCM_STAGE_WRITE;
        ret = drain_video(p, 0, stats);
    }

    if (ret >= 0 && samples > 0) {
        if (!p->audio_started) {
            p->audio_pts = av_rescale(frame_index, TCM_SAMPLE_RATE, TCM_PROGRAM_FPS);
            p->audio_started = 1;
        }
        const void *planes[1] = {pcm};
        if (av_audio_fifo_write(p->fifo, (void **)planes, samples) != samples) {
            ret = AVERROR(ENOMEM);
        } else {
            ret = send_audio_frames(p, 0, stats);
        }
    }
    if (ret < 0) {
        const int32_t status = stage == TCM_STAGE_ENCODER && !p->timed_out &&
                                       !InterlockedCompareExchange(&p->cancelled, 0, 0)
                                   ? TCM_E_ENCODER_FAILED
                                   : classify(p, ret, TCM_STAGE_WRITE);
        end_operation(p);
        set_error(error, status, stage, ret);
        return status;
    }
    end_operation(p);
    return TCM_OK;
}

TCM_API void tcm_pub_cancel(tcm_pub *p)
{
    if (p) {
        InterlockedExchange(&p->cancelled, 1);
    }
}

TCM_API int32_t tcm_pub_close(tcm_pub *p, int32_t flush, tcm_error *error)
{
    set_error(error, TCM_OK, TCM_STAGE_NONE, 0);
    if (!p) {
        return TCM_E_INVALIDARG;
    }
    if (p->closed) {
        return TCM_OK;
    }
    p->closed = 1;
    int32_t status = TCM_OK;
    int ret = 0;
    if (p->header_written) {
        begin_operation(p, p->write_timeout_ms);
        if (flush && !InterlockedCompareExchange(&p->cancelled, 0, 0)) {
            ret = send_audio_frames(p, 1, NULL);
            if (ret >= 0) {
                ret = avcodec_send_frame(p->aenc, NULL);
            }
            if (ret >= 0) {
                ret = drain_audio(p, NULL);
            }
            if (ret >= 0) {
                ret = avcodec_send_frame(p->venc, NULL);
            }
            if (ret >= 0) {
                ret = drain_video(p, 1, NULL);
            }
            if (ret >= 0) {
                ret = av_write_trailer(p->oc);
            }
            if (ret < 0) {
                status = classify(p, ret, TCM_STAGE_CLOSE);
                set_error(error, status, TCM_STAGE_CLOSE, ret);
            }
        }
        end_operation(p);
    }
    if (p->oc && p->oc->pb) {
        /* Closing sends FCUnpublish/deleteStream; bound it so a dead connection cannot hang Stop. */
        begin_operation(p, p->write_timeout_ms);
        ret = avio_closep(&p->oc->pb);
        end_operation(p);
        if (ret < 0 && status == TCM_OK && flush && !InterlockedCompareExchange(&p->cancelled, 0, 0)) {
            status = classify(p, ret, TCM_STAGE_CLOSE);
            set_error(error, status, TCM_STAGE_CLOSE, ret);
        }
    }
    return status;
}

TCM_API void tcm_pub_free(tcm_pub *p)
{
    if (!p) {
        return;
    }
    if (!p->closed) {
        tcm_pub_cancel(p);
        tcm_pub_close(p, 0, NULL);
    }
    avformat_free_context(p->oc);
    av_bsf_free(&p->bsf);
    avcodec_free_context(&p->venc);
    avcodec_free_context(&p->aenc);
    av_frame_free(&p->vframe);
    av_frame_free(&p->aframe);
    av_packet_free(&p->pkt);
    if (p->fifo) {
        av_audio_fifo_free(p->fifo);
    }
    free(p->url);
    free(p->rtmp_app);
    free(p->rtmp_playpath);
    free(p->rtmp_tcurl);
    free(p);
}
