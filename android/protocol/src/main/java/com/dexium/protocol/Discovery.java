package com.dexium.protocol;

import java.io.IOException;

/**
 * LAN discovery. The phone broadcasts {@code "DXDISC1" | nonce[4]} to UDP {@link Protocol#DISCOVERY_PORT}
 * on every interface (Wi-Fi, USB tethering, Ethernet). Each Dexium PC answers to the sender with
 * {@code "DXHERE1" | nonce[4] | u16 tcpPort | id[16] | str16 name}.
 */
public final class Discovery {
    private Discovery() {}

    public static final class Reply {
        public final int port;
        public final byte[] pcId;
        public final String name;

        Reply(int port, byte[] pcId, String name) {
            this.port = port;
            this.pcId = pcId;
            this.name = name;
        }
    }

    public static byte[] request(byte[] nonce) {
        return new Wire.Writer().bytes(Protocol.DISCOVER_MAGIC).bytes(nonce).toByteArray();
    }

    /** Parses a reply; returns null if it isn't a Dexium reply for this nonce. */
    public static Reply parseReply(byte[] data, int length, byte[] nonce) {
        try {
            byte[] exact = new byte[length];
            System.arraycopy(data, 0, exact, 0, length);
            Wire.Reader r = new Wire.Reader(exact);
            if (!Crypto.equal(r.bytes(7), Protocol.DISCOVER_REPLY_MAGIC)) return null;
            if (!Crypto.equal(r.bytes(4), nonce)) return null;
            int port = r.u16();
            byte[] id = r.bytes(16);
            String name = r.str16();
            return new Reply(port, id, name);
        } catch (IOException e) {
            return null;
        }
    }
}
