// Wired mode: drives the phone over USB with adb. It forwards the PC's listening port into the
// phone (adb reverse) and starts the Dexium engine from the installed Dexium app's APK with
// shell privileges, authenticated by a one-time token. Works without Wi-Fi and without Shizuku.
#pragma once

#include <atomic>
#include <functional>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "server.h"

namespace dx {

struct WiredOptions {
    std::string adb;           // path; empty = search
    std::string serial;        // device; empty = first one
    std::string install_apk;   // install/upgrade this APK if the app is missing
    std::vector<std::string> engine_args;  // extra engine options
    bool show_engine_output = false;
};

class WiredLauncher {
public:
    using StatusFn = std::function<void(const std::string&)>;
    WiredLauncher(Server& server, WiredOptions opts, std::string self_dir, StatusFn status);
    ~WiredLauncher();

    void start();
    void stop();
    // Starts a new session after the previous one ended (sessions don't restart by themselves).
    void retry() { retry_ = true; }

private:
    void loop();
    bool adb_ok(const std::vector<std::string>& args, std::string* out = nullptr, int timeout_ms = 15000);
    std::vector<std::string> adb_args(std::initializer_list<std::string> args) const;
    void set_status(const std::string& s);
    void sleep_ms(int ms);

    Server& server_;
    WiredOptions opts_;
    std::string self_dir_, serial_;
    StatusFn status_;
    std::string last_status_;
    std::thread thread_;
    std::atomic<bool> running_{false}, retry_{true};
};

}  // namespace dx
