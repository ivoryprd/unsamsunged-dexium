#include "app.h"

#include <algorithm>
#include <cmath>
#include <cstring>

#include "font.h"
#include "log.h"
#include "net.h"
#include "protocol.h"
#include "wire.h"

namespace dx {

namespace {

constexpr SDL_Scancode kHostKey = SDL_SCANCODE_RCTRL;
constexpr int kResizeDebounceMs = 350;
const char* kTestClipboard = "dexium-test-clipboard";

std::string codec_label(uint32_t c) {
    if (c == proto::CODEC_H264) return "H.264";
    if (c == proto::CODEC_H265) return "H.265";
    if (c == proto::CODEC_AV1) return "AV1";
    return "?";
}

}  // namespace

App::App(Options opts, std::string self_dir) : opts_(std::move(opts)), self_dir_(std::move(self_dir)), audio_(opts_.audio_buffer_ms) {
    render_frame_ = av_frame_alloc();
}

App::~App() {
    if (wired_) wired_->stop();
    if (server_) server_->stop();
    {
        std::lock_guard<std::mutex> lock(video_mutex_);
        decoder_.close();
    }
    audio_.close();
    av_frame_free(&render_frame_);
    if (texture_) SDL_DestroyTexture(texture_);
    if (renderer_) SDL_DestroyRenderer(renderer_);
    if (window_) SDL_DestroyWindow(window_);
    SDL_Quit();
}

uint64_t App::now_us() const {
    return uint64_t(std::chrono::duration_cast<std::chrono::microseconds>(Clock::now() - start_).count());
}

void App::drawable_size(int& w, int& h) const {
    SDL_GetRendererOutputSize(renderer_, &w, &h);
}

int App::default_dpi() const {
    if (opts_.dpi > 0) return opts_.dpi;
    // DeX lays out at 160 dpi on a 1080p monitor at 100% scaling; follow the PC's scale factor.
    float scale = 1.f;
    int ww, wh, dw, dh;
    SDL_GetWindowSize(window_, &ww, &wh);
    drawable_size(dw, dh);
    if (ww > 0) scale = float(dw) / float(ww);
#ifdef _WIN32
    float ddpi, hdpi, vdpi;
    if (SDL_GetDisplayDPI(SDL_GetWindowDisplayIndex(window_), &ddpi, &hdpi, &vdpi) == 0 && hdpi > 0) scale = std::max(scale, hdpi / 96.f);
#endif
    return std::clamp(int(std::lround(160.f * scale)), 120, 640);
}

Bytes App::client_config() {
    int w = opts_.width, h = opts_.height;
    if (!w || !h) drawable_size(w, h);
    int vmask = supported_video_codecs();
    if (opts_.codec_mask) vmask &= opts_.codec_mask;
    int amask = opts_.audio ? (proto::ACODEC_MASK_OPUS | proto::ACODEC_MASK_RAW | proto::ACODEC_MASK_AAC) : 0;
    Writer wr;
    wr.u8(proto::C_CLIENT_CONFIG).u16(unsigned(w)).u16(unsigned(h)).u16(unsigned(default_dpi())).u8(unsigned(vmask)).u8(unsigned(amask))
        .u32(uint32_t(opts_.bitrate_kbps) * 1000).u8(unsigned(opts_.fps));
    return wr.take();
}

// ---------------------------------------------------------------- media threads

void App::on_video_config(uint32_t codec, int width, int height) {
    std::lock_guard<std::mutex> lock(video_mutex_);
    std::string err;
    video_config_.clear();
    if (!decoder_.open(codec, opts_.hw_decode, err)) {
        logf("video: %s", err.c_str());
        return;
    }
    decoder_desc_ = decoder_.description();
    codec_name_ = codec_label(codec);
    logf("video: %s %dx%d, decoder %s", codec_name_.c_str(), width, height, decoder_desc_.c_str());
}

void App::on_video_packet(int flags, uint64_t pts_us, const uint8_t* data, size_t len) {
    std::lock_guard<std::mutex> lock(video_mutex_);
    video_bytes_ += len;
    if (flags & proto::PACKET_FLAG_CONFIG) {
        video_config_.assign(data, data + len);
        return;
    }
    if (!decoder_.is_open()) return;
    Bytes joined;
    if (!video_config_.empty()) {
        // Codec configuration (SPS/PPS/VPS) goes in front of the next frame.
        joined = video_config_;
        joined.insert(joined.end(), data, data + len);
        video_config_.clear();
        data = joined.data();
        len = joined.size();
    }
    bool ok = decoder_.decode(data, len, int64_t(pts_us), flags & proto::PACKET_FLAG_KEY, [&](AVFrame* f) {
        frames_decoded_++;
        if (have_offset_) last_latency_us_ = int64_t(now_us()) - (int64_t(f->pts) + clock_offset_us_);
        if (slot_.put(f)) frames_dropped_++;
        if (!frame_pending_.exchange(true)) {
            SDL_Event ev{};
            ev.type = ev_frame_;
            SDL_PushEvent(&ev);
        }
    });
    if (!ok) {
        decode_errors_++;
        request_keyframe();
    }
}

void App::request_keyframe() {
    auto now = Clock::now();
    if (now - last_keyframe_request_ < std::chrono::milliseconds(500)) return;
    last_keyframe_request_ = now;
    if (server_) server_->send(Writer().u8(proto::C_REQUEST_KEYFRAME).take());
}

void App::on_audio_config(uint32_t codec, int rate, int channels, const Bytes& extra) {
    if (!opts_.audio) return;
    std::string err;
    if (!audio_.open(codec, rate, channels, extra, err)) logf("audio: %s", err.c_str());
    else logf("audio: %s %d Hz, %d channel(s)", codec == proto::CODEC_OPUS ? "Opus" : codec == proto::CODEC_AAC ? "AAC" : "PCM", rate, channels);
}

void App::on_audio_packet(int, uint64_t, const uint8_t* data, size_t len) {
    if (opts_.audio) audio_.play(data, len);
}

// ---------------------------------------------------------------- main loop

int App::run() {
    SDL_SetHint(SDL_HINT_WINDOWS_DPI_AWARENESS, "permonitorv2");
    SDL_SetHint(SDL_HINT_RENDER_SCALE_QUALITY, "linear");
    SDL_SetHint(SDL_HINT_GRAB_KEYBOARD, "1");
    SDL_SetHint(SDL_HINT_MOUSE_FOCUS_CLICKTHROUGH, "1");
    SDL_SetHint(SDL_HINT_VIDEO_MINIMIZE_ON_FOCUS_LOSS, "0");
    SDL_SetHint(SDL_HINT_WINDOWS_NO_CLOSE_ON_ALT_F4, "1");
    SDL_SetHint(SDL_HINT_VIDEO_ALLOW_SCREENSAVER, "0");
    SDL_SetHint(SDL_HINT_APP_NAME, "Dexium");
    if (SDL_Init(SDL_INIT_VIDEO | SDL_INIT_AUDIO | SDL_INIT_EVENTS) != 0) {
        logf("SDL_Init failed: %s", SDL_GetError());
        return 1;
    }
    ev_server_ = SDL_RegisterEvents(2);
    ev_frame_ = ev_server_ + 1;

    int w = 1280, h = 720;
    SDL_Rect usable;
    if (SDL_GetDisplayUsableBounds(0, &usable) == 0 && usable.w > 0) {
        w = usable.w * 4 / 5;
        h = std::min(usable.h * 4 / 5, w * 9 / 16);
        w = h * 16 / 9;
    }
    if (opts_.width && opts_.height) {
        w = opts_.width;
        h = opts_.height;
        if (usable.w > 0 && (w > usable.w || h > usable.h)) {
            double s = std::min(double(usable.w) / w, double(usable.h) / h) * 0.95;
            w = int(w * s);
            h = int(h * s);
        }
    }
    Uint32 wflags = SDL_WINDOW_RESIZABLE | SDL_WINDOW_ALLOW_HIGHDPI;
    if (opts_.fullscreen) wflags |= SDL_WINDOW_FULLSCREEN_DESKTOP;
    fullscreen_ = opts_.fullscreen;
    window_ = SDL_CreateWindow("Dexium", SDL_WINDOWPOS_CENTERED, SDL_WINDOWPOS_CENTERED, w, h, wflags);
    if (!window_) {
        logf("cannot create window: %s", SDL_GetError());
        return 1;
    }
    SDL_SetWindowMinimumSize(window_, 480, 270);
    renderer_ = SDL_CreateRenderer(window_, -1, SDL_RENDERER_ACCELERATED | (opts_.vsync ? SDL_RENDERER_PRESENTVSYNC : 0));
    if (!renderer_) renderer_ = SDL_CreateRenderer(window_, -1, 0);
    if (!renderer_) {
        logf("cannot create renderer: %s", SDL_GetError());
        return 1;
    }
    SDL_RendererInfo ri;
    if (SDL_GetRendererInfo(renderer_, &ri) == 0) logf("renderer: %s", ri.name);
    SDL_SetYUVConversionMode(SDL_YUV_CONVERSION_AUTOMATIC);

    config_ = std::make_unique<Config>(opts_.config_dir);
    log_to_file(config_->dir() + "/dexium.log");
    ServerOptions so;
    so.port = opts_.port;
    so.discovery = opts_.wireless;
    so.fixed_pairing_code = opts_.pairing_code;
    server_ = std::make_unique<Server>(
        *config_, so, *this,
        [this](const ServerEvent& e) {
            {
                std::lock_guard<std::mutex> lock(events_mutex_);
                events_.push_back(e);
            }
            SDL_Event ev{};
            ev.type = ev_server_;
            SDL_PushEvent(&ev);
        },
        [this] { return client_config(); });
    try {
        server_->start();
    } catch (const std::exception& e) {
        logf("cannot listen on port %u: %s", unsigned(opts_.port ? opts_.port : proto::DEFAULT_PORT), e.what());
        return 1;
    }
    pairing_code_ = server_->pairing_code();
    if (!opts_.accept_token.empty()) server_->set_expected_token(opts_.accept_token);
    logf("listening on port %u as \"%s\"", unsigned(server_->port()), config_->pc_name().c_str());
    if (opts_.usb) {
        wired_ = std::make_unique<WiredLauncher>(*server_, opts_.wired, self_dir_, [this](const std::string& s) {
            ServerEvent e{ServerEvent::Status};
            e.level = -1;  // USB status line
            e.text = s;
            {
                std::lock_guard<std::mutex> lock(events_mutex_);
                events_.push_back(e);
            }
            SDL_Event ev{};
            ev.type = ev_server_;
            SDL_PushEvent(&ev);
        });
        wired_->start();
    }
    update_title();
    render();

    while (!quit_) {
        SDL_Event e;
        if (SDL_WaitEventTimeout(&e, 100)) {
            handle_sdl_event(e);
            while (SDL_PollEvent(&e)) handle_sdl_event(e);
        }
        periodic();
    }
    if (server_ && connected_) server_->disconnect("closed on the PC");
    return exit_code_;
}

void App::handle_sdl_event(const SDL_Event& e) {
    if (e.type == ev_server_) {
        std::deque<ServerEvent> batch;
        {
            std::lock_guard<std::mutex> lock(events_mutex_);
            batch.swap(events_);
        }
        for (auto& ev : batch) handle_server_event(ev);
        return;
    }
    if (e.type == ev_frame_) {
        frame_pending_ = false;
        if (slot_.take(render_frame_)) {
            have_frame_ = true;
            stats_frames_++;
            render();
        }
        return;
    }
    switch (e.type) {
        case SDL_QUIT:
            quit_ = true;
            break;
        case SDL_WINDOWEVENT:
            switch (e.window.event) {
                case SDL_WINDOWEVENT_SIZE_CHANGED:
                    resize_pending_ = true;
                    resize_at_ = Clock::now() + std::chrono::milliseconds(kResizeDebounceMs);
                    render();
                    break;
                case SDL_WINDOWEVENT_EXPOSED:
                    render();
                    break;
                case SDL_WINDOWEVENT_FOCUS_GAINED:
                    focused_ = true;
                    if (connected_ && opts_.grab_keyboard) {
                        SDL_SetWindowKeyboardGrab(window_, SDL_TRUE);
                        grabbed_ = true;
                    }
                    break;
                case SDL_WINDOWEVENT_FOCUS_LOST:
                    focused_ = false;
                    release_all_input();
                    break;
                case SDL_WINDOWEVENT_LEAVE:
                    if (connected_) server_->send(Writer().u8(proto::C_HOVER_EXIT).i32(last_px_).i32(last_py_).take());
                    break;
            }
            break;
        case SDL_KEYDOWN:
        case SDL_KEYUP:
            handle_key(e.key);
            break;
        case SDL_MOUSEMOTION:
            if (connected_) {
                int px, py;
                map_to_phone(e.motion.x, e.motion.y, px, py);
                send_mouse_move(px, py);
            }
            break;
        case SDL_MOUSEBUTTONDOWN:
        case SDL_MOUSEBUTTONUP: {
            if (!connected_ || e.button.which == SDL_TOUCH_MOUSEID) break;
            uint32_t b = mouse_button(e.button.button);
            if (!b) break;
            bool down = e.type == SDL_MOUSEBUTTONDOWN;
            if (down == bool(buttons_ & b)) break;
            buttons_ = down ? (buttons_ | b) : (buttons_ & ~b);
            int px, py;
            map_to_phone(e.button.x, e.button.y, px, py);
            last_px_ = px;
            last_py_ = py;
            server_->send(Writer().u8(proto::C_MOUSE_BUTTON).u8(down).u32(b).i32(px).i32(py).u32(buttons_).take());
            break;
        }
        case SDL_MOUSEWHEEL: {
            if (!connected_) break;
            int mx, my;
            SDL_GetMouseState(&mx, &my);
            int px, py;
            map_to_phone(mx, my, px, py);
            float h = e.wheel.preciseX, v = e.wheel.preciseY;
            if (e.wheel.direction == SDL_MOUSEWHEEL_FLIPPED) {
                h = -h;
                v = -v;
            }
            server_->send(Writer().u8(proto::C_SCROLL).i32(px).i32(py).f32(h).f32(v).take());
            break;
        }
        case SDL_CLIPBOARDUPDATE: {
            if (!connected_ || !SDL_HasClipboardText()) break;
            char* t = SDL_GetClipboardText();
            std::string text = t ? t : "";
            SDL_free(t);
            if (text.empty() || text == last_clip_from_phone_ || text == last_clip_sent_) break;
            last_clip_sent_ = text;
            server_->send(Writer().u8(proto::C_SET_CLIPBOARD).u8(0).str32(text).take());
            break;
        }
        default:
            break;
    }
}

void App::handle_server_event(const ServerEvent& e) {
    switch (e.type) {
        case ServerEvent::Connected:
            connected_ = true;
            session_ = e.info;
            display_w_ = e.info.width;
            display_h_ = e.info.height;
            display_dpi_ = e.info.dpi;
            last_disconnect_.clear();
            best_rtt_us_ = INT64_MAX;
            have_offset_ = false;
            logf("connected: %s (%s) %s, %dx%d @%d dpi, %s%s", e.info.phone_name.c_str(), e.info.device_model.c_str(),
                 e.info.address.c_str(), e.info.width, e.info.height, e.info.dpi, e.info.encrypted ? "encrypted" : "not encrypted",
                 (e.info.flags & proto::SESSION_FLAG_DEX) ? ", DeX" : "");
            if (!(e.info.flags & proto::SESSION_FLAG_DEX))
                toast("DeX didn't start on the phone. Showing its plain desktop instead; see the app's DeX settings.", 8);
            if (opts_.grab_keyboard && focused_) {
                SDL_SetWindowKeyboardGrab(window_, SDL_TRUE);
                grabbed_ = true;
            }
            if (opts_.phone_cursor) SDL_ShowCursor(SDL_DISABLE);
            resize_pending_ = true;
            resize_at_ = Clock::now();
            update_title();
            break;
        case ServerEvent::Disconnected:
            logf("disconnected: %s", e.text.c_str());
            connected_ = false;
            have_frame_ = false;
            last_disconnect_ = e.text;
            keyboard_.clear();
            buttons_ = 0;
            consumer_down_ = 0;
            SDL_SetWindowKeyboardGrab(window_, SDL_FALSE);
            grabbed_ = false;
            SDL_ShowCursor(SDL_ENABLE);
            audio_.close();
            {
                std::lock_guard<std::mutex> lock(video_mutex_);
                decoder_.close();
            }
            if (opts_.test_frames) {
                logf("self-test: FAILED (disconnected at stage %d)", test_stage_);
                exit_code_ = 3;
                quit_ = true;
            }
            update_title();
            render();
            break;
        case ServerEvent::Clipboard:
            if (opts_.test_frames && test_stage_ == 1) {
                logf("self-test: phone echoed \"%s\"", e.text.c_str());
                bool ok = e.text.rfind(std::string("echo:") + kTestClipboard, 0) == 0 && e.text.find("keys=2") != std::string::npos &&
                          e.text.find("buttons=2") != std::string::npos && e.text.find("scrolls=1") != std::string::npos &&
                          e.text.find("moves=1") != std::string::npos && e.text.find("consumer=2") != std::string::npos;
                if (!ok) {
                    exit_code_ = 4;
                    quit_ = true;
                } else {
                    test_stage_ = 2;
                }
                break;
            }
            last_clip_from_phone_ = e.text;
            SDL_SetClipboardText(e.text.c_str());
            break;
        case ServerEvent::Pong: {
            // a = our ping time, b = phone clock at reply
            int64_t now = int64_t(now_us());
            int64_t rtt = now - int64_t(e.a);
            rtt_us_ = rtt;
            if (rtt <= best_rtt_us_ + 1000) {
                best_rtt_us_ = std::min(best_rtt_us_, rtt);
                clock_offset_us_ = int64_t(e.a) + rtt / 2 - int64_t(e.b);
                have_offset_ = true;
            }
            break;
        }
        case ServerEvent::Status:
            if (e.level == -1) {
                usb_status_ = e.text;
                if (!connected_) render();
            } else {
                logf("phone: %s", e.text.c_str());
                if (e.level >= 1) toast(e.text, e.level >= 2 ? 8 : 4);
            }
            break;
        case ServerEvent::Display:
            display_w_ = e.info.width;
            display_h_ = e.info.height;
            display_dpi_ = e.info.dpi;
            logf("phone display is now %dx%d @%d dpi", display_w_, display_h_, display_dpi_);
            if (opts_.test_frames && test_stage_ == 22 && display_w_ == 1280 && display_h_ == 720) test_stage_ = 3;
            update_title();
            break;
        case ServerEvent::PairingCode:
            pairing_code_ = e.text;
            if (!connected_) render();
            break;
        case ServerEvent::Paired:
            logf("paired with %s", e.text.c_str());
            toast("Paired with " + e.text);
            break;
        case ServerEvent::Log:
            logf("%s", e.text.c_str());
            break;
    }
}

// ---------------------------------------------------------------- input

void App::send_keyboard() {
    auto r = keyboard_.report();
    server_->send(Writer().u8(proto::C_KEYBOARD).bytes(r.data(), r.size()).take());
}

void App::send_mouse_move(int px, int py) {
    if (px == last_px_ && py == last_py_) return;
    last_px_ = px;
    last_py_ = py;
    server_->send(Writer().u8(proto::C_MOUSE_MOVE).i32(px).i32(py).u32(buttons_).take());
}

void App::release_all_input() {
    if (!connected_) return;
    if (!keyboard_.empty()) {
        keyboard_.clear();
        send_keyboard();
    }
    if (consumer_down_) {
        consumer_down_ = 0;
        server_->send(Writer().u8(proto::C_CONSUMER).u16(0).take());
    }
    for (uint32_t b = 1; b <= proto::BUTTON_FORWARD; b <<= 1) {
        if (buttons_ & b) {
            buttons_ &= ~b;
            server_->send(Writer().u8(proto::C_MOUSE_BUTTON).u8(0).u32(b).i32(last_px_).i32(last_py_).u32(buttons_).take());
        }
    }
    host_down_ = false;
}

void App::handle_key(const SDL_KeyboardEvent& k) {
    SDL_Scancode sc = k.keysym.scancode;
    bool down = k.type == SDL_KEYDOWN;

    if (sc == kHostKey) {
        if (down && !k.repeat) {
            host_down_ = true;
            host_used_ = false;
        } else if (!down) {
            host_down_ = false;
        }
        return;  // the host key never goes to the phone
    }
    if (down && host_down_) {
        if (!k.repeat && handle_shortcut(sc)) {
            host_used_ = true;
            swallowed_.push_back(sc);
        }
        return;
    }
    if (!down) {
        auto it = std::find(swallowed_.begin(), swallowed_.end(), sc);
        if (it != swallowed_.end()) {
            swallowed_.erase(it);
            return;
        }
    }
    if (!connected_) {
        if (down && !k.repeat && (sc == SDL_SCANCODE_RETURN || sc == SDL_SCANCODE_KP_ENTER) && wired_) wired_->retry();
        if (down && !k.repeat && sc == SDL_SCANCODE_F11) {
            fullscreen_ = !fullscreen_;
            SDL_SetWindowFullscreen(window_, fullscreen_ ? SDL_WINDOW_FULLSCREEN_DESKTOP : 0);
        }
        return;
    }
    if (k.repeat) return;  // the phone repeats held keys itself
    if (uint16_t usage = consumer_usage(sc)) {
        uint16_t next = down ? usage : (consumer_down_ == usage ? 0 : consumer_down_);
        if (next != consumer_down_) {
            consumer_down_ = next;
            server_->send(Writer().u8(proto::C_CONSUMER).u16(next).take());
        }
        return;
    }
    if (keyboard_.key(sc, down)) send_keyboard();
}

bool App::handle_shortcut(SDL_Scancode sc) {
    switch (sc) {
        case SDL_SCANCODE_F:
            fullscreen_ = !fullscreen_;
            SDL_SetWindowFullscreen(window_, fullscreen_ ? SDL_WINDOW_FULLSCREEN_DESKTOP : 0);
            return true;
        case SDL_SCANCODE_Q:
            if (connected_) server_->disconnect("disconnected on the PC");
            else quit_ = true;
            return true;
        case SDL_SCANCODE_G:
            grabbed_ = !grabbed_;
            SDL_SetWindowKeyboardGrab(window_, grabbed_ ? SDL_TRUE : SDL_FALSE);
            toast(grabbed_ ? "System keys (Win, Alt+Tab) go to the phone" : "System keys stay on the PC");
            return true;
        case SDL_SCANCODE_K:
            request_keyframe();
            return true;
        case SDL_SCANCODE_M:
            audio_.set_muted(!audio_.muted());
            toast(audio_.muted() ? "Sound muted on the PC" : "Sound on");
            return true;
        case SDL_SCANCODE_P:
            if (connected_) server_->send(Writer().u8(proto::C_SCREEN_POWER).u8(2).take());  // 2 = toggle
            return true;
        case SDL_SCANCODE_V: {
            if (!connected_ || !SDL_HasClipboardText()) return true;
            char* t = SDL_GetClipboardText();
            std::string text = t ? t : "";
            SDL_free(t);
            last_clip_sent_ = text;
            server_->send(Writer().u8(proto::C_SET_CLIPBOARD).u8(1).str32(text).take());
            return true;
        }
        case SDL_SCANCODE_R:
            if (connected_) {
                resize_pending_ = true;
                resize_at_ = Clock::now();
                display_w_ = display_h_ = 0;  // force
            }
            return true;
        default:
            return false;
    }
}

bool App::map_to_phone(int wx, int wy, int& px, int& py) const {
    int ww, wh, dw, dh;
    SDL_GetWindowSize(window_, &ww, &wh);
    SDL_GetRendererOutputSize(renderer_, &dw, &dh);
    double sx = ww ? double(dw) / ww : 1, sy = wh ? double(dh) / wh : 1;
    double x = wx * sx, y = wy * sy;
    int tw = display_w_ ? display_w_ : tex_w_, th = display_h_ ? display_h_ : tex_h_;
    if (video_rect_.w <= 0 || video_rect_.h <= 0 || tw <= 0 || th <= 0) {
        px = py = 0;
        return false;
    }
    double fx = (x - video_rect_.x) / video_rect_.w, fy = (y - video_rect_.y) / video_rect_.h;
    bool inside = fx >= 0 && fx < 1 && fy >= 0 && fy < 1;
    px = std::clamp(int(fx * tw), 0, tw - 1);
    py = std::clamp(int(fy * th), 0, th - 1);
    return inside;
}

// ---------------------------------------------------------------- periodic work

void App::send_resize_if_needed() {
    if (!resize_pending_ || Clock::now() < resize_at_) return;
    resize_pending_ = false;
    if (!connected_ || (opts_.width && opts_.height) || opts_.test_frames) return;
    int w, h;
    drawable_size(w, h);
    int dpi = default_dpi();
    if (w == display_w_ && h == display_h_ && dpi == display_dpi_) return;
    logf("asking the phone for %dx%d @%d dpi", w, h, dpi);
    server_->send(Writer().u8(proto::C_RESIZE).u16(unsigned(w)).u16(unsigned(h)).u16(unsigned(dpi)).take());
}

void App::periodic() {
    auto now = Clock::now();
    send_resize_if_needed();
    if (connected_ && now - last_ping_ >= std::chrono::seconds(1)) {
        last_ping_ = now;
        server_->send(Writer().u8(proto::C_PING).u64(now_us()).u64(++ping_id_).take());
    }
    double dt = std::chrono::duration<double>(now - last_stats_).count();
    if (dt >= 1.0) {
        uint64_t bytes = video_bytes_;
        fps_ = double(stats_frames_) / dt;
        mbps_ = double(bytes - stats_bytes_) * 8 / dt / 1e6;
        stats_frames_ = 0;
        stats_bytes_ = bytes;
        last_stats_ = now;
        update_title();
    }
    if (!toast_.empty() && now > toast_until_) {
        toast_.clear();
        render();
    }
    if (opts_.test_frames) test_step();
}

void App::test_step() {
    if (std::chrono::duration_cast<std::chrono::seconds>(Clock::now() - start_).count() > opts_.test_timeout_s) {
        logf("self-test: FAILED (timeout at stage %d, %llu frames)", test_stage_, (unsigned long long)frames_decoded_.load());
        exit_code_ = 2;
        quit_ = true;
        return;
    }
    if (!connected_) return;
    if (test_stage_ == 0 && frames_decoded_ >= uint64_t(opts_.test_frames) && have_frame_) {
        // Exercise every input path once; the fake phone counts them and echoes a summary.
        keyboard_.key(SDL_SCANCODE_A, true);
        send_keyboard();
        keyboard_.key(SDL_SCANCODE_A, false);
        send_keyboard();
        server_->send(Writer().u8(proto::C_CONSUMER).u16(0xE9).take());
        server_->send(Writer().u8(proto::C_CONSUMER).u16(0).take());
        server_->send(Writer().u8(proto::C_MOUSE_MOVE).i32(100).i32(100).u32(0).take());
        server_->send(Writer().u8(proto::C_MOUSE_BUTTON).u8(1).u32(proto::BUTTON_PRIMARY).i32(100).i32(100).u32(proto::BUTTON_PRIMARY).take());
        server_->send(Writer().u8(proto::C_MOUSE_BUTTON).u8(0).u32(proto::BUTTON_PRIMARY).i32(100).i32(100).u32(0).take());
        server_->send(Writer().u8(proto::C_SCROLL).i32(100).i32(100).f32(0).f32(-1).take());
        server_->send(Writer().u8(proto::C_SET_CLIPBOARD).u8(0).str32(kTestClipboard).take());
        test_stage_ = 1;
    } else if (test_stage_ == 2) {
        server_->send(Writer().u8(proto::C_RESIZE).u16(1280).u16(720).u16(160).take());
        test_stage_ = 22;  // waiting for P_DISPLAY
    } else if (test_stage_ == 3) {
        bool audio_ok = !opts_.audio || audio_.packets() > 0;
        logf("self-test: PASSED (%llu frames decoded, %llu dropped, %llu audio packets, decoder %s, audio %s)",
             (unsigned long long)frames_decoded_.load(), (unsigned long long)frames_dropped_.load(),
             (unsigned long long)audio_.packets(), decoder_desc_.c_str(), audio_ok ? "ok" : "MISSING");
        exit_code_ = audio_ok ? 0 : 5;
        quit_ = true;
    }
}

void App::update_title() {
    std::string t = "Dexium";
    if (connected_) {
        char buf[256];
        std::snprintf(buf, sizeof buf, " - %s - %dx%d %s %.0f fps %.1f Mb/s", session_.phone_name.c_str(), display_w_, display_h_,
                      codec_name_.c_str(), fps_, mbps_);
        t += buf;
        if (rtt_us_ >= 0) t += " - rtt " + std::to_string(rtt_us_ / 1000) + " ms";
        int64_t lat = last_latency_us_;
        if (have_offset_ && lat >= 0 && lat < 5000000) t += " - latency ~" + std::to_string(lat / 1000) + " ms";
        if (session_.wired) t += " - USB";
    }
    SDL_SetWindowTitle(window_, t.c_str());
}

void App::toast(const std::string& s, int seconds) {
    toast_ = s;
    toast_until_ = Clock::now() + std::chrono::seconds(seconds);
    render();
}

// ---------------------------------------------------------------- rendering

void App::draw_text(const std::string& s, int x, int y, int scale, SDL_Color c) {
    std::vector<SDL_Rect> rects;
    rects.reserve(s.size() * 16);
    int cx = x;
    for (unsigned char ch : s) {
        int idx = (ch >= 0x20 && ch <= 0x7E) ? ch - 0x20 : '?' - 0x20;
        for (int col = 0; col < 5; col++) {
            uint8_t bits = kFont5x8[idx][col];
            for (int row = 0; row < 8; row++)
                if (bits & (1 << row)) rects.push_back({cx + col * scale, y + row * scale, scale, scale});
        }
        cx += 6 * scale;
    }
    SDL_SetRenderDrawColor(renderer_, c.r, c.g, c.b, c.a);
    if (!rects.empty()) SDL_RenderFillRects(renderer_, rects.data(), int(rects.size()));
}

void App::draw_waiting_screen(int w, int h) {
    SDL_SetRenderDrawColor(renderer_, 16, 20, 28, 255);
    SDL_RenderClear(renderer_);
    int s = std::max(1, std::min(w, h) / 360);
    const SDL_Color white{235, 238, 245, 255}, dim{140, 150, 170, 255}, accent{90, 160, 255, 255}, warn{255, 190, 90, 255};
    auto center = [&](const std::string& text, int y, int scale, SDL_Color c) { draw_text(text, (w - text_width(text, scale)) / 2, y, scale, c); };

    int y = h / 8;
    center("DEXIUM", y, s * 4, accent);
    y += s * 4 * 8 + s * 14;
    center("Waiting for your phone", y, s * 2, white);
    y += s * 2 * 8 + s * 10;
    center("On the phone: open Dexium and tap \"" + config_->pc_name() + "\"", y, s, dim);
    y += s * 8 + s * 22;
    center("Pairing code", y, s * 2, dim);
    y += s * 2 * 8 + s * 6;
    std::string code = pairing_code_.size() == 6 ? pairing_code_.substr(0, 3) + " " + pairing_code_.substr(3) : pairing_code_;
    center(code, y, s * 7, white);
    y += s * 7 * 8 + s * 20;
    std::string addrs;
    for (auto& a : net::local_addresses()) addrs += (addrs.empty() ? "" : ", ") + a;
    if (opts_.wireless) center("Wi-Fi: " + (addrs.empty() ? std::string("no network") : addrs) + "  port " + std::to_string(server_->port()), y, s, dim);
    y += s * 8 + s * 8;
    if (opts_.usb) center(usb_status_.empty() ? std::string("USB: ready") : usb_status_, y, s, dim);
    else center("USB: start with --usb to connect over a cable", y, s, dim);
    y += s * 8 + s * 14;
    if (!last_disconnect_.empty()) center("Last session: " + last_disconnect_, y, s, warn);
    center("Right Ctrl + F: full screen    Right Ctrl + Q: quit", h - s * 8 - s * 12, s, dim);
}

void App::render() {
    if (!renderer_) return;
    int w, h;
    drawable_size(w, h);
    if (!connected_ || !have_frame_) {
        if (connected_) {
            SDL_SetRenderDrawColor(renderer_, 0, 0, 0, 255);
            SDL_RenderClear(renderer_);
            int s = std::max(1, std::min(w, h) / 360);
            std::string text = "Starting DeX on " + session_.phone_name + "...";
            draw_text(text, (w - text_width(text, s * 2)) / 2, h / 2 - s * 8, s * 2, {200, 205, 215, 255});
        } else {
            draw_waiting_screen(w, h);
        }
    } else {
        AVFrame* f = render_frame_;
        int fmt = f->format == AV_PIX_FMT_NV12 ? SDL_PIXELFORMAT_NV12 : SDL_PIXELFORMAT_IYUV;
        bool supported = f->format == AV_PIX_FMT_NV12 || f->format == AV_PIX_FMT_YUV420P || f->format == AV_PIX_FMT_YUVJ420P;
        if (supported && (!texture_ || tex_w_ != f->width || tex_h_ != f->height || tex_fmt_ != fmt)) {
            if (texture_) SDL_DestroyTexture(texture_);
            texture_ = SDL_CreateTexture(renderer_, Uint32(fmt), SDL_TEXTUREACCESS_STREAMING, f->width, f->height);
            tex_w_ = f->width;
            tex_h_ = f->height;
            tex_fmt_ = fmt;
            SDL_YUV_CONVERSION_MODE mode = f->colorspace == AVCOL_SPC_BT470BG || f->colorspace == AVCOL_SPC_SMPTE170M
                                               ? SDL_YUV_CONVERSION_BT601
                                               : f->height >= 720 || f->colorspace == AVCOL_SPC_BT709 ? SDL_YUV_CONVERSION_BT709
                                                                                                       : SDL_YUV_CONVERSION_BT601;
            if (f->color_range == AVCOL_RANGE_JPEG) mode = SDL_YUV_CONVERSION_JPEG;
            SDL_SetYUVConversionMode(mode);
        }
        if (supported && texture_) {
            if (fmt == SDL_PIXELFORMAT_NV12)
                SDL_UpdateNVTexture(texture_, nullptr, f->data[0], f->linesize[0], f->data[1], f->linesize[1]);
            else
                SDL_UpdateYUVTexture(texture_, nullptr, f->data[0], f->linesize[0], f->data[1], f->linesize[1], f->data[2], f->linesize[2]);
        }
        SDL_SetRenderDrawColor(renderer_, 0, 0, 0, 255);
        SDL_RenderClear(renderer_);
        // Letterbox to the phone display's aspect ratio.
        double aspect = double(tex_w_) / std::max(1, tex_h_);
        int vw = w, vh = int(std::lround(w / aspect));
        if (vh > h) {
            vh = h;
            vw = int(std::lround(h * aspect));
        }
        video_rect_ = {(w - vw) / 2, (h - vh) / 2, vw, vh};
        if (texture_) SDL_RenderCopy(renderer_, texture_, nullptr, &video_rect_);
        if (!supported) draw_text("Unsupported video format", 20, 20, 2, {255, 120, 120, 255});
    }
    if (!toast_.empty()) {
        int s = std::max(1, std::min(w, h) / 540);
        int tw = text_width(toast_, s * 2) + s * 24, th = s * 2 * 8 + s * 16;
        SDL_Rect r{(w - tw) / 2, h - th - s * 30, tw, th};
        SDL_SetRenderDrawBlendMode(renderer_, SDL_BLENDMODE_BLEND);
        SDL_SetRenderDrawColor(renderer_, 30, 34, 44, 225);
        SDL_RenderFillRect(renderer_, &r);
        draw_text(toast_, r.x + s * 12, r.y + s * 8, s * 2, {240, 240, 245, 255});
    }
    SDL_RenderPresent(renderer_);
}

}  // namespace dx
