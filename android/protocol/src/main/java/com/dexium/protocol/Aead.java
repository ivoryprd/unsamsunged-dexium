package com.dexium.protocol;

import java.security.GeneralSecurityException;
import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * ChaCha20-Poly1305 (RFC 8439) for one direction of one channel. The nonce is a 64-bit record
 * counter, so each key is never used twice with the same nonce; keys are unique per channel and
 * direction. On Android this runs in Conscrypt's native code.
 */
public final class Aead {
    public static final int TAG_SIZE = 16;
    private final SecretKeySpec key;
    private final Cipher cipher;
    private long counter;

    public Aead(byte[] key) {
        if (key.length != 32) throw new IllegalArgumentException("key must be 32 bytes");
        this.key = new SecretKeySpec(key, "ChaCha20");
        this.cipher = newCipher();
    }

    private static Cipher newCipher() {
        for (String name : new String[] {"ChaCha20-Poly1305", "ChaCha20/Poly1305/NoPadding"}) {
            try {
                return Cipher.getInstance(name);
            } catch (GeneralSecurityException ignored) {
                // try the next name: JDK and Android (Conscrypt) use different names
            }
        }
        throw new IllegalStateException("ChaCha20-Poly1305 is not available");
    }

    private IvParameterSpec nextNonce() {
        if (counter == Long.MAX_VALUE) throw new IllegalStateException("nonce space exhausted");
        byte[] n = new byte[12];
        long c = counter++;
        for (int i = 0; i < 8; i++) n[11 - i] = (byte) (c >>> (8 * i));
        return new IvParameterSpec(n);
    }

    public byte[] seal(byte[] plain, int off, int len) {
        try {
            cipher.init(Cipher.ENCRYPT_MODE, key, nextNonce());
            return cipher.doFinal(plain, off, len);
        } catch (GeneralSecurityException e) {
            throw new IllegalStateException(e);
        }
    }

    public byte[] open(byte[] sealed, int off, int len) throws GeneralSecurityException {
        cipher.init(Cipher.DECRYPT_MODE, key, nextNonce());
        return cipher.doFinal(sealed, off, len);
    }
}
