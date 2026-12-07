#include "record.h"

#include <cstring>

#include "protocol.h"

namespace dx {

RecordChannel::RecordChannel(net::TcpStream stream) : stream_(std::move(stream)), buf_(256 * 1024) {}

void RecordChannel::set_keys(const Bytes& send_key, const Bytes& recv_key) {
    {
        std::lock_guard<std::mutex> lock(write_mutex_);
        send_ = send_key.empty() ? nullptr : std::make_unique<Aead>(send_key);
    }
    recv_ = recv_key.empty() ? nullptr : std::make_unique<Aead>(recv_key);
}

void RecordChannel::write(const uint8_t* data, size_t len) {
    std::lock_guard<std::mutex> lock(write_mutex_);
    Bytes sealed;
    if (send_) {
        sealed = send_->seal(data, len);
        data = sealed.data();
        len = sealed.size();
    }
    if (len > proto::MAX_RECORD) throw net::NetError("record too large");
    // One send per record: header and body together, so Nagle-free small messages stay one segment.
    scratch_.resize(4 + len);
    scratch_[0] = uint8_t(len >> 24);
    scratch_[1] = uint8_t(len >> 16);
    scratch_[2] = uint8_t(len >> 8);
    scratch_[3] = uint8_t(len);
    std::memcpy(scratch_.data() + 4, data, len);
    stream_.send_all(scratch_.data(), scratch_.size());
}

bool RecordChannel::fill(size_t need) {
    if (end_ - pos_ >= need) return true;
    if (pos_ > 0) {
        std::memmove(buf_.data(), buf_.data() + pos_, end_ - pos_);
        end_ -= pos_;
        pos_ = 0;
    }
    if (buf_.size() < need) buf_.resize(need);
    while (end_ < need) {
        size_t n = stream_.recv_some(buf_.data() + end_, buf_.size() - end_);
        if (n == 0) {
            if (end_ == 0) return false;
            throw net::NetError("connection closed mid-record");
        }
        end_ += n;
        bytes_in_ += n;
    }
    return true;
}

bool RecordChannel::read(Bytes& out) {
    if (!fill(4)) return false;
    const uint8_t* h = buf_.data() + pos_;
    uint32_t len = uint32_t(h[0]) << 24 | uint32_t(h[1]) << 16 | uint32_t(h[2]) << 8 | h[3];
    if (len > proto::MAX_RECORD) throw net::NetError("bad record length");
    pos_ += 4;
    if (!fill(len)) throw net::NetError("connection closed mid-record");
    const uint8_t* body = buf_.data() + pos_;
    pos_ += len;
    if (recv_) {
        if (!recv_->open(body, len, out)) throw net::NetError("record authentication failed");
    } else {
        out.assign(body, body + len);
    }
    return true;
}

Bytes RecordChannel::read_or_throw() {
    Bytes b;
    if (!read(b)) throw net::NetError("connection closed");
    return b;
}

}  // namespace dx
