package com.dexium.protocol;

import static org.junit.jupiter.api.Assertions.*;

import java.io.IOException;
import java.io.PipedInputStream;
import java.io.PipedOutputStream;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.interfaces.XECPrivateKey;
import java.security.interfaces.XECPublicKey;
import java.math.BigInteger;
import java.security.spec.NamedParameterSpec;
import java.security.spec.XECPublicKeySpec;
import javax.crypto.KeyAgreement;
import org.junit.jupiter.api.Test;

class CryptoTest {
    private static byte[] h(String s) { return Crypto.unhex(s); }

    @Test
    void x25519_rfc7748_scalar_vector() {
        byte[] k = h("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4");
        byte[] u = h("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c");
        assertEquals("c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552", Crypto.hex(X25519.scalarMult(k, u)));
    }

    @Test
    void x25519_rfc7748_diffie_hellman() {
        byte[] a = h("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        byte[] b = h("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        assertEquals("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a", Crypto.hex(X25519.publicKey(a)));
        assertEquals("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f", Crypto.hex(X25519.publicKey(b)));
        String shared = "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742";
        assertEquals(shared, Crypto.hex(X25519.sharedSecret(a, X25519.publicKey(b))));
        assertEquals(shared, Crypto.hex(X25519.sharedSecret(b, X25519.publicKey(a))));
    }

    @Test
    void x25519_matches_jdk_for_random_keys() throws Exception {
        KeyPairGenerator kpg = KeyPairGenerator.getInstance("X25519");
        for (int i = 0; i < 20; i++) {
            KeyPair jdk = kpg.generateKeyPair();
            byte[] mine = X25519.generatePrivateKey(Crypto.RANDOM);
            byte[] myPub = X25519.publicKey(mine);
            // JDK computes shared(jdkPriv, myPub); we compute shared(mine, jdkPub)
            KeyAgreement ka = KeyAgreement.getInstance("X25519");
            ka.init(jdk.getPrivate());
            ka.doPhase(KeyFactory.getInstance("X25519").generatePublic(
                    new XECPublicKeySpec(NamedParameterSpec.X25519, littleEndian(myPub))), true);
            byte[] expected = ka.generateSecret();
            byte[] jdkPub = toLittleEndian32(((XECPublicKey) jdk.getPublic()).getU());
            assertArrayEquals(expected, X25519.sharedSecret(mine, jdkPub));
            assertNotNull((XECPrivateKey) jdk.getPrivate());
        }
    }

    private static BigInteger littleEndian(byte[] b) {
        byte[] be = new byte[b.length];
        for (int i = 0; i < b.length; i++) be[i] = b[b.length - 1 - i];
        return new BigInteger(1, be);
    }

    private static byte[] toLittleEndian32(BigInteger u) {
        byte[] be = u.toByteArray();
        byte[] le = new byte[32];
        for (int i = 0; i < be.length && i < 32; i++) le[i] = be[be.length - 1 - i];
        return le;
    }

    @Test
    void hkdf_rfc5869_case1() {
        byte[] ikm = h("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b");
        byte[] salt = h("000102030405060708090a0b0c");
        byte[] info = h("f0f1f2f3f4f5f6f7f8f9");
        byte[] prk = Crypto.hkdfExtract(salt, ikm);
        assertEquals("077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5", Crypto.hex(prk));
        assertEquals("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865",
                Crypto.hex(Crypto.hkdfExpand(prk, info, 42)));
    }

    @Test
    void aead_round_trip_and_tamper_detection() throws Exception {
        byte[] key = Crypto.random(32);
        Aead tx = new Aead(key), rx = new Aead(key);
        byte[] msg = Crypto.utf8("hello DeX");
        byte[] sealed = tx.seal(msg, 0, msg.length);
        assertEquals(msg.length + Aead.TAG_SIZE, sealed.length);
        assertArrayEquals(msg, rx.open(sealed, 0, sealed.length));
        byte[] sealed2 = tx.seal(msg, 0, msg.length);
        sealed2[0] ^= 1;
        assertThrows(Exception.class, () -> rx.open(sealed2, 0, sealed2.length));
    }

    @Test
    void records_round_trip_encrypted() throws IOException {
        PipedInputStream pin = new PipedInputStream(1 << 20);
        PipedOutputStream pout = new PipedOutputStream(pin);
        RecordChannel writer = new RecordChannel(new PipedInputStream(), pout);
        RecordChannel reader = new RecordChannel(pin, new java.io.ByteArrayOutputStream());
        byte[] key = Crypto.random(32);
        writer.setKeys(key, null);
        reader.setKeys(null, key);
        for (int i = 0; i < 5; i++) writer.write(new byte[] {(byte) i, 1, 2, 3});
        for (int i = 0; i < 5; i++) assertArrayEquals(new byte[] {(byte) i, 1, 2, 3}, reader.read());
    }

    @Test
    void pairing_code_key_ignores_whitespace() {
        assertArrayEquals(Crypto.pairingCodeKey("123456"), Crypto.pairingCodeKey(" 123456\n"));
    }
}
