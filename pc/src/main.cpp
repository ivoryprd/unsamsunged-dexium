// Dexium PC client: shows a Samsung DeX desktop streamed from the Dexium phone app, and sends
// this PC's keyboard and mouse back. Wireless (LAN) and wired (USB via adb).
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include <SDL.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#endif

extern "C" {
#include <libavutil/log.h>
}

#include "app.h"
#include "log.h"
#include "net.h"
#include "protocol.h"

#ifndef DEXIUM_VERSION
#define DEXIUM_VERSION "dev"
#endif

namespace {

void usage() {
    std::printf(
        "Dexium %s - Samsung DeX on your PC\n"
        "\n"
        "Usage: dexium [options]\n"
        "\n"
        "Connection\n"
        "  --usb                 Also connect over USB: needs USB debugging and adb (wired, no Wi-Fi needed)\n"
        "  --serial SERIAL       USB: use this device (see 'adb devices')\n"
        "  --adb PATH            USB: path to adb\n"
        "  --install-apk FILE    USB: install this Dexium APK if the app is missing\n"
        "  --no-wireless         Don't answer phones on the network (USB only)\n"
        "  --port N              TCP port to listen on (default %u)\n"
        "\n"
        "Picture and sound\n"
        "  --size WxH            Fixed DeX resolution (default: follows the window size)\n"
        "  --dpi N               DeX density (default: 160 x your display scaling)\n"
        "  --fps N               Frame rate cap (default: the phone app's setting)\n"
        "  --bitrate MBPS        Video bitrate (default: the phone app's setting)\n"
        "  --codec h264|h265|av1 Allow only this video codec\n"
        "  --software-decoder    Don't use the GPU video decoder\n"
        "  --vsync               Wait for vertical sync (no tearing, about one frame more latency)\n"
        "  --no-audio            Don't play the phone's sound on the PC\n"
        "  --audio-buffer MS     Audio buffer target (default 40)\n"
        "\n"
        "Window and input\n"
        "  --fullscreen          Start full screen\n"
        "  --phone-cursor        Hide the PC mouse pointer over DeX (use DeX's own)\n"
        "  --no-keyboard-grab    Leave Win, Alt+Tab and similar keys to the PC\n"
        "\n"
        "Pairing\n"
        "  --list-phones         List paired phones and exit\n"
        "  --forget ID|NAME      Remove a paired phone and exit\n"
        "  --config-dir DIR      Where to keep the PC identity and paired phones\n"
        "\n"
        "Shortcuts (hold Right Ctrl):  F full screen  Q disconnect/quit  G keyboard grab  M mute\n"
        "  P phone screen on/off  V paste PC clipboard  K refresh picture  R refit resolution\n",
        DEXIUM_VERSION, unsigned(dx::proto::DEFAULT_PORT));
}

bool parse_size(const char* s, int& w, int& h) {
    return std::sscanf(s, "%dx%d", &w, &h) == 2 && w >= 320 && h >= 240 && w <= 7680 && h <= 4320;
}

}  // namespace

int main(int argc, char** argv) {
#ifdef _WIN32
    // Built as a GUI program; show output when started from a console.
    if (AttachConsole(ATTACH_PARENT_PROCESS)) {
        std::freopen("CONOUT$", "w", stdout);
        std::freopen("CONOUT$", "w", stderr);
    }
#endif
    dx::Options o;
    bool list = false;
    std::string forget;
    for (int i = 1; i < argc; i++) {
        std::string a = argv[i];
        auto next = [&]() -> const char* {
            if (i + 1 >= argc) {
                std::fprintf(stderr, "%s needs a value\n", a.c_str());
                std::exit(2);
            }
            return argv[++i];
        };
        if (a == "-h" || a == "--help") {
            usage();
            return 0;
        } else if (a == "--version") {
            std::printf("Dexium %s\n", DEXIUM_VERSION);
            return 0;
        } else if (a == "--usb") o.usb = true;
        else if (a == "--serial") o.wired.serial = next();
        else if (a == "--adb") o.wired.adb = next();
        else if (a == "--install-apk") o.wired.install_apk = next();
        else if (a == "--engine-output") o.wired.show_engine_output = true;
        else if (a == "--engine-arg") o.wired.engine_args.push_back(next());
        else if (a == "--no-wireless") o.wireless = false;
        else if (a == "--port") o.port = uint16_t(std::atoi(next()));
        else if (a == "--size") {
            if (!parse_size(next(), o.width, o.height)) {
                std::fprintf(stderr, "--size wants WIDTHxHEIGHT, e.g. 1920x1080\n");
                return 2;
            }
        } else if (a == "--dpi") o.dpi = std::atoi(next());
        else if (a == "--fps") o.fps = std::atoi(next());
        else if (a == "--bitrate") o.bitrate_kbps = int(std::atof(next()) * 1000);
        else if (a == "--codec") {
            std::string c = next();
            o.codec_mask = c == "h264" ? dx::proto::VCODEC_MASK_H264 : c == "h265" || c == "hevc" ? dx::proto::VCODEC_MASK_H265
                         : c == "av1" ? dx::proto::VCODEC_MASK_AV1 : 0;
            if (!o.codec_mask) {
                std::fprintf(stderr, "unknown codec %s\n", c.c_str());
                return 2;
            }
        } else if (a == "--software-decoder") o.hw_decode = false;
        else if (a == "--vsync") o.vsync = true;
        else if (a == "--no-audio") o.audio = false;
        else if (a == "--audio-buffer") o.audio_buffer_ms = std::max(10, std::atoi(next()));
        else if (a == "--fullscreen") o.fullscreen = true;
        else if (a == "--phone-cursor") o.phone_cursor = true;
        else if (a == "--no-keyboard-grab") o.grab_keyboard = false;
        else if (a == "--config-dir") o.config_dir = next();
        else if (a == "--list-phones") list = true;
        else if (a == "--forget") forget = next();
        // Testing aids (see pc/tests/e2e.sh)
        else if (a == "--pairing-code") o.pairing_code = next();
        else if (a == "--accept-token") o.accept_token = next();
        else if (a == "--test-frames") o.test_frames = std::atoi(next());
        else if (a == "--test-timeout") o.test_timeout_s = std::atoi(next());
        else {
            std::fprintf(stderr, "unknown option %s (see --help)\n", a.c_str());
            return 2;
        }
    }

    if (list || !forget.empty()) {
        dx::Config config(o.config_dir);
        if (!forget.empty()) {
            bool ok = config.remove_phone(forget);
            std::printf(ok ? "Forgot %s\n" : "No paired phone %s\n", forget.c_str());
            return ok ? 0 : 1;
        }
        auto phones = config.phones();
        if (phones.empty()) std::printf("No paired phones.\n");
        for (auto& p : phones) std::printf("%s  %s\n", dx::to_hex(p.id).c_str(), p.name.c_str());
        return 0;
    }

    av_log_set_level(AV_LOG_ERROR);
    try {
        dx::net::init();
    } catch (const std::exception& e) {
        dx::logf("%s", e.what());
        return 1;
    }
    std::string self_dir;
    if (char* base = SDL_GetBasePath()) {
        self_dir = base;
        SDL_free(base);
        while (!self_dir.empty() && (self_dir.back() == '/' || self_dir.back() == '\\')) self_dir.pop_back();
    }
    dx::App app(o, self_dir);
    return app.run();
}
