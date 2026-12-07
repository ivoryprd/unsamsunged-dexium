// Low-latency video decoding with FFmpeg: hardware (D3D11VA/DXVA2, VideoToolbox, VAAPI) when
// available, software otherwise. Decoded frames go to a single "latest frame" slot: if the
// renderer falls behind, older frames are dropped instead of queuing up latency.
#pragma once

#include <atomic>
#include <cstdint>
#include <functional>
#include <mutex>
#include <string>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavutil/frame.h>
}

namespace dx {

class FrameSlot {
public:
    FrameSlot();
    ~FrameSlot();
    // Moves `frame` into the slot, replacing (dropping) any frame not yet taken. Returns true if one was dropped.
    bool put(AVFrame* frame);
    // Moves the latest frame into `out` if there is a new one.
    bool take(AVFrame* out);

private:
    std::mutex mutex_;
    AVFrame* frame_;
    bool fresh_ = false;
};

class VideoDecoder {
public:
    ~VideoDecoder() { close(); }
    // codec is a protocol fourcc (h264/h265/av01). Returns false with `error` set on failure.
    bool open(uint32_t codec, bool allow_hw, std::string& error);
    void close();
    // Decodes one access unit; calls on_frame for each output frame (software format: NV12/YUV420P).
    // Returns false on a decode error (caller may request a keyframe).
    bool decode(const uint8_t* data, size_t len, int64_t pts, bool key, const std::function<void(AVFrame*)>& on_frame);
    bool is_open() const { return ctx_ != nullptr; }
    const std::string& description() const { return description_; }

private:
    bool open_internal(uint32_t codec, bool hw, std::string& error);
    static enum AVPixelFormat get_format(AVCodecContext* ctx, const enum AVPixelFormat* fmts);

    AVCodecContext* ctx_ = nullptr;
    AVBufferRef* hw_device_ = nullptr;
    AVPacket* packet_ = nullptr;
    AVFrame* frame_ = nullptr;
    AVFrame* sw_frame_ = nullptr;
    enum AVPixelFormat hw_format_ = AV_PIX_FMT_NONE;
    uint32_t codec_ = 0;
    bool hw_ = false;
    int hw_errors_ = 0;
    std::string description_;
};

// Which of the protocol's video codecs this FFmpeg build can decode (VCODEC_MASK_* bits).
int supported_video_codecs();

}  // namespace dx
