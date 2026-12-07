// PC side of the Dexium handshake (see Handshake.java for the phone side and the full description).
#pragma once

#include <functional>
#include <string>

#include "crypto.h"
#include "record.h"

namespace dx {

struct SessionKeys {
    bool encrypted = false;
    Bytes control_p2c, control_c2p, video_p2c, audio_p2c, attach_key, session_id, pairing_key;
    Bytes attach_proof(int channel) const;
};

struct Hello {
    int version = 0, mode = 0, flags = 0;
    Bytes phone_id;  // 16 bytes
    std::string phone_name;
    bool encrypt() const;
    bool pair_only() const;
};

// Decides how to answer a HELLO: a status and, for STATUS_OK, the pre-shared key.
struct PskDecision {
    int status = 0;
    Bytes psk;
};

struct HandshakeError : std::runtime_error {
    HandshakeError(const std::string& msg, bool wrong_secret = false) : std::runtime_error(msg), wrong_secret(wrong_secret) {}
    bool wrong_secret;  // the phone's confirmation didn't verify (wrong code/key/token)
};

// Parses a HELLO record. Throws HandshakeError if it isn't one.
Hello parse_hello(const Bytes& record);

// Runs the handshake after `hello_record` was read from `channel`. Installs the control keys.
SessionKeys run_pc_handshake(RecordChannel& channel, const Bytes& hello_record, const Hello& hello, const Bytes& pc_id,
                             const std::string& pc_name, const std::function<PskDecision(const Hello&)>& decide);

// Pairing code -> pre-shared key: SHA-256("dexium-pairing-code:" + code)
Bytes pairing_code_key(const std::string& code);

}  // namespace dx
