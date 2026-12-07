// Length-prefixed records over a TCP stream (u32 BE length | body), sealed with
// ChaCha20-Poly1305 once keys are installed. Mirrors RecordChannel.java.
// Writes are thread-safe; reads must come from a single thread.
#pragma once

#include <memory>
#include <mutex>

#include "crypto.h"
#include "net.h"

namespace dx {

class RecordChannel {
public:
    explicit RecordChannel(net::TcpStream stream);

    // Null/empty key keeps that direction in plaintext.
    void set_keys(const Bytes& send_key, const Bytes& recv_key);
    void write(const uint8_t* data, size_t len);
    void write(const Bytes& b) { write(b.data(), b.size()); }
    // Reads one record into `out`. Returns false at a clean end of stream; throws on errors.
    bool read(Bytes& out);
    Bytes read_or_throw();

    void shutdown() { stream_.shutdown(); }
    net::TcpStream& stream() { return stream_; }
    uint64_t bytes_received() const { return bytes_in_; }

private:
    bool fill(size_t need);  // ensure `need` buffered bytes; false at EOF before any byte
    net::TcpStream stream_;
    std::mutex write_mutex_;
    std::unique_ptr<Aead> send_, recv_;
    Bytes buf_;
    size_t pos_ = 0, end_ = 0;
    Bytes scratch_;
    uint64_t bytes_in_ = 0;
};

}  // namespace dx
