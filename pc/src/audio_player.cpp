#include "audio_player.h"

#include <cstring>

#include "protocol.h"

namespace dx {

bool AudioPlayer::open(uint32_t codec, int rate, int channels, const Bytes& extra, std::string& error) {
    close();
    std::lock_guard<std::mutex> lock(mutex_);
    if (channels < 1 || channels > 8 || rate < 8000 || rate > 192000) {
        error = "bad audio format";
        return false;
    }
    rate_ = rate;
    channels_ = channels;
    codec_ = codec;
    if (codec != proto::CODEC_RAW) {
        AVCodecID id = codec == proto::CODEC_OPUS ? AV_CODEC_ID_OPUS : codec == proto::CODEC_AAC ? AV_CODEC_ID_AAC : AV_CODEC_ID_NONE;
        const AVCodec* dec = id == AV_CODEC_ID_NONE ? nullptr : avcodec_find_decoder(id);
        if (!dec) {
            error = "no decoder for this audio codec";
            return false;
        }
        ctx_ = avcodec_alloc_context3(dec);
        ctx_->sample_rate = rate;
        av_channel_layout_default(&ctx_->ch_layout, channels);
        ctx_->request_sample_fmt = AV_SAMPLE_FMT_FLT;
        if (!extra.empty()) {
            ctx_->extradata = static_cast<uint8_t*>(av_mallocz(extra.size() + AV_INPUT_BUFFER_PADDING_SIZE));
            std::memcpy(ctx_->extradata, extra.data(), extra.size());
            ctx_->extradata_size = int(extra.size());
        }
        if (avcodec_open2(ctx_, dec, nullptr) < 0) {
            avcodec_free_context(&ctx_);
            error = "cannot open audio decoder";
            return false;
        }
        packet_ = av_packet_alloc();
        frame_ = av_frame_alloc();
    }

    SDL_AudioSpec want{}, have{};
    want.freq = rate;
    want.format = AUDIO_F32SYS;
    want.channels = Uint8(channels);
    want.samples = 256;
    device_ = SDL_OpenAudioDevice(nullptr, 0, &want, &have, 0);
    if (!device_) {
        error = std::string("cannot open audio output: ") + SDL_GetError();
        return false;
    }
    started_ = false;
    return true;
}

void AudioPlayer::close() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (device_) SDL_CloseAudioDevice(device_);
    device_ = 0;
    if (ctx_) avcodec_free_context(&ctx_);
    av_packet_free(&packet_);
    av_frame_free(&frame_);
}

int AudioPlayer::buffered_ms() const {
    if (!device_) return 0;
    return int(uint64_t(SDL_GetQueuedAudioSize(device_)) * 1000 / (uint64_t(rate_) * channels_ * sizeof(float)));
}

void AudioPlayer::queue(const float* samples, size_t frames) {
    int ms = int(frames * 1000 / size_t(rate_));
    int buffered = buffered_ms();
    // Keep latency bounded: if the queue has grown well past the target (network burst, clock
    // drift), drop this packet instead of letting the delay accumulate.
    if (buffered > target_ms_ * 2 + 20) {
        dropped_ms_ += uint64_t(ms);
        return;
    }
    if (muted_) {
        buf_.assign(frames * size_t(channels_), 0.f);
        samples = buf_.data();
    }
    SDL_QueueAudio(device_, samples, Uint32(frames * size_t(channels_) * sizeof(float)));
    if (!started_ && buffered + ms >= target_ms_ / 2) {
        SDL_PauseAudioDevice(device_, 0);
        started_ = true;
    }
}

void AudioPlayer::play(const uint8_t* data, size_t len) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!device_) return;
    packets_++;
    if (codec_ == proto::CODEC_RAW) {
        size_t frames = len / (2 * size_t(channels_));
        std::vector<float> pcm(frames * size_t(channels_));
        for (size_t i = 0; i < pcm.size(); i++) {
            int16_t s = int16_t(uint16_t(data[2 * i]) | uint16_t(data[2 * i + 1]) << 8);  // little-endian PCM
            pcm[i] = float(s) / 32768.f;
        }
        queue(pcm.data(), frames);
        return;
    }
    av_packet_unref(packet_);
    if (av_new_packet(packet_, int(len)) < 0) return;
    std::memcpy(packet_->data, data, len);
    if (avcodec_send_packet(ctx_, packet_) < 0) return;
    while (avcodec_receive_frame(ctx_, frame_) == 0) {
        size_t frames = size_t(frame_->nb_samples);
        int ch = frame_->ch_layout.nb_channels;
        std::vector<float> out(frames * size_t(channels_), 0.f);
        auto fmt = AVSampleFormat(frame_->format);
        for (size_t i = 0; i < frames; i++) {
            for (int c = 0; c < channels_ && c < ch; c++) {
                float v = 0;
                switch (fmt) {
                    case AV_SAMPLE_FMT_FLTP: v = reinterpret_cast<float*>(frame_->extended_data[c])[i]; break;
                    case AV_SAMPLE_FMT_FLT: v = reinterpret_cast<float*>(frame_->extended_data[0])[i * size_t(ch) + size_t(c)]; break;
                    case AV_SAMPLE_FMT_S16P: v = reinterpret_cast<int16_t*>(frame_->extended_data[c])[i] / 32768.f; break;
                    case AV_SAMPLE_FMT_S16: v = reinterpret_cast<int16_t*>(frame_->extended_data[0])[i * size_t(ch) + size_t(c)] / 32768.f; break;
                    default: break;
                }
                out[i * size_t(channels_) + size_t(c)] = v;
            }
        }
        queue(out.data(), frames);
        av_frame_unref(frame_);
    }
}

}  // namespace dx
