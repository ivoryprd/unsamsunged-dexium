#pragma once

#include <atomic>
#include <cstdint>
#include <chrono>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include <SDL.h>

#include "audio_player.h"
#include "config.h"
#include "keymap.h"
#include "server.h"
#include "video_decoder.h"
#include "wired.h"

namespace dx {

struct Options {
    uint16_t port = 0;
    bool wireless = true;
    bool usb = false;
    WiredOptions wired;
    int width = 0, height = 0;  // fixed DeX resolution; 0 = follow the window
    int dpi = 0;
    int fps = 0;                // 0 = phone setting
    int bitrate_kbps = 0;       // 0 = phone setting
    int codec_mask = 0;         // 0 = everything we can decode
    bool audio = true;
    int audio_buffer_ms = 40;
    bool hw_decode = true;
    bool fullscreen = false;
    bool vsync = false;
    bool phone_cursor = false;
    bool grab_keyboard = true;
    std::string config_dir;
    std::string pairing_code;   // fixed code (tests)
    std::string accept_token;   // accept this token (tests)
    // Self-test mode: exit 0 after this many frames and a verified input/clipboard round trip.
    int test_frames = 0;
    int test_timeout_s = 30;
};

class App : public MediaSink {
public:
    App(Options opts, std::string self_dir);
    ~App() override;
    int run();

    // MediaSink, called on the media threads
    void on_video_config(uint32_t codec, int width, int height) override;
    void on_video_packet(int flags, uint64_t pts_us, const uint8_t* data, size_t len) override;
    void on_audio_config(uint32_t codec, int rate, int channels, const Bytes& extra) override;
    void on_audio_packet(int flags, uint64_t pts_us, const uint8_t* data, size_t len) override;

private:
    using Clock = std::chrono::steady_clock;

    void handle_server_event(const ServerEvent& e);
    void handle_sdl_event(const SDL_Event& e);
    void handle_key(const SDL_KeyboardEvent& k);
    bool handle_shortcut(SDL_Scancode sc);
    void release_all_input();
    void send_keyboard();
    void send_mouse_move(int x, int y);
    void send_resize_if_needed();
    void periodic();
    void render();
    void draw_waiting_screen(int w, int h);
    void draw_text(const std::string& s, int x, int y, int scale, SDL_Color c);
    int text_width(const std::string& s, int scale) const { return int(s.size()) * 6 * scale - scale; }
    void toast(const std::string& s, int seconds = 4);
    bool map_to_phone(int wx, int wy, int& px, int& py) const;
    void update_title();
    Bytes client_config();
    int default_dpi() const;
    void drawable_size(int& w, int& h) const;
    void request_keyframe();
    uint64_t now_us() const;
    void test_step();

    Options opts_;
    std::string self_dir_;
    std::unique_ptr<Config> config_;
    std::unique_ptr<Server> server_;
    std::unique_ptr<WiredLauncher> wired_;

    SDL_Window* window_ = nullptr;
    SDL_Renderer* renderer_ = nullptr;
    SDL_Texture* texture_ = nullptr;
    int tex_w_ = 0, tex_h_ = 0, tex_fmt_ = -1;
    AVFrame* render_frame_ = nullptr;
    bool have_frame_ = false;
    SDL_Rect video_rect_{};
    Uint32 ev_server_ = 0, ev_frame_ = 0;

    // Server events are queued by server threads and handled on the main thread.
    std::mutex events_mutex_;
    std::deque<ServerEvent> events_;

    // Video (media thread)
    std::mutex video_mutex_;
    VideoDecoder decoder_;
    FrameSlot slot_;
    Bytes video_config_;
    std::atomic<bool> frame_pending_{false};
    std::atomic<uint64_t> frames_decoded_{0}, frames_dropped_{0}, video_bytes_{0}, decode_errors_{0};
    std::atomic<int64_t> last_latency_us_{-1};
    std::string decoder_desc_, codec_name_;
    Clock::time_point last_keyframe_request_{};

    AudioPlayer audio_;

    // Session state (main thread)
    bool connected_ = false;
    SessionInfo session_;
    int display_w_ = 0, display_h_ = 0, display_dpi_ = 0;
    HidKeyboard keyboard_;
    uint16_t consumer_down_ = 0;
    uint32_t buttons_ = 0;
    int last_px_ = 0, last_py_ = 0;
    bool host_down_ = false, host_used_ = false;
    std::vector<SDL_Scancode> swallowed_;
    bool grabbed_ = false, focused_ = true;
    bool fullscreen_ = false;
    Clock::time_point resize_at_{};
    bool resize_pending_ = false;
    std::string last_clip_from_phone_, last_clip_sent_;
    std::string pairing_code_, usb_status_;
    std::string toast_;
    Clock::time_point toast_until_{};
    std::string last_disconnect_;

    // Stats
    Clock::time_point start_ = Clock::now(), last_stats_ = Clock::now(), last_ping_{};
    uint64_t stats_frames_ = 0, stats_bytes_ = 0, ping_id_ = 0;
    double fps_ = 0, mbps_ = 0;
    int64_t rtt_us_ = -1, best_rtt_us_ = INT64_MAX;
    std::atomic<int64_t> clock_offset_us_{0};
    std::atomic<bool> have_offset_{false};

    // Self-test
    int test_stage_ = 0;
    bool quit_ = false;
    int exit_code_ = 0;
};

}  // namespace dx
