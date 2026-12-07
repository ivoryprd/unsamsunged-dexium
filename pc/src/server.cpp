#include "server.h"

#include <chrono>
#include <cstring>
#include <vector>

#include "protocol.h"
#include "wire.h"

namespace dx {

struct Server::Session {
    std::unique_ptr<RecordChannel> control;
    SessionKeys keys;
    Hello hello;
    SessionInfo info;
    std::mutex media_mutex;
    std::vector<RecordChannel*> media;  // owned by their threads; shut down on teardown
    std::atomic<bool> closed{false};
};

Server::Server(Config& config, ServerOptions options, MediaSink& sink, EventFn on_event, ConfigFn client_config)
    : config_(config), opts_(std::move(options)), sink_(sink), on_event_(std::move(on_event)), client_config_(std::move(client_config)) {
    code_ = opts_.fixed_pairing_code;
    if (code_.empty()) rotate_code();
}

Server::~Server() { stop(); }

void Server::rotate_code() {
    if (!opts_.fixed_pairing_code.empty()) return;
    uint32_t v;
    random_bytes(reinterpret_cast<uint8_t*>(&v), sizeof v);
    char buf[8];
    std::snprintf(buf, sizeof buf, "%06u", unsigned(v % 1000000));
    {
        std::lock_guard<std::mutex> lock(mutex_);
        code_ = buf;
    }
    emit({ServerEvent::PairingCode, {}, buf});
}

std::string Server::pairing_code() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return code_;
}

void Server::set_expected_token(const std::string& hex) {
    std::lock_guard<std::mutex> lock(mutex_);
    token_ = hex;
}

void Server::start() {
    listener_.listen(opts_.port ? opts_.port : proto::DEFAULT_PORT);
    port_ = listener_.port();
    running_ = true;
    accept_thread_ = std::thread([this] { accept_loop(); });
    if (opts_.discovery) {
        try {
            udp_.bind(proto::DISCOVERY_PORT, false);
            discovery_thread_ = std::thread([this] { discovery_loop(); });
        } catch (const net::NetError& e) {
            log(std::string("LAN discovery unavailable (") + e.what() + "); phones can still connect by address");
        }
    }
}

void Server::stop() {
    if (!running_.exchange(false)) return;
    disconnect("PC client closed");
    listener_.shutdown();
    listener_.close();
    if (accept_thread_.joinable()) accept_thread_.join();
    if (discovery_thread_.joinable()) discovery_thread_.join();
    udp_.close();
    std::unique_lock<std::mutex> lock(mutex_);
    threads_cv_.wait_for(lock, std::chrono::seconds(3), [this] { return live_threads_ == 0; });
}

bool Server::connected() const {
    std::lock_guard<std::mutex> lock(mutex_);
    return session_ != nullptr;
}

bool Server::send(const Bytes& msg) {
    std::shared_ptr<Session> s;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        s = session_;
    }
    if (!s || s->closed) return false;
    try {
        s->control->write(msg);
        return true;
    } catch (const std::exception&) {
        s->control->shutdown();
        return false;
    }
}

void Server::disconnect(const std::string& reason) {
    std::shared_ptr<Session> s;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        s = session_;
    }
    if (!s) return;
    try {
        s->control->write(Writer().u8(proto::C_BYE).str16(reason).take());
    } catch (const std::exception&) {
    }
    s->control->shutdown();
}

void Server::accept_loop() {
    while (running_) {
        net::TcpStream stream;
        try {
            stream = listener_.accept();
        } catch (const net::NetError&) {
            if (!running_) break;
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            continue;
        }
        {
            std::lock_guard<std::mutex> lock(mutex_);
            live_threads_++;
        }
        std::thread([this, st = std::move(stream)]() mutable {
            try {
                handle_connection(std::move(st));
            } catch (const std::exception& e) {
                log(std::string("connection error: ") + e.what());
            }
            std::lock_guard<std::mutex> lock(mutex_);
            live_threads_--;
            threads_cv_.notify_all();
        }).detach();
    }
}

void Server::discovery_loop() {
    uint8_t buf[512];
    while (running_) {
        net::UdpPeer from;
        int n;
        try {
            n = udp_.recv_from(buf, sizeof buf, from, 300);
        } catch (const net::NetError&) {
            if (!running_) break;
            continue;
        }
        if (n < 11 || std::memcmp(buf, proto::DISCOVER_MAGIC, 7) != 0) continue;
        Writer w;
        w.raw(proto::DISCOVER_REPLY_MAGIC).bytes(buf + 7, 4).u16(port_).bytes(config_.pc_id()).str16(config_.pc_name());
        udp_.send_to(w.data().data(), w.data().size(), from);
    }
}

void Server::handle_connection(net::TcpStream stream) {
    bool loopback = stream.peer_is_loopback();
    std::string addr = stream.peer_address();
    stream.set_recv_timeout(10000);
    auto ch = std::make_unique<RecordChannel>(std::move(stream));
    Bytes first;
    if (!ch->read(first)) return;
    if (first.size() >= 4 && std::memcmp(first.data(), proto::MAGIC, 4) == 0) {
        handle_hello(std::move(ch), first, loopback);
    } else if (first.size() >= 4 && std::memcmp(first.data(), proto::ATTACH_MAGIC, 4) == 0) {
        handle_attach(std::move(ch), first);
    } else {
        log("ignored a connection from " + addr + " that isn't a Dexium phone");
    }
}

void Server::handle_hello(std::unique_ptr<RecordChannel> ch, const Bytes& first, bool loopback) {
    Hello hello = parse_hello(first);
    std::string addr = ch->stream().peer_address();

    auto decide = [&](const Hello& h) {
        PskDecision d;
        std::lock_guard<std::mutex> lock(mutex_);
        if (!h.pair_only() && session_) {
            d.status = proto::STATUS_BUSY;
            return d;
        }
        switch (h.mode) {
            case proto::AUTH_TOKEN:
                if (token_.empty()) d.status = proto::STATUS_REFUSED;
                else d.psk = from_hex(token_);
                break;
            case proto::AUTH_PAIRED: {
                PairedPhone p;
                if (config_.find_phone(h.phone_id, p)) d.psk = p.key;
                else d.status = proto::STATUS_UNKNOWN_PHONE;
                break;
            }
            case proto::AUTH_PAIRING:
                if (!opts_.allow_pairing) d.status = proto::STATUS_REFUSED;
                else d.psk = pairing_code_key(code_);
                break;
            default:
                d.status = proto::STATUS_REFUSED;
        }
        return d;
    };

    SessionKeys keys;
    try {
        keys = run_pc_handshake(*ch, first, hello, config_.pc_id(), config_.pc_name(), decide);
    } catch (const HandshakeError& e) {
        if (hello.mode == proto::AUTH_PAIRING && e.wrong_secret) {
            log("pairing attempt from " + hello.phone_name + " used the wrong code; new code issued");
            rotate_code();
        } else {
            log(hello.phone_name + " (" + addr + "): " + e.what());
        }
        return;
    }

    if (hello.mode == proto::AUTH_TOKEN) {
        std::lock_guard<std::mutex> lock(mutex_);
        token_.clear();  // one-time
    }
    if (hello.mode == proto::AUTH_PAIRING) {
        config_.add_phone({hello.phone_id, keys.pairing_key, hello.phone_name});
        emit({ServerEvent::Paired, {}, hello.phone_name});
        rotate_code();
    }
    if (hello.pair_only()) return;

    auto s = std::make_shared<Session>();
    s->keys = keys;
    s->hello = hello;
    s->info.phone_name = hello.phone_name;
    s->info.address = addr;
    s->info.encrypted = keys.encrypted;
    s->info.wired = loopback;
    ch->stream().set_recv_timeout(0);
    s->control = std::move(ch);
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (session_) {
            s->control->write(Writer().u8(proto::C_BYE).str16("another phone connected first").take());
            return;
        }
        session_ = s;
    }
    control_loop(s);
}

void Server::control_loop(const std::shared_ptr<Session>& s) {
    std::string reason = "the phone disconnected";
    try {
        s->control->write(client_config_());
        Bytes msg;
        while (s->control->read(msg)) {
            if (msg.empty()) continue;
            Reader r(msg);
            unsigned type = r.u8();
            switch (type) {
                case proto::P_SESSION: {
                    SessionInfo& i = s->info;
                    i.width = int(r.u16());
                    i.height = int(r.u16());
                    i.dpi = int(r.u16());
                    i.display_id = r.i32();
                    i.flags = int(r.u8());
                    i.device_model = r.str16();
                    emit({ServerEvent::Connected, i});
                    break;
                }
                case proto::P_CLIPBOARD:
                    emit({ServerEvent::Clipboard, {}, r.str32()});
                    break;
                case proto::P_PONG: {
                    ServerEvent e{ServerEvent::Pong};
                    e.a = r.u64();
                    e.b = r.u64();
                    emit(e);
                    break;
                }
                case proto::P_STATUS: {
                    ServerEvent e{ServerEvent::Status};
                    e.level = int(r.u8());
                    e.text = r.str16();
                    emit(e);
                    break;
                }
                case proto::P_DISPLAY: {
                    ServerEvent e{ServerEvent::Display};
                    e.info.width = int(r.u16());
                    e.info.height = int(r.u16());
                    e.info.dpi = int(r.u16());
                    emit(e);
                    break;
                }
                case proto::P_BYE:
                    reason = r.str16();
                    if (reason.empty()) reason = "the phone ended the session";
                    break;
                default:
                    break;  // unknown messages are ignored for forward compatibility
            }
        }
    } catch (const std::exception& e) {
        if (reason == "the phone disconnected") reason = std::string("connection lost: ") + e.what();
    }
    s->closed = true;
    s->control->shutdown();
    {
        std::lock_guard<std::mutex> lock(s->media_mutex);
        for (auto* m : s->media) m->shutdown();
    }
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (session_ == s) session_.reset();
    }
    emit({ServerEvent::Disconnected, s->info, reason});
}

void Server::handle_attach(std::unique_ptr<RecordChannel> ch, const Bytes& first) {
    Reader r(first);
    r.skip(4);
    int channel = int(r.u8());
    Bytes sid = r.bytes(16), proof = r.bytes(32);
    std::shared_ptr<Session> s;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        s = session_;
    }
    if (!s || s->closed || !constant_time_equal(sid, s->keys.session_id) ||
        !constant_time_equal(proof, s->keys.attach_proof(channel)) ||
        (channel != proto::CHANNEL_VIDEO && channel != proto::CHANNEL_AUDIO)) {
        uint8_t no = 1;
        ch->write(&no, 1);
        return;
    }
    uint8_t ok = 0;
    ch->write(&ok, 1);
    if (s->keys.encrypted) ch->set_keys({}, channel == proto::CHANNEL_VIDEO ? s->keys.video_p2c : s->keys.audio_p2c);
    ch->stream().set_recv_timeout(0);
    ch->stream().set_buffers(0, 4 * 1024 * 1024);
    {
        std::lock_guard<std::mutex> lock(s->media_mutex);
        if (s->closed) return;
        s->media.push_back(ch.get());
    }
    try {
        media_loop(*ch, channel);
    } catch (const std::exception& e) {
        if (!s->closed) log(std::string(channel == proto::CHANNEL_VIDEO ? "video" : "audio") + " channel: " + e.what());
    }
    std::lock_guard<std::mutex> lock(s->media_mutex);
    for (auto it = s->media.begin(); it != s->media.end(); ++it)
        if (*it == ch.get()) {
            s->media.erase(it);
            break;
        }
}

void Server::media_loop(RecordChannel& ch, int channel) {
    Bytes rec;
    while (ch.read(rec)) {
        if (rec.empty()) continue;
        Reader r(rec);
        unsigned type = r.u8();
        if (type == proto::MEDIA_CONFIG) {
            uint32_t codec = r.u32();
            if (channel == proto::CHANNEL_VIDEO) {
                int w = int(r.u16()), h = int(r.u16());
                sink_.on_video_config(codec, w, h);
            } else {
                int rate = int(r.u32());
                int chn = int(r.u8());
                Bytes extra = r.bytes(r.u16());
                sink_.on_audio_config(codec, rate, chn, extra);
            }
        } else if (type == proto::MEDIA_PACKET) {
            int flags = int(r.u8());
            uint64_t pts = r.u64();
            if (channel == proto::CHANNEL_VIDEO) sink_.on_video_packet(flags, pts, r.cursor(), r.remaining());
            else sink_.on_audio_packet(flags, pts, r.cursor(), r.remaining());
        }
    }
}

}  // namespace dx
