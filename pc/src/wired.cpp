#include "wired.h"

#include <chrono>
#include <cstdio>
#include <sstream>

#include "log.h"
#include "child_process.h"

namespace dx {

namespace {
constexpr const char* kPackage = "com.dexium.app";
constexpr const char* kEngineClass = "com.dexium.engine.Main";
}  // namespace

WiredLauncher::WiredLauncher(Server& server, WiredOptions opts, std::string self_dir, StatusFn status)
    : server_(server), opts_(std::move(opts)), self_dir_(std::move(self_dir)), status_(std::move(status)) {}

WiredLauncher::~WiredLauncher() { stop(); }

void WiredLauncher::start() {
    if (opts_.adb.empty()) opts_.adb = find_executable("adb", self_dir_);
    if (opts_.install_apk.empty() && !self_dir_.empty()) {
        // Release packages ship the phone app next to the client, so USB setup needs nothing else.
#ifdef _WIN32
        std::string bundled = self_dir_ + "\\dexium.apk";
#else
        std::string bundled = self_dir_ + "/dexium.apk";
#endif
        if (FILE* f = std::fopen(bundled.c_str(), "rb")) {
            std::fclose(f);
            opts_.install_apk = bundled;
        }
    }
    running_ = true;
    thread_ = std::thread([this] { loop(); });
}

void WiredLauncher::stop() {
    running_ = false;
    if (thread_.joinable()) thread_.join();
}

void WiredLauncher::set_status(const std::string& s) {
    if (s == last_status_) return;
    last_status_ = s;
    logf("usb: %s", s.c_str());
    if (status_) status_(s);
}

void WiredLauncher::sleep_ms(int ms) {
    for (int i = 0; i < ms / 50 && running_; i++) std::this_thread::sleep_for(std::chrono::milliseconds(50));
}

std::vector<std::string> WiredLauncher::adb_args(std::initializer_list<std::string> args) const {
    std::vector<std::string> v{opts_.adb};
    if (!serial_.empty()) {
        v.push_back("-s");
        v.push_back(serial_);
    }
    v.insert(v.end(), args.begin(), args.end());
    return v;
}

bool WiredLauncher::adb_ok(const std::vector<std::string>& args, std::string* out, int timeout_ms) {
    RunResult r = run_process(args, timeout_ms);
    if (out) *out = r.output;
    return r.exit_code == 0;
}

void WiredLauncher::loop() {
    if (opts_.adb.empty()) {
        set_status("USB: adb not found. Put adb next to dexium or install Android platform-tools.");
        return;
    }
    while (running_) {
        if (server_.connected() || !retry_) {
            sleep_ms(300);
            continue;
        }

        // 1. Find a device.
        std::string out;
        adb_ok({opts_.adb, "devices"}, &out, 10000);
        std::istringstream lines(out);
        std::string line, found, state;
        while (std::getline(lines, line)) {
            std::istringstream ls(line);
            std::string serial, st;
            if (!(ls >> serial >> st) || serial == "List") continue;
            if (!opts_.serial.empty() && serial != opts_.serial) continue;
            if (found.empty() || (state != "device" && st == "device")) {
                found = serial;
                state = st;
            }
        }
        if (found.empty()) {
            set_status("USB: connect your phone with a USB cable (USB debugging on)");
            sleep_ms(1000);
            continue;
        }
        if (state == "unauthorized") {
            set_status("USB: allow USB debugging on the phone's screen");
            sleep_ms(1000);
            continue;
        }
        if (state != "device") {
            set_status("USB: phone is " + state);
            sleep_ms(1000);
            continue;
        }
        serial_ = found;

        // 2. Locate the Dexium app (the engine runs from its APK).
        std::string pm;
        adb_ok(adb_args({"shell", "pm", "path", kPackage}), &pm);
        auto pos = pm.find("package:");
        if (pos == std::string::npos && !opts_.install_apk.empty()) {
            set_status("USB: installing the Dexium app...");
            adb_ok(adb_args({"install", "-r", opts_.install_apk}), &out, 120000);
            adb_ok(adb_args({"shell", "pm", "path", kPackage}), &pm);
            pos = pm.find("package:");
        }
        if (pos == std::string::npos) {
            set_status("USB: install the Dexium app on the phone");
            sleep_ms(3000);
            continue;
        }
        std::string apk = pm.substr(pos + 8);
        apk = apk.substr(0, apk.find_first_of("\r\n"));

        // 3. Tunnel the phone's localhost:port to this PC and start the engine.
        std::string port = std::to_string(server_.port());
        if (!adb_ok(adb_args({"reverse", "tcp:" + port, "tcp:" + port}), &out)) {
            set_status("USB: adb reverse failed: " + out);
            sleep_ms(2000);
            continue;
        }
        std::string token = to_hex(random_bytes(16));
        server_.set_expected_token(token);
        std::vector<std::string> cmd = adb_args({"shell", "CLASSPATH=" + apk, "app_process", "/", kEngineClass, "--wired",
                                                 "--host", "127.0.0.1", "--port", port, "--token", token});
        cmd.insert(cmd.end(), opts_.engine_args.begin(), opts_.engine_args.end());
        ChildProcess engine;
        set_status("USB: starting DeX on the phone...");
        if (!engine.start(cmd, opts_.show_engine_output)) {
            set_status("USB: cannot run adb");
            sleep_ms(2000);
            continue;
        }
        auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(20);
        while (running_ && engine.running() && !server_.connected() && std::chrono::steady_clock::now() < deadline) sleep_ms(100);
        if (!server_.connected()) {
            set_status(engine.running() ? "USB: the phone didn't connect; retrying" : "USB: the engine stopped on the phone; retrying");
            engine.kill();
            sleep_ms(2000);
            continue;
        }
        set_status("");
        while (running_ && server_.connected() && engine.running()) sleep_ms(200);
        // Let the engine finish its cleanup (restoring the phone's settings) before stopping adb.
        for (int i = 0; i < 40 && engine.running(); i++) sleep_ms(50);
        engine.kill();
        adb_ok(adb_args({"reverse", "--remove", "tcp:" + port}), nullptr, 5000);
        retry_ = false;
        set_status("USB: session ended. Press Enter to start it again.");
    }
}

}  // namespace dx
