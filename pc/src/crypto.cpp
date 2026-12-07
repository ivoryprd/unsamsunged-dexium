#include "crypto.h"

#include <cstring>
#include <stdexcept>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#else
#include <fstream>
#endif

namespace dx {

// ---------------------------------------------------------------- SHA-256

namespace {

constexpr uint32_t K256[64] = {
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};

inline uint32_t rotr(uint32_t x, int n) { return (x >> n) | (x << (32 - n)); }

void sha256_block(uint32_t h[8], const uint8_t* p) {
    uint32_t w[64];
    for (int i = 0; i < 16; i++)
        w[i] = uint32_t(p[4 * i]) << 24 | uint32_t(p[4 * i + 1]) << 16 | uint32_t(p[4 * i + 2]) << 8 | p[4 * i + 3];
    for (int i = 16; i < 64; i++) {
        uint32_t s0 = rotr(w[i - 15], 7) ^ rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
        uint32_t s1 = rotr(w[i - 2], 17) ^ rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
    for (int i = 0; i < 64; i++) {
        uint32_t S1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25);
        uint32_t ch = (e & f) ^ (~e & g);
        uint32_t t1 = hh + S1 + ch + K256[i] + w[i];
        uint32_t S0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22);
        uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
        uint32_t t2 = S0 + maj;
        hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
    }
    h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
}

}  // namespace

Bytes sha256(const uint8_t* data, size_t len) {
    uint32_t h[8] = {0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
    size_t full = len / 64;
    for (size_t i = 0; i < full; i++) sha256_block(h, data + 64 * i);
    uint8_t tail[128] = {};
    size_t rem = len - full * 64;
    if (rem) std::memcpy(tail, data + full * 64, rem);
    tail[rem] = 0x80;
    size_t tail_len = rem + 1 + 8 <= 64 ? 64 : 128;
    uint64_t bits = uint64_t(len) * 8;
    for (int i = 0; i < 8; i++) tail[tail_len - 1 - i] = uint8_t(bits >> (8 * i));
    sha256_block(h, tail);
    if (tail_len == 128) sha256_block(h, tail + 64);
    Bytes out(32);
    for (int i = 0; i < 8; i++) {
        out[4 * i] = uint8_t(h[i] >> 24);
        out[4 * i + 1] = uint8_t(h[i] >> 16);
        out[4 * i + 2] = uint8_t(h[i] >> 8);
        out[4 * i + 3] = uint8_t(h[i]);
    }
    return out;
}

Bytes sha256(const Bytes& data) { return sha256(data.data(), data.size()); }

Bytes hmac_sha256(const Bytes& key_in, const Bytes& data) {
    Bytes key = key_in.size() > 64 ? sha256(key_in) : key_in;
    key.resize(64, 0);
    Bytes inner(64 + data.size()), outer(64 + 32);
    for (int i = 0; i < 64; i++) {
        inner[i] = key[i] ^ 0x36;
        outer[i] = key[i] ^ 0x5c;
    }
    std::memcpy(inner.data() + 64, data.data(), data.size());
    Bytes ih = sha256(inner);
    std::memcpy(outer.data() + 64, ih.data(), 32);
    return sha256(outer);
}

Bytes hkdf_extract(const Bytes& salt, const Bytes& ikm) {
    return hmac_sha256(salt.empty() ? Bytes(32, 0) : salt, ikm);
}

Bytes hkdf_expand(const Bytes& prk, const Bytes& info, size_t length) {
    if (length > 255 * 32) throw std::invalid_argument("hkdf length");
    Bytes out, t;
    for (uint8_t i = 1; out.size() < length; i++) {
        Bytes msg = t;
        msg.insert(msg.end(), info.begin(), info.end());
        msg.push_back(i);
        t = hmac_sha256(prk, msg);
        out.insert(out.end(), t.begin(), t.end());
    }
    out.resize(length);
    return out;
}

// ---------------------------------------------------------------- X25519 (TweetNaCl port)

namespace {

using gf = int64_t[16];

const gf A24 = {0xDB41, 1};

void sel25519(gf p, gf q, int b) {
    int64_t c = ~(int64_t(b) - 1);
    for (int i = 0; i < 16; i++) {
        int64_t t = c & (p[i] ^ q[i]);
        p[i] ^= t;
        q[i] ^= t;
    }
}

void car25519(gf o) {
    for (int i = 0; i < 16; i++) {
        o[i] += int64_t(1) << 16;
        int64_t c = o[i] >> 16;
        if (i < 15) o[i + 1] += c - 1;
        else o[0] += 38 * (c - 1);
        o[i] -= c * (int64_t(1) << 16);
    }
}

void pack25519(uint8_t* o, const gf n) {
    gf m, t;
    for (int i = 0; i < 16; i++) t[i] = n[i];
    car25519(t);
    car25519(t);
    car25519(t);
    for (int j = 0; j < 2; j++) {
        m[0] = t[0] - 0xffed;
        for (int i = 1; i < 15; i++) {
            m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
            m[i - 1] &= 0xffff;
        }
        m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
        int b = int((m[15] >> 16) & 1);
        m[14] &= 0xffff;
        sel25519(t, m, 1 - b);
    }
    for (int i = 0; i < 16; i++) {
        o[2 * i] = uint8_t(t[i] & 0xff);
        o[2 * i + 1] = uint8_t(t[i] >> 8);
    }
}

void unpack25519(gf o, const uint8_t* n) {
    for (int i = 0; i < 16; i++) o[i] = n[2 * i] + (int64_t(n[2 * i + 1]) << 8);
    o[15] &= 0x7fff;
}

void A(gf o, const gf a, const gf b) { for (int i = 0; i < 16; i++) o[i] = a[i] + b[i]; }
void Z(gf o, const gf a, const gf b) { for (int i = 0; i < 16; i++) o[i] = a[i] - b[i]; }

void M(gf o, const gf a, const gf b) {
    int64_t t[31] = {};
    for (int i = 0; i < 16; i++)
        for (int j = 0; j < 16; j++) t[i + j] += a[i] * b[j];
    for (int i = 0; i < 15; i++) t[i] += 38 * t[i + 16];
    for (int i = 0; i < 16; i++) o[i] = t[i];
    car25519(o);
    car25519(o);
}

void inv25519(gf o, const gf in) {
    gf c;
    for (int a = 0; a < 16; a++) c[a] = in[a];
    for (int a = 253; a >= 0; a--) {
        M(c, c, c);
        if (a != 2 && a != 4) M(c, c, in);
    }
    for (int a = 0; a < 16; a++) o[a] = c[a];
}

}  // namespace

void x25519(uint8_t out[32], const uint8_t n[32], const uint8_t p[32]) {
    uint8_t z[32];
    std::memcpy(z, n, 32);
    z[31] = (n[31] & 127) | 64;
    z[0] &= 248;
    gf x, a = {}, b, c = {}, d = {}, e, f;
    unpack25519(x, p);
    for (int i = 0; i < 16; i++) b[i] = x[i];
    a[0] = d[0] = 1;
    for (int i = 254; i >= 0; --i) {
        int r = (z[i >> 3] >> (i & 7)) & 1;
        sel25519(a, b, r);
        sel25519(c, d, r);
        A(e, a, c);
        Z(a, a, c);
        A(c, b, d);
        Z(b, b, d);
        M(d, e, e);
        M(f, a, a);
        M(a, c, a);
        M(c, b, e);
        A(e, a, c);
        Z(a, a, c);
        M(b, a, a);
        Z(c, d, f);
        M(a, c, A24);
        A(a, a, d);
        M(c, c, a);
        M(a, d, f);
        M(d, b, x);
        M(b, e, e);
        sel25519(a, b, r);
        sel25519(c, d, r);
    }
    inv25519(c, c);
    M(a, a, c);
    pack25519(out, a);
}

void x25519_public_key(uint8_t out[32], const uint8_t priv[32]) {
    uint8_t base[32] = {9};
    x25519(out, priv, base);
}

Bytes x25519_generate_private_key() {
    Bytes k = random_bytes(32);
    k[0] &= 248;
    k[31] &= 127;
    k[31] |= 64;
    return k;
}

// ---------------------------------------------------------------- ChaCha20-Poly1305

namespace {

inline uint32_t le32(const uint8_t* p) {
    return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24;
}
inline void put_le32(uint8_t* p, uint32_t v) {
    p[0] = uint8_t(v); p[1] = uint8_t(v >> 8); p[2] = uint8_t(v >> 16); p[3] = uint8_t(v >> 24);
}
inline uint32_t rotl(uint32_t x, int n) { return (x << n) | (x >> (32 - n)); }

#define QR(a, b, c, d) \
    a += b; d ^= a; d = rotl(d, 16); \
    c += d; b ^= c; b = rotl(b, 12); \
    a += b; d ^= a; d = rotl(d, 8);  \
    c += d; b ^= c; b = rotl(b, 7)

void chacha20_block(uint8_t out[64], const uint8_t key[32], uint32_t counter, const uint8_t nonce[12]) {
    uint32_t s[16] = {0x61707865, 0x3320646e, 0x79622d32, 0x6b206574};
    for (int i = 0; i < 8; i++) s[4 + i] = le32(key + 4 * i);
    s[12] = counter;
    for (int i = 0; i < 3; i++) s[13 + i] = le32(nonce + 4 * i);
    uint32_t x[16];
    std::memcpy(x, s, sizeof x);
    for (int i = 0; i < 10; i++) {
        QR(x[0], x[4], x[8], x[12]);
        QR(x[1], x[5], x[9], x[13]);
        QR(x[2], x[6], x[10], x[14]);
        QR(x[3], x[7], x[11], x[15]);
        QR(x[0], x[5], x[10], x[15]);
        QR(x[1], x[6], x[11], x[12]);
        QR(x[2], x[7], x[8], x[13]);
        QR(x[3], x[4], x[9], x[14]);
    }
    for (int i = 0; i < 16; i++) put_le32(out + 4 * i, x[i] + s[i]);
}

void chacha20_xor(uint8_t* out, const uint8_t* in, size_t len, const uint8_t key[32], uint32_t counter, const uint8_t nonce[12]) {
    uint8_t block[64];
    for (size_t off = 0; off < len; off += 64, counter++) {
        chacha20_block(block, key, counter, nonce);
        size_t n = len - off < 64 ? len - off : 64;
        for (size_t i = 0; i < n; i++) out[off + i] = in[off + i] ^ block[i];
    }
}

struct Poly1305 {
    uint32_t r[5], s[4], h[5] = {};

    explicit Poly1305(const uint8_t key[32]) {
        r[0] = le32(key + 0) & 0x3ffffff;
        r[1] = (le32(key + 3) >> 2) & 0x3ffff03;
        r[2] = (le32(key + 6) >> 4) & 0x3ffc0ff;
        r[3] = (le32(key + 9) >> 6) & 0x3f03fff;
        r[4] = (le32(key + 12) >> 8) & 0x00fffff;
        for (int i = 0; i < 4; i++) s[i] = le32(key + 16 + 4 * i);
    }

    void block(const uint8_t m[16], uint32_t hibit) {
        const uint32_t s1 = r[1] * 5, s2 = r[2] * 5, s3 = r[3] * 5, s4 = r[4] * 5;
        h[0] += le32(m + 0) & 0x3ffffff;
        h[1] += (le32(m + 3) >> 2) & 0x3ffffff;
        h[2] += (le32(m + 6) >> 4) & 0x3ffffff;
        h[3] += (le32(m + 9) >> 6) & 0x3ffffff;
        h[4] += (le32(m + 12) >> 8) | hibit;
        uint64_t d0 = uint64_t(h[0]) * r[0] + uint64_t(h[1]) * s4 + uint64_t(h[2]) * s3 + uint64_t(h[3]) * s2 + uint64_t(h[4]) * s1;
        uint64_t d1 = uint64_t(h[0]) * r[1] + uint64_t(h[1]) * r[0] + uint64_t(h[2]) * s4 + uint64_t(h[3]) * s3 + uint64_t(h[4]) * s2;
        uint64_t d2 = uint64_t(h[0]) * r[2] + uint64_t(h[1]) * r[1] + uint64_t(h[2]) * r[0] + uint64_t(h[3]) * s4 + uint64_t(h[4]) * s3;
        uint64_t d3 = uint64_t(h[0]) * r[3] + uint64_t(h[1]) * r[2] + uint64_t(h[2]) * r[1] + uint64_t(h[3]) * r[0] + uint64_t(h[4]) * s4;
        uint64_t d4 = uint64_t(h[0]) * r[4] + uint64_t(h[1]) * r[3] + uint64_t(h[2]) * r[2] + uint64_t(h[3]) * r[1] + uint64_t(h[4]) * r[0];
        uint32_t c = uint32_t(d0 >> 26); h[0] = uint32_t(d0) & 0x3ffffff;
        d1 += c; c = uint32_t(d1 >> 26); h[1] = uint32_t(d1) & 0x3ffffff;
        d2 += c; c = uint32_t(d2 >> 26); h[2] = uint32_t(d2) & 0x3ffffff;
        d3 += c; c = uint32_t(d3 >> 26); h[3] = uint32_t(d3) & 0x3ffffff;
        d4 += c; c = uint32_t(d4 >> 26); h[4] = uint32_t(d4) & 0x3ffffff;
        h[0] += c * 5; c = h[0] >> 26; h[0] &= 0x3ffffff;
        h[1] += c;
    }

    void update(const uint8_t* m, size_t len) {
        while (len >= 16) {
            block(m, 1u << 24);
            m += 16;
            len -= 16;
        }
        if (len) {
            uint8_t last[16] = {};
            std::memcpy(last, m, len);
            last[len] = 1;
            block(last, 0);
        }
    }

    void finish(uint8_t tag[16]) {
        uint32_t c = h[1] >> 26; h[1] &= 0x3ffffff;
        h[2] += c; c = h[2] >> 26; h[2] &= 0x3ffffff;
        h[3] += c; c = h[3] >> 26; h[3] &= 0x3ffffff;
        h[4] += c; c = h[4] >> 26; h[4] &= 0x3ffffff;
        h[0] += c * 5; c = h[0] >> 26; h[0] &= 0x3ffffff;
        h[1] += c;

        uint32_t g0 = h[0] + 5; c = g0 >> 26; g0 &= 0x3ffffff;
        uint32_t g1 = h[1] + c; c = g1 >> 26; g1 &= 0x3ffffff;
        uint32_t g2 = h[2] + c; c = g2 >> 26; g2 &= 0x3ffffff;
        uint32_t g3 = h[3] + c; c = g3 >> 26; g3 &= 0x3ffffff;
        uint32_t g4 = h[4] + c - (1u << 26);

        uint32_t mask = (g4 >> 31) - 1;  // all ones if h >= p
        g0 &= mask; g1 &= mask; g2 &= mask; g3 &= mask; g4 &= mask;
        mask = ~mask;
        h[0] = (h[0] & mask) | g0;
        h[1] = (h[1] & mask) | g1;
        h[2] = (h[2] & mask) | g2;
        h[3] = (h[3] & mask) | g3;
        h[4] = (h[4] & mask) | g4;

        uint32_t f0 = h[0] | (h[1] << 26);
        uint32_t f1 = (h[1] >> 6) | (h[2] << 20);
        uint32_t f2 = (h[2] >> 12) | (h[3] << 14);
        uint32_t f3 = (h[3] >> 18) | (h[4] << 8);
        uint64_t f = uint64_t(f0) + s[0]; put_le32(tag + 0, uint32_t(f));
        f = uint64_t(f1) + s[1] + (f >> 32); put_le32(tag + 4, uint32_t(f));
        f = uint64_t(f2) + s[2] + (f >> 32); put_le32(tag + 8, uint32_t(f));
        f = uint64_t(f3) + s[3] + (f >> 32); put_le32(tag + 12, uint32_t(f));
    }
};

void aead_tag(uint8_t tag[16], const uint8_t key[32], const uint8_t nonce[12], const uint8_t* ct, size_t len) {
    uint8_t block0[64];
    chacha20_block(block0, key, 0, nonce);
    Poly1305 p(block0);  // first 32 bytes are the one-time key
    // No additional data: AAD is empty, so only the ciphertext (padded) and the lengths are MACed.
    size_t full = len & ~size_t(15);
    p.update(ct, full);
    if (len > full) {
        uint8_t pad[16] = {};
        std::memcpy(pad, ct + full, len - full);
        p.block(pad, 1u << 24);
    }
    uint8_t lens[16] = {};
    uint64_t l = len;
    for (int i = 0; i < 8; i++) lens[8 + i] = uint8_t(l >> (8 * i));
    p.block(lens, 1u << 24);
    p.finish(tag);
}

}  // namespace

void poly1305(uint8_t tag[16], const uint8_t* msg, size_t len, const uint8_t key[32]) {
    Poly1305 p(key);
    p.update(msg, len);
    p.finish(tag);
}

Bytes aead_seal(const uint8_t key[32], const uint8_t nonce[12], const uint8_t* plain, size_t len) {
    Bytes out(len + 16);
    chacha20_xor(out.data(), plain, len, key, 1, nonce);
    aead_tag(out.data() + len, key, nonce, out.data(), len);
    return out;
}

bool aead_open(const uint8_t key[32], const uint8_t nonce[12], const uint8_t* sealed, size_t len, Bytes& out) {
    if (len < 16) return false;
    size_t ct_len = len - 16;
    uint8_t tag[16];
    aead_tag(tag, key, nonce, sealed, ct_len);
    uint8_t diff = 0;
    for (int i = 0; i < 16; i++) diff |= tag[i] ^ sealed[ct_len + i];
    if (diff) return false;
    out.resize(ct_len);
    chacha20_xor(out.data(), sealed, ct_len, key, 1, nonce);
    return true;
}

Aead::Aead(const Bytes& key) {
    if (key.size() != 32) throw std::invalid_argument("aead key must be 32 bytes");
    std::memcpy(key_.data(), key.data(), 32);
}

void Aead::next_nonce(uint8_t nonce[12]) {
    std::memset(nonce, 0, 12);
    uint64_t c = counter_++;
    for (int i = 0; i < 8; i++) nonce[11 - i] = uint8_t(c >> (8 * i));
}

Bytes Aead::seal(const uint8_t* data, size_t len) {
    uint8_t nonce[12];
    next_nonce(nonce);
    return aead_seal(key_.data(), nonce, data, len);
}

bool Aead::open(const uint8_t* data, size_t len, Bytes& out) {
    uint8_t nonce[12];
    next_nonce(nonce);
    return aead_open(key_.data(), nonce, data, len, out);
}

// ---------------------------------------------------------------- helpers

void random_bytes(uint8_t* out, size_t len) {
    if (len == 0) return;  // BCryptGenRandom rejects empty (null) buffers
#ifdef _WIN32
    if (BCryptGenRandom(nullptr, out, ULONG(len), BCRYPT_USE_SYSTEM_PREFERRED_RNG) != 0)
        throw std::runtime_error("BCryptGenRandom failed");
#else
    std::ifstream f("/dev/urandom", std::ios::binary);
    if (!f.read(reinterpret_cast<char*>(out), std::streamsize(len))) throw std::runtime_error("cannot read /dev/urandom");
#endif
}

Bytes random_bytes(size_t len) {
    Bytes b(len);
    random_bytes(b.data(), len);
    return b;
}

bool constant_time_equal(const Bytes& a, const Bytes& b) {
    if (a.size() != b.size()) return false;
    uint8_t d = 0;
    for (size_t i = 0; i < a.size(); i++) d |= a[i] ^ b[i];
    return d == 0;
}

std::string to_hex(const Bytes& b) {
    static const char* digits = "0123456789abcdef";
    std::string s;
    s.reserve(b.size() * 2);
    for (uint8_t x : b) {
        s.push_back(digits[x >> 4]);
        s.push_back(digits[x & 15]);
    }
    return s;
}

Bytes from_hex(const std::string& s) {
    auto nib = [](char c) -> int {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        throw std::invalid_argument("bad hex");
    };
    if (s.size() % 2) throw std::invalid_argument("odd hex length");
    Bytes b(s.size() / 2);
    for (size_t i = 0; i < b.size(); i++) b[i] = uint8_t(nib(s[2 * i]) << 4 | nib(s[2 * i + 1]));
    return b;
}

Bytes concat(std::initializer_list<const Bytes*> parts) {
    Bytes out;
    for (auto* p : parts) out.insert(out.end(), p->begin(), p->end());
    return out;
}

Bytes utf8(const std::string& s) { return Bytes(s.begin(), s.end()); }

}  // namespace dx
