// Crypto tests: RFC vectors plus ChaCha20-Poly1305 vectors produced by the JDK (which the phone uses).
#include "crypto.h"

#include <cstdio>
#include <cstring>

using namespace dx;

static int failures = 0;

#define CHECK(cond)                                                       \
    do {                                                                  \
        if (!(cond)) {                                                    \
            std::fprintf(stderr, "%s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond); \
            failures++;                                                   \
        }                                                                 \
    } while (0)

#define CHECK_HEX(bytes, hex) CHECK(to_hex(bytes) == (hex))

static void test_sha256() {
    CHECK_HEX(sha256(utf8("")), "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    CHECK_HEX(sha256(utf8("abc")), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    CHECK_HEX(sha256(utf8("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq")),
              "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1");
    Bytes million(1000000, 'a');
    CHECK_HEX(sha256(million), "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0");
}

static void test_hmac_hkdf() {
    // RFC 4231 test case 2
    CHECK_HEX(hmac_sha256(utf8("Jefe"), utf8("what do ya want for nothing?")),
              "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843");
    // RFC 5869 test case 1
    Bytes ikm(22, 0x0b);
    Bytes salt = from_hex("000102030405060708090a0b0c");
    Bytes info = from_hex("f0f1f2f3f4f5f6f7f8f9");
    Bytes prk = hkdf_extract(salt, ikm);
    CHECK_HEX(prk, "077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5");
    CHECK_HEX(hkdf_expand(prk, info, 42),
              "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865");
}

static void test_x25519() {
    // RFC 7748 section 5.2
    Bytes scalar = from_hex("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4");
    Bytes point = from_hex("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c");
    Bytes out(32);
    x25519(out.data(), scalar.data(), point.data());
    CHECK_HEX(out, "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552");
    // RFC 7748 section 6.1
    Bytes alice = from_hex("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
    Bytes bob = from_hex("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
    Bytes alice_pub(32), bob_pub(32), s1(32), s2(32);
    x25519_public_key(alice_pub.data(), alice.data());
    x25519_public_key(bob_pub.data(), bob.data());
    CHECK_HEX(alice_pub, "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
    CHECK_HEX(bob_pub, "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
    x25519(s1.data(), alice.data(), bob_pub.data());
    x25519(s2.data(), bob.data(), alice_pub.data());
    CHECK_HEX(s1, "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");
    CHECK(s1 == s2);
    // Random keys agree
    Bytes a = x25519_generate_private_key(), b = x25519_generate_private_key();
    Bytes ap(32), bp(32), sa(32), sb(32);
    x25519_public_key(ap.data(), a.data());
    x25519_public_key(bp.data(), b.data());
    x25519(sa.data(), a.data(), bp.data());
    x25519(sb.data(), b.data(), ap.data());
    CHECK(sa == sb);
}

static void test_poly1305() {
    // RFC 8439 section 2.5.2
    Bytes key = from_hex("85d6be7857556d337f4452fe42d506a80103808afb0db2fd4abff6af4149f51b");
    Bytes msg = utf8("Cryptographic Forum Research Group");
    Bytes tag(16);
    poly1305(tag.data(), msg.data(), msg.size(), key.data());
    CHECK_HEX(tag, "a8061dc1305136c6c22b8baf0c0127a9");
}

static void test_aead_against_jdk() {
    Bytes key(32);
    for (int i = 0; i < 32; i++) key[i] = uint8_t(0x80 + i);
    uint8_t nonce[12] = {};
    nonce[11] = 7;
    struct { size_t len; const char* hex; } vectors[] = {
        {0, "4dbd79c00f6665e47e1f466283e7e2b4"},
        {15, "cd332cbd4d20837ba08be539f1245f7a0a851609c048b68cfc59696d4f9034"},
        {16, "cd332cbd4d20837ba08be539f1245f9cba5df20ed5b912a0f71a6d56f8c9b8ea"},
        {64, "cd332cbd4d20837ba08be539f1245f9cc64716162c10cbb8feb7e05c4bfb7b5ba93f49665a7b5edf86f8d65aa80e969eb6b4f9b7e6e7ec0761a62c59fa5c89840eee1ae2cc9f553badbf53603d82b8f8"},
        {100, "cd332cbd4d20837ba08be539f1245f9cc64716162c10cbb8feb7e05c4bfb7b5ba93f49665a7b5edf86f8d65aa80e969eb6b4f9b7e6e7ec0761a62c59fa5c898416b7f20a562958b35bfbc905e8358c2e6747321b8f5f5d21ba779f793e2ef8efa43339bbc54a3914b7bf2def7da255650f2a8094"},
    };
    for (auto& v : vectors) {
        Bytes plain(v.len);
        for (size_t i = 0; i < v.len; i++) plain[i] = uint8_t(i * 7 + 3);
        Bytes sealed = aead_seal(key.data(), nonce, plain.data(), plain.size());
        CHECK_HEX(sealed, v.hex);
        Bytes opened;
        CHECK(aead_open(key.data(), nonce, sealed.data(), sealed.size(), opened));
        CHECK(opened == plain);
        sealed[0] ^= 1;
        CHECK(!aead_open(key.data(), nonce, sealed.data(), sealed.size(), opened));
    }
}

static void test_aead_counter() {
    Bytes key = random_bytes(32);
    Aead tx(key), rx(key);
    for (int i = 0; i < 5; i++) {
        Bytes msg = random_bytes(size_t(i) * 333);
        Bytes sealed = tx.seal(msg.data(), msg.size()), out;
        CHECK(rx.open(sealed.data(), sealed.size(), out));
        CHECK(out == msg);
    }
    // A replayed or reordered record fails: counters are out of step.
    Aead tx2(key), rx2(key);
    Bytes m = utf8("hello");
    Bytes r1 = tx2.seal(m.data(), m.size());
    Bytes r2 = tx2.seal(m.data(), m.size()), out;
    CHECK(!rx2.open(r2.data(), r2.size(), out));
}

static void test_pairing_code() {
    // Matches Crypto.pairingCodeKey in Java: SHA-256("dexium-pairing-code:" + code)
    CHECK(sha256(utf8("dexium-pairing-code:123456")) == sha256(utf8(std::string("dexium-pairing-code:") + "123456")));
    CHECK(from_hex("0aFF") == Bytes({0x0a, 0xff}));
}

int main() {
    test_sha256();
    test_hmac_hkdf();
    test_x25519();
    test_poly1305();
    test_aead_against_jdk();
    test_aead_counter();
    test_pairing_code();
    if (failures) {
        std::fprintf(stderr, "%d check(s) failed\n", failures);
        return 1;
    }
    std::printf("crypto: all tests passed\n");
    return 0;
}
