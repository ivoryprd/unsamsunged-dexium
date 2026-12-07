#include "video_decoder.h"

#include <cstring>

extern "C" {
#include <libavutil/hwcontext.h>
#include <libavutil/pixdesc.h>
}

#include "protocol.h"

namespace dx {

FrameSlot::FrameSlot() : frame_(av_frame_alloc()) {}
FrameSlot::~FrameSlot() { av_frame_free(&frame_); }

bool FrameSlot::put(AVFrame* frame) {
    std::lock_guard<std::mutex> lock(mutex_);
    bool dropped = fresh_;
    av_frame_unref(frame_);
    av_frame_move_ref(frame_, frame);
    fresh_ = true;
    return dropped;
}

bool FrameSlot::take(AVFrame* out) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!fresh_) return false;
    av_frame_unref(out);
    av_frame_move_ref(out, frame_);
    fresh_ = false;
    return true;
}

namespace {

AVCodecID codec_id(uint32_t codec) {
    if (codec == proto::CODEC_H264) return AV_CODEC_ID_H264;
    if (codec == proto::CODEC_H265) return AV_CODEC_ID_HEVC;
    if (codec == proto::CODEC_AV1) return AV_CODEC_ID_AV1;
    return AV_CODEC_ID_NONE;
}

const AVHWDeviceType kHwTypes[] = {
#ifdef _WIN32
    AV_HWDEVICE_TYPE_D3D11VA, AV_HWDEVICE_TYPE_DXVA2,
#elif defined(__APPLE__)
    AV_HWDEVICE_TYPE_VIDEOTOOLBOX,
#else
    AV_HWDEVICE_TYPE_VAAPI, AV_HWDEVICE_TYPE_VDPAU, AV_HWDEVICE_TYPE_CUDA,
#endif
};

}  // namespace

int supported_video_codecs() {
    int mask = 0;
    if (avcodec_find_decoder(AV_CODEC_ID_H264)) mask |= proto::VCODEC_MASK_H264;
    if (avcodec_find_decoder(AV_CODEC_ID_HEVC)) mask |= proto::VCODEC_MASK_H265;
    if (avcodec_find_decoder(AV_CODEC_ID_AV1)) mask |= proto::VCODEC_MASK_AV1;
    return mask;
}

enum AVPixelFormat VideoDecoder::get_format(AVCodecContext* ctx, const enum AVPixelFormat* fmts) {
    auto* self = static_cast<VideoDecoder*>(ctx->opaque);
    for (const enum AVPixelFormat* p = fmts; *p != AV_PIX_FMT_NONE; p++)
        if (*p == self->hw_format_) return *p;
    // Hardware format not offered (e.g. unsupported profile): take the first software format.
    for (const enum AVPixelFormat* p = fmts; *p != AV_PIX_FMT_NONE; p++) {
        const AVPixFmtDescriptor* d = av_pix_fmt_desc_get(*p);
        if (d && !(d->flags & AV_PIX_FMT_FLAG_HWACCEL)) return *p;
    }
    return AV_PIX_FMT_NONE;
}

bool VideoDecoder::open(uint32_t codec, bool allow_hw, std::string& error) {
    close();
    hw_errors_ = 0;
    if (allow_hw && open_internal(codec, true, error)) return true;
    close();
    return open_internal(codec, false, error);
}

bool VideoDecoder::open_internal(uint32_t codec, bool hw, std::string& error) {
    AVCodecID id = codec_id(codec);
    const AVCodec* dec = id == AV_CODEC_ID_NONE ? nullptr : avcodec_find_decoder(id);
    if (!dec) {
        error = "no decoder for this video codec";
        return false;
    }
    // Prefer libdav1d for AV1 software decoding when present: it's much faster than the native decoder.
    if (id == AV_CODEC_ID_AV1 && !hw) {
        if (const AVCodec* d = avcodec_find_decoder_by_name("libdav1d")) dec = d;
    }
    ctx_ = avcodec_alloc_context3(dec);
    ctx_->opaque = this;
    ctx_->flags |= AV_CODEC_FLAG_LOW_DELAY;
    ctx_->flags2 |= AV_CODEC_FLAG2_FAST;
    hw_format_ = AV_PIX_FMT_NONE;
    description_.clear();

    if (hw) {
        for (AVHWDeviceType type : kHwTypes) {
            for (int i = 0;; i++) {
                const AVCodecHWConfig* cfg = avcodec_get_hw_config(dec, i);
                if (!cfg) break;
                if (cfg->device_type == type && (cfg->methods & AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX)) {
                    if (av_hwdevice_ctx_create(&hw_device_, type, nullptr, nullptr, 0) == 0) {
                        hw_format_ = cfg->pix_fmt;
                        description_ = std::string(dec->name) + " (" + av_hwdevice_get_type_name(type) + ")";
                    }
                    break;
                }
            }
            if (hw_device_) break;
        }
        if (!hw_device_) {
            error = "no hardware decoder";
            return false;
        }
        ctx_->hw_device_ctx = av_buffer_ref(hw_device_);
        ctx_->get_format = get_format;
    } else {
        // Slice threads only: frame threading would add a frame of latency per thread.
        ctx_->thread_type = FF_THREAD_SLICE;
        ctx_->thread_count = 0;
        description_ = std::string(dec->name) + " (software)";
    }

    if (avcodec_open2(ctx_, dec, nullptr) < 0) {
        error = "cannot open video decoder";
        return false;
    }
    packet_ = av_packet_alloc();
    frame_ = av_frame_alloc();
    sw_frame_ = av_frame_alloc();
    codec_ = codec;
    hw_ = hw;
    return true;
}

void VideoDecoder::close() {
    if (ctx_) avcodec_free_context(&ctx_);
    av_buffer_unref(&hw_device_);
    av_packet_free(&packet_);
    av_frame_free(&frame_);
    av_frame_free(&sw_frame_);
}

bool VideoDecoder::decode(const uint8_t* data, size_t len, int64_t pts, bool key, const std::function<void(AVFrame*)>& on_frame) {
    if (!ctx_) return false;
    av_packet_unref(packet_);
    if (av_new_packet(packet_, int(len)) < 0) return false;
    std::memcpy(packet_->data, data, len);
    packet_->pts = pts;
    if (key) packet_->flags |= AV_PKT_FLAG_KEY;

    int ret = avcodec_send_packet(ctx_, packet_);
    if (ret < 0 && ret != AVERROR(EAGAIN)) {
        if (hw_ && ++hw_errors_ >= 3) {
            // The hardware decoder keeps failing on this stream: fall back to software.
            std::string err;
            uint32_t c = codec_;
            close();
            open_internal(c, false, err);
        }
        return false;
    }
    bool ok = true;
    for (;;) {
        ret = avcodec_receive_frame(ctx_, frame_);
        if (ret == AVERROR(EAGAIN) || ret == AVERROR_EOF) break;
        if (ret < 0) {
            ok = false;
            break;
        }
        hw_errors_ = 0;
        if (frame_->format == hw_format_ && hw_format_ != AV_PIX_FMT_NONE) {
            av_frame_unref(sw_frame_);
            if (av_hwframe_transfer_data(sw_frame_, frame_, 0) < 0) {
                ok = false;
                av_frame_unref(frame_);
                break;
            }
            av_frame_copy_props(sw_frame_, frame_);
            av_frame_unref(frame_);
            on_frame(sw_frame_);
        } else {
            on_frame(frame_);
        }
        av_frame_unref(frame_);
        av_frame_unref(sw_frame_);
    }
    return ok;
}

}  // namespace dx
