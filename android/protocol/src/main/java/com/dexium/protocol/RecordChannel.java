package com.dexium.protocol;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.DataInputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.security.GeneralSecurityException;

/**
 * Length-prefixed records over a byte stream: {@code u32 length | body}. Once keys are installed,
 * bodies are ChaCha20-Poly1305 sealed. Writes are thread-safe; reads must come from one thread.
 */
public final class RecordChannel {
    private final DataInputStream in;
    private final OutputStream out;
    private final Object writeLock = new Object();
    private Aead sendAead, receiveAead;

    public RecordChannel(InputStream in, OutputStream out) {
        this.in = new DataInputStream(new BufferedInputStream(in, 64 * 1024));
        this.out = new BufferedOutputStream(out, 64 * 1024);
    }

    /** Enables encryption from the next record on. Null keys keep that direction in plaintext. */
    public void setKeys(byte[] sendKey, byte[] receiveKey) {
        synchronized (writeLock) {
            sendAead = sendKey == null ? null : new Aead(sendKey);
        }
        receiveAead = receiveKey == null ? null : new Aead(receiveKey);
    }

    public void write(byte[] body) throws IOException {
        write(body, 0, body.length);
    }

    public void write(byte[] body, int off, int len) throws IOException {
        synchronized (writeLock) {
            byte[] data = body;
            int dOff = off, dLen = len;
            if (sendAead != null) {
                data = sendAead.seal(body, off, len);
                dOff = 0;
                dLen = data.length;
            }
            if (dLen > Protocol.MAX_RECORD) throw new IOException("record too large: " + dLen);
            out.write(dLen >>> 24);
            out.write(dLen >>> 16);
            out.write(dLen >>> 8);
            out.write(dLen);
            out.write(data, dOff, dLen);
            out.flush();
        }
    }

    /** Reads one record body; throws EOFException at end of stream. */
    public byte[] read() throws IOException {
        int len;
        try {
            len = in.readInt();
        } catch (EOFException e) {
            throw e;
        }
        if (len < 0 || len > Protocol.MAX_RECORD) throw new IOException("bad record length " + len);
        byte[] data = new byte[len];
        in.readFully(data);
        if (receiveAead == null) return data;
        try {
            return receiveAead.open(data, 0, data.length);
        } catch (GeneralSecurityException e) {
            throw new IOException("record authentication failed", e);
        }
    }
}
