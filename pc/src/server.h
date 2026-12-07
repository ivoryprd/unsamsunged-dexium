// Accepts phones: LAN discovery replies, handshakes (token / paired / pairing code), the control
// channel and the video/audio media channels. Runs on its own threads and reports to the app
// through callbacks.
#pragma once

#include <atomic>
#include <condition_variable>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

#include "config.h"
#include "handshake.h"
#include "net.h"
#include "record.h"

namespace dx {

struct MediaSink {
    virtual ~MediaSink() = default;
    virtual void on_video_config(uint32_t codec, int width, int height) = 0;
    virtual void on_video_packet(int flags, uint64_t pts_us, const uint8_t* data, size_t len) = 0;
    virtual void on_audio_config(uint32_t codec, int rate, int channels, const Bytes& extra) = 0;
    virtual void on_audio_packet(int flags, uint64_t pts_us, const uint8_t* data, size_t len) = 0;
};

struct SessionInfo {
    std::string phone_name, device_model, address;
    int width = 0, height = 0, dpi = 0, display_id = 0, flags = 0;
    bool encrypted = false, wired = false;
};

struct ServerEvent {
    enum Type {
        Connected,        // info
        Disconnected,     // text = reason
        Clipboard,        // text
        Status,           // level, text
        Display,          // info.width/height/dpi
        Pong,             // a = id, b = phone timestamp
        PairingCode,      // text = new code
        Paired,           // text = phone name
        Log,              // text
    } type;
    SessionInfo info;
    std::string text;
    int level = 0;
    uint64_t a = 0, b = 0;
};

struct ServerOptions {
    uint16_t port = 0;              // 0 = DEFAULT_PORT
    bool discovery = true;          // answer LAN discovery (wireless)
    bool allow_pairing = true;
    std::string fixed_pairing_code; // for tests; empty = random, rotated after each attempt
};

class Server {
public:
    using EventFn = std::function<void(const ServerEvent&)>;
    // Builds the CLIENT_CONFIG message sent right after a phone connects.
    using ConfigFn = std::function<Bytes()>;

    Server(Config& config, ServerOptions options, MediaSink& sink, EventFn on_event, ConfigFn client_config);
    ~Server();

    void start();
    void stop();

    uint16_t port() const { return port_; }
    std::string pairing_code() const;
    // A one-time token accepted in AUTH_TOKEN mode (wired sessions started over ADB).
    void set_expected_token(const std::string& hex);

    bool connected() const;
    // Sends a control message (PC -> phone). Returns false if no session.
    bool send(const Bytes& msg);
    void disconnect(const std::string& reason);

private:
    struct Session;

    void accept_loop();
    void discovery_loop();
    void handle_connection(net::TcpStream stream);
    void handle_hello(std::unique_ptr<RecordChannel> ch, const Bytes& first, bool loopback);
    void handle_attach(std::unique_ptr<RecordChannel> ch, const Bytes& first);
    void control_loop(const std::shared_ptr<Session>& s);
    void media_loop(RecordChannel& ch, int channel);
    void rotate_code();
    void emit(ServerEvent e) { if (on_event_) on_event_(e); }
    void log(const std::string& text) { emit({ServerEvent::Log, {}, text}); }

    Config& config_;
    ServerOptions opts_;
    MediaSink& sink_;
    EventFn on_event_;
    ConfigFn client_config_;
    uint16_t port_ = 0;

    net::TcpListener listener_;
    net::UdpSocket udp_;
    std::thread accept_thread_, discovery_thread_;
    std::atomic<bool> running_{false};

    mutable std::mutex mutex_;
    std::shared_ptr<Session> session_;
    std::string code_, token_;
    std::condition_variable threads_cv_;
    int live_threads_ = 0;
};

}  // namespace dx
