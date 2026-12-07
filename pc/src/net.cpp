#include "net.h"

#include <cstring>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
using socklen_t = int;
#else
#include <arpa/inet.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <sys/socket.h>
#include <unistd.h>
#include <cerrno>
#include <csignal>
#endif

namespace dx::net {

namespace {

std::string last_error(const char* what) {
#ifdef _WIN32
    return std::string(what) + " failed (WSA error " + std::to_string(WSAGetLastError()) + ")";
#else
    return std::string(what) + " failed: " + std::strerror(errno);
#endif
}

}  // namespace

void init() {
#ifdef _WIN32
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) throw NetError("WSAStartup failed");
#else
    signal(SIGPIPE, SIG_IGN);
#endif
}

Handle Socket::invalid() {
#ifdef _WIN32
    return INVALID_SOCKET;
#else
    return -1;
#endif
}

Socket& Socket::operator=(Socket&& o) noexcept {
    if (this != &o) {
        close();
        h_ = o.h_;
        o.h_ = invalid();
    }
    return *this;
}

void Socket::close() {
    if (!valid()) return;
#ifdef _WIN32
    closesocket(h_);
#else
    ::close(h_);
#endif
    h_ = invalid();
}

void Socket::shutdown() {
    if (!valid()) return;
#ifdef _WIN32
    ::shutdown(h_, SD_BOTH);
#else
    ::shutdown(h_, SHUT_RDWR);
#endif
}

void TcpStream::send_all(const uint8_t* data, size_t len) {
    while (len > 0) {
        int chunk = len > (1 << 30) ? (1 << 30) : int(len);
#ifdef _WIN32
        int n = ::send(h_, reinterpret_cast<const char*>(data), chunk, 0);
#else
        ssize_t n = ::send(h_, data, size_t(chunk), MSG_NOSIGNAL);
        if (n < 0 && errno == EINTR) continue;
#endif
        if (n <= 0) throw NetError(last_error("send"));
        data += n;
        len -= size_t(n);
    }
}

size_t TcpStream::recv_some(uint8_t* data, size_t len) {
    for (;;) {
        int chunk = len > (1 << 30) ? (1 << 30) : int(len);
#ifdef _WIN32
        int n = ::recv(h_, reinterpret_cast<char*>(data), chunk, 0);
#else
        ssize_t n = ::recv(h_, data, size_t(chunk), 0);
        if (n < 0 && errno == EINTR) continue;
#endif
        if (n < 0) throw NetError(last_error("recv"));
        return size_t(n);
    }
}

void TcpStream::set_nodelay(bool on) {
    int v = on ? 1 : 0;
    setsockopt(h_, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&v), sizeof v);
}

void TcpStream::set_recv_timeout(int ms) {
#ifdef _WIN32
    DWORD v = DWORD(ms);
    setsockopt(h_, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&v), sizeof v);
#else
    timeval tv{ms / 1000, (ms % 1000) * 1000};
    setsockopt(h_, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof tv);
#endif
}

void TcpStream::set_buffers(int send_bytes, int recv_bytes) {
    if (send_bytes > 0) setsockopt(h_, SOL_SOCKET, SO_SNDBUF, reinterpret_cast<const char*>(&send_bytes), sizeof send_bytes);
    if (recv_bytes > 0) setsockopt(h_, SOL_SOCKET, SO_RCVBUF, reinterpret_cast<const char*>(&recv_bytes), sizeof recv_bytes);
}

std::string TcpStream::peer_address() const {
    sockaddr_in a{};
    socklen_t len = sizeof a;
    if (getpeername(h_, reinterpret_cast<sockaddr*>(&a), &len) != 0) return "?";
    char buf[INET_ADDRSTRLEN] = "?";
    inet_ntop(AF_INET, &a.sin_addr, buf, sizeof buf);
    return buf;
}

bool TcpStream::peer_is_loopback() const {
    sockaddr_in a{};
    socklen_t len = sizeof a;
    if (getpeername(h_, reinterpret_cast<sockaddr*>(&a), &len) != 0) return false;
    return (ntohl(a.sin_addr.s_addr) >> 24) == 127;
}

void TcpListener::listen(uint16_t port) {
    close();
    h_ = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (!valid()) throw NetError(last_error("socket"));
#ifndef _WIN32
    int one = 1;
    setsockopt(h_, SOL_SOCKET, SO_REUSEADDR, &one, sizeof one);
#endif
    sockaddr_in a{};
    a.sin_family = AF_INET;
    a.sin_port = htons(port);
    a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (::bind(h_, reinterpret_cast<sockaddr*>(&a), sizeof a) != 0) throw NetError(last_error("bind"));
    if (::listen(h_, 8) != 0) throw NetError(last_error("listen"));
}

TcpStream TcpListener::accept() {
    for (;;) {
        Handle c = ::accept(h_, nullptr, nullptr);
        if (c != invalid()) {
            TcpStream s(c);
            s.set_nodelay(true);
            return s;
        }
#ifndef _WIN32
        if (errno == EINTR) continue;
#endif
        throw NetError(last_error("accept"));
    }
}

uint16_t TcpListener::port() const {
    sockaddr_in a{};
    socklen_t len = sizeof a;
    getsockname(h_, reinterpret_cast<sockaddr*>(&a), &len);
    return ntohs(a.sin_port);
}

void UdpSocket::bind(uint16_t port, bool broadcast) {
    close();
    h_ = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (!valid()) throw NetError(last_error("socket"));
    int one = 1;
    setsockopt(h_, SOL_SOCKET, SO_REUSEADDR, reinterpret_cast<const char*>(&one), sizeof one);
    if (broadcast) setsockopt(h_, SOL_SOCKET, SO_BROADCAST, reinterpret_cast<const char*>(&one), sizeof one);
    sockaddr_in a{};
    a.sin_family = AF_INET;
    a.sin_port = htons(port);
    a.sin_addr.s_addr = htonl(INADDR_ANY);
    if (::bind(h_, reinterpret_cast<sockaddr*>(&a), sizeof a) != 0) throw NetError(last_error("bind udp"));
}

int UdpSocket::recv_from(uint8_t* buf, size_t len, UdpPeer& from, int timeout_ms) {
#ifdef _WIN32
    WSAPOLLFD p{h_, POLLRDNORM, 0};
    int r = WSAPoll(&p, 1, timeout_ms);
#else
    pollfd p{h_, POLLIN, 0};
    int r = ::poll(&p, 1, timeout_ms);
    if (r < 0 && errno == EINTR) return -1;
#endif
    if (r < 0) throw NetError(last_error("poll"));
    if (r == 0) return -1;
    sockaddr_in a{};
    socklen_t alen = sizeof a;
#ifdef _WIN32
    int n = ::recvfrom(h_, reinterpret_cast<char*>(buf), int(len), 0, reinterpret_cast<sockaddr*>(&a), &alen);
#else
    ssize_t n = ::recvfrom(h_, buf, len, 0, reinterpret_cast<sockaddr*>(&a), &alen);
#endif
    if (n < 0) {
#ifdef _WIN32
        // ICMP port-unreachable from an earlier send shows up as WSAECONNRESET on Windows; ignore it.
        if (WSAGetLastError() == WSAECONNRESET) return -1;
#endif
        throw NetError(last_error("recvfrom"));
    }
    from.ip = ntohl(a.sin_addr.s_addr);
    from.port = ntohs(a.sin_port);
    return int(n);
}

void UdpSocket::send_to(const uint8_t* buf, size_t len, const UdpPeer& to) {
    sockaddr_in a{};
    a.sin_family = AF_INET;
    a.sin_port = htons(to.port);
    a.sin_addr.s_addr = htonl(to.ip);
    ::sendto(h_, reinterpret_cast<const char*>(buf), int(len), 0, reinterpret_cast<sockaddr*>(&a), sizeof a);
}

std::vector<std::string> local_addresses() {
    std::vector<std::string> out;
#ifdef _WIN32
    ULONG size = 16 * 1024;
    std::vector<uint8_t> buf(size);
    auto* list = reinterpret_cast<IP_ADAPTER_ADDRESSES*>(buf.data());
    ULONG flags = GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER;
    if (GetAdaptersAddresses(AF_INET, flags, nullptr, list, &size) == ERROR_BUFFER_OVERFLOW) {
        buf.resize(size);
        list = reinterpret_cast<IP_ADAPTER_ADDRESSES*>(buf.data());
    }
    if (GetAdaptersAddresses(AF_INET, flags, nullptr, list, &size) == NO_ERROR) {
        for (auto* ad = list; ad; ad = ad->Next) {
            if (ad->OperStatus != IfOperStatusUp || ad->IfType == IF_TYPE_SOFTWARE_LOOPBACK) continue;
            for (auto* u = ad->FirstUnicastAddress; u; u = u->Next) {
                auto* sin = reinterpret_cast<sockaddr_in*>(u->Address.lpSockaddr);
                char s[INET_ADDRSTRLEN];
                inet_ntop(AF_INET, &sin->sin_addr, s, sizeof s);
                out.emplace_back(s);
            }
        }
    }
#else
    ifaddrs* ifs = nullptr;
    if (getifaddrs(&ifs) == 0) {
        for (auto* i = ifs; i; i = i->ifa_next) {
            if (!i->ifa_addr || i->ifa_addr->sa_family != AF_INET) continue;
            if ((i->ifa_flags & IFF_LOOPBACK) || !(i->ifa_flags & IFF_UP)) continue;
            char s[INET_ADDRSTRLEN];
            inet_ntop(AF_INET, &reinterpret_cast<sockaddr_in*>(i->ifa_addr)->sin_addr, s, sizeof s);
            out.emplace_back(s);
        }
        freeifaddrs(ifs);
    }
#endif
    return out;
}

std::string host_name() {
    char buf[256] = {};
    if (gethostname(buf, sizeof buf - 1) != 0) return "PC";
    std::string s(buf);
    auto dot = s.find('.');
    if (dot != std::string::npos) s.resize(dot);
    return s.empty() ? "PC" : s;
}

}  // namespace dx::net
