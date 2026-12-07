package com.dexium.protocol;

import java.io.IOException;

/**
 * Phone side of the Dexium handshake. Both sides contribute an ephemeral X25519 key, and a
 * pre-shared secret (one-time token, stored pairing key, or the 6-digit pairing code) authenticates
 * the exchange: without the secret the confirmation MACs don't verify. Because the session key
 * also depends on the ephemeral DH secret, a passive observer of a pairing can't brute-force the
 * code offline.
 *
 * <pre>
 * HELLO   (phone) = "DXM1" | u8 ver | u8 mode | u8 flags | id[16] | eph[32] | nonce[16] | str16 name
 * WELCOME (PC)    = "DXM1" | u8 ver | u8 status | id[16] | eph[32] | nonce[16] | str16 name
 * th  = SHA-256(HELLO | WELCOME)
 * prk = HKDF-Extract(salt = psk, ikm = X25519(eph_phone, eph_pc))
 * k(label) = HKDF-Expand(prk, "dexium/v1/" | label | th)
 * phone -> PC: HMAC(k("confirm-phone"), th);  PC -> phone: HMAC(k("confirm-pc"), th)
 * </pre>
 */
public final class Handshake {
    private Handshake() {}

    /** Supplies the pre-shared key once the PC is known (from WELCOME). Return null to abort. */
    public interface PskProvider {
        byte[] psk(byte[] pcId, String pcName, int status) throws IOException;
    }

    public static final class Failure extends IOException {
        public final int status;
        public Failure(String message, int status) {
            super(message);
            this.status = status;
        }
    }

    public static SessionKeys runPhone(RecordChannel channel, byte[] phoneId, String phoneName, int mode, boolean encrypt,
                                       boolean pairOnly, PskProvider pskProvider) throws IOException {
        byte[] ephPriv = X25519.generatePrivateKey(Crypto.RANDOM);
        byte[] ephPub = X25519.publicKey(ephPriv);
        int flags = (encrypt ? Protocol.FLAG_ENCRYPT : 0) | (pairOnly ? Protocol.FLAG_PAIR_ONLY : 0);
        byte[] hello = new Wire.Writer()
                .bytes(Protocol.MAGIC).u8(Protocol.VERSION).u8(mode).u8(flags)
                .bytes(phoneId).bytes(ephPub).bytes(Crypto.random(16)).str16(phoneName)
                .toByteArray();
        channel.write(hello);

        byte[] welcome = channel.read();
        Wire.Reader r = new Wire.Reader(welcome);
        byte[] magic = r.bytes(4);
        if (!Crypto.equal(magic, Protocol.MAGIC)) throw new Failure("not a Dexium PC", -1);
        int version = r.u8();
        int status = r.u8();
        byte[] pcId = r.bytes(16);
        byte[] pcEph = r.bytes(32);
        r.bytes(16); // PC nonce, covered by the transcript hash
        String pcName = r.str16();
        if (version != Protocol.VERSION) throw new Failure("PC speaks protocol version " + version, Protocol.STATUS_BAD_VERSION);
        if (status != Protocol.STATUS_OK) throw new Failure(statusText(status), status);

        byte[] psk = pskProvider.psk(pcId, pcName, status);
        if (psk == null) throw new Failure("cancelled", Protocol.STATUS_REFUSED);

        byte[] th = Crypto.sha256(hello, welcome);
        byte[] shared = X25519.sharedSecret(ephPriv, pcEph);
        byte[] prk = Crypto.hkdfExtract(psk, shared);
        channel.write(Crypto.hmac(derive(prk, "confirm-phone", th, 32), th));

        byte[] pcConfirm;
        try {
            pcConfirm = channel.read();
        } catch (IOException e) {
            throw new Failure(mode == Protocol.AUTH_PAIRING ? "wrong pairing code" : "the PC rejected this phone", Protocol.STATUS_REFUSED);
        }
        if (!Crypto.equal(pcConfirm, Crypto.hmac(derive(prk, "confirm-pc", th, 32), th)))
            throw new Failure("the PC could not prove its identity", Protocol.STATUS_REFUSED);

        SessionKeys keys = new SessionKeys(encrypt, prk, th, pcId, pcName);
        if (encrypt) channel.setKeys(keys.controlP2c, keys.controlC2p);
        return keys;
    }

    /** Opens a media channel on an already-authenticated session. */
    public static void attach(RecordChannel channel, SessionKeys keys, int channelType) throws IOException {
        channel.write(new Wire.Writer().bytes(Protocol.ATTACH_MAGIC).u8(channelType).bytes(keys.sessionId)
                .bytes(keys.attachProof(channelType)).toByteArray());
        byte[] reply = channel.read();
        if (reply.length != 1 || reply[0] != 0) throw new IOException("the PC refused the media channel");
        if (keys.encrypted) {
            byte[] key = channelType == Protocol.CHANNEL_VIDEO ? keys.videoP2c : keys.audioP2c;
            channel.setKeys(key, null);
        }
    }

    static byte[] derive(byte[] prk, String label, byte[] th, int length) {
        return Crypto.hkdfExpand(prk, concat(Crypto.utf8("dexium/v1/" + label), th), length);
    }

    private static byte[] concat(byte[] a, byte[] b) {
        byte[] c = new byte[a.length + b.length];
        System.arraycopy(a, 0, c, 0, a.length);
        System.arraycopy(b, 0, c, a.length, b.length);
        return c;
    }

    public static String statusText(int status) {
        switch (status) {
            case Protocol.STATUS_UNKNOWN_PHONE: return "this PC doesn't know this phone; pair again";
            case Protocol.STATUS_REFUSED: return "the PC refused the connection";
            case Protocol.STATUS_BAD_VERSION: return "the PC runs an incompatible Dexium version";
            case Protocol.STATUS_BUSY: return "the PC is already showing another phone";
            default: return "unexpected status " + status;
        }
    }
}
