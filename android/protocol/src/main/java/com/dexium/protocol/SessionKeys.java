package com.dexium.protocol;

/** Keys derived by the handshake. "p2c" = phone to PC, "c2p" = PC to phone. */
public final class SessionKeys {
    public final boolean encrypted;
    public final byte[] controlP2c, controlC2p, videoP2c, audioP2c;
    public final byte[] attachKey;
    public final byte[] sessionId;
    /** Long-term key to store after a successful pairing handshake. */
    public final byte[] pairingKey;
    public final byte[] pcId;
    public final String pcName;

    SessionKeys(boolean encrypted, byte[] prk, byte[] th, byte[] pcId, String pcName) {
        this.encrypted = encrypted;
        this.controlP2c = Handshake.derive(prk, "control-p2c", th, 32);
        this.controlC2p = Handshake.derive(prk, "control-c2p", th, 32);
        this.videoP2c = Handshake.derive(prk, "video-p2c", th, 32);
        this.audioP2c = Handshake.derive(prk, "audio-p2c", th, 32);
        this.attachKey = Handshake.derive(prk, "attach", th, 32);
        this.sessionId = Handshake.derive(prk, "session-id", th, 16);
        this.pairingKey = Handshake.derive(prk, "pairing-key", th, 32);
        this.pcId = pcId;
        this.pcName = pcName;
    }

    /** Proof sent when opening the video or audio channel. */
    public byte[] attachProof(int channel) {
        return Crypto.hmac(attachKey, Protocol.ATTACH_MAGIC, new byte[] {(byte) channel}, sessionId);
    }
}
