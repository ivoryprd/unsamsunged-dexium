package com.dexium.app

import com.dexium.protocol.Crypto
import com.dexium.protocol.Handshake
import com.dexium.protocol.Protocol
import com.dexium.protocol.RecordChannel
import java.net.InetSocketAddress
import java.net.Socket

/** Pairs with a PC using the 6-digit code it shows. Runs the handshake in the app (no Shizuku needed). */
object Pairing {
    /** Returns the paired PC, or throws with a message for the user. */
    fun pair(settings: AppSettings, host: String, port: Int, code: String): PairedPc {
        Socket().use { s ->
            s.connect(InetSocketAddress(host, port), 5000)
            s.soTimeout = 10000
            val ch = RecordChannel(s)
            val keys = Handshake.runPhone(ch, Crypto.unhex(settings.phoneId), settings.phoneName, Protocol.AUTH_PAIRING, true, true) { _, _, _ ->
                Crypto.pairingCodeKey(code)
            }
            val pc = PairedPc(Crypto.hex(keys.pcId), keys.pcName, Crypto.hex(keys.pairingKey), host, port)
            settings.savePc(pc)
            return pc
        }
    }
}
