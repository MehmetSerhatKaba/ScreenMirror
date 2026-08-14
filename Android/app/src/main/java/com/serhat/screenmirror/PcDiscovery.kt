package com.serhat.screenmirror

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException

/**
 * PC tarafındaki DiscoveryService ile eşleşir.
 * UDP broadcast ile ağdaki PC'yi arar, PC "SCREEN_MIRROR_HERE:<isim>:<port>" ile cevap verince
 * o PC'nin IP adresini ve stream portunu döner. Kullanıcının elle IP girmesine gerek kalmaz.
 */
data class DiscoveredPc(val ipAddress: String, val name: String, val streamPort: Int)

class PcDiscovery {

    companion object {
        private const val DISCOVER_PORT = 50000
        private const val DISCOVER_MESSAGE = "SCREEN_MIRROR_DISCOVER"
        private const val RESPONSE_PREFIX = "SCREEN_MIRROR_HERE:"
        private const val TIMEOUT_MS = 3000
    }

    /**
     * Ağa broadcast discovery mesajı gönderir ve TIMEOUT_MS süresince gelen cevapları toplar.
     * Aynı anda birden fazla PC açıksa hepsini listeler (kullanıcı hangisine bağlanacağını seçer).
     */
    suspend fun discoverPcs(): List<DiscoveredPc> = withContext(Dispatchers.IO) {
        val found = mutableListOf<DiscoveredPc>()
        val socket = DatagramSocket().apply {
            broadcast = true
            soTimeout = TIMEOUT_MS
        }

        try {
            val messageBytes = DISCOVER_MESSAGE.toByteArray()
            val broadcastAddress = InetAddress.getByName("255.255.255.255")
            val sendPacket = DatagramPacket(messageBytes, messageBytes.size, broadcastAddress, DISCOVER_PORT)
            socket.send(sendPacket)

            val buffer = ByteArray(1024)
            val deadline = System.currentTimeMillis() + TIMEOUT_MS

            while (System.currentTimeMillis() < deadline) {
                try {
                    val receivePacket = DatagramPacket(buffer, buffer.size)
                    socket.receive(receivePacket)

                    val message = String(receivePacket.data, 0, receivePacket.length)
                    if (message.startsWith(RESPONSE_PREFIX)) {
                        val parts = message.removePrefix(RESPONSE_PREFIX).split(":")
                        if (parts.size == 2) {
                            val pcName = parts[0]
                            val port = parts[1].toIntOrNull() ?: continue
                            val ip = receivePacket.address.hostAddress ?: continue

                            // Aynı PC'den birden fazla cevap gelirse tekrar ekleme
                            if (found.none { it.ipAddress == ip }) {
                                found.add(DiscoveredPc(ip, pcName, port))
                            }
                        }
                    }
                } catch (e: SocketTimeoutException) {
                    break
                }
            }
        } finally {
            socket.close()
        }

        found
    }
}
