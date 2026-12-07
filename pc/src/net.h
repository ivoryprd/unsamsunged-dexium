// Minimal cross-platform TCP/UDP sockets (Winsock / BSD sockets).
#pragma once

#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <vector>

namespace dx::net {

struct NetError : std::runtime_error {
    using std::runtime_error::runtime_error;
};

#ifdef _WIN32
using Handle = uintptr_t;
#else
using Handle = int;
#endif

void init();  // call once before using sockets

class Socket {
public:
    Socket() = default;
    explicit Socket(Handle h) : h_(h) {}
    Socket(Socket&& o) noexcept : h_(o.h_) { o.h_ = invalid(); }
    Socket& operator=(Socket&& o) noexcept;
    Socket(const Socket&) = delete;
    Socket& operator=(const Socket&) = delete;
    ~Socket() { close(); }

    bool valid() const { return h_ != invalid(); }
    void close();
    // Unblocks other threads waiting on this socket without releasing the handle.
    void shutdown();
    Handle handle() const { return h_; }
    static Handle invalid();

protected:
    Handle h_ = invalid();
};

class TcpStream : public Socket {
public:
    TcpStream() = default;
    explicit TcpStream(Handle h) : Socket(h) {}
    void send_all(const uint8_t* data, size_t len);
    // Returns bytes read (>0), or 0 at end of stream. Throws on error/timeout.
    size_t recv_some(uint8_t* data, size_t len);
    void set_nodelay(bool on);
    void set_recv_timeout(int ms);  // 0 = none
    void set_buffers(int send_bytes, int recv_bytes);
    std::string peer_address() const;
    bool peer_is_loopback() const;
};

class TcpListener : public Socket {
public:
    // Binds to all interfaces (IPv4). port 0 picks a free port.
    void listen(uint16_t port);
    TcpStream accept();  // throws NetError when closed
    uint16_t port() const;
};

struct UdpPeer {
    uint32_t ip = 0;  // host byte order
    uint16_t port = 0;
};

class UdpSocket : public Socket {
public:
    void bind(uint16_t port, bool broadcast);
    // Returns -1 on timeout.
    int recv_from(uint8_t* buf, size_t len, UdpPeer& from, int timeout_ms);
    void send_to(const uint8_t* buf, size_t len, const UdpPeer& to);
};

// Non-loopback IPv4 addresses of this machine, as dotted strings.
std::vector<std::string> local_addresses();
std::string host_name();

}  // namespace dx::net
