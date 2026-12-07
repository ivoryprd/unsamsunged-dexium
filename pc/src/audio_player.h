// Audio playback: Opus/AAC decoding with FFmpeg (or raw PCM), played through an SDL audio queue
// kept short so audio stays in step with the picture.
#pragma once

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

#include <SDL.h>

extern "C" {
#include <libavcodec/avcodec.h>
}

#include "crypto.h"

namespace dx {

class AudioPlayer {
public:
    explicit AudioPlayer(int target_ms = 40) : target_ms_(target_ms) {}
    ~AudioPlayer() { close(); }

    bool open(uint32_t codec, int rate, int channels, const Bytes& extra, std::string& error);
    void close();
    void play(const uint8_t* data, size_t len);
    void set_muted(bool muted) { muted_ = muted; }
    bool muted() const { return muted_; }
    int buffered_ms() const;
    uint64_t dropped_ms() const { return dropped_ms_; }
    uint64_t packets() const { return packets_; }

private:
    void queue(const float* samples, size_t frames);

    std::mutex mutex_;
    AVCodecContext* ctx_ = nullptr;
    AVPacket* packet_ = nullptr;
    AVFrame* frame_ = nullptr;
    SDL_AudioDeviceID device_ = 0;
    uint32_t codec_ = 0;
    int rate_ = 48000, channels_ = 2, target_ms_;
    bool started_ = false;
    std::atomic<bool> muted_{false};
    std::atomic<uint64_t> dropped_ms_{0}, packets_{0};
    std::vector<float> buf_;
};

}  // namespace dx
