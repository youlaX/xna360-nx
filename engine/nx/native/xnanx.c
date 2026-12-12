/* xnanx: the native half of the game-free NRO's on-device preparation (XnaNx.dll calls it through P/Invoke as
 * library "xnanx"; on the Switch, mono-nx's dl_shim table resolves it, see build_nro.py).
 *
 *   xnanx_xma_decode   one XACT XMA entry (as a RIFF WAVE in memory) -> interleaved float samples   (FFmpeg)
 *   xnanx_wmv_to_ogv   the trailer: WMV (WMV3 + WMA2 in ASF) -> Ogg Theora + Vorbis, for FNA's VideoPlayer
 *   xnanx_console_*    a text screen for the preparation (libnx console; stdout on the desktop)
 *   xnanx_relaunch     on the Switch: ask hbloader to start this NRO again once it exits
 *
 * Builds for the Switch (devkitA64, devkitPro's switch-ffmpeg, libtheora, libvorbis, libogg) and for desktop Linux
 * (the system's FFmpeg 6 and Xiph libraries), so the whole preparation can be tested on a PC.
 */
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/opt.h>
#include <ogg/ogg.h>
#include <theora/theoraenc.h>
#include <vorbis/vorbisenc.h>

#ifdef __SWITCH__
#include <switch.h>
static PrintConsole *g_console;
#endif

#define EXPORT __attribute__((visibility("default")))

/* ------------------------------------------------------------------ console */
EXPORT void xnanx_console_init(void)
{
#ifdef __SWITCH__
    if (!g_console)
        g_console = consoleInit(NULL);
#endif
}

EXPORT void xnanx_console_print(const char *text)
{
#ifdef __SWITCH__
    if (g_console) {
        printf("%s", text);
        consoleUpdate(NULL);
        return;
    }
#endif
    fputs(text, stdout);
    fflush(stdout);
}

/* Returns 1 while the + button is not pressed (or always 1 on the desktop): lets the screen wait for a press. */
EXPORT int xnanx_console_wait_plus(void)
{
#ifdef __SWITCH__
    static PadState pad;
    static int ready;
    if (!ready) {
        padConfigureInput(1, HidNpadStyleSet_NpadStandard);
        padInitializeDefault(&pad);
        ready = 1;
    }
    if (!appletMainLoop())
        return 0;
    padUpdate(&pad);
    consoleUpdate(NULL);
    return !(padGetButtonsDown(&pad) & HidNpadButton_Plus);
#else
    return 0;
#endif
}

EXPORT void xnanx_console_exit(void)
{
#ifdef __SWITCH__
    if (g_console) {
        consoleExit(NULL);
        g_console = NULL;
    }
#endif
}

/* hbloader starts `path` (this NRO) again after this process exits. 1 if a relaunch is set up. */
EXPORT int xnanx_relaunch(const char *path)
{
#ifdef __SWITCH__
    if (!envHasNextLoad())
        return 0;
    char argv[1024];
    snprintf(argv, sizeof argv, "\"%s\"", path);
    return R_SUCCEEDED(envSetNextLoad(path, argv)) ? 1 : 0;
#else
    (void)path;
    return 0;
#endif
}

/* ------------------------------------------------------------------ memory input for libavformat */
struct membuf { const uint8_t *data; int64_t size, pos; };

static int mem_read(void *opaque, uint8_t *buf, int n)
{
    struct membuf *m = opaque;
    int64_t left = m->size - m->pos;
    if (left <= 0)
        return AVERROR_EOF;
    if (n > left)
        n = (int)left;
    memcpy(buf, m->data + m->pos, n);
    m->pos += n;
    return n;
}

static int64_t mem_seek(void *opaque, int64_t off, int whence)
{
    struct membuf *m = opaque;
    if (whence == AVSEEK_SIZE)
        return m->size;
    int64_t p = whence == SEEK_SET ? off : whence == SEEK_CUR ? m->pos + off : m->size + off;
    if (p < 0 || p > m->size)
        return -1;
    m->pos = p;
    return p;
}

/* Decodes one XMA entry, given as a complete RIFF WAVE (format 0x166, as xwb_to_adpcm.py builds it), into
 * `out` (max_frames * channels interleaved floats). Returns the frames written, or a negative error. */
EXPORT int xnanx_xma_decode(const uint8_t *wav, int len, float *out, int max_frames, int channels)
{
    struct membuf m = { wav, len, 0 };
    int ret = -1, frames = 0;
    AVFormatContext *fmt = avformat_alloc_context();
    uint8_t *iobuf = av_malloc(65536);
    AVIOContext *io = avio_alloc_context(iobuf, 65536, 0, &m, mem_read, NULL, mem_seek);
    AVCodecContext *dec = NULL;
    AVPacket *pkt = av_packet_alloc();
    AVFrame *frame = av_frame_alloc();
    if (!fmt || !io || !pkt || !frame)
        goto done;
    fmt->pb = io;
    if (avformat_open_input(&fmt, NULL, av_find_input_format("wav"), NULL) < 0) { ret = -2; goto done; }
    if (avformat_find_stream_info(fmt, NULL) < 0) { ret = -3; goto done; }
    AVStream *st = fmt->streams[0];
    const AVCodec *codec = avcodec_find_decoder(st->codecpar->codec_id);
    if (!codec) { ret = -4; goto done; }
    dec = avcodec_alloc_context3(codec);
    avcodec_parameters_to_context(dec, st->codecpar);
    if (avcodec_open2(dec, codec, NULL) < 0) { ret = -5; goto done; }
    for (int eof = 0; !eof;) {
        int r = av_read_frame(fmt, pkt);
        if (r < 0) {
            eof = 1;
            avcodec_send_packet(dec, NULL);
        } else {
            avcodec_send_packet(dec, pkt);
            av_packet_unref(pkt);
        }
        while (avcodec_receive_frame(dec, frame) == 0) {
            int ch = frame->ch_layout.nb_channels;
            for (int i = 0; i < frame->nb_samples && frames < max_frames; i++, frames++)
                for (int c = 0; c < channels; c++) {
                    float v = 0;
                    if (c < ch) {
                        if (frame->format == AV_SAMPLE_FMT_FLTP)
                            v = ((const float *)frame->extended_data[c])[i];
                        else if (frame->format == AV_SAMPLE_FMT_FLT)
                            v = ((const float *)frame->extended_data[0])[i * ch + c];
                        else if (frame->format == AV_SAMPLE_FMT_S16P)
                            v = ((const int16_t *)frame->extended_data[c])[i] / 32768.0f;
                    }
                    out[frames * channels + c] = v;
                }
            av_frame_unref(frame);
        }
    }
    ret = frames;
done:
    av_frame_free(&frame);
    av_packet_free(&pkt);
    avcodec_free_context(&dec);
    if (fmt)
        avformat_close_input(&fmt);
    if (io) {
        av_freep(&io->buffer);
        avio_context_free(&io);
    }
    return ret;
}

/* ------------------------------------------------------------------ WMV -> Ogg Theora + Vorbis */
struct oggout {
    FILE *f;
    ogg_stream_state vs, as;
    struct held { unsigned char *data; long header_len, body_len; ogg_int64_t granule; } vh, ah;
    int vp_ready, ap_ready;
    th_enc_ctx *th;
    vorbis_dsp_state vd;
    vorbis_block vb;
    vorbis_info vi;
    int audio;
};

static void write_page(FILE *f, const ogg_page *p)
{
    fwrite(p->header, 1, p->header_len, f);
    fwrite(p->body, 1, p->body_len, f);
}

/* A page held back for interleaving is copied: libogg reuses the memory a page points to on the next call. */
static int hold(ogg_stream_state *s, struct held *h, int final)
{
    ogg_page pg;
    if ((final ? ogg_stream_flush(s, &pg) : ogg_stream_pageout(s, &pg)) <= 0)
        return 0;
    h->data = malloc(pg.header_len + pg.body_len);
    memcpy(h->data, pg.header, pg.header_len);
    memcpy(h->data + pg.header_len, pg.body, pg.body_len);
    h->header_len = pg.header_len;
    h->body_len = pg.body_len;
    h->granule = ogg_page_granulepos(&pg);
    return 1;
}

static void emit(FILE *f, struct held *h)
{
    fwrite(h->data, 1, h->header_len + h->body_len, f);
    free(h->data);
    h->data = NULL;
}

/* Writes pages of both streams in time order (the interleaving of libtheora's encoder_example). */
static void flush_pages(struct oggout *o, int final)
{
    for (;;) {
        if (!o->vp_ready)
            o->vp_ready = hold(&o->vs, &o->vh, final);
        if (o->audio && !o->ap_ready)
            o->ap_ready = hold(&o->as, &o->ah, final);
        if (!o->vp_ready && !o->ap_ready)
            return;
        if (!final && ((o->audio && !o->ap_ready) || !o->vp_ready))
            return;                     /* wait until both have a page, to keep them ordered */
        double vt = o->vp_ready ? th_granule_time(o->th, o->vh.granule) : 1e30;
        double at = o->ap_ready ? vorbis_granule_time(&o->vd, o->ah.granule) : 1e30;
        if (o->vp_ready && (vt <= at || !o->ap_ready)) {
            emit(o->f, &o->vh);
            o->vp_ready = 0;
        } else {
            emit(o->f, &o->ah);
            o->ap_ready = 0;
        }
    }
}

static void vorbis_drain(struct oggout *o)
{
    ogg_packet op;
    while (vorbis_analysis_blockout(&o->vd, &o->vb) == 1) {
        vorbis_analysis(&o->vb, NULL);
        vorbis_bitrate_addblock(&o->vb);
        while (vorbis_bitrate_flushpacket(&o->vd, &op))
            ogg_stream_packetin(&o->as, &op);
    }
}

/* Converts the trailer. Returns 0, or a negative error. Video quality 44/63 and Vorbis q0.4, as
 * `ffmpeg -c:v libtheora -q:v 7 -c:a libvorbis -q:a 4` (wmv_to_ogv.py). */
EXPORT int xnanx_wmv_to_ogv(const char *src, const char *dst)
{
    AVFormatContext *in = NULL;
    AVCodecContext *vdec = NULL, *adec = NULL;
    AVPacket *pkt = av_packet_alloc();
    AVFrame *frame = av_frame_alloc();
    struct oggout o;
    memset(&o, 0, sizeof o);
    int ret = -1, vi = -1, ai = -1;
    /* "file:" so that a device path (sdmc:/...) is not taken for a protocol name */
    char url[1100];
    snprintf(url, sizeof url, "file:%s", src);
    if (avformat_open_input(&in, url, NULL, NULL) < 0)
        return -2;
    if (avformat_find_stream_info(in, NULL) < 0) { ret = -3; goto done; }
    for (unsigned i = 0; i < in->nb_streams; i++) {
        enum AVMediaType t = in->streams[i]->codecpar->codec_type;
        if (t == AVMEDIA_TYPE_VIDEO && vi < 0) vi = (int)i;
        if (t == AVMEDIA_TYPE_AUDIO && ai < 0) ai = (int)i;
    }
    if (vi < 0) { ret = -4; goto done; }
    AVCodecParameters *vp = in->streams[vi]->codecpar;
    const AVCodec *vc = avcodec_find_decoder(vp->codec_id);
    vdec = avcodec_alloc_context3(vc);
    avcodec_parameters_to_context(vdec, vp);
    if (!vc || avcodec_open2(vdec, vc, NULL) < 0) { ret = -5; goto done; }
    if (ai >= 0) {
        AVCodecParameters *ap = in->streams[ai]->codecpar;
        const AVCodec *ac = avcodec_find_decoder(ap->codec_id);
        if (ac) {
            adec = avcodec_alloc_context3(ac);
            avcodec_parameters_to_context(adec, ap);
            if (avcodec_open2(adec, ac, NULL) < 0)
                avcodec_free_context(&adec);
        }
    }
    o.f = fopen(dst, "wb");
    if (!o.f) { ret = -6; goto done; }

    /* Theora */
    int w = vdec->width, h = vdec->height;
    AVRational fr = in->streams[vi]->avg_frame_rate.num ? in->streams[vi]->avg_frame_rate : in->streams[vi]->r_frame_rate;
    if (!fr.num) fr = (AVRational){ 30000, 1001 };
    th_info ti;
    th_info_init(&ti);
    ti.frame_width = (w + 15) & ~15;
    ti.frame_height = (h + 15) & ~15;
    ti.pic_width = w;
    ti.pic_height = h;
    ti.pic_x = ti.pic_y = 0;
    ti.fps_numerator = fr.num;
    ti.fps_denominator = fr.den;
    ti.aspect_numerator = ti.aspect_denominator = 1;
    ti.colorspace = TH_CS_UNSPECIFIED;
    ti.pixel_fmt = TH_PF_420;
    ti.target_bitrate = 0;
    ti.quality = 44;
    o.th = th_encode_alloc(&ti);
    th_info_clear(&ti);
    if (!o.th) { ret = -7; goto done; }
    ogg_stream_init(&o.vs, 1);
    th_comment tc;
    th_comment_init(&tc);
    ogg_packet op;
    while (th_encode_flushheader(o.th, &tc, &op) > 0) {
        ogg_stream_packetin(&o.vs, &op);
        if (op.b_o_s) {                 /* the first header gets a page of its own */
            ogg_page pg;
            while (ogg_stream_flush(&o.vs, &pg) > 0)
                write_page(o.f, &pg);
        }
    }
    th_comment_clear(&tc);

    /* Vorbis */
    int arate = adec ? adec->sample_rate : 0, ach = adec ? adec->ch_layout.nb_channels : 0;
    if (adec && ach > 0) {
        vorbis_info_init(&o.vi);
        if (vorbis_encode_init_vbr(&o.vi, ach, arate, 0.4f) == 0) {
            vorbis_comment vc2;
            vorbis_comment_init(&vc2);
            vorbis_analysis_init(&o.vd, &o.vi);
            vorbis_block_init(&o.vd, &o.vb);
            ogg_stream_init(&o.as, 2);
            ogg_packet h1, h2, h3;
            vorbis_analysis_headerout(&o.vd, &vc2, &h1, &h2, &h3);
            ogg_stream_packetin(&o.as, &h1);
            ogg_page pg;
            while (ogg_stream_flush(&o.as, &pg) > 0)
                write_page(o.f, &pg);
            ogg_stream_packetin(&o.as, &h2);
            ogg_stream_packetin(&o.as, &h3);
            vorbis_comment_clear(&vc2);
            o.audio = 1;
        }
    }
    /* the remaining headers of both streams finish before any data page */
    {
        ogg_page pg;
        while (ogg_stream_flush(&o.vs, &pg) > 0)
            write_page(o.f, &pg);
        if (o.audio)
            while (ogg_stream_flush(&o.as, &pg) > 0)
                write_page(o.f, &pg);
    }

    /* frame buffer for Theora (padded to 16) */
    int fw = (w + 15) & ~15, fh = (h + 15) & ~15;
    unsigned char *planes = calloc((size_t)fw * fh * 3 / 2, 1);
    th_ycbcr_buffer yuv;
    yuv[0] = (th_img_plane){ fw, fh, fw, planes };
    yuv[1] = (th_img_plane){ fw / 2, fh / 2, fw / 2, planes + fw * fh };
    yuv[2] = (th_img_plane){ fw / 2, fh / 2, fw / 2, planes + fw * fh + (fw / 2) * (fh / 2) };
    memset(planes + fw * fh, 128, (size_t)fw * fh / 2);
    int64_t frames_out = 0, have_frame = 0;
    AVRational vtb = in->streams[vi]->time_base;

    #define ENCODE_FRAME(last) do { \
        th_encode_ycbcr_in(o.th, yuv); \
        while (th_encode_packetout(o.th, (last), &op) > 0) ogg_stream_packetin(&o.vs, &op); \
        frames_out++; flush_pages(&o, 0); \
    } while (0)

    for (int eof = 0; !eof;) {
        int r = av_read_frame(in, pkt);
        AVCodecContext *d = NULL;
        if (r < 0) {
            eof = 1;
        } else if (pkt->stream_index == vi) {
            d = vdec;
        } else if (pkt->stream_index == ai && o.audio) {
            d = adec;
        }
        AVCodecContext *targets[2] = { vdec, o.audio ? adec : NULL };
        for (int k = 0; k < 2; k++) {
            AVCodecContext *c = targets[k];
            if (!c)
                continue;
            if (eof)
                avcodec_send_packet(c, NULL);
            else if (c == d)
                avcodec_send_packet(c, pkt);
            else
                continue;
            while (avcodec_receive_frame(c, frame) == 0) {
                if (c == vdec) {
                    if (frame->format != AV_PIX_FMT_YUV420P) { av_frame_unref(frame); ret = -8; goto close; }
                    for (int y = 0; y < h; y++)
                        memcpy(yuv[0].data + y * fw, frame->data[0] + y * frame->linesize[0], w);
                    for (int y = 0; y < h / 2; y++) {
                        memcpy(yuv[1].data + y * (fw / 2), frame->data[1] + y * frame->linesize[1], w / 2);
                        memcpy(yuv[2].data + y * (fw / 2), frame->data[2] + y * frame->linesize[2], w / 2);
                    }
                    /* keep the stream at a constant rate: repeat or drop by timestamp */
                    int64_t pts = frame->best_effort_timestamp;
                    int64_t target = pts == AV_NOPTS_VALUE ? frames_out
                        : av_rescale_q(pts, vtb, av_inv_q(fr));
                    if (!have_frame) target = frames_out;
                    have_frame = 1;
                    if (target < frames_out) { av_frame_unref(frame); continue; }
                    while (frames_out < target)
                        ENCODE_FRAME(0);
                    ENCODE_FRAME(0);
                } else {
                    float **buf = vorbis_analysis_buffer(&o.vd, frame->nb_samples);
                    for (int c2 = 0; c2 < ach; c2++)
                        for (int i = 0; i < frame->nb_samples; i++) {
                            float v = 0;
                            if (frame->format == AV_SAMPLE_FMT_FLTP)
                                v = ((const float *)frame->extended_data[c2])[i];
                            else if (frame->format == AV_SAMPLE_FMT_FLT)
                                v = ((const float *)frame->extended_data[0])[i * ach + c2];
                            else if (frame->format == AV_SAMPLE_FMT_S16P)
                                v = ((const int16_t *)frame->extended_data[c2])[i] / 32768.0f;
                            else if (frame->format == AV_SAMPLE_FMT_S16)
                                v = ((const int16_t *)frame->extended_data[0])[i * ach + c2] / 32768.0f;
                            buf[c2][i] = v;
                        }
                    vorbis_analysis_wrote(&o.vd, frame->nb_samples);
                    vorbis_drain(&o);
                    flush_pages(&o, 0);
                }
                av_frame_unref(frame);
            }
        }
        if (!eof)
            av_packet_unref(pkt);
    }
    /* last video packet flagged, audio end of stream, then everything out */
    if (have_frame)
        ENCODE_FRAME(1);
    if (o.audio) {
        vorbis_analysis_wrote(&o.vd, 0);
        vorbis_drain(&o);
    }
    flush_pages(&o, 1);
    ret = 0;
close:
    free(planes);
done:
    if (o.f)
        fclose(o.f);
    if (o.th)
        th_encode_free(o.th);
    if (o.audio) {
        ogg_stream_clear(&o.as);
        vorbis_block_clear(&o.vb);
        vorbis_dsp_clear(&o.vd);
        vorbis_info_clear(&o.vi);
    }
    if (o.vs.body_data)
        ogg_stream_clear(&o.vs);
    av_frame_free(&frame);
    av_packet_free(&pkt);
    avcodec_free_context(&vdec);
    avcodec_free_context(&adec);
    if (in)
        avformat_close_input(&in);
    return ret;
}

/* ------------------------------------------------------------------ files (newlib/libnx or glibc)
 * .NET's directory APIs assert on device paths (sdmc:/...) in the Switch runtime; these take any path. */
#include <dirent.h>
#include <sys/stat.h>
#include <unistd.h>

/* "name\t0|1\n" per entry (1 = folder), into out. Returns the length, the length needed, or -1. */
EXPORT int xnanx_list_dir(const char *path, char *out, int outlen)
{
    DIR *d = opendir(path);
    if (!d)
        return -1;
    int n = 0;
    struct dirent *e;
    char full[1024];
    while ((e = readdir(d))) {
        if (!strcmp(e->d_name, ".") || !strcmp(e->d_name, ".."))
            continue;
        snprintf(full, sizeof full, "%s%s%s", path, path[strlen(path) - 1] == '/' ? "" : "/", e->d_name);
        struct stat st;
        int dir = stat(full, &st) == 0 && S_ISDIR(st.st_mode);
        int len = snprintf(NULL, 0, "%s\t%d\n", e->d_name, dir);
        if (n + len < outlen)
            snprintf(out + n, outlen - n, "%s\t%d\n", e->d_name, dir);
        n += len;
    }
    closedir(d);
    if (n < outlen)
        out[n] = 0;
    return n < outlen ? n : n + 1;
}

/* 0: nothing there, 1: a file, 2: a folder */
EXPORT int xnanx_exists(const char *path)
{
    struct stat st;
    if (stat(path, &st) != 0)
        return 0;
    return S_ISDIR(st.st_mode) ? 2 : 1;
}

EXPORT int xnanx_remove(const char *path)
{
    struct stat st;
    if (stat(path, &st) == 0 && S_ISDIR(st.st_mode))
        return rmdir(path);
    return unlink(path);
}
