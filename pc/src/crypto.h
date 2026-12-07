// Small, dependency-free crypto for the Dexium protocol: SHA-256, HMAC, HKDF, X25519 and
// ChaCha20-Poly1305. Mirrors android/protocol (Java); both are tested against RFC vectors.
#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace dx {

using Bytes = std::vector<uint8_t>;

Bytes sha256(const uint8_t* data, size_t len);
Bytes sha256(const Bytes& data);
Bytes hmac_sha256(const Bytes& key, const Bytes& data);
Bytes hkdf_extract(const Bytes& salt, const Bytes& ikm);
Bytes hkdf_expand(const Bytes& prk, const Bytes& info, size_t length);

// X25519 (RFC 7748). Keys are 32 bytes.
void x25519(uint8_t out[32], const uint8_t scalar[32], const uint8_t point[32]);
void x25519_public_key(uint8_t out[32], const uint8_t priv[32]);
Bytes x25519_generate_private_key();

// ChaCha20-Poly1305 (RFC 8439) with a 12-byte nonce.
Bytes aead_seal(const uint8_t key[32], const uint8_t nonce[12], const uint8_t* plain, size_t len);
// Returns false if the tag doesn't verify.
bool aead_open(const uint8_t key[32], const uint8_t nonce[12], const uint8_t* sealed, size_t len, Bytes& out);
void poly1305(uint8_t tag[16], const uint8_t* msg, size_t len, const uint8_t key[32]);

// Cryptographically secure random bytes from the OS.
void random_bytes(uint8_t* out, size_t len);
Bytes random_bytes(size_t len);

bool constant_time_equal(const Bytes& a, const Bytes& b);
std::string to_hex(const Bytes& b);
Bytes from_hex(const std::string& s);  // throws std::invalid_argument
Bytes concat(std::initializer_list<const Bytes*> parts);
Bytes utf8(const std::string& s);

// One direction of an encrypted channel: nonce = 4 zero bytes | u64 big-endian counter.
class Aead {
public:
    explicit Aead(const Bytes& key);
    Bytes seal(const uint8_t* data, size_t len);
    bool open(const uint8_t* data, size_t len, Bytes& out);

private:
    void next_nonce(uint8_t nonce[12]);
    std::array<uint8_t, 32> key_{};
    uint64_t counter_ = 0;
};

}  // namespace dx
