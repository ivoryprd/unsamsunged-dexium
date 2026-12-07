package com.dexium.app

import com.dexium.protocol.Crypto
import com.dexium.protocol.Discovery
import com.dexium.protocol.Protocol
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

data class FoundPc(val id: String, val name: String, val host: String, val port: Int)

/** Finds Dexium PCs on every local network (Wi-Fi, USB tethering, Ethernet) by UDP broadcast. */
object PcDiscovery {
    fun scan(timeoutMs: Int = 1500): List<FoundPc> {
        val nonce = Crypto.random(4)
        val request = Discovery.request(nonce)
        val found = LinkedHashMap<String, FoundPc>()
        DatagramSocket().use { socket ->
            socket.broadcast = true
            socket.soTimeout = 200
            val targets = broadcastAddresses() + InetAddress.getByName("255.255.255.255")
            val deadline = System.currentTimeMillis() + timeoutMs
            var nextSend = 0L
            val buf = ByteArray(512)
            while (System.currentTimeMillis() < deadline) {
                if (System.currentTimeMillis() >= nextSend) {
                    for (t in targets) runCatching { socket.send(DatagramPacket(request, request.size, t, Protocol.DISCOVERY_PORT)) }
                    nextSend = System.currentTimeMillis() + 500
                }
                val packet = DatagramPacket(buf, buf.size)
                try {
                    socket.receive(packet)
                } catch (e: SocketTimeoutException) {
                    continue
                }
                val reply = Discovery.parseReply(packet.data, packet.length, nonce) ?: continue
                val id = Crypto.hex(reply.pcId)
                found[id] = FoundPc(id, reply.name, packet.address.hostAddress ?: continue, reply.port)
            }
        }
        return found.values.toList()
    }

    private fun broadcastAddresses(): List<InetAddress> = runCatching {
        NetworkInterface.getNetworkInterfaces().toList().filter { it.isUp && !it.isLoopback }
            .flatMap { it.interfaceAddresses }.filter { it.address is Inet4Address }.mapNotNull { it.broadcast }
    }.getOrDefault(emptyList())
}
