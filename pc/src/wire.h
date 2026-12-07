// Big-endian message building and parsing; mirrors Wire.java.
#pragma once

#include <cstdint>
#include <cstring>
#include <stdexcept>
#include <string>
#include <vector>

#include "crypto.h"

namespace dx {

struct WireError : std::runtime_error {
    using std::runtime_error::runtime_error;
};

class Writer {
public:
    Writer& u8(unsigned v) { b_.push_back(uint8_t(v)); return *this; }
    Writer& u16(unsigned v) { u8(v >> 8); return u8(v); }
    Writer& i32(int32_t v) { return u32(uint32_t(v)); }
    Writer& u32(uint32_t v) { u8(v >> 24); u8(v >> 16); u8(v >> 8); return u8(v); }
    Writer& u64(uint64_t v) { for (int i = 7; i >= 0; i--) u8(unsigned(v >> (8 * i))); return *this; }
    Writer& f32(float f) { uint32_t v; std::memcpy(&v, &f, 4); return u32(v); }
    Writer& bytes(const uint8_t* p, size_t n) { b_.insert(b_.end(), p, p + n); return *this; }
    Writer& bytes(const Bytes& v) { return bytes(v.data(), v.size()); }
    Writer& raw(const char* s) { return bytes(reinterpret_cast<const uint8_t*>(s), std::strlen(s)); }
    Writer& str16(const std::string& s) {
        size_t n = s.size() > 0xFFFF ? 0xFFFF : s.size();
        u16(unsigned(n));
        return bytes(reinterpret_cast<const uint8_t*>(s.data()), n);
    }
    Writer& str32(const std::string& s) {
        u32(uint32_t(s.size()));
        return bytes(reinterpret_cast<const uint8_t*>(s.data()), s.size());
    }
    Bytes& data() { return b_; }
    Bytes take() { return std::move(b_); }

private:
    Bytes b_;
};

class Reader {
public:
    Reader(const uint8_t* p, size_t n) : p_(p), n_(n) {}
    explicit Reader(const Bytes& b) : p_(b.data()), n_(b.size()) {}

    unsigned u8() { need(1); return p_[i_++]; }
    unsigned u16() { unsigned v = u8() << 8; return v | u8(); }
    uint32_t u32() { uint32_t v = 0; for (int k = 0; k < 4; k++) v = v << 8 | u8(); return v; }
    int32_t i32() { return int32_t(u32()); }
    uint64_t u64() { uint64_t v = 0; for (int k = 0; k < 8; k++) v = v << 8 | u8(); return v; }
    float f32() { uint32_t v = u32(); float f; std::memcpy(&f, &v, 4); return f; }
    Bytes bytes(size_t n) { need(n); Bytes b(p_ + i_, p_ + i_ + n); i_ += n; return b; }
    const uint8_t* skip(size_t n) { need(n); const uint8_t* p = p_ + i_; i_ += n; return p; }
    std::string str16() { size_t n = u16(); need(n); std::string s(reinterpret_cast<const char*>(p_ + i_), n); i_ += n; return s; }
    std::string str32() { size_t n = u32(); need(n); std::string s(reinterpret_cast<const char*>(p_ + i_), n); i_ += n; return s; }
    bool magic(const char* m) { size_t n = std::strlen(m); need(n); bool ok = std::memcmp(p_ + i_, m, n) == 0; i_ += n; return ok; }
    size_t remaining() const { return n_ - i_; }
    const uint8_t* cursor() const { return p_ + i_; }

private:
    void need(size_t n) const { if (n_ - i_ < n) throw WireError("truncated message"); }
    const uint8_t* p_;
    size_t n_, i_ = 0;
};

}  // namespace dx
