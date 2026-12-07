#include "handshake.h"

#include "protocol.h"
#include "wire.h"

namespace dx {

namespace {

Bytes derive(const Bytes& prk, const char* label, const Bytes& th, size_t len) {
    Bytes info = utf8(std::string("dexium/v1/") + label);
    info.insert(info.end(), th.begin(), th.end());
    return hkdf_expand(prk, info, len);
}

}  // namespace

bool Hello::encrypt() const { return flags & proto::FLAG_ENCRYPT; }
bool Hello::pair_only() const { return flags & proto::FLAG_PAIR_ONLY; }

Bytes SessionKeys::attach_proof(int channel) const {
    Bytes msg = utf8(proto::ATTACH_MAGIC);
    msg.push_back(uint8_t(channel));
    msg.insert(msg.end(), session_id.begin(), session_id.end());
    return hmac_sha256(attach_key, msg);
}

Bytes pairing_code_key(const std::string& code) {
    size_t a = code.find_first_not_of(" \t\r\n"), b = code.find_last_not_of(" \t\r\n");
    std::string trimmed = a == std::string::npos ? "" : code.substr(a, b - a + 1);
    return sha256(utf8("dexium-pairing-code:" + trimmed));
}

Hello parse_hello(const Bytes& record) {
    try {
        Reader r(record);
        if (!r.magic(proto::MAGIC)) throw HandshakeError("not a Dexium phone");
        Hello h;
        h.version = int(r.u8());
        h.mode = int(r.u8());
        h.flags = int(r.u8());
        h.phone_id = r.bytes(16);
        r.skip(32 + 16);  // ephemeral key and nonce, read again in the handshake
        h.phone_name = r.str16();
        return h;
    } catch (const WireError&) {
        throw HandshakeError("malformed HELLO");
    }
}

SessionKeys run_pc_handshake(RecordChannel& channel, const Bytes& hello_record, const Hello& hello, const Bytes& pc_id,
                             const std::string& pc_name, const std::function<PskDecision(const Hello&)>& decide) {
    Reader r(hello_record);
    r.skip(4 + 3 + 16);
    Bytes phone_eph = r.bytes(32);

    PskDecision d;
    if (hello.version != proto::VERSION) d.status = proto::STATUS_BAD_VERSION;
    else d = decide(hello);

    Bytes eph_priv = x25519_generate_private_key();
    Bytes eph_pub(32);
    x25519_public_key(eph_pub.data(), eph_priv.data());

    Writer w;
    w.raw(proto::MAGIC).u8(proto::VERSION).u8(unsigned(d.status)).bytes(pc_id).bytes(eph_pub).bytes(random_bytes(16)).str16(pc_name);
    Bytes welcome = w.take();
    channel.write(welcome);
    if (d.status != proto::STATUS_OK) throw HandshakeError(std::string("refused phone: ") + proto::status_text(d.status));

    Bytes transcript = hello_record;
    transcript.insert(transcript.end(), welcome.begin(), welcome.end());
    Bytes th = sha256(transcript);
    Bytes shared(32);
    x25519(shared.data(), eph_priv.data(), phone_eph.data());
    Bytes zero(32, 0);
    if (shared == zero) throw HandshakeError("invalid phone key");
    Bytes prk = hkdf_extract(d.psk, shared);

    Bytes phone_confirm = channel.read_or_throw();
    if (!constant_time_equal(phone_confirm, hmac_sha256(derive(prk, "confirm-phone", th, 32), th)))
        throw HandshakeError("the phone's key didn't match", true);
    channel.write(hmac_sha256(derive(prk, "confirm-pc", th, 32), th));

    SessionKeys k;
    k.encrypted = hello.encrypt();
    k.control_p2c = derive(prk, "control-p2c", th, 32);
    k.control_c2p = derive(prk, "control-c2p", th, 32);
    k.video_p2c = derive(prk, "video-p2c", th, 32);
    k.audio_p2c = derive(prk, "audio-p2c", th, 32);
    k.attach_key = derive(prk, "attach", th, 32);
    k.session_id = derive(prk, "session-id", th, 16);
    k.pairing_key = derive(prk, "pairing-key", th, 32);
    if (k.encrypted) channel.set_keys(k.control_c2p, k.control_p2c);
    return k;
}

}  // namespace dx
